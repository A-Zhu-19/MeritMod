using System;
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
                        Settlement village = Settlement.Find(rec.SettlementId);
                        if (village == null || village.Village == null) continue;

                        MobileParty garrison = MeritHallGarrisonService.GetGarrison(village);
                        if (garrison == null) continue;

                        int limit = MeritHallGarrisonService.GetGarrisonPartySizeLimit(garrison);
                        RecruitIntoGarrison(village, garrison, limit, "荣军院");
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
                        RecruitIntoGarrison(village, garrison, limit, "骑士领");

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
        private static void RecruitIntoGarrison(Settlement village, MobileParty garrison, int limit, string who)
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

                CharacterObject troop = PickLocalBasicTroop(village);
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
