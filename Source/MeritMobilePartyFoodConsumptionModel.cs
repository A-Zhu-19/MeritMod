using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;

namespace MeritMod.Core
{
    /// <summary>
    /// 荣军院驻军**不参与原生的「背包食物消耗」**。
    ///
    /// ⚠️ 为什么必须拦（2026-09-15 实测"驻军会饿伤"的根因）：
    ///   `DefaultMobilePartyFoodConsumptionModel.DoesPartyConsumeFood` 的排除名单是
    ///   **garrison / caravan / bandit / militia / patrol —— 没有 `IsCustomParty`**
    ///   ⇒ 第二版驻军（`CustomPartyComponent`）被当成普通部队，每天从**自己的背包**扣食物
    ///   （`NumberOfMenOnMapToEatOneFood = 20`，即每 20 人每天 1 份），背包空着就
    ///   `PartyBase.IsStarving => _remainingFoodPercentage < 0` 成立 ⇒ **每天受伤 / 减员**。
    ///   （第一版用 garrison 没这毛病，恰恰因为它在那份排除名单里。）
    ///
    /// 荣军院的粮草口径是**从荣军院贮藏处（`Settlement.Stash`）统一扣**
    /// （`MeritHallGarrisonService.UpkeepDaily`），而不是部队背包 ⇒ 这里直接让原生别管这支部队的饭。
    ///
    /// ✅ 好处：粮草不足时**只告警、绝不饿伤减员**，与维护者拍板的方案 A 完全一致。
    /// ⚠️ 判定条件与 `MeritHallGarrisonService.IsHallGarrison` 同源：custom party + 老家是荣军院村庄。
    /// </summary>
    public class MeritMobilePartyFoodConsumptionModel : DefaultMobilePartyFoodConsumptionModel
    {
        public override bool DoesPartyConsumeFood(MobileParty mobileParty)
        {
            try
            {
                if (mobileParty != null && mobileParty.IsCustomParty)
                {
                    // 【专属募兵队】粮草豁免：它要围着十几个定居点跑，按原生吃背包粮必然半路饿到掉速/减员，
                    // 结果就是「永远招不满」。理由与下面的荣军院驻军完全一致。
                    // ⚠️ 判定必须放在驻军那一段**之前**：募兵队的老家可能是任意定居点（野外时为 null），
                    //    两者本来不重叠，但先判标记更省一次 MeritHallManager 查询。
                    if (SquireRecruitPartyService.HasRecruitPartyMark(mobileParty))
                        return false;

                    Settlement home = mobileParty.HomeSettlement;
                    if (home != null && home.Village != null && MeritHallManager.FindHall(home) != null)
                        return false;   // 荣军院驻军：粮草由荣军院贮藏处统一扣，不走原生背包消耗
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritMobilePartyFoodConsumptionModel异常", ex);
            }
            return base.DoesPartyConsumeFood(mobileParty);
        }
    }
}
