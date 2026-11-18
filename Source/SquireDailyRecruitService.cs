using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 【每日巡检补员】每个侍从队每天补一次兵，**最多 10 人／次**，补到接近队伍上限即停。
    /// 口径（维护者定）：只受「募兵开关」和「队伍上限」影响；钱从**侍从金库**按原生档位扣。
    /// ⚠️ 与「募兵指令」互不替代：指令是玩家点名要某个兵、快速补一批；这里是日常托底。
    /// ⚠️ 补进来的兵必须走 `MeritDataManager.AddTroops` 建档，否则履历里是凭空出现。
    /// </summary>
    internal static class SquireDailyRecruitService
    {
        /// <summary>每次巡检最多补多少人</summary>
        private const int DailyCap = 10;

        /// <summary>每天调一次（由日 tick 驱动）</summary>
        internal static void DailyTick()
        {
            try
            {
                if (!MeritModSettings.SquireSystemOn) return;
                List<SquireInfo> all = SquireManager.Squires;
                if (all == null) return;
                for (int i = 0; i < all.Count; i++)
                {
                    try { TickOne(all[i]); }
                    catch (Exception one) { MeritModSubModule.LogError("巡检补员：单队异常", one); }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("巡检补员异常", ex);
            }
        }

        private static void TickOne(SquireInfo info)
        {
            if (info == null) return;
            if (!info.AutoRecruit) return;                       // 只看募兵开关

            MobileParty mp = SquireFollowBehavior.GetIndependentParty(info);
            if (mp == null || !mp.IsActive) return;

            // 【维护者定案】指令募兵高于自动募兵：任务在跑时，每日兜底让位。
            if (SquireRecruitPartyService.HasActiveJob(mp.LeaderHero)) return;

            int limit = 0, current = 0;
            try
            {
                limit = mp.Party.PartySizeLimit;
                current = mp.Party.NumberOfAllMembers;
            }
            catch { return; }

            int room = limit - current;
            if (room <= 0) return;
            int want = room < DailyCap ? room : DailyCap;        // 补到接近上限，但一次最多 10

            // 【虚空补兵】选兵/扣款（扣到 0 为止）/建档/日志全部交给唯一内核。
            //   placeName 取当前定居点（为空才落「野外」），免得村内补员被日志写成野外。
            string placeName = null;
            try
            {
                if (mp.CurrentSettlement != null && mp.CurrentSettlement.Name != null)
                    placeName = mp.CurrentSettlement.Name.ToString();
            }
            catch { }
            SquireVirtualRecruit.TryFill(mp, info, want, null, false, "每日兜底", placeName);
        }

    }
}
