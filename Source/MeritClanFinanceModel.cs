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
    ///
    /// ⚠️⚠️ **荣军院产出的卖货钱不经过本类**（2026-09-25 起）：产出的那一部分直接投进村庄库房、
    ///   由原生村民队拉去城里卖，回村后进 `村庄.TradeTaxAccumulated`，由**原生**的村名收入行体现
    ///   （详见 `MeritHallManager.DistributeOutputs` 的方法头注释）。⇒ 家族面板里
    ///   **不会**再有「XX的荣军院市场收入」这一行，本类现在只负责酒馆收入。
    /// </summary>
    public class MeritClanFinanceModel : DefaultClanFinanceModel
    {
        /// <summary>
        /// **酒馆收入日志去重表**（2026-09-19 新增）。
        /// ⚠️ 为什么必须去重：本模型被 UI **每帧**调用（家族面板 / Alt 地图明细都会刷新），
        ///   原来每调一次就打一行 ⇒ 实测 3.5 分钟刷出 `[荣军院]` 956 行 + `[酒馆]` 902 行
        ///   （≈300 行/分钟），把真正的排查线索整个埋掉。现行**只在数值变化时打一行**。
        /// </summary>
        private static readonly System.Collections.Generic.Dictionary<string, int> _lastTavernLogged =
            new System.Collections.Generic.Dictionary<string, int>();

        /// <summary>新战役清空去重表（静态字段不随战役重置）</summary>
        public static void ClearLogCache()
        {
            try { _lastTavernLogged.Clear(); } catch { }
        }

        /// <summary>值变了才返回 true（并记下新值）</summary>
        private static bool ShouldLog(System.Collections.Generic.Dictionary<string, int> table, string id, int value)
        {
            try
            {
                int old;
                if (table.TryGetValue(id, out old) && old == value) return false;
                table[id] = value;
            }
            catch { }
            return true;
        }

        public override ExplainedNumber CalculateClanIncome(Clan clan, bool includeDescriptions = false,
            bool applyWithdrawals = false, bool includeDetails = false)
        {
            ExplainedNumber result = base.CalculateClanIncome(clan, includeDescriptions, applyWithdrawals, includeDetails);
            AddTavernIncome(clan, result);
            return result;
        }

        /// <summary>
        /// ⚠️ **必须同时重写这个方法** —— 反编译实证（`DefaultClanFinanceModel.cs:108`）：
        ///   `CalculateClanGoldChange` 内部直接调用**私有的** `CalculateClanIncomeInternal`，
        ///   **完全绕过** `CalculateClanIncome` 这个虚方法。
        ///   而**每日结算**与 **Alt 大地图明细**（`MapInfoVM.cs:204`，它传的就是
        ///   `includeDescriptions: true`）走的都是 `CalculateClanGoldChange`
        ///   ⇒ 只重写 Income 的话，酒馆收入既不入账、也不显示。
        ///
        /// ⚠️ 两个方法都要加、且**不会重复计**：它们各自被不同路径调用
        ///   （家族面板只调 Income，结算与 Alt 明细只调 GoldChange），互不叠加。
        /// </summary>
        public override ExplainedNumber CalculateClanGoldChange(Clan clan, bool includeDescriptions = false,
            bool applyWithdrawals = false, bool includeDetails = false)
        {
            ExplainedNumber result = base.CalculateClanGoldChange(clan, includeDescriptions, applyWithdrawals, includeDetails);
            AddTavernIncome(clan, result);
            return result;
        }

        /// <summary>把各荣军院酒馆收入逐村加进财务结果（纯计算，绝不产生副作用）</summary>
        private void AddTavernIncome(Clan clan, ExplainedNumber result)
        {
            try
            {
                if (clan == null || clan != Clan.PlayerClan) return;

                var halls = MeritHallManager.Halls;
                if (halls == null || halls.Count == 0) return;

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

                    // ⚠️ 同上：只在数值变化时打日志
                    if (ShouldLog(_lastTavernLogged, s.StringId, income))
                    {
                        // ⭐ 侍女职位也算 1 名工作人员（+10%）⇒ 日志里点名，方便一眼核对
                        string maidNote = "";
                        try { if (MeritHallMaidService.IsPostActive(s)) maidNote = "（含侍女 1 位）"; } catch { }
                        MeritDebug.Log("酒馆", string.Format(
                            "[酒馆] {0} 日收入 {1}（户数 {2} × 1 + 工作人员 {3} 人 ×10%{4}）| 计入后本家族收支合计={5}",
                            s.StringId, income, hearths, workers, maidNote, result.ResultNumber));
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritClanFinanceModel 酒馆收入计算异常", ex);
            }
        }
    }
}
