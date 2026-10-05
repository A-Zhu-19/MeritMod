using System;
using System.Collections.Generic;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Election;

namespace MeritMod.Core
{
    /// <summary>
    /// 【附庸约束 · 候选池】让附庸家族**不参与领地选举占位**（维护者 2026-10-03 需求，2026-10-05 补齐实现）。
    ///
    /// 需求原话：「他不参与选举占位，但是可以投票给玩家。就是禁止领地申请」
    ///   ⇒ ① **候选池里不该有他**（本补丁）；
    ///   ⇒ ② 他的**投票权一个字不碰**（绝不碰 `KingdomDecision.DetermineSupporters`）。
    ///
    /// 【为什么之前没做到】旧方案只拦"最后一刻"（`VassalSettlementGrantBlockPatch` 拦
    ///   `ChangeOwnerOfSettlementAction.ApplyByKingDecision`）⇒ 名字**照样在候选名单上占位**，只是最后拿不到地
    ///   ⇒ 与维护者要的"不参与占位"不符。当时放弃候选池的理由是"`ClanAsDecisionOutcome` 类型编译不到（CS0246）"——
    ///   ⚠️ 那是**我少写了外层类名**：它其实是 **`SettlementClaimantDecision` 的嵌套 public 类**
    ///   （`SettlementClaimantDecision.cs:19`）⇒ 写全名就能用，这条路本来就通。
    ///
    /// 【hook 点（反编译实证）】`SettlementClaimantDecision.DetermineInitialCandidates()`
    ///   （`SettlementClaimantDecision.cs:231-243`）：`foreach (Clan clan in obj.Clans)` —— obj = 定居点所属王国
    ///   ⇒ **王国的全部家族**都会进候选；附庸家族已在王国里（归属同步），于是自然进了名单。
    ///
    /// ⚠️ 只改**这一个**决议：另外 10 个带 `DetermineInitialCandidates` 的决议里，
    ///   `SettlementClaimantPreliminaryDecision`（领地预选）的候选是两个固定选项（换/不换），不含家族；
    ///   其余 9 个是宣战/议和/政策/同盟/通商/受邀参战（候选是阵营或政策）⇒ 都不需要动。
    ///   ⚠️ `KingSelectionKingdomDecision`（选王）的候选是家族 —— **维护者没要求，本补丁不碰**。
    ///
    /// ⚠️ 安全兜底：**全都剔完就恢复原列表**（否则决议没候选可能出问题）+ 留一行日志。
    /// ⚠️ 手动挂（`Apply(HarmonyInstance)`），与 `VassalSettlementGrantBlockPatch` 那条"最后一刻改派"形成双保险。
    /// </summary>
    public static class VassalCandidateExcludePatch
    {
        public static void Apply(Harmony harmony)
        {
            try
            {
                var mi = AccessTools.Method(typeof(SettlementClaimantDecision), "DetermineInitialCandidates", Type.EmptyTypes);
                if (mi == null)
                {
                    MeritModSubModule.LogInfo("[附庸约束] ⚠️ 找不到 SettlementClaimantDecision.DetermineInitialCandidates ⇒ 候选池剔除**未挂上**");
                    return;
                }
                harmony.Patch(mi, postfix: new HarmonyMethod(
                    AccessTools.Method(typeof(VassalCandidateExcludePatch), "Postfix")));
                MeritModSubModule.LogInfo("[附庸约束] 候选池剔除已挂载：SettlementClaimantDecision.DetermineInitialCandidates（附庸家族不参与选举占位）");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("附庸候选池剔除挂载失败", ex);
            }
        }

        /// <summary>把附庸家族从候选里剔掉；**保留投票权**（不碰 DetermineSupporters）。</summary>
        private static void Postfix(ref IEnumerable<DecisionOutcome> __result)
        {
            try
            {
                if (__result == null) return;

                var kept = new List<DecisionOutcome>();
                int removed = 0;
                int total = 0;

                foreach (DecisionOutcome outcome in __result)
                {
                    total++;
                    var clanOutcome = outcome as SettlementClaimantDecision.ClanAsDecisionOutcome;
                    if (clanOutcome != null && clanOutcome.Clan != null && VassalClanManager.IsVassalClan(clanOutcome.Clan))
                    {
                        removed++;
                        continue;
                    }
                    kept.Add(outcome);
                }

                if (removed == 0) return;   // 没命中 ⇒ 原样放行（零开销、零日志）

                // ⚠️ 兜底：全被剔掉就恢复原列表（否则这场决议没有候选）
                if (kept.Count == 0)
                {
                    MeritModSubModule.LogInfo(string.Format(
                        "[附庸约束] ⚠️ 候选池里 {0} 位全是附庸家族 ⇒ **改回原列表**（避免决议没有候选）", total));
                    return;
                }

                __result = kept;
                MeritModSubModule.LogInfo(string.Format(
                    "[附庸约束] ⭐ 候选池已剔除 {0} 位附庸家族（不参与选举占位；他的投票权照旧）｜候选 {1} ⇒ {2}",
                    removed, total, kept.Count));
            }
            catch (Exception ex)
            {
                // 失败一律放行原生（绝不让一个约束把领地选举搞坏）
                MeritModSubModule.LogError("附庸候选池剔除 Postfix 异常（已放行原生）", ex);
            }
        }
    }
}
