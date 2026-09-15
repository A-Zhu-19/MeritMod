using System;
using System.Collections.Generic;
using Helpers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 模块 H：荣军院驻军。
    ///
    /// 设计口径（2026-09-15 维护者拍板）：
    ///   · 驻军 = 往荣军院所在**村庄**挂一支原生 `GarrisonPartyComponent`，可存兵、可防御；
    ///   · **军饷**：保留原生。⚠️ 实测原生 `DefaultClanFinanceModel.AddExpensesFromPartiesAndGarrisons`
    ///     只遍历 `clan.Fiefs`（= Town），**村庄驻军根本不进工资结算** ⇒ 现状等于「不发军饷」，
    ///     真实消耗只剩下面的粮草。不改原生工资模型（改了要把村庄塞进 Fiefs 遍历，风险远大于收益）。
    ///   · **粮草**：每天按「每 `TroopsPerFoodUnit` 名驻军吃 1 单位食物」从**荣军院贮藏处**
    ///     （`Settlement.Stash`）扣，优先谷物；不够只告警，**绝不减员**（方案 A：算错不至于让玩家白养一场）。
    ///
    /// 三条反编译实测的安全边界（详见 `内部资料` 模块 H）：
    ///   ① 村庄无 `Town` ⇒ `GarrisonPartyComponent.OnInitialize/OnFinalize` 必 NRE → `MeritGarrisonPatch` 拦掉；
    ///   ② 村庄驻军的 `PartySizeLimit` 走 `DefaultPartySizeLimitModel.CalculateGarrisonPartySizeLimit`，
    ///      `IsTown` 分支跳过、其余都带 `IsFortification` 判断 ⇒ 安全（基础 200 + 领导技能加成）；
    ///   ③ `DefaultPartyWageModel.GetTotalWage` 的驻军特化块带 `CurrentSettlement?.Town != null` 保护 ⇒ 安全。
    ///
    /// ⚠️ 驻军会被算进 `Village.GetDefenderParties`（条件对驻军恒真）⇒ **村庄被劫掠时驻军真的会参战**，
    ///   可能被打光。这是「能守」与「可能赔兵」的两面，属设计内，不做额外保护。
    /// </summary>
    internal static class MeritHallGarrisonService
    {
        /// <summary>每多少名驻军每天消耗 1 单位食物（向上取整）</summary>
        public const int TroopsPerFoodUnit = 10;

        /// <summary>优先消耗的谷物物品 id（原生物品 id 即 grain）</summary>
        private const string GrainItemId = "grain";

        /// <summary>本存档里已经因为「粮草不足」告警过的据点（每天重置，避免刷屏）</summary>
        private static readonly HashSet<string> _warnedToday = new HashSet<string>();

        // ───────────────────────────── 查询 ─────────────────────────────

        /// <summary>驻军部队的 StringId（前缀 merit_garrison_，与其他部队区分，便于排查）</summary>
        public static string BuildStringId(Settlement s)
        {
            return s == null ? null : "merit_garrison_" + s.StringId;
        }

        /// <summary>
        /// 取该据点的荣军院驻军。
        /// ⚠️ 不能走 `Settlement.Town.GarrisonParty` —— 村庄没有 Town；只能扫 `Settlement.Parties`，
        ///   并用 `GarrisonPartyComponent.Settlement == s` 确认是**本据点**的驻军。
        /// </summary>
        public static MobileParty GetGarrison(Settlement s)
        {
            try
            {
                if (s == null || s.Parties == null) return null;
                for (int i = 0; i < s.Parties.Count; i++)
                {
                    MobileParty p = s.Parties[i];
                    if (p == null) continue;
                    GarrisonPartyComponent g = p.GarrisonPartyComponent;
                    if (g != null && g.Settlement == s) return p;
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallGarrisonService.GetGarrison异常", ex);
            }
            return null;
        }

        /// <summary>该据点驻军的**总人数**（含伤员；没有驻军返回 0）</summary>
        public static int CountGarrison(Settlement s)
        {
            MobileParty p = GetGarrison(s);
            if (p == null) return 0;
            try { return p.MemberRoster.TotalManCount; }
            catch { return 0; }
        }

        // ───────────────────────────── 创建 / 拆除 ─────────────────────────────

        /// <summary>
        /// 确保该据点有驻军（已有直接返回）。失败返回 null 并给屏幕提示。
        /// 前置：`MeritGarrisonPatch` 必须先挂上，否则村庄建驻军必 NRE。
        /// </summary>
        public static MobileParty EnsureGarrison(Settlement s)
        {
            try
            {
                if (s == null || s.Village == null) return null;

                MobileParty exist = GetGarrison(s);
                if (exist != null) return exist;

                // 村庄驻军的 OwnerClan 来自 Settlement.OwnerClan；`CalculateGarrisonPartySizeLimit`
                // 第一行就要 `OwnerClan.Leader.CharacterObject` ⇒ 无主村庄必须先挡住，别交给原生 NRE。
                if (s.OwnerClan == null || s.OwnerClan.Leader == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage(
                        "这座村庄还没有归属，立不起驻军营。"));
                    MeritDebug.Log("荣军院", string.Format("{0} 无法建驻军：OwnerClan 为空", s.StringId));
                    return null;
                }

                if (!MeritGarrisonPatch.EnsureInstalled())
                {
                    InformationManager.DisplayMessage(new InformationMessage(
                        "驻军功能初始化失败，详见运行日志。"));
                    return null;
                }

                MobileParty party = GarrisonPartyComponent.CreateGarrisonParty(BuildStringId(s), s);

                MeritDebug.Log("荣军院", string.Format("{0} 已建立荣军院驻军（{1}）",
                    s.StringId, party != null ? party.StringId : "null"));

                return party;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallGarrisonService.EnsureGarrison异常", ex);
                InformationManager.DisplayMessage(new InformationMessage("建立驻军失败，详见运行日志。"));
                return null;
            }
        }

        /// <summary>打开原生驻军管理界面（与城镇「管理驻军」同一个界面）</summary>
        public static bool OpenManageScreen(Settlement s)
        {
            try
            {
                MobileParty party = EnsureGarrison(s);
                if (party == null) return false;

                // 原生城镇「管理驻军」用的就是这个入口（`PlayerTownVisitCampaignBehavior` 同款）
                PartyScreenHelper.OpenScreenAsManageTroops(party);
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallGarrisonService.OpenManageScreen异常", ex);
                return false;
            }
        }

        /// <summary>
        /// 拆除该据点的驻军（撤销荣军院 / 搬迁荣军院时调用）。
        /// 走原生 `DestroyPartyAction`，人不会回到玩家队里 —— 这是「荣军院没了，驻军解散」的口径。
        /// </summary>
        public static void RemoveGarrison(Settlement s, string reason)
        {
            try
            {
                MobileParty p = GetGarrison(s);
                if (p == null) return;

                int count = 0;
                try { count = p.MemberRoster.TotalManCount; } catch { }

                if (!p.IsActive)
                {
                    MeritDebug.Log("荣军院", string.Format("{0} 驻军已不活跃，无需拆除", s != null ? s.StringId : "?"));
                    return;
                }

                DestroyPartyAction.Apply(null, p);
                MeritDebug.Log("荣军院", string.Format("{0} 已拆除驻军（{1} 人，原因：{2}）",
                    s != null ? s.StringId : "?", count, reason ?? "-"));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallGarrisonService.RemoveGarrison异常", ex);
            }
        }

        // ───────────────────────────── 每日粮草 ─────────────────────────────

        /// <summary>
        /// 每日粮草结算：每座荣军院按驻军规模从**贮藏处**扣口粮。
        /// 扣不出就只告警（方案 A），驻军原样不动。
        /// </summary>
        public static void UpkeepDaily()
        {
            try
            {
                _warnedToday.Clear();

                List<MeritHallRecord> halls = MeritHallManager.Halls;
                if (halls == null || halls.Count == 0) return;

                for (int i = 0; i < halls.Count; i++)
                {
                    MeritHallRecord rec = halls[i];
                    if (rec == null || string.IsNullOrEmpty(rec.SettlementId)) continue;

                    Settlement s = null;
                    try { s = Settlement.Find(rec.SettlementId); } catch { }
                    if (s == null) continue;

                    MobileParty party = GetGarrison(s);
                    if (party == null) continue;

                    int count = 0;
                    try { count = party.MemberRoster.TotalManCount; } catch { }
                    if (count <= 0) continue;

                    int need = (count + TroopsPerFoodUnit - 1) / TroopsPerFoodUnit;
                    int got = ConsumeFood(s.Stash, need);

                    if (got >= need)
                    {
                        MeritDebug.Log("荣军院", string.Format("{0} 驻军 {1} 人，口粮 {2}/{3} 已从贮藏处扣除",
                            rec.SettlementId, count, got, need));
                    }
                    else
                    {
                        string name = string.IsNullOrEmpty(rec.DisplayName) ? s.Name.ToString() : rec.DisplayName;
                        if (_warnedToday.Add(rec.SettlementId))
                        {
                            InformationManager.DisplayMessage(new InformationMessage(string.Format(
                                "荣军院粮草不足：{0} 驻军 {1} 人今日需 {2} 份，贮藏处只凑出 {3} 份。",
                                name, count, need, got)));
                        }
                        MeritDebug.Log("荣军院", string.Format("{0} 驻军 {1} 人口粮不足：需 {2} 实得 {3}",
                            rec.SettlementId, count, need, got));
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallGarrisonService.UpkeepDaily异常", ex);
            }
        }

        /// <summary>
        /// 从贮藏处扣出 need 份食物，返回实际扣到的份数。
        /// 顺序：先谷物（`grain`）→ 不够再吃其它 `IsFood` 物品。
        /// ⚠️ 遍历前先把候选物品收成快照 —— `AddToCounts` 会改动底层列表，边遍历边扣会错位。
        /// </summary>
        private static int ConsumeFood(ItemRoster stash, int need)
        {
            if (stash == null || need <= 0) return 0;

            int taken = 0;
            try
            {
                ItemObject grain = FindItem(GrainItemId);
                if (grain != null && grain.IsFood)
                    taken += TakeFromStash(stash, grain, need - taken);

                if (taken < need)
                {
                    List<ItemObject> others = new List<ItemObject>();
                    int entries = stash.Count;
                    for (int i = 0; i < entries; i++)
                    {
                        ItemObject it = null;
                        try { it = stash.GetItemAtIndex(i); } catch { }
                        if (it == null || !it.IsFood || it == grain) continue;
                        if (!others.Contains(it)) others.Add(it);
                    }

                    for (int i = 0; i < others.Count && taken < need; i++)
                        taken += TakeFromStash(stash, others[i], need - taken);
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallGarrisonService.ConsumeFood异常", ex);
            }
            return taken;
        }

        /// <summary>从贮藏处扣指定物品，返回实际扣掉的份数</summary>
        private static int TakeFromStash(ItemRoster stash, ItemObject item, int want)
        {
            if (stash == null || item == null || want <= 0) return 0;
            try
            {
                int have = stash.GetItemNumber(item);
                int use = have < want ? have : want;
                if (use <= 0) return 0;
                stash.AddToCounts(item, -use);
                return use;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallGarrisonService.TakeFromStash异常", ex);
                return 0;
            }
        }

        private static ItemObject FindItem(string id)
        {
            try
            {
                if (string.IsNullOrEmpty(id)) return null;
                return TaleWorlds.Core.Game.Current?.ObjectManager?.GetObject<ItemObject>(id);
            }
            catch { return null; }
        }
    }
}
