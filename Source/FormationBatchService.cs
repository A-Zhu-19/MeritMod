using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;

namespace MeritMod.Core.Formations
{
    internal sealed class FormationBatchImpact
    {
        public string PartyKey = "";
        public string Name = "";
        public int PendingCount;
        public int TaskCount;
        public int TotalPrice;
        public int PlayerCap;
        public int PlayerIncrease;
        public int ExistingTraining;
        public bool WouldCancelTraining;
        public bool ProportionChanged;
        public string MissingTroops = "";
        public int TrainingTotalPrice;
        public int PlayerOutstanding;
        public string Warning = "";
    }

    internal sealed class FormationBatchResult
    {
        public bool Blocked;
        public string BlockMessage = "";
        public List<string> Succeeded = new List<string>();
        public List<string> Skipped = new List<string>();
    }

    /// <summary>
    /// 调度台批量操作的后端预告/执行：
    ///  · 仅列出所选队伍的有效待审批或模板套用影响，未选队伍不进入；
    ///  · 批量审批前做整批玩家余额预检，预算不足整批拒绝，不按顺序静默批准部分队伍；
    ///  · 批量套用模板前展示受影响的训练数（会在 ApplyConfig 中取消并释放预算）。
    /// UI 表格与真正多选控件仍待接入。
    /// </summary>
    internal static class FormationBatchService
    {
        private static List<string> Clean(IEnumerable<string> keys)
        {
            var list = new List<string>();
            if (keys == null) return list;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var k in keys) if (!string.IsNullOrEmpty(k) && seen.Add(k)) list.Add(k);
            return list;
        }

        public static List<FormationBatchImpact> PreviewPendingApprovals(IEnumerable<string> partyKeys)
        {
            var result = new List<FormationBatchImpact>();
            foreach (var key in Clean(partyKeys))
            {
                try
                {
                    var ctx = FormationParties.FindByKey(key);
                    if (ctx == null) continue;
                    var plan = FormationService.FindPlanFor(ctx);
                    if (plan == null) continue;
                    var rec = FormationService.LatestPending(plan);
                    if (rec == null) continue;
                    var item = new FormationBatchImpact
                    {
                        PartyKey = key, Name = ctx.DisplayName ?? key, PendingCount = 1,
                        TaskCount = rec.TaskCount, TotalPrice = rec.TotalPrice, PlayerCap = rec.PlayerCap,
                        PlayerIncrease = Math.Max(0, rec.PlayerCap - plan.AuthorizedPlayerCap),
                        ExistingTraining = plan.Training != null ? plan.Training.Count : 0,
                        WouldCancelTraining = false,
                    };
                    if (!plan.AutoEnabled) item.Warning = "自动整编已关闭";
                    else if (!FormationParties.SafeForFormationWrite(ctx)) item.Warning = "当前不是安全时机";
                    if (rec.IsTopUp) item.TaskCount = 0;
                    result.Add(item);
                }
                catch (Exception ex) { try { MeritModSubModule.LogError("FormationBatchService.PreviewPendingApprovals异常", ex); } catch { } }
            }
            return result;
        }

        public static List<FormationBatchImpact> PreviewTemplateApply(IEnumerable<string> partyKeys, string templateId)
        {
            var t = FormationStore.FindTemplate(templateId);
            if (t == null) return new List<FormationBatchImpact>();
            return PreviewTemplateApply(partyKeys, t.Slots);
        }

