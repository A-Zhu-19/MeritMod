using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Localization;

namespace MeritMod.Core
{
    /// <summary>
    /// 城市 / 城堡忠诚度模型接管（2026-09-17 新增）：在原生算出的「忠诚度每日变化量」上，
    /// 追加一行**荣军院贡献**。
    ///
    /// 【为什么走模型接管，而不是 Harmony 或自建 UI】
    ///   反编译实证：
    ///     · `DefaultSettlementLoyaltyModel.CalculateLoyaltyChange(Town, bool)`（:92）是个 override 的虚方法，
    ///       原生把它返回的 `ExplainedNumber` 直接拿去结算每日忠诚度；
    ///     · 管理城镇 / 管理城堡 / 管理村庄（点村庄进的界面）**共用同一个 `TownManagementVM`**
    ///       （`GameMenuEventHandler` 的 town / town_keep / castle / village 四处都调 `OpenTownManagement()`），
    ///       它读的就是 `SettlementLoyaltyModel.CalculateLoyaltyChange(town)`；
    ///     · 忠诚度提示框走 `CampaignUIHelper.GetTownLoyaltyTooltip(town)` →
    ///       `town.LoyaltyChangeExplanation`（内部 `includeDescriptions: true`）⇒ **明细按行自动展开**。
    ///   ⇒ 只要 `Add(bonus, 新 TextObject)`，面板与提示框里就**自动多出一行**，
    ///     不需要写任何 Gauntlet 面板、也没有任何 Harmony 补丁。
    ///
    /// ⚠️ **绝不在本方法里产生副作用**（它被 UI 每帧反复调用）：纯计算 + 读缓存。
    /// ⚠️ 家族封地面板（`ClanFinanceTownItemVM`）原生**没有忠诚度字段**，维护者已确认不做。
    /// ⚠️ 修正值来自 `MeritHallLoyaltyService`（每日缓存 + 增删改即时失效），保证不会每帧遍历全部部队。
    /// </summary>
    public class MeritSettlementLoyaltyModel : DefaultSettlementLoyaltyModel
    {
        /// <summary>明细里那一行的名字（纯中文，禁止 Markdown 记号；全项目展示文本统一口径）</summary>
        private static readonly TextObject LoyaltyBonusText = new TextObject(MeritHallLoyaltyService.BonusDisplayName);

        public override ExplainedNumber CalculateLoyaltyChange(Town town, bool includeDescriptions = false)
        {
            ExplainedNumber result = base.CalculateLoyaltyChange(town, includeDescriptions);

            // ⚠️ 整段必须兜底：本方法抛异常 = 忠诚度界面整个打不出来（比不加这一行严重得多）
            try
            {
                int troops;
                int bonus = MeritHallLoyaltyService.GetLoyaltyBonus(town, out troops);
                if (bonus > 0)
                {
                    result.Add(bonus, LoyaltyBonusText);
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritSettlementLoyaltyModel.CalculateLoyaltyChange 异常", ex);
            }

            return result;
        }
    }
}
