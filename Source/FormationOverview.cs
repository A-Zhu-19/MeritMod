using System;
using System.Collections.Generic;
using System.Text;
using TaleWorlds.CampaignSystem;

namespace MeritMod.Core.Formations
{
    internal sealed class FormationOverviewRow
    {
        public string PartyKey = "";
        public string Name = "";
        public string TroopInfo = "";
        public string AutoText = "";
        public string CompletionText = "";
        public string ProgressText = "";
        public string CostText = "";
        public string StatusText = "";
        public int FamilyPercent, TargetPercent, TrainingCount, PendingCount, ExpectedPlayerCost;
    }

    /// <summary>
    /// 调度台编制总览的数据后端（纯读取）：所有可编制队伍、当前兵力/上限、两项完成度、训练进度、
    /// 预计玩家支出与异常状态。UI 可据此做筛选/排序/点击进入原面板；批量套用/审批入口仍待接。
    /// </summary>
    internal static class FormationOverview
    {
        public static List<FormationOverviewRow> BuildRows()
        {
            var rows = new List<FormationOverviewRow>();
            try
            {
                foreach (var ctx in FormationParties.All())
                {
                    try
                    {
                        var plan = FormationService.FindPlanFor(ctx);
                        if (plan == null) continue;
                        var snap = FormationService.Snapshot(ctx.Party, plan.PartyKey);
                        var input = new FormationPlanInput
                        {
                            Slots = FormationEngine.NormalizeSlots(plan.Slots),
                            Counts = new Dictionary<string, int>(snap.Counts, StringComparer.Ordinal),
                            Unavailable = new Dictionary<string, int>(snap.Protected, StringComparer.Ordinal),
                            UpgradeTargets = FormationCatalog.Upgrades, Tiers = FormationCatalog.Tiers,
                        };
                        var res = FormationEngine.Plan(input);
                        long full = 0, ready = 0, denom = Math.Max(0, res.Total);
                        foreach (var r in res.Rows)
                        {
                            full += Math.Min(r.Target, r.CurrentFamily);
                            ready += Math.Min(r.Target, r.OwnTarget + r.HigherBranch);
                        }
                        var row = new FormationOverviewRow { PartyKey = ctx.Key, Name = ctx.DisplayName ?? ctx.Key };
                        try { row.TroopInfo = ctx.Party.MemberRoster.TotalManCount + "/" + ctx.Party.Party.PartySizeLimit; } catch { row.TroopInfo = "?"; }
                        row.AutoText = plan.AutoEnabled ? "自动整编：开" : "自动整编：关";
                        row.FamilyPercent = denom > 0 ? (int)Math.Round(100.0 * full / denom) : 0;
                        row.TargetPercent = denom > 0 ? (int)Math.Round(100.0 * ready / denom) : 0;
                        row.CompletionText = string.Format("兵系 {0}% · 目标兵 {1}%", row.FamilyPercent, row.TargetPercent);
                        int totalHours = 0, trainedHours = 0, training = 0;
                        long expPlayer = 0;
                        if (plan.Training != null) foreach (var t in plan.Training)
                        {
                            if (t == null) continue;
                            totalHours += Math.Max(0, t.TotalHours); trainedHours += Math.Max(0, t.TrainedHours);
                            if (t.Status == (int)FormationTrainingStatus.Training || t.Status == (int)FormationTrainingStatus.ReadyWaitingFunds) training++;
                            expPlayer += Math.Max(0, t.ExpectedPlayer - t.PlayerPaid);
                        }
                        row.TrainingCount = training;
                        row.ExpectedPlayerCost = expPlayer > int.MaxValue ? int.MaxValue : (int)expPlayer;
                        int prog = totalHours > 0 ? (int)Math.Min(100, Math.Round(100.0 * trainedHours / totalHours)) : 0;
                        row.ProgressText = training > 0 ? string.Format("在训 {0} 人 · 进度 {1}%", training, prog) : "无在训";
                        row.CostText = "预计玩家支出 " + row.ExpectedPlayerCost;
                        var pending = FormationService.LatestPending(plan);
                        row.PendingCount = pending != null ? 1 : 0;
                        row.StatusText = pending != null ? "待审批：" + pending.Summary
                            : plan.PausedForMinimum ? "等待补员（最低人数不足）"
                            : !plan.AutoEnabled ? "自动整编已关闭"
                            : (res.Unmatched > 0 ? "待匹配 " + res.Unmatched + " 人" : "正常");
                        rows.Add(row);
                    }
                    catch (Exception one) { try { MeritModSubModule.LogError("FormationOverview.BuildRows单队异常", one); } catch { } }
                }
            }
            catch (Exception ex) { try { MeritModSubModule.LogError("FormationOverview.BuildRows异常", ex); } catch { } }
            return rows;
        }

        public static string BuildText(int maxRows = 0)
        {
            var sb = new StringBuilder();
            var rows = BuildRows();
            int n = maxRows > 0 && rows.Count > maxRows ? maxRows : rows.Count;
            for (int i = 0; i < n; i++)
            {
                var r = rows[i];
                if (sb.Length > 0) sb.Append("\n");
                sb.AppendFormat("{0}｜{1}/{2} 人｜{3}｜{4}｜{5}｜{6}｜{7}",
                    r.Name, r.TroopInfo, r.AutoText, r.CompletionText, r.ProgressText, r.CostText, r.StatusText);
            }
            if (rows.Count == 0) sb.Append("尚无部队编制方案");
            else if (maxRows > 0 && rows.Count > maxRows) sb.Append("\n… 共 " + rows.Count + " 支队伍");
            return sb.ToString();
        }

        public static string BuildCompactText()
        {
            try
            {
                var rows = BuildRows();
                if (rows.Count == 0) return "编制：尚无方案";
                int training = 0, pending = 0;
                foreach (var r in rows) { training += r.TrainingCount; pending += r.PendingCount; }
                return string.Format("编制：{0} 队 · 在训 {1} 人 · 待批 {2}", rows.Count, training, pending);
            }
            catch { return "编制：?"; }
        }
    }
}