        public static List<FormationBatchImpact> PreviewTemplateApply(IEnumerable<string> partyKeys, IEnumerable<FormationSlot> newSlotsRaw)
        {
            var result = new List<FormationBatchImpact>();
            var newSlots = FormationEngine.NormalizeSlots(newSlotsRaw);
            var missing = new List<string>();
            foreach (var sl in newSlots)
            {
                var c = FormationCatalog.Find(sl.TroopId);
                if (c == null || !FormationCatalog.IsValid(c)) missing.Add(sl.TroopId);
            }
            string missingText = string.Join(",", missing.ToArray());
            foreach (var key in Clean(partyKeys))
            {
                try
                {
                    var ctx = FormationParties.FindByKey(key);
                    if (ctx == null) continue;
                    var plan = FormationService.FindPlanFor(ctx);
                    if (plan == null) continue;
                    int training = plan.Training != null ? plan.Training.Count : 0;
                    var oldSlots = FormationEngine.NormalizeSlots(plan.Slots);
                    bool changed = oldSlots.Count != newSlots.Count;
                    if (!changed)
                        for (int i = 0; i < oldSlots.Count; i++)
                            if (oldSlots[i].TroopId != newSlots[i].TroopId || oldSlots[i].Weight != newSlots[i].Weight || oldSlots[i].Minimum != newSlots[i].Minimum)
                            { changed = true; break; }
                    long price = 0, player = 0;
                    if (plan.Training != null) foreach (var tr in plan.Training) if (tr != null)
                    {
                        price += Math.Max(0, tr.UnitPrice);
                        player += Math.Max(0, tr.ExpectedPlayer - tr.PlayerPaid);
                    }
                    string warning = "";
                    if (!plan.AutoEnabled) warning = "自动整编关闭（仅改模板与补员）";
                    else if (changed && training > 0) warning = "槽位变化将取消未完成转训并释放预算，需先确认";
                    if (!string.IsNullOrEmpty(missingText)) warning = (warning.Length > 0 ? warning + "；" : "") + "模板含缺失兵种：" + missingText;
                    result.Add(new FormationBatchImpact
                    {
                        PartyKey = key, Name = ctx.DisplayName ?? key, PendingCount = 0, TaskCount = 0,
                        ExistingTraining = training, WouldCancelTraining = changed && training > 0,
                        ProportionChanged = changed, MissingTroops = missingText,
                        TrainingTotalPrice = price > int.MaxValue ? int.MaxValue : (int)price,
                        PlayerOutstanding = player > int.MaxValue ? int.MaxValue : (int)player,
                        Warning = warning,
                    });
                }
                catch (Exception ex) { try { MeritModSubModule.LogError("FormationBatchService.PreviewTemplateApply异常", ex); } catch { } }
            }
            return result;
        }

        public static int TotalPlayerIncrease(IEnumerable<FormationBatchImpact> items)
        {
            long sum = 0;
            if (items != null) foreach (var i in items) if (i != null) sum += Math.Max(0, i.PlayerIncrease);
            return sum > int.MaxValue ? int.MaxValue : (int)sum;
        }

        /// <summary>批量批准所选队伍的待审批申请；任一队伍不在安全时机或余额不足 → 整批不执行。</summary>
        public static FormationBatchResult ApprovePending(IEnumerable<string> partyKeys)
        {
            var result = new FormationBatchResult();
            var impacts = PreviewPendingApprovals(partyKeys);
            if (impacts.Count == 0) { result.Blocked = true; result.BlockMessage = "所选队伍没有待审批申请。"; return result; }
            var blocked = impacts.FirstOrDefault(i => !string.IsNullOrEmpty(i.Warning));
            if (blocked != null)
            {
                result.Blocked = true;
                result.BlockMessage = blocked.Name + "：" + blocked.Warning;
                return result;
            }
            int total = TotalPlayerIncrease(impacts);
            long gold = Hero.MainHero != null ? Hero.MainHero.Gold : 0;
            if (total > gold)
            {
                result.Blocked = true;
                result.BlockMessage = string.Format("玩家余额 {0} 不足以覆盖本批需新增承担 {1}，请调整选择。", gold, total);
                return result;
            }
            foreach (var item in impacts)
            {
                try
                {
                    var ctx = FormationParties.FindByKey(item.PartyKey);
                    var plan = ctx != null ? FormationService.FindPlanFor(ctx) : null;
                    if (plan == null) { result.Skipped.Add(item.Name); continue; }
                    var before = FormationService.LatestPending(plan);
                    if (before == null) { result.Skipped.Add(item.Name); continue; }
                    string approvalId = before.Id;
                    FormationService.ApprovePending(ctx, plan);
                    bool approvedNow = plan.Approvals != null && plan.Approvals.Any(a => a != null && a.Id == approvalId && a.State == (int)FormationApprovalState.Approved);
                    if (approvedNow) result.Succeeded.Add(item.PartyKey); else result.Skipped.Add(item.Name);
                }
                catch (Exception ex)
                {
                    try { MeritModSubModule.LogError("FormationBatchService.ApprovePending异常", ex); } catch { }
                    result.Skipped.Add(item.Name);
                }
            }
            return result;
        }

        /// <summary>批量套用模板（独立复制或跟随）。返回实际成功套用数；no silent per-team approval。</summary>
        public static int ApplyTemplate(IEnumerable<string> partyKeys, string templateId, bool follow)
        {
            int n = 0;
            foreach (var key in Clean(partyKeys))
            {
                try
                {
                    var ctx = FormationParties.FindByKey(key);
                    if (ctx == null) continue;
                    var plan = FormationService.FindPlanFor(ctx);
                    if (plan == null) continue;
                    if (FormationTemplates.ApplyTemplate(ctx, plan, templateId, follow)) n++;
                }
                catch (Exception ex) { try { MeritModSubModule.LogError("FormationBatchService.ApplyTemplate异常", ex); } catch { } }
            }
            return n;
        }
    }
}
