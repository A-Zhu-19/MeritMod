using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;
using TaleWorlds.ObjectSystem;

namespace MeritMod.Core
{
    /// <summary>
    /// 荣军院护民队 · **拨兵 / 回收**（2026-09-16，维护者需求）。
    ///
    /// 【需求】村民队伍出村时，把护民队的兵**拨给**它护航；村民队伍回村时**收回**护民队。
    ///
    /// 【为什么用「状态机轮询」而不是事件】
    ///   ⚠️ 反编译实证：`CampaignEvents` 里**没有**"离开定居点"事件（只有 `SettlementEntered` 系列），
    ///   所以"村民出村"这件事无法用事件捕获，必须靠每小时巡检队伍状态
    ///   （挂 `HourlyTickPartyEvent`，原生 `VillagerCampaignBehavior` 用的也是它）。
    ///
    /// 【状态机】只看**本荣军院村庄的村民队伍**（`IsVillager && HomeSettlement == 荣军院村`）：
    ///   · `CurrentSettlement != 本村`（在路上 / 在贸易城镇）且尚未拨过 → **拨兵 + 登记**
    ///   · `CurrentSettlement == 本村`（回来了）且已拨过          → **回收 + 销登记**
    ///   ⚠️ 村民队伍回村后**不会被销毁**，停在村里等下次派遣复用（原生行为），
    ///     所以"在本村"就是可靠的"已回村"判据。
    ///
    /// 【不丢档案 —— 三道保险】档案是**按位置分仓**的，而护民队的位置 id 与驻军同池
    ///   （= `settlement.StringId`，见 `MeritDataManager.GetPartyLocationId` 的荣军院分支）。
    ///   ⇒ 兵从护民队挪到村民队伍身上时，**档案位置完全不动**，因此：
    ///     ① 正常往返：只动 `MemberRoster` 实体，档案原地不动，一个都不会丢；
    ///     ② 途中战损：回收时按「登记数 vs 村民队伍里实际数」的差额调
    ///        `RemoveTroopsFromBatches(..., dismissReason:"护民队阵亡")` **销账留档**（是阵亡记录，不是凭空消失）；
    ///     ③ 队伍被摧毁：`MobilePartyDestroyed` 时把该村剩余登记全部销账。
    ///
    /// ⚠️ 村民队伍**不消耗食物**（`DefaultMobilePartyFoodConsumptionModel:93` 直接 `return !IsVillager`），
    ///   所以往里塞多少兵都不会把它饿死；速度也是固定值，不受兵力影响。
    /// </summary>
    internal sealed class MeritHallEscortDispatchBehavior : CampaignBehaviorBase
    {
        private const string SaveKey = "MeritEscortLent";

        /// <summary>
        /// 外派登记，每项一个元素：`"村庄id|兵种id|数量"`。
        /// ⚠️ 刻意用**扁平 List&lt;string&gt;** 而不是嵌套字典：项目铁律第 8 条 ——
        ///   原生存档器容不下复杂对象图，内嵌只放 `List&lt;string&gt;`（元素都远小于 32KB）。
        /// </summary>
        private static List<string> _lent = new List<string>();

        /// <summary>
        /// 【新开战役必须清】`_lent` 是**静态**外派登记，而「开新档」在**同一游戏进程**里做：
        /// 不清的话旧档「借给护民队的兵」会算进新档的账。由 `MeritCampaignBehavior.OnNewGame` 调用。
        /// （读档路径没这问题：`SyncData` 后会 `if (_lent == null) _lent = new List&lt;string&gt;();` 重建。）
        /// </summary>
        public static void Clear()
        {
            try { _lent = new List<string>(); }
            catch (Exception ex) { MeritModSubModule.LogError("MeritHallEscortDispatchBehavior.Clear异常", ex); }
        }

        public override void RegisterEvents()
        {
            CampaignEvents.HourlyTickPartyEvent.AddNonSerializedListener(this, OnHourlyTickParty);
            CampaignEvents.MobilePartyDestroyed.AddNonSerializedListener(this, OnPartyDestroyed);
            CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, OnDailySweep);
        }

        public override void SyncData(IDataStore dataStore)
        {
            try
            {
                dataStore.SyncData(SaveKey, ref _lent);
                if (_lent == null) _lent = new List<string>();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("护民队外派登记存档异常", ex);
            }
        }

