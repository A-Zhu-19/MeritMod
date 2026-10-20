using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 【驻军本地补员 + 骑士领练兵】—— 2026-10-03 维护者拍板的新功能。
    ///
    /// 【要解决的问题】
    ///   荣军院驻军与骑士领驻军**都只能靠玩家手动搬兵**：两边的服务类里从来就没有"招募/补充"方法。
    ///   而原生的城镇驻军是**自动补员**的（`RecruitmentCampaignBehavior`：每天从头人志愿兵池往驻军送兵，
    ///   枚举 `VolunteerFromIndividualToGarrison`）—— 我们的驻军用的是 `CustomPartyComponent`
    ///   （当年为了躲 `GarrisonPartyComponent` 的三次 `0xC0000005` 才这么选），所以**享受不到**。
    ///
    /// 【维护者选定的口径（2026-10-03）】
    ///   · **兵源 = 本地自然增长**（**完全不碰头人志愿兵池**）⇒ 玩家自己招兵的兵源一点不受影响；
    ///   · **速度 = 每 100 户每天 1 人**，余数部分按概率再补 1 个
    ///     （例：240 户 ⇒ 每天 2 人，另有 40% 概率当天再补 1 个；不足 100 户的小村也能慢慢涨）；
    ///   · **兵种 = 该村文化的基础兵**（`CultureObject.BasicTroop`，取不到按兜底链降级）；
    ///   · **质量靠练兵解决**（维护者要的）：补进来的 1 级兵**自己练上去** ——
    ///     荣军院侧本来就有（`MeritHallTroopTraining`：贵族头人每天给驻军带 500 经验），
    ///     骑士领侧本类**接上同一条**（始祖每天给驻军带同样经验），复用同一个 `TrainParty` 唯一出口。
    ///
    /// ⚠️ **受驻军上限约束**：只在未满时补（荣军院 / 骑士领都是 50 / 100 / 150）。
    /// ⚠️ **纯本地人守本村**：与骑士领"粮草豁免"的设定同源，不消耗贮藏处、不影响任何玩家资源。
    /// ⚠️ 日志只在**真的补到兵**时打一行（每日巡检不能刷屏）。
    /// </summary>
    public static class GarrisonLocalRecruitService
    {
        public const string LogTag = "驻军补员";

        // ══════════════ 可调常量（维护者要改数字直接说，不用动逻辑）══════════════

        /// <summary>每多少户每天补 1 名驻军（维护者 2026-10-03 定：100）</summary>
        public const int HearthPerRecruit = 100;

        /// <summary>练兵经验：每天每支驻军获得多少（与荣军院贵族头人口径一致）</summary>
        public const int DrillXpPerDay = 500;

        // ══════════════════ 每日入口 ══════════════════

        /// <summary>荣军院驻军补员（由 `MeritCampaignBehavior` 的荣军院日流程调用）</summary>
        public static void RecruitDailyForHalls()
        {
            try
            {
                var halls = MeritHallManager.Halls;
                if (halls == null || halls.Count == 0) return;

                for (int i = 0; i < halls.Count; i++)
                {
                    try
                    {
                        MeritHallRecord rec = halls[i];
                        if (rec == null || string.IsNullOrEmpty(rec.SettlementId)) continue;

                        // ⚠️ 2026-10-15 新增：**每座院各自一个开关**（维护者要求"驻军与押运队招募分开调控"）。
                        //   面板「领地管理 → 荣军院 → 招募设置」里可单独关掉这一座院的驻军自动招募。
                        //   默认 true ⇒ 老档行为不变。
                        if (!rec.GarrisonAutoRecruit) continue;
                        Settlement village = Settlement.Find(rec.SettlementId);
                        if (village == null || village.Village == null) continue;

                        MobileParty garrison = MeritHallGarrisonService.GetGarrison(village);
                        if (garrison == null) continue;

                        int limit = MeritHallGarrisonService.GetGarrisonPartySizeLimit(garrison);
                        RecruitIntoGarrison(village, garrison, limit, "荣军院", rec);
                    }
                    catch (Exception ex) { MeritDebug.Log(LogTag, "荣军院补员单院异常: " + ex.Message); }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("GarrisonLocalRecruitService.RecruitDailyForHalls异常", ex); }
        }

        /// <summary>骑士领驻军补员 + 驻军练兵（由 `VassalEstateDailyService.DailyTick` 调用）</summary>
        public static void RecruitAndDrillDailyForEstates()
        {
            try
            {
                var estates = VassalClanManager.Estates;
                if (estates == null || estates.Count == 0) return;

                for (int i = 0; i < estates.Count; i++)
                {
                    try
                    {
                        KnightEstateRecord estate = estates[i];
                        if (estate == null || string.IsNullOrEmpty(estate.VillageId)) continue;
                        Settlement village = VassalClanManager.ResolveVillage(estate.VillageId);
                        if (village == null || village.Village == null) continue;

                        MobileParty garrison = VassalEstateGarrisonService.GetGarrison(village);
                        if (garrison == null) continue;

                        int limit = VassalEstateGarrisonService.GetGarrisonPartySizeLimit(garrison);
                        RecruitIntoGarrison(village, garrison, limit, "骑士领", null);

                        // ⭐ 练兵：始祖（附庸领主）给自己的驻军带经验 ⇒ 补进来的 1 级兵会自己练上去
                        //   ⚠️ 复用荣军院那套的唯一出口（加经验 + 按 UpgradeTargets 升级 + 档案跟着走）
                        int upgraded = MeritHallTroopTraining.TrainParty(garrison, estate.VillageId, DrillXpPerDay, village);
                        if (upgraded > 0)
                        {
                            MeritDebug.Log("练兵", string.Format(
                                "[练兵] {0}（骑士领 {1}）驻军升级 {2} 人（每日 {3} 经验）",
                                village.Name, estate.DisplayName, upgraded, DrillXpPerDay));
                        }
                    }
                    catch (Exception ex) { MeritDebug.Log(LogTag, "骑士领补员单家异常: " + ex.Message); }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("GarrisonLocalRecruitService.RecruitAndDrillDailyForEstates异常", ex); }
        }

        // ══════════════════ 核心：按户数补 1~n 人 ══════════════════

        /// <summary>
        /// 按「每 <see cref="HearthPerRecruit"/> 户每天 1 人」给驻军补兵；余数按概率再补 1 个。
        /// ⚠️ **绝不碰头人志愿兵池**（兵源是本地自然增长）⇒ 玩家自己招兵完全不受影响。
        /// ⚠️ 只在**未满**时补；兵种取该村文化的基础兵，取不到就按兜底链降级。
        /// </summary>
        private static void RecruitIntoGarrison(Settlement village, MobileParty garrison, int limit, string who, MeritHallRecord rec)
        {
            try
            {
                if (village == null || garrison == null || limit <= 0) return;

                int hearths = 0;
                try { hearths = (int)village.Village.Hearth; } catch { }
                if (hearths <= 0) return;

                int current = 0;
                try { current = garrison.MemberRoster != null ? garrison.MemberRoster.TotalManCount : 0; } catch { }
                int room = limit - current;
                if (room <= 0) return;                       // 已满 ⇒ 不补（也不打日志）

                // 数量：整数部分 + 余数按概率
                int n = hearths / HearthPerRecruit;
                int rest = hearths % HearthPerRecruit;
                if (rest > 0 && MBRandom.RandomFloat < (rest / (float)HearthPerRecruit)) n++;
                if (n <= 0) return;
                if (n > room) n = room;                      // 不超上限

                // ⚠️ 2026-10-15 维护者改口径：驻军**不再本地自然增长** ⇒ 兵种只从**被选中的驻留头人**处取。
                //   一个头人都没选 ⇒ 本方法直接返回（驻军不补员，这是刻意行为，不是漏补）。
                CharacterObject troop = PickTroopBySource(rec, village, false);
                if (troop == null) return;

                garrison.MemberRoster.AddToCounts(troop, n);
                MeritDebug.Log(LogTag, string.Format(
                    "[驻军补员] {0}（{1}）：户数 {2} ⇒ 补 {3} 人（{4}）｜驻军 {5}/{6}",
                    village.Name, who, hearths, n, troop.Name, current + n, limit));
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "补员异常: " + ex.Message);
            }
        }

        // ══════════════════ 2026-10-15 新增：押运队自动招募（与驻军**分开调控**）══════════════════

        /// <summary>
        /// 押运队自动招募（由 `MeritCampaignBehavior` 的荣军院日流程调用）。
        ///
        /// ⚠️ 口径（维护者 2026-10-15 定）：**与驻军分开调控** —— 每座院自己一个开关
        ///   （`MeritHallRecord.EscortAutoRecruit`，默认 **false** = 保持改造前的行为：押运队只能手动拨兵）。
        /// 速度与驻军同口径（每 <see cref="HearthPerRecruit"/> 户每天 1 人），只在**未满编制**时补，
        /// 上限 = `MeritHallEscortService.GetEscortTroopCap(level)`（一级 25 / 二级 50 / 三级 100）。
        /// </summary>
        public static void RecruitDailyForEscorts()
        {
            try
            {
                var halls = MeritHallManager.Halls;
                if (halls == null || halls.Count == 0) return;

                for (int i = 0; i < halls.Count; i++)
                {
                    try
                    {
                        MeritHallRecord rec = halls[i];
                        if (rec == null || string.IsNullOrEmpty(rec.SettlementId)) continue;
                        if (!rec.EscortAutoRecruit) continue;      // 开关关着 ⇒ 完全不碰

                        Settlement village = Settlement.Find(rec.SettlementId);
                        if (village == null || village.Village == null) continue;

                        MobileParty escort = MeritHallEscortService.GetEscort(village);
                        if (escort == null) continue;

                        int limit = MeritHallEscortService.GetEscortTroopCap(rec.Level);
                        RecruitIntoEscort(village, escort, limit, rec);
                    }
                    catch (Exception ex) { MeritDebug.Log(LogTag, "押运队补员单院异常: " + ex.Message); }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("GarrisonLocalRecruitService.RecruitDailyForEscorts异常", ex); }
        }

        private static void RecruitIntoEscort(Settlement village, MobileParty escort, int limit, MeritHallRecord rec)
        {
            try
            {
                if (village == null || escort == null || limit <= 0) return;

                int hearths = 0;
                try { hearths = (int)village.Village.Hearth; } catch { }
                if (hearths <= 0) return;

                int current = 0;
                try { current = escort.MemberRoster != null ? escort.MemberRoster.TotalManCount : 0; } catch { }
                int room = limit - current;
                if (room <= 0) return;

                int n = hearths / HearthPerRecruit;
                int rest = hearths % HearthPerRecruit;
                if (rest > 0 && MBRandom.RandomFloat < (rest / (float)HearthPerRecruit)) n++;
                if (n <= 0) return;
                if (n > room) n = room;

                CharacterObject troop = PickTroopBySource(rec, village, true);
                if (troop == null) return;

                escort.MemberRoster.AddToCounts(troop, n);
                MeritDebug.Log(LogTag, string.Format(
                    "[押运队补员] {0}：户数 {1} ⇒ 补 {2} 人（{3}）｜押运队 {4}/{5}",
                    village.Name, hearths, n, troop.Name, current + n, limit));
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "押运队补员异常: " + ex.Message);
            }
        }

        /// <summary>
        /// 按本院记录里的**兵源设置**取兵种。
        ///   · 没设头人（空）⇒ **本地自然增长**：该村文化基础兵（= 原有口径，`PickLocalBasicTroop`）；
        ///   · 设了头人 ⇒ 那位**驻留头人兵种树的一级兵**（`MeritTroopTreeService.ResolveHeadmanEntryTroop`）。
        /// ⚠️ 走头人兵源**不消耗**他的 `VolunteerTypes` 权贵池 ⇒ **不抢玩家自己招兵的兵源**
        ///   （这是本服务从 2026-10-03 起就守着的纪律，见类注释）。
        /// ⚠️ 头人取不到（已离开/已阵亡）⇒ **退回本地自然增长**并留一行日志，绝不静默补错兵。
        /// </summary>
        public static CharacterObject PickTroopBySource(MeritHallRecord rec, Settlement village, bool escort)
        {
            try
            {
                // ⚠️ 驻军与押运队**两套口径**（2026-10-15 维护者定案）：
                //   · 驻军：只认**多选列表** `GarrisonHeadmanIds`；列表为空 ⇒ 返回 null（**不补员**，不退回本地）。
                //   · 押运队：仍旧单值 `EscortSourceHeadmanId`，没设就退回本地自然增长（保持原行为）。
                if (!escort)
                {
                    List<string> picked = rec == null ? null : rec.GarrisonHeadmanIds;
                    if (picked == null || picked.Count == 0)
                    {
                        // 刻意不补：维护者要的是"直接在头人处招募"，没选头人就不该有人进驻军。
                        return null;
                    }

                    var heads = GetStationedHeadmenSafe(village);
                    // 在**被选中且仍在驻留**的头人里轮流取一个（避免每天都只补同一条兵种线）
                    for (int k = 0; k < heads.Count; k++)
                    {
                        int idx = (_garrisonRotate + k) % heads.Count;
                        Hero h = heads[idx];
                        if (h == null) continue;
                        if (!picked.Contains(h.StringId)) continue;

                        CharacterObject t = MeritTroopTreeService.ResolveHeadmanEntryTroop(h);
                        if (t != null && !t.IsHero)
                        {
                            _garrisonRotate = (idx + 1) % heads.Count;
                            return t;
                        }
                    }

                    MeritDebug.Log(LogTag, string.Format(
                        "[兵源] {0} 选中的头人都已不在本院驻留（或取不到兵种树一级兵）⇒ 本次不补员",
                        village != null ? village.StringId : "?"));
                    return null;
                }

                string headmanId = (rec == null) ? null : rec.EscortSourceHeadmanId;
                if (!string.IsNullOrEmpty(headmanId))
                {
                    Hero headman = null;
                    try
                    {
                        var heads = MeritHallManager.GetStationedHeadmen(village);
                        if (heads != null)
                            for (int i = 0; i < heads.Count; i++)
                            {
                                if (heads[i] == null || heads[i].HeroStringId != headmanId) continue;
                                headman = heads[i].GetHero();
                                break;
                            }
                    }
                    catch (Exception ex) { MeritDebug.Log(LogTag, "读驻留头人异常: " + ex.Message); }

                    if (headman != null)
                    {
                        CharacterObject t = MeritTroopTreeService.ResolveHeadmanEntryTroop(headman);
                        if (t != null && !t.IsHero) return t;
                        MeritDebug.Log(LogTag, string.Format(
                            "[兵源] {0} 指定的头人 {1} 取不到兵种树一级兵（该线可能没有 is_basic_troop）⇒ 退回本地自然增长",
                            village != null ? village.StringId : "?", headmanId));
                    }
                    else
                    {
                        MeritDebug.Log(LogTag, string.Format(
                            "[兵源] {0} 指定的头人 {1} 已不在本院驻留 ⇒ 退回本地自然增长",
                            village != null ? village.StringId : "?", headmanId));
                    }
                }
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "兵源解析异常: " + ex.Message);
            }

            return PickLocalBasicTroop(village);
        }

        /// <summary>驻军的头人轮取游标（静态、仅本次会话；进程重启后从 0 开始，不影响正确性）</summary>
        private static int _garrisonRotate;

        /// <summary>取驻留头人的**实际 Hero 列表**（跳过解析不出的），供"多选兵源"使用</summary>
        public static List<Hero> GetStationedHeadmenSafe(Settlement village)
        {
            var list = new List<Hero>();
            try
            {
                var heads = MeritHallManager.GetStationedHeadmen(village);
                if (heads == null) return list;
                for (int i = 0; i < heads.Count; i++)
                {
                    if (heads[i] == null || string.IsNullOrEmpty(heads[i].HeroStringId)) continue;
                    Hero h = null;
                    try { h = heads[i].GetHero(); } catch { }
                    if (h != null) list.Add(h);
                }
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "读驻留头人列表异常: " + ex.Message); }
            return list;
        }

        /// <summary>
        /// 取该村的**基础兵**：`Culture.BasicTroop` ⇒ 取不到退 `EliteBasicTroop`（照 `MeritHallMaidService` 的兜底链）。
        /// ⚠️ 村庄文化优先用 `Settlement.Culture`，拿不到再退 `Village.Bound.Culture`。
        /// </summary>
        private static CharacterObject PickLocalBasicTroop(Settlement village)
        {
            try
            {
                CultureObject culture = null;
                try { culture = village.Culture; } catch { }
                if (culture == null)
                {
                    try { if (village.Village != null && village.Village.Bound != null) culture = village.Village.Bound.Culture; } catch { }
                }
                if (culture == null) return null;

                if (culture.BasicTroop != null && !culture.BasicTroop.IsHero) return culture.BasicTroop;
                if (culture.EliteBasicTroop != null && !culture.EliteBasicTroop.IsHero) return culture.EliteBasicTroop;
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "取本地兵种异常: " + ex.Message);
            }
            return null;
        }
    }
}
