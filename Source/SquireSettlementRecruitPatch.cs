using System;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;

namespace MeritMod.Core
{
    /// <summary>
    /// 进村拦截：侍从队**进入定居点**时，直接跳过原生
    /// `RecruitmentCampaignBehavior.OnBeforeSettlementEntered` 的 7 轮随机招募。
    /// ⚠️ 只拦不发：本补丁不调用任何我们的招募逻辑。侍从补员由 `SquireVirtualRecruit` 负责
    ///    （虚空补兵，不读村池）——入口在 `SquirePartyBrain.TryAutoRecruit` 的村内分支与每日兜底。
    ///
    /// 【为什么挂这里】原生招募有两条触发，都绕开我们的 AI 决策层：
    ///   · `OnBeforeSettlementEntered`（进村瞬间 7 轮）⇒ **本补丁拦下**；
    ///   · `HourlyTickParty`（停在村里每小时）⇒ 由 `SquireNativeRecruitBlocker` 拦下。
    ///
    /// 【边界】
    ///   · 只认 `SquireManager.IsSquire`（全项目唯一侍从判据）；玩家主队 / 其他领主 / 商队一律放行。
    ///   · 异常一律放行原生（Prefix 兜底铁律：补丁出错不改游戏行为）。
    /// </summary>
    [HarmonyPatch(typeof(RecruitmentCampaignBehavior), "OnBeforeSettlementEntered")]
    internal static class SquireSettlementRecruitPatch
    {
        private static bool Prefix(MobileParty mobileParty, Settlement settlement)
        {
            // 【维护者定案】侍从队进村：拦掉原生那 7 轮招募，补员改由虚空内核负责（不读村池）。
            //   其他部队（玩家主队 / 领主 / 商队）一律放行；异常照旧兜底放行。
            try
            {
                if (mobileParty == null) return true;
                Hero leader = mobileParty.LeaderHero;
                if (leader != null && SquireManager.IsSquire(leader)) return false;
                return true;
            }
            catch (Exception ex)
            {
                try { MeritModSubModule.LogError("SquireSettlementRecruitPatch.Prefix异常", ex); } catch { }
                return true;
            }
        }
    }
}
