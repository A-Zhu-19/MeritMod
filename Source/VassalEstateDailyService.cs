using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Settlements;

namespace MeritMod.Core
{
    /// <summary>
    /// 【骑士领日结算】—— **全项目唯一给骑士领收入的地方**（2026-10-03，骑士领 MVP 第二步）。
    ///
    /// 由 `MeritCampaignBehavior.OnDailyTick()` 调用（受 MCM「附庸家族功能总开关」门控，
    /// 与荣军院那块 `HallDailyTick()` 并列、互不影响）。
    ///
    /// 【为什么给钱只能在这里】
    ///   收入要写进 `Hero.Gold`（= 附庸家族金库，原生口径 `Clan.cs:280`）。
    ///   任何会被 UI 反复调用的地方（家族财务模型 / 面板刷新）给钱都会**重复给** ——
    ///   这是 `MeritTavernIncomeService` 顶部就写下的教训。`DailyTickEvent` 天然一天一次 ⇒ 挂这里。
    ///
    /// 【口径】
    ///   · 金额一律来自 `VassalEstateIncomeService`（**别在本类里另写一套加法**）；
    ///   · 只处理**有效附庸家族**（`IsActive` 且家族对象还在）+ 该家族的骑士领 + 始祖英雄还在；
    ///   · 任一环节缺失 ⇒ **跳过并打一行日志**（失败路径绝不静默）；
    ///   · 始祖的 id 会被"身份转换"改掉 ⇒ 引用同步在 `HeroIdentitySwapService.SyncReferences`
    ///     的第 ⑥ 项（本日同批补上），这里只负责报告"找不到始祖"。
    /// </summary>
    internal static class VassalEstateDailyService
    {
        /// <summary>骑士领日结算（一天一次；由 `MeritCampaignBehavior.OnDailyTick` 调）</summary>
        public static void DailyTick()
        {
            try
            {
                int day = 0;
                try { day = (int)CampaignTime.Now.ToDays; } catch { }

                List<KnightEstateRecord> snapshot = VassalClanManager.Estates;
                if (snapshot == null || snapshot.Count == 0)
                {
                    MeritDebug.Log(VassalClanManager.LogTag, string.Format("骑士领日结算：当前没有骑士领，跳过（第 {0} 天）", day));
                    return;
                }

                // 拷贝一份再遍历：本循环内不会增删列表，但存档自愈/家族灭亡可能在别处动它
                var list = new List<KnightEstateRecord>(snapshot);

                int settled = 0;
                int totalGold = 0;
                int skipped = 0;

                foreach (KnightEstateRecord estate in list)
                {
                    if (estate == null) continue;
                    estate.EnsureDefaults();

                    VassalClanRecord vassal = VassalClanManager.FindByClanId(estate.VassalClanId);
                    if (vassal == null)
                    {
                        skipped++;
                        MeritDebug.Log(VassalClanManager.LogTag, string.Format(
                            "骑士领「{0}」跳过：找不到附庸家族记录（ClanId={1}）",
                            estate.DisplayName, estate.VassalClanId));
                        continue;
                    }
                    if (!vassal.IsActive)
                    {
                        skipped++;
                        MeritDebug.Log(VassalClanManager.LogTag, string.Format(
                            "骑士领「{0}」跳过：附庸家族已作废（{1}）", estate.DisplayName, vassal.ClanNameSnapshot));
                        continue;
                    }
                    if (VassalClanManager.ResolveClan(vassal.ClanId) == null)
                    {
                        skipped++;
                        MeritDebug.Log(VassalClanManager.LogTag, string.Format(
                            "骑士领「{0}」跳过：附庸家族对象不存在（ClanId={1}）", estate.DisplayName, vassal.ClanId));
                        continue;
                    }

                    Settlement village = VassalClanManager.ResolveVillage(estate.VillageId);
                    if (village == null)
                    {
                        skipped++;
                        MeritDebug.Log(VassalClanManager.LogTag, string.Format(
                            "骑士领「{0}」跳过：所在村庄不存在（VillageId={1}）", estate.DisplayName, estate.VillageId));
                        continue;
                    }

                    Hero founder = VassalClanManager.ResolveHero(vassal.FounderHeroId);
                    if (founder == null)
                    {
                        skipped++;
                        MeritDebug.Log(VassalClanManager.LogTag, string.Format(
                            "骑士领「{0}」跳过：找不到始祖英雄（FounderHeroId={1}）⇒ 收不到钱；若他刚换过身份，说明引用同步漏了",
                            estate.DisplayName, vassal.FounderHeroId));
                        continue;
                    }

                    int hearths;
                    int tavern;
                    int tax;
                    string note;
                    int total = VassalEstateIncomeService.GetDailyTotal(village, out tavern, out tax, out hearths, out note);

                    // 0 收入也照实写一行（写明原因）—— 否则"没结算"和"结算了但是 0"同形
                    if (total <= 0)
                    {
                        estate.LastIncomeDay = day;
                        estate.DailyIncomeSnapshot = 0;
                        MeritDebug.Log(VassalClanManager.LogTag, string.Format(
                            "骑士领「{0}」（{1} 村）日结算：酒馆 +0｜税收分成 +0｜合计 0｜原因：{2}",
                            estate.DisplayName, village.Name, note));
                        continue;
                    }

                    // ⭐ 唯一给钱处：附庸家族金库 = 领袖 Hero.Gold（setter 内部 MathF.Max(0, value) 夹零）
                    founder.Gold += total;

                    estate.LastIncomeDay = day;
                    estate.DailyIncomeSnapshot = total;
                    estate.TotalIncome += total;
                    settled++;
                    totalGold += total;

                    MeritDebug.Log(VassalClanManager.LogTag, string.Format(
                        "骑士领「{0}」（{1} 村）日结算：酒馆 +{2}｜税收分成 +{3}｜合计 +{4}｜家族金库 {5}（{6} 户｜始祖 {7}｜驻军上限 {8}）",
                        estate.DisplayName, village.Name, tavern, tax, total, founder.Gold,
                        hearths, founder.Name, estate.GarrisonLimit));

                    // ⭐ 纳贡（策划 §8.2）：按**当日收入**抽成给玩家；附庸金库不够则暂停并累计拖欠天数
                    SettleTribute(vassal, founder, total, day);
                }

                MeritDebug.Log(VassalClanManager.LogTag, string.Format(
                    "骑士领日结算完成：结算 {0} 座、跳过 {1} 座、合计入账 {2} 第纳尔（第 {3} 天）",
                    settled, skipped, totalGold, day));

                // ⭐ 骑士领驻军的每日军饷（按原生工资模型算，从附庸家族金库扣；不够只告警、不减员）
                VassalEstateGarrisonService.PayWagesDaily();

                // ⭐ 家族战功与等级（同一趟每日流程：先给成员补档案，再汇总战功、判升级）
                VassalFamilyRankService.DailyTick();

                // ⭐ 附庸外交与生存守卫（同一天一次）：纠正交战状态 / 纠正王国归属
                //    ⚠️ 放在"给钱"之后 —— 纠偏本身不改钱，但归属变了会影响次日的纳贡口径
                VassalDiplomacyGuard.DailyGuard();

                // ⭐ 2026-10-03：骑士领驻军**本地补员**（每 100 户每天 1 人；不碰头人池）+ **驻军练兵**（补进来的 1 级兵自己练上去）
                GarrisonLocalRecruitService.RecruitAndDrillDailyForEstates();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalEstateDailyService.DailyTick异常", ex);
            }
        }

