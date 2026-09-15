using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace MeritMod.Core
{
    /// <summary>
    /// 荣军院记录（内嵌存档，一个荣军院一条）。
    /// 参照 SquireInfo 的模式：标量 + 列表，JSON 序列化成字符串存入原生存档。
    /// 等级 / 驻留侍从为后续批次预留字段，现在先落位，避免以后再改存档结构。
    /// </summary>
    [Serializable]
    public class MeritHallRecord
    {
        /// <summary>荣军院所在村庄 Settlement.StringId</summary>
        public string SettlementId { get; set; }

        /// <summary>玩家自由命名的显示名（同时写入 Party.CustomName 用于地图/界面显示）</summary>
        public string DisplayName { get; set; }

        /// <summary>等级 1/2/3 → 容量 5/10/15（后续批次使用）</summary>
        public int Level { get; set; } = 1;

        /// <summary>驻留侍从 HeroStringId 列表（后续批次使用）</summary>
        public List<string> SquireIds { get; set; } = new List<string>();

        /// <summary>建造时的游戏天数</summary>
        public int BuiltDay { get; set; }
    }

    /// <summary>
    /// 荣军院管理（批1 + 数据层）。
    ///
    /// 【设计依据（反编译核对，非推测）】
    /// · Settlement.Name 只读，但 getter 优先返回 Party.CustomName（Settlement.cs:295）
    ///       ⇒ 显示名 = Party.CustomName；原始 _name 原封不动 ⇒ 撤销即可还原
    /// · 村庄菜单 id = "village"（PlayerTownVisitCampaignBehavior.cs:154-162）
    /// · 弹窗：InformationManager.ShowTextInquiry + TextInquiryData（项目既有用法见 MeritPanelVM.cs:435）
    ///
    /// 【标识为什么要用独立数据，而不是靠名字】
    /// 维护者要求「玩家自由命名」⇒ 名字不再固定 ⇒ 不能再用「名字 == "荣军院"」来判定身份。
    /// 因此引入 MeritHallRecord 列表随原生存档持久化，身份一律以数据为准。
    /// </summary>
    public static class MeritHallManager
    {
        /// <summary>内嵌存档键名（MeritCampaignBehavior 读写用）</summary>
        public const string SaveKey = "Merit_Halls";

        /// <summary>全部荣军院记录</summary>
        public static List<MeritHallRecord> Halls = new List<MeritHallRecord>();

        // ───────────────────────── 查询 ─────────────────────────

        /// <summary>按据点查荣军院记录（身份以数据为准，不看名字）</summary>
        public static MeritHallRecord FindHall(Settlement s)
        {
            try
            {
                if (s == null || string.IsNullOrEmpty(s.StringId)) return null;
                for (int i = 0; i < Halls.Count; i++)
                {
                    MeritHallRecord r = Halls[i];
                    if (r != null && r.SettlementId == s.StringId) return r;
                }
            }
            catch { }
            return null;
        }

        /// <summary>该据点是否已是荣军院</summary>
        public static bool IsMeritHall(Settlement s) { return FindHall(s) != null; }

        /// <summary>数量上限：按玩家家族等级（1级1座 … 6级6座）</summary>
        public static int GetMaxHalls()
        {
            try
            {
                Clan c = Clan.PlayerClan;
                if (c == null) return 0;
                int tier = c.Tier;
                if (tier < 1) tier = 1;
                if (tier > 6) tier = 6;
                return tier;
            }
            catch { return 1; }
        }

        /// <summary>能否改造：玩家家族的村庄 + 尚未改造 + 数量未超上限</summary>
        public static bool CanConvert(Settlement s, out string reason)
        {
            reason = null;
            if (s == null) { reason = "无效据点"; return false; }
            if (!s.IsVillage) { reason = "只有村庄可以改造为荣军院"; return false; }
            if (IsMeritHall(s)) { reason = "这里已经是荣军院了"; return false; }

            Clan playerClan = Clan.PlayerClan;
            if (playerClan == null) { reason = "玩家家族无效"; return false; }

            // ⚠️ 必须比较【家族】而不是【派系】：MapFaction 是王国级，同王国的友方封臣也会相等。
            if (s.OwnerClan == null || s.OwnerClan != playerClan)
            {
                reason = "只能改造自己家族拥有的村庄";
                return false;
            }

            int max = GetMaxHalls();
            if (Halls.Count >= max)
            {
                reason = string.Format("荣军院数量已达上限（家族{0}级最多{1}座）", playerClan.Tier, max);
                return false;
            }
            return true;
        }

        /// <summary>能否撤销：记录在册、【或】是早期版本遗留的固定名「荣军院」——
        /// 刻意不限归属与上限。兼容旧遗留的理由：引入数据层之前改造过的村庄没有记录，
        /// 若不兼容它们，玩家的旧档里会留下"改不回去的村庄"。</summary>
        public static bool CanRestore(Settlement s, out string reason)
        {
            reason = null;
            if (s == null) { reason = "无效据点"; return false; }
            if (IsMeritHall(s)) return true;
            if (IsLegacyHall(s)) return true;      // 旧版遗留（有固定名、无记录）
            reason = "这里不是荣军院";
            return false;
        }

        /// <summary>早期版本以固定名「荣军院」作标识、且未写入记录 —— 仅用于识别遗留数据</summary>
        private const string LegacyHallName = "荣军院";

        private static bool IsLegacyHall(Settlement s)
        {
            try
            {
                if (s == null || s.Party == null) return false;
                TextObject cn = s.Party.CustomName;
                return cn != null && cn.ToString() == LegacyHallName;
            }
            catch { return false; }
        }

        // ───────────────────────── 动作 ─────────────────────────

        /// <summary>改造为荣军院：写入记录 + 设 CustomName 为玩家取的名字</summary>
        public static bool Convert(Settlement s, string displayName)
        {
            string reason;
            if (!CanConvert(s, out reason))
            {
                if (!string.IsNullOrEmpty(reason))
                    InformationManager.DisplayMessage(new InformationMessage(reason));
                return false;
            }

            string name = string.IsNullOrEmpty(displayName) ? "荣军院" : displayName.Trim();

            if (!SetCustomName(s, new TextObject(name)))
            {
                InformationManager.DisplayMessage(new InformationMessage("改造失败：无法设置据点名称。"));
                MeritModSubModule.LogError("MeritHallManager.Convert 设置 CustomName 失败",
                    new InvalidOperationException("PartyBase.CustomName 不可写"));
                return false;
            }

            Halls.Add(new MeritHallRecord
            {
                SettlementId = s.StringId,
                DisplayName = name,
                Level = 1,
                SquireIds = new List<string>(),
                BuiltDay = MeritDataManager.GetCurrentDay()
            });

            MeritDebug.Log("荣军院", string.Format("{0} 已改造为荣军院「{1}」（原名保留，可撤销）",
                s.StringId, name));
            InformationManager.DisplayMessage(new InformationMessage(
                string.Format("村庄已改造为荣军院：{0}", name)));
            return true;
        }

        /// <summary>撤销荣军院：删记录 + 清 CustomName（村庄恢复原名，原生逻辑从未被改动过）</summary>
        public static bool Restore(Settlement s)
        {
            if (s == null || s.Party == null) return false;

            MeritHallRecord rec = FindHall(s);
            bool legacy = IsLegacyHall(s);
            if (rec == null && !legacy)
            {
                InformationManager.DisplayMessage(new InformationMessage("这里不是荣军院，无需撤销。"));
                return false;
            }

            if (!SetCustomName(s, null))
            {
                InformationManager.DisplayMessage(new InformationMessage("撤销失败：无法清除据点名称。"));
                MeritModSubModule.LogError("MeritHallManager.Restore 清除 CustomName 失败",
                    new InvalidOperationException("PartyBase.CustomName 不可写"));
                return false;
            }

            if (rec != null) Halls.Remove(rec);
            MeritDebug.Log("荣军院", string.Format("{0} 已撤销荣军院，恢复原名{1}",
                s.StringId, legacy && rec == null ? "（旧版遗留数据，无记录可删）" : ""));
            InformationManager.DisplayMessage(new InformationMessage("已撤销荣军院，该村庄恢复原名。"));
            return true;
        }

        // ───────────────────────── 搬迁（批2 · 两段式）─────────────────────────
        //
        // 交互：① 在荣军院菜单点「搬迁荣军院（另择一地）」记下源 →
        //       ② 走到玩家自己的另一座村庄，点「迁入荣军院」完成。
        // 为什么分两段：玩家按家族等级可以有 1~6 座荣军院，"搬哪一座"必须由玩家指定，
        // 而弹列表选择需要自建面板 —— 两段式让"走位"承担选择，零新 UI。

        /// <summary>「待搬迁源」的独立存档键（与 SaveKey 同理，不动 Merit_Ver）</summary>
        public const string SaveKeyMove = "Merit_HallMove";

        /// <summary>待搬迁源据点的 StringId；null / 空 = 没有进行中的搬迁</summary>
        public static string PendingMoveSourceId = null;

        /// <summary>取待搬迁的源据点对象（已失效返回 null）</summary>
        public static Settlement GetPendingMoveSource()
        {
            try
            {
                if (string.IsNullOrEmpty(PendingMoveSourceId)) return null;
                return Settlement.All != null
                    ? Settlement.All.FirstOrDefault(x => x != null && x.StringId == PendingMoveSourceId)
                    : null;
            }
            catch { return null; }
        }

        /// <summary>第一段：记下源。源本身**不改变**，玩家随时可以取消。</summary>
        public static bool BeginMove(Settlement from)
        {
            MeritHallRecord rec = FindHall(from);
            if (rec == null)
            {
                InformationManager.DisplayMessage(new InformationMessage("当前村庄不是荣军院，无法搬迁。"));
                return false;
            }

            PendingMoveSourceId = from.StringId;
            MeritDebug.Log("荣军院", string.Format("开始搬迁：源={0}（{1}）", from.StringId, rec.DisplayName));
            InformationManager.DisplayMessage(new InformationMessage(string.Format(
                "已选择搬迁「{0}」。请前往你想设为荣军院的村庄，在其菜单里选择「迁入荣军院」。", rec.DisplayName)));
            return true;
        }

        /// <summary>取消进行中的搬迁</summary>
        public static void CancelMove()
        {
            PendingMoveSourceId = null;
            InformationManager.DisplayMessage(new InformationMessage("已取消荣军院搬迁。"));
        }

        /// <summary>第二段：完成搬迁。原村庄还原为普通村庄，目标村庄接管名称 / 等级 / 驻留侍从 / 建造日。</summary>
        public static bool MoveHall(Settlement from, Settlement to, out string reason)
        {
            reason = null;
            if (from == null || to == null) { reason = "据点无效"; return false; }
            if (from == to) { reason = "源与目标是同一座村庄"; return false; }

            MeritHallRecord old = FindHall(from);
            if (old == null) { reason = "源村庄不是荣军院"; return false; }
            if (!to.IsVillage) { reason = "只能迁入村庄"; return false; }
            if (to.OwnerClan != Clan.PlayerClan) { reason = "只能迁入你自己的村庄"; return false; }
            if (FindHall(to) != null) { reason = "目标已经是荣军院"; return false; }

            // 先把要带过去的东西备份下来：Restore / Convert 会重建记录，等级与驻留列表会丢
            string name = old.DisplayName;
            int level = old.Level;
            List<string> squires = old.SquireIds != null ? new List<string>(old.SquireIds) : new List<string>();
            int builtDay = old.BuiltDay;

            // ⚠️ 顺序不能反：先 Restore 使总数 -1，Convert 的数量上限检查才会通过（搬迁不增加总数）
            if (!Restore(from))
            {
                reason = "还原原荣军院失败";
                return false;
            }
            if (!Convert(to, name))
            {
                reason = "改造目标村庄失败（原荣军院已还原，可重新改造）";
                return false;
            }

            MeritHallRecord moved = FindHall(to);
            if (moved != null)
            {
                moved.Level = level;
                moved.SquireIds = squires;
                moved.BuiltDay = builtDay;
            }
            PendingMoveSourceId = null;

            MeritDebug.Log("荣军院", string.Format("搬迁完成：{0} → {1}（{2}，等级{3}，驻留{4}人）",
                from.StringId, to.StringId, name, level, squires.Count));
            InformationManager.DisplayMessage(new InformationMessage(string.Format("荣军院已迁至此处：{0}", name)));
            return true;
        }

        /// <summary>「待搬迁源」的存档（单元素，远小于 32KB 元素硬限）</summary>
        public static List<string> SaveMoveToStrings()
        {
            return new List<string> { PendingMoveSourceId ?? "" };
        }

        /// <summary>读档恢复「待搬迁源」（旧档无此键 → strings 为 null → 无进行中的搬迁）</summary>
        public static void LoadMoveFromStrings(List<string> strings)
        {
            try
            {
                PendingMoveSourceId =
                    (strings != null && strings.Count > 0 && !string.IsNullOrEmpty(strings[0]))
                        ? strings[0] : null;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallManager.LoadMoveFromStrings异常", ex);
            }
        }

        /// <summary>读档后把 CustomName 与记录对齐（防止存档里名字被别处改动）</summary>
        public static void SyncDisplayNames()
        {
            try
            {
                for (int i = 0; i < Halls.Count; i++)
                {
                    MeritHallRecord r = Halls[i];
                    if (r == null || string.IsNullOrEmpty(r.SettlementId)) continue;
                    Settlement s = Settlement.All != null
                        ? Settlement.All.FirstOrDefault(x => x != null && x.StringId == r.SettlementId)
                        : null;
                    if (s == null || s.Party == null) continue;

                    string want = string.IsNullOrEmpty(r.DisplayName) ? "荣军院" : r.DisplayName;
                    TextObject cur = s.Party.CustomName;
                    if (cur == null || cur.ToString() != want)
                        SetCustomName(s, new TextObject(want));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritHallManager.SyncDisplayNames异常", ex); }
        }

        // ───────────────────────── 内嵌存档（照抄 SquireManager 模式）─────────────────────────

        /// <summary>序列化成字符串列表（每条一个 JSON）</summary>
        public static List<string> SaveToStrings()
        {
            try { return Halls.Select(h => JsonConvert.SerializeObject(h, Formatting.None)).ToList(); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallManager.SaveToStrings异常", ex);
                return new List<string>();
            }
        }

        /// <summary>从字符串列表恢复（旧档无此键时 strings 为 null → 空列表，天然兼容）</summary>
        public static void LoadFromStrings(List<string> strings)
        {
            Halls = new List<MeritHallRecord>();
            try
            {
                if (strings != null)
                {
                    foreach (string s in strings)
                    {
                        try
                        {
                            MeritHallRecord r = JsonConvert.DeserializeObject<MeritHallRecord>(s);
                            if (r != null && !string.IsNullOrEmpty(r.SettlementId)) Halls.Add(r);
                        }
                        catch { }
                    }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritHallManager.LoadFromStrings异常", ex); }
        }

        // ───────────────────────── 工具 ─────────────────────────

        /// <summary>设/清 PartyBase.CustomName（属性可写性跨版本可能不同，走反射兜底）</summary>
        private static bool SetCustomName(Settlement s, TextObject name)
        {
            try
            {
                PartyBase party = s.Party;
                if (party == null) return false;

                PropertyInfo p = typeof(PartyBase).GetProperty("CustomName",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (p != null && p.CanWrite)
                {
                    p.SetValue(party, name);
                    NotifyMapRefresh(s);
                    return true;
                }
                return false;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallManager.SetCustomName异常", ex);
                return false;
            }
        }

        /// <summary>
        /// 改名后请求地图侧刷新名牌。
        ///
        /// 【为什么需要】PartyBase.CustomName 是 { get; private set; } 的纯属性、setter 内无通知逻辑，
        /// 而大地图的据点名走「Nameplate（名牌）」体系
        /// （SettlementNameplateWidget / NameplateVM.IsVisibleOnMap 等，SandBox.ViewModelCollection.Nameplate），
        /// 名牌是按需创建/销毁的 —— 只改数据不会即时反映，表现为「改名后要读档才看到新名字」。
        ///
        /// 【手段】NameplateVM.IsVisibleOnMap 是带 OnPropertyChangedWithValue 的属性，
        /// 切换一次 Settlement.IsVisible（false→true）可促使名牌实体重建；
        /// 再叠加 VisualTrackerManager.SetDirty() 让追踪器版本号变化、请求地图侧重算。
        /// </summary>
        private static void NotifyMapRefresh(Settlement s)
        {
            try
            {
                // ① 切换可见性，促使名牌实体重建
                if (s != null)
                {
                    bool vis = s.IsVisible;
                    s.IsVisible = false;
                    s.IsVisible = vis;
                }

                // ② 标记追踪器为脏
                if (Campaign.Current != null && Campaign.Current.VisualTrackerManager != null)
                    Campaign.Current.VisualTrackerManager.SetDirty();

                // ③ 刷新当前菜单：玩家正开着村庄菜单时改造/撤销，选项的 condition 不会自动重算
                //    （GameMenuOption 的条件在菜单打开时求值一次），表现为「改造后选项还亮着、撤销还灰着」。
                //    MenuContext.Refresh() 是 public（MenuContext.cs:50），可促使选项状态重算。
                //    这里用 var 承接，避免依赖 MenuContext 所在命名空间（跨版本可能不同）。
                var mc = Campaign.Current != null ? Campaign.Current.CurrentMenuContext : null;
                if (mc != null) mc.Refresh();

                // ④ 退出重进当前村庄菜单 —— 让菜单 init **完整重跑**。
                //    ⚠️ `MenuContext.Refresh()` 只重算**选项状态**，不重跑 init 里的**文案替换**
                //    （菜单标题与措辞都是 init 阶段改的）⇒ 改造/撤销后标题、措辞会停在旧状态。
                //    所以这里真的退一次菜单再激活同名菜单，等价于玩家手动「退出重进本村庄」。
                //    荣军院走的就是原生村庄菜单，id 固定为 "village"（见 MeritHallMenuBehavior.MenuId）。
                try
                {
                    TaleWorlds.CampaignSystem.GameMenus.GameMenu.ExitToLast();
                    TaleWorlds.CampaignSystem.GameMenus.GameMenu.ActivateGameMenu("village");
                }
                catch (Exception ex2)
                {
                    // 重进失败不影响数据，只是菜单文案要等玩家自己重进
                    MeritDebug.Log("荣军院", "菜单退出重进失败（已忽略，退化为仅 Refresh）: " + ex2.Message);
                }

                MeritDebug.Log("荣军院", "已请求地图名牌刷新（切换可见性 + SetDirty + 菜单 Refresh + 退出重进）");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallManager.NotifyMapRefresh异常", ex);
            }
        }
    }
}
