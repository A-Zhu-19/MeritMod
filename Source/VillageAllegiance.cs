using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace MeritMod.Core
{
    /// <summary>
    /// 【村庄归附】（2026-10-24 · 维护者定案：「先按你说的做出来」）
    ///
    /// 【为什么必须自己记一张表】
    /// 原生**结构上不允许"单独占领一个村庄"** —— 已逐条核实（反编译 v1.4）：
    ///   · `Settlement.OwnerClan`（`Settlement.cs:490-508`）对村庄是 **只读派生**：
    ///       `if (Village != null) return Village.Bound.OwnerClan;` ⇒ 村庄的"主"永远是**它所属城镇**的主；
    ///   · `Village` 类里**根本没有 owner 字段**（`:36-47` 的 SaveableField 只有 `_villageState/_bound/_marketData`）；
    ///   · 连存档反序列化都写着 `if (clan != null && Town != null) Town.OwnerClan = clan;`（`Settlement.cs:1039-1043`）。
    ///   ⇒ 所以"我拥有这个村"只能是**我们自己的登记**，原生归属一行都不碰。
    ///
    /// 【红线（别再有人想走这两条路）】
    ///   · ⛔ **不调 `ChangeOwnerOfSettlementAction`**：它对村庄 100% 无效（改归属那句被
    ///     `settlement.IsFortification` 守住，村庄永远 false），**但它照样派发 `OnSettlementOwnerChanged`**，
    ///     而原生有 168 处监听 ⇒ 等于给一堆系统喂假事实，比不调更糟。
    ///   · ⛔ **不反射改 `Village.Bound`**：会打断贸易绑定 / 关税 / 巡逻缓存，且 `Village.MapFaction`
    ///     （`:124`，`=> Bound.MapFaction`，无判空）会跟着分裂。
    ///
    /// 【收益口径】
    ///   · 每日分成 = `(int)Village.Hearth × TaxBasePerHearth × TaxShareRatio` —— 与骑士领同一套"凭空口径"
    ///     （不是从原生税收里扣，见 `VassalEstateIncomeService` 的既有注释）。
    ///   · 村庄被劫掠/围攻（`VillageState != Normal`）⇒ 当日归零，与骑士领口径一致。
    /// </summary>
    [Serializable]
    public class VillageAllegianceRecord
    {
        /// <summary>村 `Settlement.StringId`（**主键**）</summary>
        public string VillageId { get; set; }

        /// <summary>宗主家族 id（= 玩家家族 `Clan.PlayerClan.StringId`）</summary>
        public string SuzerainClanId { get; set; }

        /// <summary>归附方式：0=要求归附（和平）｜1=武力接管</summary>
        public int Mode { get; set; }

        /// <summary>归附日（战役天数）</summary>
        public int StartDay { get; set; }

        /// <summary>抽成比例（默认 0.2；改它只影响这一座村）</summary>
        public float TaxShareRatio { get; set; }

        /// <summary>是否允许在此征兵（P0 只记着，消费点留到征兵批次）</summary>
        public bool LevyOn { get; set; }

        /// <summary>经手人 Hero id（要求归附时那位村长；用于"他还在不在"）</summary>
        public string SourceHeroId { get; set; }

        /// <summary>村名快照（防改名/易主后认不出）</summary>
        public string VillageNameSnapshot { get; set; }

        /// <summary>累计已到手的分成（展示用，不是金库）</summary>
        public double TotalIncome { get; set; }

        /// <summary>上次结算的战役天数</summary>
        public int LastSettleDay { get; set; }

        /// <summary>旧档自愈：补默认值</summary>
        public void EnsureDefaults()
        {
            if (TaxShareRatio <= 0f) TaxShareRatio = VillageAllegianceManager.DefaultShareRatio;
            if (TaxShareRatio > 1f) TaxShareRatio = 1f;
        }
    }

    /// <summary>村庄归附：唯一入口 + 唯一判据出口 + 唯一结算出口。</summary>
    internal static class VillageAllegianceManager
    {
        /// <summary>日志标签（搜 `[归附村]`）</summary>
        public const string LogTag = "归附村";

        /// <summary>独立存档键（⛔ 不动 `Merit_Ver`）</summary>
        public const string SaveKey = "Merit_VillageAllegiance";

        /// <summary>全部归附记录（唯一真源）</summary>
        public static List<VillageAllegianceRecord> Records { get; private set; } = new List<VillageAllegianceRecord>();

        // ══════════════════════ 数值口径（改这里，别在调用点各写一份）══════════════════════

        /// <summary>每户每日基准（与骑士领 `VassalTaxBasePerHearth` 同量级）</summary>
        public const float TaxBasePerHearth = 2f;

        /// <summary>默认抽成比例</summary>
        public const float DefaultShareRatio = 0.2f;

        /// <summary>
        /// 「要求归附」需要的**村长好感**（村里 Power 最高的那位名流）。
        /// ⚠️ 2026-10-24 当天从 **10 改成 0**：新档/旧档里玩家和村里名流的好感默认是 0，
        ///   门槛 10 会让菜单第一项**一上手就是灰的**，验收时会被误判成"功能坏了"。
        ///   现在的门槛 = **不敌对 + 3000 金**；想要关系门槛把这个数调回去即可（判据逻辑不用动）。
        /// </summary>
        public const int MinRelationToAlly = 0;

        /// <summary>「要求归附」的花费（第纳尔）</summary>
        public const int AllyCostGold = 3000;

        /// <summary>「武力接管」允许的最大距离（与村门口，单位≈地图单位）</summary>
        public const float ForceTakeRadius = 12f;

        /// <summary>归附方式：和平要求</summary>
        public const int ModePeaceful = 0;

        /// <summary>归附方式：武力接管</summary>
        public const int ModeForced = 1;

        // ══════════════════════ 查询 ══════════════════════

        public static VillageAllegianceRecord FindByVillage(string villageId)
        {
            if (string.IsNullOrEmpty(villageId) || Records == null) return null;
            for (int i = 0; i < Records.Count; i++)
            {
                VillageAllegianceRecord r = Records[i];
                if (r != null && string.Equals(r.VillageId, villageId, StringComparison.Ordinal)) return r;
            }
            return null;
        }

        public static VillageAllegianceRecord FindByVillage(Settlement s)
        {
            if (s == null) return null;
            return FindByVillage(s.StringId);
        }

        /// <summary>⭐ 全项目"这是不是我的归附村"的**唯一判据**（别在调用点各写一份）。</summary>
        public static bool IsAllegiance(Settlement s)
        {
            return FindByVillage(s) != null;
        }

        /// <summary>归附记录里的村对象（读档后靠 id 反解）</summary>
        public static Settlement ResolveVillage(string villageId)
        {
            if (string.IsNullOrEmpty(villageId)) return null;
            try { return Settlement.Find(villageId); } catch { return null; }
        }

        public static int CountActive()
        {
            return Records != null ? Records.Count : 0;
        }

        /// <summary>
        /// 归附村数量上限 = **玩家家族 Tier × 2**（与 `VassalClanService.MaxVassals` 同一口径）。
        ///
        /// ⚠️ 为什么必须有上限（2026-10-24 补 —— 第一版漏了这条）：
        ///   ① **产品**：没有上限就能把全图村庄一个个买下来，附庸家族（骑士领）那套"按功勋换封地"会被直接绕过；
        ///   ② **性能**：`MeritClanFinanceModel` 是**每帧**被家族面板 / Alt 明细调用的，它要遍历全部记录
        ///      ⇒ 记录数必须有界（Tier 6 = 12 座，每帧 12 次字典查找，可以接受；不设限则可能是几百次）。
        /// </summary>
        public static int MaxAllegiances()
        {
            try
            {
                Clan pc = Clan.PlayerClan;
                if (pc == null) return 0;
                int tier = pc.Tier;
                if (tier < 1) tier = 1;
                return Math.Max(1, tier * 2);
            }
            catch { return 1; }
        }

        /// <summary>
        /// ⭐ **"这座村是不是玩家可控的"唯一出口**（2026-10-24）。
        /// 覆盖两种：① 原生归玩家家族（`OwnerClan == PlayerClan`）② 已归附（本模块）。
        /// ⚠️ 荣军院的 4 处归属门、以及将来任何"玩家领地"判断，都必须调用它 ——
        ///   各写一份就会出现"改造能点、读档又被删"这种半死状态。
        /// </summary>
        public static bool IsPlayerControlledVillage(Settlement s)
        {
            if (s == null || !s.IsVillage) return false;
            if (IsAllegiance(s)) return true;
            try
            {
                Clan pc = Clan.PlayerClan;
                return pc != null && s.OwnerClan != null && s.OwnerClan == pc;
            }
            catch { return false; }
        }

        // ══════════════════════ 判据 ══════════════════════

        /// <summary>村里影响力最高的活名流（"村长"的现实对应物）</summary>
        public static Hero GetLeadingNotable(Settlement s)
        {
            try
            {
                if (s == null || s.Notables == null) return null;
                Hero best = null;
                float bestInfluence = -1f;
                for (int i = 0; i < s.Notables.Count; i++)
                {
                    Hero h = s.Notables[i];
                    if (h == null || !h.IsAlive) continue;
                    float inf = 0f;
                    // ⚠️ Hero 并没有 Influence（影响力是家族级的 Clan.Influence）⇒ 用 Hero.Power 当"村里最有分量"的排序键
                    try { inf = h.Power; } catch { }
                    if (inf > bestInfluence) { bestInfluence = inf; best = h; }
                }
                return best;
            }
            catch { return null; }
        }

        /// <summary>
        /// 能不能**要求归附**（和平）。
        /// ⚠️ 只读、无副作用（菜单条件里会被频繁调）。
        /// </summary>
        public static bool CanRequireAllegiance(Settlement s, out string reason)
        {
            reason = null;
            if (s == null) { reason = "无效据点"; return false; }
            if (!s.IsVillage) { reason = "只有村庄可以要求归附"; return false; }
            if (IsAllegiance(s)) { reason = "这座村庄已经归附你了"; return false; }

            int maxAlly = MaxAllegiances();
            if (CountActive() >= maxAlly)
            {
                int tierNow = 1;
                try { tierNow = Clan.PlayerClan != null ? Clan.PlayerClan.Tier : 1; } catch { }
                reason = string.Format("归附村已达上限（家族 {0} 级最多 {1} 座）", tierNow, maxAlly);
                return false;
            }

            // 战争状态 ⇒ 只能武力接管（和平要求在一个正在打你的村里没有意义）
            bool atWar = false;
            try { atWar = s.MapFaction != null && Hero.MainHero != null && s.MapFaction.IsAtWarWith(Hero.MainHero.MapFaction); } catch { }
            if (atWar) { reason = "这座村所属的派系正与你作战 ⇒ 只能「武力接管」"; return false; }

            Hero notable = GetLeadingNotable(s);
            if (notable == null) { reason = "村里没有可以谈的人（不认识的村庄）"; return false; }
            int rel = 0;
            try { rel = Hero.MainHero.GetRelation(notable); } catch { }
            if (rel < MinRelationToAlly)
            {
                reason = string.Format("村里没人信你（{0} 的好感 {1}，需要 {2}）", notable.Name, rel, MinRelationToAlly);
                return false;
            }

            Clan pc = Clan.PlayerClan;
            int gold = 0;
            try { gold = Hero.MainHero.Gold; } catch { }
            if (gold < AllyCostGold)
            {
                reason = string.Format("需要 {0} 第纳尔（你现在 {1}）", AllyCostGold, gold);
                return false;
            }

            if (pc == null) { reason = "玩家家族无效"; return false; }
            return true;
        }

        /// <summary>执行「要求归附」（扣钱 + 登记 + 日志）。</summary>
        public static bool TryRequireAllegiance(Settlement s, out string detail)
        {
            detail = null;
            string reason;
            if (!CanRequireAllegiance(s, out reason)) { detail = reason; return false; }
            bool paid = false;      // ⭐ 2026-10-24 补：扣钱与建记录之间任何一步炸掉 ⇒ 必须退钱
            try
            {
                GiveGoldAction.ApplyBetweenCharacters(Hero.MainHero, null, AllyCostGold, true);
                paid = true;
                VillageAllegianceRecord rec = BuildRecord(s, ModePeaceful, GetLeadingNotable(s));
                Records.Add(rec);
                SyncAllegianceBanner(s, true, "要求归附");   // ⭐ 挂玩家的旗（名字牌 / 村民队一起变）
                detail = string.Format("「{0}」已归附你（花费 {1} 第纳尔，抽成 {2:P0}）",
                    rec.VillageNameSnapshot, AllyCostGold, rec.TaxShareRatio);
                MeritDebug.LogPermanent(LogTag, "[归附村] ★新归附★ " + detail
                    + string.Format("｜户数={0}｜日分成≈{1}", rec.VillageNameSnapshot, EstimateDailyIncome(s, rec)));
                return true;
            }
            catch (Exception ex)
            {
                // ⭐ 失败退款（项目纪律：`VassalClanService` 那套「失败必须退还已付的钱」，
                //   我第一版漏了 —— 扣了 3000 却因为建记录炸掉而不退，玩家会白丢一笔钱且没有任何提示）。
                if (paid)
                {
                    try
                    {
                        GiveGoldAction.ApplyBetweenCharacters(null, Hero.MainHero, AllyCostGold, true);
                        MeritDebug.LogPermanent(LogTag, string.Format(
                            "★已退款★ 要求「{0}」归附失败，已把 {1} 第纳尔退回（原因：{2}）",
                            SafeName(s), AllyCostGold, ex.Message));
                    }
                    catch (Exception rex)
                    {
                        MeritDebug.LogPermanent(LogTag, string.Format(
                            "★退款失败★ 「{0}」归附失败且 {1} 第纳尔没能退回：{2}",
                            SafeName(s), AllyCostGold, rex.Message));
                    }
                }
                MeritModSubModule.LogError("归附村：要求归附失败", ex);
                detail = "归附过程出错（详见日志）";
                return false;
            }
        }

        /// <summary>能不能**武力接管**。</summary>
        public static bool CanForceTake(Settlement s, out string reason)
        {
            reason = null;
            if (s == null) { reason = "无效据点"; return false; }
            if (!s.IsVillage) { reason = "只有村庄可以武力接管"; return false; }
            if (IsAllegiance(s)) { reason = "这座村庄已经归附你了"; return false; }

            int maxAlly = MaxAllegiances();
            if (CountActive() >= maxAlly)
            {
                int tierNow = 1;
                try { tierNow = Clan.PlayerClan != null ? Clan.PlayerClan.Tier : 1; } catch { }
                reason = string.Format("归附村已达上限（家族 {0} 级最多 {1} 座）", tierNow, maxAlly);
                return false;
            }

            bool atWar = false;
            try { atWar = s.MapFaction != null && Hero.MainHero != null && s.MapFaction.IsAtWarWith(Hero.MainHero.MapFaction); } catch { }
            if (!atWar) { reason = "必须与该村的所属派系处于战争状态，才能武力接管"; return false; }

            float distSq = float.MaxValue;
            try
            {
                MobileParty mp = MobileParty.MainParty;
                if (mp != null) distSq = mp.Position.DistanceSquared(s.GatePosition);
            }
            catch { }
            if (distSq > ForceTakeRadius * ForceTakeRadius)
            {
                reason = string.Format("你的部队离村口太远（需要在 {0} 以内）", (int)ForceTakeRadius);
                return false;
            }

            if (Clan.PlayerClan == null) { reason = "玩家家族无效"; return false; }
            return true;
        }

        /// <summary>执行「武力接管」（不扣钱 + 登记 + 日志）。</summary>
        public static bool TryForceTake(Settlement s, out string detail)
        {
            detail = null;
            string reason;
            if (!CanForceTake(s, out reason)) { detail = reason; return false; }
            try
            {
                VillageAllegianceRecord rec = BuildRecord(s, ModeForced, GetLeadingNotable(s));
                Records.Add(rec);
                SyncAllegianceBanner(s, true, "武力接管");   // ⭐ 同上
                detail = string.Format("「{0}」已被你武力接管（抽成 {1:P0}）", rec.VillageNameSnapshot, rec.TaxShareRatio);
                MeritDebug.LogPermanent(LogTag, "[归附村] ★武力接管★ " + detail
                    + string.Format("｜户数={0}｜日分成≈{1}", rec.VillageNameSnapshot, EstimateDailyIncome(s, rec)));
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("归附村：武力接管失败", ex);
                detail = "接管过程出错（详见日志）";
                return false;
            }
        }

        /// <summary>
        /// ⭐ **归附村挂 / 摘玩家家族的旗**（2026-10-24 旗帜机制调研后的落地，唯一出口）。
        ///
        /// 【为什么是 `Party.CustomBanner` 而不是去 patch 显示层】
        ///   `Settlement.Banner`（`Settlement.cs:112-128`）的三个来源里 **第①优先级就是 `Party.CustomBanner`**；
        ///   而 `PartyBase.CustomBanner`（`PartyBase.cs:273-274`）带 **`[SaveableProperty(215)]`** ⇒ 会进存档。
        ///   ⇒ 零 patch 写这一个字段，就让下面这些**一起**变成玩家家族的旗：
        ///     · 地图上**定居点名字牌**的旗（`SettlementNameplateVM.cs:474` 读的正是 `Settlement.Banner`）
        ///     · 该村的**村民队**（`VillagerPartyComponent.cs:91` 读 `HomeSettlement.Banner`）、民兵、驻军、巡逻队
        ///   ⭐ 而且存的是 **`Banner` 对象引用** ⇒ 玩家之后用 BannerForgeMod 改自己家族旗，村庄旗**自动跟着变**。
        ///
        /// ⚠️ `Clan.PlayerClan.Banner` 在「玩家是王国统治家族」时返回 `Kingdom.Banner`（`Clan.cs:282-296`）——
        ///   那也是玩家国家的旗，语义正确。
        /// ⚠️ `CustomBanner` 是 `private set` ⇒ 只能反射写；写失败必须打 `★CustomBanner 写不进★`，不许静默。
        /// ⚠️ **解除归附必须摘掉**（否则村子不归你还挂着你的旗）。
        /// ⚠️ 路线 B（patch `Settlement.Banner` getter）已评估为备选：影响所有读取方（含 AI 判断），不如本路线干净。
        /// </summary>
        public static bool SyncAllegianceBanner(Settlement s, bool on, string reason)
        {
            if (s == null || s.Party == null) return false;
            try
            {
                TaleWorlds.Core.Banner want = null;
                if (on)
                {
                    Clan pc = Clan.PlayerClan;
                    if (pc == null) { MeritDebug.Log(LogTag, "[归附村] 旗帜同步跳过：玩家家族为空"); return false; }
                    want = pc.Banner;
                    if (want == null) { MeritDebug.Log(LogTag, "[归附村] 旗帜同步跳过：玩家家族旗为空"); return false; }
                }

                System.Reflection.PropertyInfo pi = typeof(PartyBase).GetProperty(
                    "CustomBanner",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public
                    | System.Reflection.BindingFlags.NonPublic);
                if (pi == null || !pi.CanWrite)
                {
                    MeritDebug.LogPermanent(LogTag,
                        "[归附村] ★CustomBanner 写不进★（反射找不到可写属性）⇒ 村庄旗不会跟着变，但归附本身仍然有效");
                    return false;
                }

                pi.SetValue(s.Party, want, null);
                bool ok = on
                    ? ReferenceEquals(s.Party.CustomBanner, want)
                    : (s.Party.CustomBanner == null);
                MeritDebug.Log(LogTag, string.Format("[归附村] 旗帜同步：{0} → {1}（原因：{2}｜成功={3}）",
                    SafeName(s), on ? "玩家家族旗" : "摘掉（还原原主）", reason ?? "?", ok));
                return ok;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("归附村：旗帜同步异常（" + SafeName(s) + "）", ex);
                return false;
            }
        }

        /// <summary>
        /// 解除归附（**可逆出口**）：只删我们自己的登记，**原生归属一行都没动过、也不需要还原**。
        /// ⚠️ 没有这个出口的话，玩家误点一次就永远退不回来 —— 那不是"功能"，那是陷阱。
        /// </summary>
        public static bool TryRelease(Settlement s, out string detail)
        {
            detail = null;
            if (s == null) { detail = "无效据点"; return false; }
            try
            {
                VillageAllegianceRecord rec = FindByVillage(s);
                if (rec == null) { detail = "这座村没有归附记录"; return false; }

                // ⚠️ 村里还挂着荣军院 / 骑士领 ⇒ 不许解除（否则荣军院会在下一次读档对账时被
                //    "已不属于玩家"那条自愈摘掉 —— 那才是真的把玩家的东西弄没了）。
                try
                {
                    if (MeritHallManager.IsMeritHall(s)) { detail = "这座村上还有一座荣军院，请先撤销荣军院再解除归附"; return false; }
                    if (VassalClanManager.FindEstateByVillage(s.StringId) != null) { detail = "这座村是某个附庸家族的骑士领，不能解除归附"; return false; }
                }
                catch { }
                Records.Remove(rec);
                SyncAllegianceBanner(s, false, "解除归附");   // ⭐ 必须摘掉，否则村不归你还挂你的旗
                detail = string.Format("已解除对「{0}」的归附（原生归属从未改变）", rec.VillageNameSnapshot);
                MeritDebug.LogPermanent(LogTag, "[归附村] ★解除归附★ " + detail);
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("归附村：解除归附失败", ex);
                detail = "解除过程出错（详见日志）";
                return false;
            }
        }

        private static VillageAllegianceRecord BuildRecord(Settlement s, int mode, Hero source)
        {
            var rec = new VillageAllegianceRecord
            {
                VillageId = s.StringId,
                SuzerainClanId = Clan.PlayerClan != null ? Clan.PlayerClan.StringId : null,
                Mode = mode,
                StartDay = (int)CampaignTime.Now.ToDays,
                TaxShareRatio = DefaultShareRatio,
                LevyOn = true,
                SourceHeroId = source != null ? source.StringId : null,
                VillageNameSnapshot = SafeName(s),
                TotalIncome = 0,
                LastSettleDay = 0,
            };
            rec.EnsureDefaults();
            return rec;
        }

        // ══════════════════════ 每日结算 ══════════════════════

        /// <summary>单村日分成（只读，供日志/面板复用）。</summary>
        public static int GetDailyIncome(Settlement s, VillageAllegianceRecord rec, out int hearths)
        {
            hearths = 0;
            if (s == null || !s.IsVillage || s.Village == null) return 0;
            try { hearths = (int)s.Village.Hearth; } catch { }
            if (hearths <= 0) return 0;

            bool normal = true;
            try { normal = s.Village.VillageState == Village.VillageStates.Normal; } catch { }
            if (!normal) return 0;      // 被劫掠/断供 ⇒ 当日归零（与骑士领同口径）

            float ratio = rec != null ? rec.TaxShareRatio : DefaultShareRatio;
            int income = (int)Math.Round(hearths * TaxBasePerHearth * ratio);
            return income > 0 ? income : 0;
        }

        private static int EstimateDailyIncome(Settlement s, VillageAllegianceRecord rec)
        {
            int hearths;
            return GetDailyIncome(s, rec, out hearths);
        }

        /// <summary>
        /// 每日结算（唯一入口）。由 `MeritCampaignBehavior.OnDailyTick` 调。
        /// ⚠️ 一天只跑一次 ⇒ 日志一行汇总即可，不刷屏。
        /// </summary>
        public static void DailyTick()
        {
            try
            {
                if (Records == null || Records.Count == 0) return;
                if (Hero.MainHero == null) return;

                int day = (int)CampaignTime.Now.ToDays;
                int total = 0, paidCount = 0, missing = 0, zeroed = 0;

                for (int i = 0; i < Records.Count; i++)
                {
                    VillageAllegianceRecord rec = Records[i];
                    if (rec == null) continue;
                    rec.EnsureDefaults();

                    Settlement s = ResolveVillage(rec.VillageId);
                    if (s == null || !s.IsVillage)
                    {
                        missing++;
                        continue;      // 村没了：不删记录（等玩家自己决定），只计数
                    }

                    int hearths;
                    int income = GetDailyIncome(s, rec, out hearths);
                    if (income <= 0) { zeroed++; rec.LastSettleDay = day; continue; }

                    // ⚠️ 2026-10-24 改口径：**钱不在这里发**。
                    //   已接进 `MeritClanFinanceModel.CalculateClanGoldChange` ⇒ 原生每日结算会真的
                    //   `GiveGoldAction.ApplyBetweenCharacters(null, clan.Leader, num, true)`
                    //   （`ClanVariablesCampaignBehavior.cs:413-414`）。
                    //   ⛔ 这里再给一次就是**双发**。本方法只做统计 + 日志。

                    rec.LastSettleDay = day;
                    rec.TotalIncome += income;
                    total += income;
                    paidCount++;
                }

                if (paidCount > 0 || missing > 0 || zeroed > 0)
                {
                    MeritDebug.Log(LogTag, string.Format(
                        "[归附村] 每日对账：{0} 座在册 / 本日应得合计 {1} 第纳尔（由原生家族结算入账；被劫掠或零户 {2} 座；村已不存在 {3} 座）",
                        paidCount, total, zeroed, missing));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VillageAllegianceManager.DailyTick异常", ex);
            }
        }

        // ══════════════════════ 存档 / 载入 / 清场 ══════════════════════

        public static void Clear()
        {
            try { Records = new List<VillageAllegianceRecord>(); } catch { }
        }

        public static List<string> SaveToStrings()
        {
            var list = new List<string>();
            try
            {
                if (Records == null) return list;
                for (int i = 0; i < Records.Count; i++)
                {
                    VillageAllegianceRecord r = Records[i];
                    if (r == null || string.IsNullOrEmpty(r.VillageId)) continue;
                    try { list.Add(JsonConvert.SerializeObject(r)); } catch { }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("归附村存档异常", ex); }
            return list;
        }

        public static void LoadFromStrings(List<string> data)
        {
            try
            {
                Records = new List<VillageAllegianceRecord>();
                if (data == null || data.Count == 0) return;
                int bad = 0;
                for (int i = 0; i < data.Count; i++)
                {
                    string raw = data[i];
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    try
                    {
                        VillageAllegianceRecord r = JsonConvert.DeserializeObject<VillageAllegianceRecord>(raw);
                        if (r == null || string.IsNullOrEmpty(r.VillageId)) { bad++; continue; }
                        r.EnsureDefaults();
                        Records.Add(r);
                    }
                    catch { bad++; }
                }
                MeritDebug.Log(LogTag, string.Format("[归附村] 内嵌加载：{0} 座村（坏条跳过 {1}）", Records.Count, bad));
            }
            catch (Exception ex) { MeritModSubModule.LogError("归附村读档异常", ex); }
        }

        /// <summary>
        /// 读档体检：记录还在、村还在、村还是村庄。**只报告不改数据**（不动玩家的档）。
        /// 由 `MeritCampaignBehavior.OnGameLoaded` 调（那时 `Settlement.All` 已装完）。
        /// </summary>
        public static void AuditAfterLoad()
        {
            try
            {
                if (Records == null || Records.Count == 0) return;
                int ok = 0, lost = 0, notVillage = 0, bannerFixed = 0;
                for (int i = 0; i < Records.Count; i++)
                {
                    VillageAllegianceRecord r = Records[i];
                    if (r == null) continue;
                    Settlement s = ResolveVillage(r.VillageId);
                    if (s == null) { lost++; continue; }
                    if (!s.IsVillage) { notVillage++; continue; }
                    ok++;

                    // ⭐ 2026-10-24 旗帜校正（幂等）：`Party.CustomBanner` 存的是 `Banner` **对象引用**，
                    //   读档后可能变成副本或丢失 ⇒ 每次读档把"归附村应当挂玩家家族旗"这件事重新对齐一次。
                    //   ⚠️ 已对齐就不动（`ReferenceEquals` 判），不会每读一次档就改一次存档。
                    try
                    {
                        Clan pc = Clan.PlayerClan;
                        TaleWorlds.Core.Banner want = pc != null ? pc.Banner : null;
                        TaleWorlds.Core.Banner have = s.Party != null ? s.Party.CustomBanner : null;
                        if (want != null && !ReferenceEquals(have, want))
                        {
                            if (SyncAllegianceBanner(s, true, "读档校正")) bannerFixed++;
                        }
                    }
                    catch { }
                }
                MeritModSubModule.LogInfo(string.Format(
                    "[读档体检] 归附村 {0} 座：正常 {1}｜村已不存在 {2}｜已不是村庄 {3}｜旗帜重挂 {4}（记录一律保留，不自动删）",
                    Records.Count, ok, lost, notVillage, bannerFixed));
                if (lost > 0 || notVillage > 0)
                {
                    MeritDebug.LogPermanent(LogTag, string.Format(
                        "★归附村异常★ 有 {0} 座记录指向的村已不在（可能是旧档/别的 mod 删了村）⇒ 这些记录不会发钱，但**不会被自动删除**",
                        lost + notVillage));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("VillageAllegianceManager.AuditAfterLoad异常", ex); }
        }

        private static string SafeName(Settlement s)
        {
            try { if (s != null && s.Name != null) return s.Name.ToString(); } catch { }
            return "（无名）";
        }
    }
}
