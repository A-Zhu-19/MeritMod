using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Localization;

namespace MeritMod.Core
{
    /// <summary>
    /// 家族财务模型接管（2026-09-16）：把**荣军院酒馆收入**接进家族的「日收入」里，
    /// 这样它会自动出现在大地图的金额汇总明细中（维护者要求「显示为 XXXX的酒馆收入」）。
    ///
    /// 【为什么必须走这个模型，而不是像驻军军饷那样自己加钱】
    ///   原生 `DefaultClanFinanceModel.CalculateClanIncome` 返回的是 `ExplainedNumber`，
    ///   金额由原生按 `CalculateClanGoldChange = 收入 − 支出` 统一结算入账，
    ///   并且 `includeDescriptions = true` 时会把每一行显示在家族财务明细里。
    ///   自己写 `clan.Gold += n` 只会让钱包变多，**明细里一个字都不会出现**。
    ///
    /// 【原生的同款先例（反编译实证）】
    ///   `DefaultClanFinanceModel.cs:137`：
    ///     `if (clan == Clan.PlayerClan) { AddPlayerClanIncomeFromOwnedAlleys(ref goldChange); }`
    ///   —— 玩家家族专有收入就是这么挂的，我们的酒馆收入完全同构。
    ///
    /// ⚠️ **绝不在本方法里产生副作用**：它会被 UI 反复调用（打开财务面板/刷新提示都会调），
    ///   在这里给钱必然重复给。本类只往 `ExplainedNumber` 里 `Add` 金额与说明文字。
    /// ⚠️ 只对 `Clan.PlayerClan` 生效，其它家族的财务完全不受影响。
    /// ⚠️ 每座荣军院**各占一行**（带村名），便于玩家看出哪座村子贡献了多少。
    /// </summary>
    public class MeritClanFinanceModel : DefaultClanFinanceModel
    {
        public override ExplainedNumber CalculateClanIncome(Clan clan, bool includeDescriptions = false,
            bool applyWithdrawals = false, bool includeDetails = false)
        {
            ExplainedNumber result = base.CalculateClanIncome(clan, includeDescriptions, applyWithdrawals, includeDetails);

            try
            {
                if (clan == null || clan != Clan.PlayerClan) return result;

                var halls = MeritHallManager.Halls;
                if (halls == null || halls.Count == 0) return result;

                for (int i = 0; i < halls.Count; i++)
                {
                    MeritHallRecord rec = halls[i];
                    if (rec == null || string.IsNullOrEmpty(rec.SettlementId)) continue;

                    Settlement s = null;
                    try { s = Settlement.Find(rec.SettlementId); } catch { }
                    if (s == null || s.Village == null) continue;

                    int hearths, workers;
                    int income = MeritTavernIncomeService.GetDailyIncomeFor(s, out hearths, out workers);
                    if (income <= 0) continue;

                    string name = s.Name != null ? s.Name.ToString() : s.StringId;
                    result.Add(income, new TextObject(string.Format("{0}的荣军院酒馆收入", name)));

                    MeritDebug.Log("酒馆", string.Format(
                        "[酒馆] {0} 日收入 {1}（户数 {2} × 1 + 工作人员 {3} 人 ×10%）| 带说明={4} | 本家族日收入合计={5}",
                        s.StringId, income, hearths, workers, includeDescriptions, result.ResultNumber));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritClanFinanceModel.CalculateClanIncome异常", ex);
            }

            return result;
        }
    }
}