        /// <summary>纳贡的「财政困难」阈值（策划 §8.2：附庸金库低于它时暂停纳贡）</summary>
        public const int TributeMinGold = 500;

        /// <summary>拖欠多少天扣一次关系（策划 §8.2：连续 7 天 ⇒ 关系 −5）</summary>
        public const int TributeArrearsDaysPerPenalty = 7;

        /// <summary>拖欠一次的关系惩罚值</summary>
        public const int TributeArrearsRelationPenalty = -5;

        /// <summary>
        /// 纳贡结算（策划 §8.2）—— 按**当日收入**抽 `TributeRatio`（默认 10%，0~30% 可调）交给玩家。
        /// ⚠️ `GiveGoldAction.ApplyBetweenCharacters(founder, player, amount, true)` 是**原生真转账**（不是凭空加钱）
        ///   ⇒ 附庸金库会真的减少，玩家真的收到。
        /// ⚠️ 附庸金库 &lt; `TributeMinGold` ⇒ **暂停纳贡**并累计拖欠天数（每满 7 天扣一次关系）；
        ///   钱不够还硬抽会把附庸掏空 —— 他后面还要发驻军军饷。
        /// </summary>
        private static void SettleTribute(VassalClanRecord vassal, Hero founder, int dayIncome, int day)
        {
            try
            {
                if (vassal == null || founder == null) return;

                float ratio = vassal.TributeRatio;
                if (ratio <= 0f)
                {
                    MeritDebug.Log(VassalClanManager.LogTag, string.Format(
                        "[纳贡] {0}：纳贡比例设为 0 ⇒ 本次不纳贡（家族金库 {1}）", Display(vassal), founder.Gold));
                    return;
                }

                int tribute = (int)Math.Round(dayIncome * (double)ratio);
                if (tribute <= 0)
                {
                    MeritDebug.Log(VassalClanManager.LogTag, string.Format(
                        "[纳贡] {0}：当日收入 {1} 折算纳贡为 0 ⇒ 跳过", Display(vassal), dayIncome));
                    return;
                }

                Hero player = Hero.MainHero;
                if (player == null) return;

                if (founder.Gold < TributeMinGold)
                {
                    vassal.TributeArrearsDays++;
                    MeritDebug.Log(VassalClanManager.LogTag, string.Format(
                        "[纳贡] {0}：财政困难（家族金库 {1} < {2}）⇒ 本次暂停纳贡，已连续拖欠 {3} 天",
                        Display(vassal), founder.Gold, TributeMinGold, vassal.TributeArrearsDays));

                    if (vassal.TributeArrearsDays % TributeArrearsDaysPerPenalty == 0)
                    {
                        try
                        {
                            ChangeRelationAction.ApplyRelationChangeBetweenHeroes(
                                founder, player, TributeArrearsRelationPenalty, false);
                            MeritDebug.Log(VassalClanManager.LogTag, string.Format(
                                "[纳贡] {0}：累计拖欠满 {1} 天 ⇒ 他与你的关系 {2}",
                                Display(vassal), vassal.TributeArrearsDays, TributeArrearsRelationPenalty));
                        }
                        catch (Exception ex) { MeritDebug.Log(VassalClanManager.LogTag, "[纳贡] 关系惩罚失败: " + ex.Message); }
                    }
                    return;
                }

                GiveGoldAction.ApplyBetweenCharacters(founder, player, tribute, true);
                vassal.LastTributeDay = day;
                vassal.TotalTribute += tribute;
                vassal.TributeArrearsDays = 0;
                MeritDebug.Log(VassalClanManager.LogTag, string.Format(
                    "[纳贡] {0}：从当日收入 {1} 抽 {2}% ⇒ 纳贡 {3}｜家族金库 {4}｜累计纳贡 {5}",
                    Display(vassal), dayIncome, (int)Math.Round(ratio * 100f), tribute, founder.Gold, vassal.TotalTribute));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalEstateDailyService.SettleTribute异常", ex);
            }
        }

        /// <summary>日志/提示用的家族显示名（实时 `Clan.Name` 优先，读不到用快照）</summary>
        private static string Display(VassalClanRecord v)
        {
            if (v == null) return "（空）";
            try
            {
                Clan clan = VassalClanManager.ResolveClan(v.ClanId);
                if (clan != null && clan.Name != null) return clan.Name.ToString();
            }
            catch { }
            return string.IsNullOrEmpty(v.ClanNameSnapshot) ? "（未命名家族）" : v.ClanNameSnapshot;
        }
    }
}