        // ───────────────────────── 登记表 ─────────────────────────

        private static string MakeKey(string villageId, string troopId)
        {
            return villageId + "|" + troopId;
        }

        private static void AddLent(string villageId, string troopId, int count)
        {
            if (count <= 0) return;
            string prefix = villageId + "|" + troopId + "|";
            for (int i = 0; i < _lent.Count; i++)
            {
                if (!_lent[i].StartsWith(prefix, StringComparison.Ordinal)) continue;
                int old = 0;
                try { int.TryParse(_lent[i].Substring(prefix.Length), out old); } catch { }
                _lent[i] = prefix + (old + count);
                return;
            }
            _lent.Add(prefix + count);
        }

        private static bool HasLent(string villageId)
        {
            string prefix = villageId + "|";
            for (int i = 0; i < _lent.Count; i++)
                if (_lent[i].StartsWith(prefix, StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>
        /// 某村当前**外派在村民队伍里**的护民队总人数（外派登记表求和）。
        ///
        /// ⚠️ 【为什么必须存在这个方法】护民队**基本常年都是外派的**：村民队伍一出村就把
        ///   **全部健康兵**拨走（`Dispatch` 只把伤员留在本队），所以
        ///   `escort.MemberRoster.TotalManCount`（= `MeritHallEscortService.CountEscort`）
        ///   通常只剩零头、甚至恒为 0 —— 想统计"这个荣军院到底有多少护民队兵力"，
        ///   **必须把外派登记一起算上**。
        ///
        /// ⚠️ 与留守部分**不会重复计**：拨出去的人已经从护民队 roster 里扣掉了
        ///   （`src.AddToCounts(c, -n)`），两部分天然互斥。
        ///
        /// ⚠️ 另一边：护民队部队**被拆/找不到**时 `GetEscort` 返回 null，但登记表还在 ⇒
        ///   本方法照样能报出人数（这也是它比 `CountEscort` 更可靠的地方）。
        /// </summary>
        public static int CountLent(string villageId)
        {
            if (string.IsNullOrEmpty(villageId)) return 0;
            try
            {
                int total = 0;
                List<KeyValuePair<string, int>> lent = GetLentOf(villageId);
                for (int i = 0; i < lent.Count; i++) total += lent[i].Value;
                return total;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("护民队外派人数统计异常", ex);
                return 0;
            }
        }

        /// <summary>取某村的全部登记（返回 "兵种id" → 数量）</summary>
        private static List<KeyValuePair<string, int>> GetLentOf(string villageId)
        {
            var list = new List<KeyValuePair<string, int>>();
            string prefix = villageId + "|";
            for (int i = 0; i < _lent.Count; i++)
            {
                if (!_lent[i].StartsWith(prefix, StringComparison.Ordinal)) continue;
                string rest = _lent[i].Substring(prefix.Length);
                int bar = rest.LastIndexOf('|');
                if (bar <= 0) continue;
                string troopId = rest.Substring(0, bar);
                int n = 0;
                try { int.TryParse(rest.Substring(bar + 1), out n); } catch { }
                if (n > 0) list.Add(new KeyValuePair<string, int>(troopId, n));
            }
            return list;
        }

        private static void ClearLent(string villageId)
        {
            string prefix = villageId + "|";
            _lent.RemoveAll(x => x != null && x.StartsWith(prefix, StringComparison.Ordinal));
        }

        private static CharacterObject FindTroop(string troopId)
        {
            if (string.IsNullOrEmpty(troopId)) return null;
            try { return MBObjectManager.Instance.GetObject<CharacterObject>(troopId); }
            catch { return null; }
        }

        private static int CountInRoster(TroopRoster roster, CharacterObject c)
        {
            if (roster == null || c == null) return 0;
            try
            {
                int total = 0;
                for (int i = 0; i < roster.Count; i++)
                {
                    var el = roster.GetElementCopyAtIndex(i);
                    if (el.Character != null && el.Character.StringId == c.StringId) total += el.Number;
                }
                return total;
            }
            catch { return 0; }
        }

        // ───────────────────────── 状态机 ─────────────────────────

        private void OnHourlyTickParty(MobileParty mp)
        {
            try
            {
                if (mp == null || !mp.IsActive || !mp.IsVillager) return;

                Settlement home = null;
                try { home = mp.HomeSettlement; } catch { }
                if (home == null) return;

                // 只认**本荣军院的**村民队伍；其余村庄（含所有原生村子）一律不碰
                if (!MeritHallManager.IsMeritHall(home)) return;

                string villageId = home.StringId;
                bool inHomeVillage;
                try { inHomeVillage = (mp.CurrentSettlement == home); } catch { inHomeVillage = false; }

                if (inHomeVillage) Reclaim(mp, home, villageId);
                else Dispatch(mp, home, villageId);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("护民队拨兵状态机异常", ex);
            }
        }

        /// <summary>把护民队的兵拨给正在外出的村民队伍</summary>
        private void Dispatch(MobileParty villager, Settlement home, string villageId)
        {
            if (HasLent(villageId)) return;   // 这一趟已经拨过了（防重复）

            MobileParty escort = MeritHallEscortService.GetEscort(home);
            if (escort == null || !escort.IsActive) return;

            TroopRoster src;
            try { src = escort.MemberRoster; } catch { src = null; }
            if (src == null || src.TotalManCount <= 0) return;

            // ⚠️ 先**快照**再改：绝不能边遍历 roster 边 AddToCounts（会改到正在遍历的集合）
            var snapshot = new List<KeyValuePair<CharacterObject, int>>();
            try
            {
                for (int i = 0; i < src.Count; i++)
                {
                    var el = src.GetElementCopyAtIndex(i);
                    if (el.Character == null || el.Number <= 0) continue;
                    // 只拨**健康**的兵；伤员留在护民队养着（它们本来也打不了仗）
                    int healthy = el.Number - el.WoundedNumber;
                    if (healthy <= 0) continue;
                    snapshot.Add(new KeyValuePair<CharacterObject, int>(el.Character, healthy));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("护民队拨兵：读取护民队失败", ex);
                return;
            }

            if (snapshot.Count == 0) return;

            int moved = 0;
            for (int i = 0; i < snapshot.Count; i++)
            {
                CharacterObject c = snapshot[i].Key;
                int n = snapshot[i].Value;
                try
                {
                    villager.MemberRoster.AddToCounts(c, n);
                    src.AddToCounts(c, -n);
                    AddLent(villageId, c.StringId, n);
                    moved += n;
                }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError(string.Format(
                        "护民队拨兵失败：{0} x{1}", c != null ? c.StringId : "?", n), ex);
                }
            }

            if (moved > 0)
            {
                MeritDebug.Log("荣军院", string.Format(
                    "[护民队] {0} 村民队伍外出，已拨 {1} 人护航（护民队剩余 {2}，登记 {3} 项）",
                    villageId, moved, SafeCount(src), GetLentOf(villageId).Count));
            }
        }

        /// <summary>村民队伍回村后，把兵收回护民队；不足的部分按阵亡销账留档</summary>
        private void Reclaim(MobileParty villager, Settlement home, string villageId)
        {
            if (!HasLent(villageId)) return;   // 这一趟没拨过

            MobileParty escort = MeritHallEscortService.GetEscort(home);
            if (escort == null || !escort.IsActive)
            {
                // 护民队暂时不在（被拆/未建）：**保留登记**，等它重建后再收。
                // 村民队伍里的兵此刻仍挂着档案（位置是本村），不会丢。
                return;
            }

            TroopRoster dst;
            try { dst = escort.MemberRoster; } catch { dst = null; }
            if (dst == null) return;

            List<KeyValuePair<string, int>> lent = GetLentOf(villageId);
            int back = 0, lost = 0, day = MeritDataManager.GetCurrentDay();

            for (int i = 0; i < lent.Count; i++)
            {
                string troopId = lent[i].Key;
                int want = lent[i].Value;
                CharacterObject c = FindTroop(troopId);
                if (c == null) continue;

                int actual = CountInRoster(villager.MemberRoster, c);
                int give = Math.Min(want, actual);

                try
                {
                    if (give > 0)
                    {
                        villager.MemberRoster.AddToCounts(c, -give);
                        dst.AddToCounts(c, give);
                        back += give;
                    }
                }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError(string.Format("护民队回收失败：{0} x{1}", troopId, give), ex);
                    continue;
                }

                int missing = want - give;
                if (missing > 0)
                {
                    // 差额 = 这一趟折损掉了 ⇒ **销账留档**（记为阵亡），而不是放任档案挂着
                    lost += missing;
                    try
                    {
                        MeritDataManager.RemoveTroopsFromBatches(
                            troopId, missing, MeritDataManager.GetEscortLocationId(villageId),
                            includeVeterans: true, currentDay: day, dismissReason: "护民队阵亡");
                    }
                    catch (Exception ex)
                    {
                        MeritModSubModule.LogError(string.Format("护民队阵亡销账失败：{0} x{1}", troopId, missing), ex);
                    }
                }
            }

            ClearLent(villageId);
            MeritDebug.Log("荣军院", string.Format(
                "[护民队] {0} 村民队伍回村，已收回 {1} 人（阵亡销账 {2} 人，护民队现有 {3}）",
                villageId, back, lost, SafeCount(dst)));
        }

        /// <summary>
        /// 【**搬迁前强制回收**】把外派在村民队伍里的护民队兵**立刻**收回护民队。
        ///
        /// ⚠️⚠️ 为什么必须在 `MeritHallManager.MoveHall` / `Restore` **之前**调（2026-09-18 实测踩坑）：
        ///   搬迁时那些兵通常正外派在村民队伍里护航 ⇒ `GetEscort(from)` 只看到"队里剩 0 人"，
        ///   编制搬了 0 人；随后 `Restore` 会 `RemoveEscort`（拆护民队），而每日巡检发现"这个村已不是荣军院"
        ///   就把整条外派登记**当悬空销账**（`dismissReason: "荣军院已撤销"`）——
        ///   **可那些人实际还在村民队伍里跟着跑** ⇒ 档案销了、人还在 = 数据不一致，玩家再也收不回来。
        ///   （实测日志：`搬迁完成…护民队 0 人` + `清理悬空外派登记 171 人`。）
        ///
        /// 本方法只把兵从村民队伍搬回护民队并清登记；**护民队不在时不销账、保留登记**（交给后续逻辑）。
        /// </summary>
        public static void ForceReclaimVillage(string villageId, string reason)
        {
            try
            {
                if (string.IsNullOrEmpty(villageId)) return;
                if (!HasLent(villageId))
                {
                    MeritDebug.Log("荣军院", string.Format("[护民队] {0} 没有外派登记，无需强制回收（{1}）",
                        villageId, reason ?? "-"));
                    return;
                }

                Settlement s = null;
                try { s = Settlement.Find(villageId); } catch { }
                if (s == null)
                {
                    MeritDebug.Log("荣军院", string.Format("[护民队] {0} 强制回收跳过：找不到该村庄", villageId));
                    return;
                }

                MobileParty villager = null;
                try { villager = s.Village != null && s.Village.VillagerPartyComponent != null
                        ? s.Village.VillagerPartyComponent.MobileParty : null; } catch { }
                if (villager == null || !villager.IsActive || villager.MemberRoster == null)
                {
                    // 村民队伍不在（已被摧毁/解散）⇒ 不在此处销账，交给覆灭处理与每日巡检
                    MeritDebug.Log("荣军院", string.Format(
                        "[护民队] {0} 强制回收跳过：村民队伍不在（{1}）", villageId, reason ?? "-"));
                    return;
                }

                MobileParty escort = MeritHallEscortService.GetEscort(s);
                if (escort == null || !escort.IsActive || escort.MemberRoster == null)
                {
                    // ⚠️ 护民队不在就不动：**保留登记**（宁可留着，也不能把还在村民队里的兵销成阵亡）
                    MeritDebug.Log("荣军院", string.Format(
                        "[护民队] {0} 强制回收跳过：护民队不在（保留登记，不销账）（{1}）", villageId, reason ?? "-"));
                    return;
                }

                List<KeyValuePair<string, int>> lent = GetLentOf(villageId);
                int back = 0;
                for (int i = 0; i < lent.Count; i++)
                {
                    CharacterObject c = FindTroop(lent[i].Key);
                    if (c == null) continue;
                    int actual = CountInRoster(villager.MemberRoster, c);
                    int give = Math.Min(lent[i].Value, actual);
                    if (give <= 0) continue;
                    try
                    {
                        villager.MemberRoster.AddToCounts(c, -give);
                        escort.MemberRoster.AddToCounts(c, give);
                        back += give;
                    }
                    catch (Exception ex)
                    {
                        MeritModSubModule.LogError(string.Format("护民队强制回收失败：{0} x{1}", lent[i].Key, give), ex);
                    }
                }
                ClearLent(villageId);
                MeritDebug.Log("荣军院", string.Format(
                    "[护民队] {0} 已强制回收外派人员 {1} 人（原因：{2}，护民队现有 {3}）",
                    villageId, back, reason ?? "-", SafeCount(escort.MemberRoster)));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("护民队强制回收异常", ex);
            }
        }

        /// <summary>村民队伍在途中被击溃/解散 ⇒ 该村剩余登记全部销账留档</summary>
        private void OnPartyDestroyed(MobileParty mp, PartyBase destroyer)
        {
            try
            {
                if (mp == null || !mp.IsVillager) return;

                Settlement home = null;
                try { home = mp.HomeSettlement; } catch { }
                if (home == null) return;

                string villageId = home.StringId;
                if (!HasLent(villageId)) return;

                int lost = 0, day = MeritDataManager.GetCurrentDay();
                List<KeyValuePair<string, int>> lent = GetLentOf(villageId);
                for (int i = 0; i < lent.Count; i++)
                {
                    lost += lent[i].Value;
                    try
                    {
                        MeritDataManager.RemoveTroopsFromBatches(
                            lent[i].Key, lent[i].Value, MeritDataManager.GetEscortLocationId(villageId),
                            includeVeterans: true, currentDay: day, dismissReason: "护民队随村民队伍覆灭");
                    }
                    catch (Exception ex)
                    {
                        MeritModSubModule.LogError("护民队覆灭销账失败", ex);
                    }
                }
                ClearLent(villageId);

                MeritDebug.Log("荣军院", string.Format(
                    "[护民队] {0} 村民队伍在途中覆灭，外派 {1} 人全部销账（已留阵亡记录）", villageId, lost));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("护民队覆灭处理异常", ex);
            }
        }

        /// <summary>
        /// 每日巡检兜底：村庄已经不再是荣军院（被撤销/搬迁）时，把悬空的登记清掉并销账。
        /// ⚠️ 没有这一步，玩家撤销荣军院后登记会永远留在存档里。
        /// </summary>
        private void OnDailySweep()
        {
            try
            {
                if (_lent.Count == 0) return;

                var villages = new List<string>();
                for (int i = 0; i < _lent.Count; i++)
                {
                    string item = _lent[i];
                    if (string.IsNullOrEmpty(item)) continue;
                    int bar = item.IndexOf('|');
                    if (bar <= 0) continue;
                    string vid = item.Substring(0, bar);
                    if (!villages.Contains(vid)) villages.Add(vid);
                }

                for (int i = 0; i < villages.Count; i++)
                {
                    string vid = villages[i];
                    Settlement s = null;
                    try { s = Settlement.Find(vid); } catch { }
                    if (s != null && MeritHallManager.IsMeritHall(s)) continue;

                    int lost = 0, day = MeritDataManager.GetCurrentDay();
                    List<KeyValuePair<string, int>> lent = GetLentOf(vid);
                    for (int k = 0; k < lent.Count; k++)
                    {
                        lost += lent[k].Value;
                        try
                        {
                            MeritDataManager.RemoveTroopsFromBatches(
                                lent[k].Key, lent[k].Value, MeritDataManager.GetEscortLocationId(vid),
                                includeVeterans: true, currentDay: day, dismissReason: "荣军院已撤销");
                        }
                        catch { }
                    }
                    ClearLent(vid);
                    MeritDebug.Log("荣军院", string.Format(
                        "[护民队] {0} 已不是荣军院，清理悬空外派登记 {1} 人", vid, lost));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("护民队每日巡检异常", ex);
            }
        }

        private static int SafeCount(TroopRoster roster)
        {
            try { return roster != null ? roster.TotalManCount : 0; }
            catch { return 0; }
        }
    }
}
