using System;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;

namespace MeritMod.Core
{
    /// <summary>
    /// 进村接管：侍从队**进入定居点**时，改为跑我们自己的募兵逻辑
    /// （`SquirePartyBrain.RecruitOnSettlementEntered`），并跳过原生
    /// `RecruitmentCampaignBehavior.OnBeforeSettlementEntered` 的 7 轮随机招募。
    ///
    /// 【为什么挂这里】原生招募有两条触发，都绕开我们的 AI 决策层：
    ///   · `OnBeforeSettlementEntered`（进村瞬间 7 轮）⇒ **本补丁接管**；
    ///   · `HourlyTickParty`（停在村里每小时）⇒ 由 `SquireNativeRecruitBlocker` 拦下。
    ///
    /// 【为什么不能只拦】我们的 `TryAutoRecruit` 是"主动赶路"模型，且对
    /// `Follow` / `Raid` / `ReturnHome` 直接排除 ⇒ 跟随状态进村也一个兵不招。
    /// 所以「进村」这个时机必须单独接：由本补丁调 `RecruitOnSettlementEntered`，
    /// 用偏好/比例/开关都归我们的逻辑招一次。
    ///
    /// 【边界】
    ///   · 只认 `SquireManager.IsSquire`（全项目唯一侍从判据）；玩家主队 / 其他领主 / 商队一律放行。
    ///   · 我们的逻辑没招到（开关关 / 满员 / 钱不够）也跳过原生 —— 「开关关 = 不招」是维护者定的语义。
    ///   · 异常一律放行原生（Prefix 兜底铁律：补丁出错不改游戏行为）。
    /// </summary>
    [HarmonyPatch(typeof(RecruitmentCampaignBehavior), "OnBeforeSettlementEntered")]
    internal static class SquireSettlementRecruitPatch
    {
        private static bool Prefix(MobileParty mobileParty, Settlement settlement)
        {
            try
            {
                if (mobileParty == null || settlement == null) return true;
                if (mobileParty.LeaderHero == null) return true;
                if (!SquireManager.IsSquire(mobileParty.LeaderHero)) return true;

                SquirePartyBrain.RecruitOnSettlementEntered(mobileParty, settlement);
                return false;   // 侍从队：原生 7 轮不跑
            }
            catch (Exception ex)
            {
                try { MeritModSubModule.LogError("SquireSettlementRecruitPatch.Prefix异常", ex); } catch { }
                return true;
            }
        }
    }
}
