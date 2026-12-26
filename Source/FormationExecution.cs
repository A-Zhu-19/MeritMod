using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using M = MeritMod.Core.MeritDataManager;

namespace MeritMod.Core.Formations
{
    /// <summary>
    /// 转训队列推进与结业写入。名册、个人兵种、履历、扣款在同一同步操作内完成并校验，失败回滚。
    /// </summary>
    internal static class FormationExecution
    {
        private struct Agg
        {
            public int N, W, X;
        }

        /// <summary>一次结算内按“来源兵种→目标兵种”合并的结业统计（仅统计本次真实完成的任务）。</summary>
        private sealed class CompletionGroup
        {
            public string FromTroopId;
            public string ToTroopId;
            public int Count;
            public int PlayerPaid;
            public int CaptainPaid;
        }

        private static void AddCompletion(List<CompletionGroup> groups, FormationTrainingTask task, int playerPay, int captainPay)
        {
            if (groups == null || task == null) return;
            for (int i = 0; i < groups.Count; i++)
            {
                var g = groups[i];
                if (g == null || g.FromTroopId != task.FromTroopId || g.ToTroopId != task.ToTroopId) continue;
                g.Count++;
                g.PlayerPaid += Math.Max(0, playerPay);
                g.CaptainPaid += Math.Max(0, captainPay);
                return;
            }
            groups.Add(new CompletionGroup
            {
                FromTroopId = task.FromTroopId ?? "",
                ToTroopId = task.ToTroopId ?? "",
                Count = 1,
                PlayerPaid = Math.Max(0, playerPay),
                CaptainPaid = Math.Max(0, captainPay),
            });
        }

        private static bool Read(TroopRoster r, CharacterObject c, out Agg a)
        {
            a = new Agg();
            if (r == null || c == null) return false;
            try
            {
                int idx = r.FindIndexOfTroop(c);
                if (idx < 0) return true;
                var e = r.GetElementCopyAtIndex(idx);
                a.N = e.Number; a.W = e.WoundedNumber; a.X = e.Xp;
                return true;
            }
            catch { return false; }
        }

        private static void Restore(TroopRoster r, CharacterObject c, Agg old)
        {
            Agg cur;
            if (!Read(r, c, out cur)) return;
            int dn = old.N - cur.N, dw = old.W - cur.W, dx = old.X - cur.X;
            if (dn != 0 || dw != 0 || dx != 0)
                r.AddToCounts(c, dn, false, dw, dx, true, -1);
        }

        private static bool Totals(TroopRoster r, out long n, out long w, out long x)
        {
            n = w = x = 0;
            try
            {
                for (int i = 0; i < r.Count; i++)
                {
                    var e = r.GetElementCopyAtIndex(i);
                    if (e.Character == null) continue;
                    n += e.Number; w += e.WoundedNumber; x += e.Xp;
                }
                return true;
            }
            catch { return false; }
        }

        private static FormationApprovalRecord FindApproval(FormationPartyPlan plan, string id)
        {
            if (plan.Approvals == null) return null;
            for (int i = plan.Approvals.Count - 1; i >= 0; i--)
                if (plan.Approvals[i] != null && plan.Approvals[i].Id == id) return plan.Approvals[i];
            return null;
        }

        private static void CancelTask(FormationPartyPlan plan, FormationTrainingTask task, string why)
        {
            if (plan == null || task == null) return;
            plan.Training.Remove(task);
            FormationService.Log(string.Format("取消未完成转训：{0} {1}→{2}，原因：{3}，释放预算",
                task.SoldierInstanceId, task.FromTroopId, task.ToTroopId, why));
        }

        private static VeteranRecord FindAnyVeteranById(string instanceId)
        {
            if (string.IsNullOrEmpty(instanceId)) return null;
            try
            {
                var all = M.Veterans;
                if (all == null) return null;
                for (int i = 0; i < all.Count; i++)
                {
                    var v = all[i];
                    if (v != null && v.InstanceId == instanceId) return v;
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// 将游戏内的档案状态映射为纯逻辑判定输入：活跃档案看兵种/保护/模板修订；
        /// 已离开活跃名册的档案再区分阵亡、遣散、晋升、英雄档案与调离。
        /// </summary>
        private static FormationTrainingInvalidity ClassifyTaskInvalidity(FormationPartyPlan plan, FormationTrainingTask task, VeteranRecord active)
        {
            if (active != null)
            {
                return FormationLifecycle.ClassifyTrainingTask(new FormationTrainingState
                {
                    RecordExists = true,
                    ActiveInParty = true,
                    TroopChanged = !string.Equals(active.TroopId ?? "", task.FromTroopId ?? "", StringComparison.Ordinal),
                    IsProtected = FormationService.IsProtectedVeteran(active),
                    IsRecruitJobReserved = !string.IsNullOrEmpty(plan.LeaderHeroId)
                        && SquireRecruitPartyService.IsSoldierReservedByRecruitJob(plan.LeaderHeroId, active),
                    TemplateChanged = task.PlanRevision != 0 && task.PlanRevision != plan.Revision,
                });
            }
            var any = FindAnyVeteranById(task.SoldierInstanceId);
            if (any == null)
                return FormationLifecycle.ClassifyTrainingTask(new FormationTrainingState { RecordExists = false });
            return FormationLifecycle.ClassifyTrainingTask(new FormationTrainingState
            {
                RecordExists = true,
                ActiveInParty = false,
                IsDead = any.IsDead,
                IsDismissed = any.IsDismissed,
                IsPromoted = any.IsPromoted,
                IsHeroArchive = any.IsHeroMeritArchive || !string.IsNullOrEmpty(any.BoundHeroStringId),
                Transferred = !string.IsNullOrEmpty(any.LocationId) && !string.Equals(any.LocationId, plan.PartyKey ?? "", StringComparison.Ordinal),
            });
        }

        /// <summary>
        /// 清理已失效的在训任务（阵亡、遣散、升级/兵种变化、调离、晋升、受保护、模板修订等）。
        /// 不依赖自动整编开关、暂停状态或是否处于安全写入时机：只读档案并移除队列项，释放未付预算。
        /// 返回取消的任务数。
        /// </summary>
        internal static int ReconcileInvalidTasks(FormationPartyPlan plan, List<VeteranRecord> activeRecords)
        {
            if (plan == null || plan.Training == null || plan.Training.Count == 0) return 0;
            // 档案表尚未加载时不能把“查不到”当成阵亡/遣散而误清队列。
            try { if (M.Veterans == null) return 0; } catch { return 0; }
            var byId = new Dictionary<string, VeteranRecord>(StringComparer.Ordinal);
            if (activeRecords != null)
            {
                for (int i = 0; i < activeRecords.Count; i++)
                {
                    var v = activeRecords[i];
                    if (v == null || string.IsNullOrEmpty(v.InstanceId) || byId.ContainsKey(v.InstanceId)) continue;
                    byId[v.InstanceId] = v;
                }
            }
            int removed = 0;
            for (int i = plan.Training.Count - 1; i >= 0; i--)
            {
                var t = plan.Training[i];
                if (t == null) { plan.Training.RemoveAt(i); continue; }
                VeteranRecord active;
                byId.TryGetValue(t.SoldierInstanceId ?? "", out active);
                var invalidity = ClassifyTaskInvalidity(plan, t, active);
                if (invalidity == FormationTrainingInvalidity.None) continue;
                CancelTask(plan, t, FormationLifecycle.CancelReason(invalidity));
                removed++;
            }
            return removed;
        }

        public static void AdvanceAndSettle(FormationPartyContext ctx, FormationPartyPlan plan, int day,
            List<VeteranRecord> activeRecords = null)
        {
            if (ctx == null || plan == null || plan.Training == null || plan.Training.Count == 0) return;
            if (!plan.AutoEnabled || plan.PausedForMinimum || FormationStore.Corrupt) return;
            // 每小时只读一次所需档案：校验队列身份并取消已失效的个人任务（阵亡/遣散/升级/调动/保护/模板修订等）。
            var records = activeRecords ?? FormationService.ActiveRecords(plan.PartyKey);
            ReconcileInvalidTasks(plan, records);
            // 先推进训练小时。战斗/围城等由调用方安全 gate 排除；每个有效游戏小时计 1 小时。
            foreach (var t in plan.Training)
            {
                if (t == null || t.Status != (int)FormationTrainingStatus.Training) continue;
                if (t.TrainedHours < t.TotalHours) t.TrainedHours++;
                if (t.TrainedHours >= t.TotalHours)
                {
                    t.Status = (int)FormationTrainingStatus.ReadyWaitingFunds;
                    FormationService.Log(string.Format("转训到达结业点：{0} {1}→{2}，计划时长 {3} 小时，等待安全结算",
                        t.SoldierInstanceId, t.FromTroopId, t.ToTroopId, t.TotalHours));
                }
            }
            // 逐项结业（每次写入后重新读名册；健康名额不足时自然暂停后面的席位）。
            var completionGroups = new List<CompletionGroup>();
            foreach (var t in plan.Training.ToList())
            {
                if (t == null || !plan.Training.Contains(t)) continue;
                if (t.Status != (int)FormationTrainingStatus.ReadyWaitingFunds) continue;
                string reason;
                bool permanent;
                if (!TryComplete(ctx, plan, t, day, out reason, out permanent, records, completionGroups))
                {
                    if (permanent)
                    {
                        CancelTask(plan, t, reason ?? "身份/名册校验失败");
                        continue;
                    }
                    string note = reason ?? "等待条件";
                    if (t.Note != note)
                    {
                        t.Note = note;
                        plan.LastSummary = ctx.DisplayName + " 等待结算：" + note;
                        FormationService.Log(ctx.DisplayName + " 转训待结算：" + note);
                    }
                    // 资金/健康名额等阻塞保留 ReadyWaitingFunds，下一安全小时重试。
                }
            }
            // 同一批次里相同兵种转换只输出一条结业通知/汇总日志；逐人明细仍保留在结业日志中。
            if (completionGroups.Count > 0)
            {
                try
                {
                    bool includeCaptain = ctx.IsSquireParty;
                    int totalCount = 0, totalPlayerPaid = 0, totalCaptainPaid = 0;
                    var parts = new List<string>();
                    foreach (var g in completionGroups)
                    {
                        if (g == null || g.Count <= 0) continue;
                        string fromName = FormationService.CatalogName(g.FromTroopId);
                        string toName = FormationService.CatalogName(g.ToTroopId);
                        string payReport = FormationRules.PaymentReport(g.PlayerPaid, g.CaptainPaid, includeCaptain);
                        FormationService.Say(string.Format("{0} 已完成 {1} 人转训：{2}→{3}，{4}。",
                            ctx.DisplayName, g.Count, fromName, toName, payReport));
                        FormationService.Log(string.Format("{0} 已完成 {1} 人转训：{2}→{3}，{4}",
                            ctx.DisplayName, g.Count, fromName, toName, payReport));
                        totalCount += g.Count;
                        totalPlayerPaid += g.PlayerPaid;
                        totalCaptainPaid += g.CaptainPaid;
                        parts.Add(string.Format("{0}→{1} ×{2}", fromName, toName, g.Count));
                    }
                    if (totalCount > 0)
                    {
                        plan.LastSummary = string.Format("已完成 {0} 人同阶转训：{1}，{2}",
                            totalCount, string.Join("；", parts.ToArray()),
                            FormationRules.PaymentReport(totalPlayerPaid, totalCaptainPaid, includeCaptain));
                    }
                }
                catch (Exception ex)
                {
                    try { MeritModSubModule.LogError("FormationExecution.AdvanceAndSettle 汇总通知异常", ex); } catch { }
                }
            }
        }

        /// <summary>尝试结业一个士兵；返回 false 时 permanent=false 表示保留待重试。</summary>
        private static bool TryComplete(FormationPartyContext ctx, FormationPartyPlan plan, FormationTrainingTask task,
            int day, out string reason, out bool permanent, List<VeteranRecord> activeRecords = null,
            List<CompletionGroup> completionGroups = null)
        {
            reason = null; permanent = false;
            var mp = ctx.Party;
            if (!FormationParties.SafeForFormationWrite(ctx)) { reason = "当前不是安全写入时机"; return false; }
            if (task.TrainedHours < task.TotalHours) { reason = "训练尚未完成"; return false; }
            // 同一批 active 列表在一次结业里复用：记录是 VeteranRecord 引用，结业成功后其 TroopId 已变化，
            // 后续人数校验直接看新值，无需每步重扫全队老兵（大地图每小时每队 O(V) 的关键优化）。
            var active = activeRecords ?? FormationService.ActiveRecords(plan.PartyKey);
            VeteranRecord rec = null;
            foreach (var v in active)
                if (v != null && v.InstanceId == task.SoldierInstanceId) { rec = v; break; }
            if (rec == null)
            {
                reason = FormationLifecycle.CancelReason(ClassifyTaskInvalidity(plan, task, null));
                permanent = true;
                return false;
            }
            if (rec.TroopId != task.FromTroopId)
            {
                reason = FormationLifecycle.CancelReason(FormationTrainingInvalidity.TroopChanged);
                permanent = true;
                return false;
            }
            if (FormationService.IsProtectedVeteran(rec))
            {
                reason = FormationLifecycle.CancelReason(FormationTrainingInvalidity.Protected);
                permanent = true;
                return false;
            }
            if (!string.IsNullOrEmpty(plan.LeaderHeroId)
                && SquireRecruitPartyService.IsSoldierReservedByRecruitJob(plan.LeaderHeroId, rec))
            {
                reason = FormationLifecycle.CancelReason(FormationTrainingInvalidity.RecruitJobReserved);
                permanent = true;
                return false;
            }
            var source = snapFind(mp, task.FromTroopId) ?? FormationCatalog.Find(task.FromTroopId);
            var target = FormationCatalog.Find(task.ToTroopId);
            if (source == null || target == null || !FormationCatalog.IsValid(source) || !FormationCatalog.IsValid(target))
            { reason = "来源或目标兵种不可用"; permanent = true; return false; }
            var r = mp.MemberRoster;
            if (r == null || M.Veterans == null) { reason = "名册尚未加载"; return false; }
            Agg oldS, oldT;
            if (!Read(r, source, out oldS) || !Read(r, target, out oldT)) { reason = "名册读取失败"; return false; }
            if (oldS.N <= oldS.W) { reason = "健康名额不足，暂停该席位"; return false; }
            // 名册与档案数量必须对得上；缺失/重复记录不补造，整队跳过。
            if (FormationService.HasDuplicateActiveRecordIds(active))
            {
                reason = "个人档案 InstanceId 重复，暂停结业";
                return false;
            }
            int srcRecords = 0, dstRecords = 0;
            foreach (var v in active) { if (v.TroopId == task.FromTroopId) srcRecords++; else if (v.TroopId == task.ToTroopId) dstRecords++; }
            if (srcRecords != oldS.N || dstRecords != oldT.N) { reason = "名册与功勋档案数量不符"; return false; }
            if ((M.Batches != null) && M.Batches.Any(b => b != null && b.LocationId == plan.PartyKey && b.Count > 0
                    && (b.TroopId == task.FromTroopId || b.TroopId == task.ToTroopId)))
            { reason = "功勋批次尚未同步"; return false; }

            var approval = FindApproval(plan, task.ApprovalId);
            if (approval == null || approval.State != (int)FormationApprovalState.Approved)
            { reason = "转训授权缺失或已作废"; permanent = true; return false; }

            // 实际付款：主队/共用钱包由玩家全付；侍从金库先付、差额玩家补，均按实际金库重算。
            Hero captain = ctx.IsSquireParty ? ctx.Leader : null;
            Hero player = Hero.MainHero;
            long captainGold = captain != null ? captain.Gold : 0;
            int captainPay = captain != null ? (int)Math.Min(captainGold, (long)task.UnitPrice) : 0;
            int playerPay = task.UnitPrice - captainPay;
            if (playerPay > 0 && (player == null || player.Gold < playerPay))
            { reason = "玩家余额不足，保留待筹款状态"; return false; }
            int authorizedCap = plan.AuthorizedPlayerCap;
            if (authorizedCap <= 0 && plan.Approvals != null)
                foreach (var ar in plan.Approvals)
                    if (ar != null && ar.State == (int)FormationApprovalState.Approved && ar.PlayerCap > authorizedCap) authorizedCap = ar.PlayerCap;
            if (authorizedCap <= 0) authorizedCap = approval.PlayerCap;
            if ((long)plan.TotalPlayerPaid + playerPay > authorizedCap)
            {
                TryRequestTopUp(plan, task, day, authorizedCap, playerPay, captainPay, ctx != null && ctx.IsSquireParty);
                reason = "超出已批准玩家承担上限，等待重新审批";
                return false;
            }

            long tn, tw, tx;
            if (!Totals(r, out tn, out tw, out tx)) { reason = "名册汇总失败"; return false; }
            int xpShare = oldS.N > 0 ? oldS.X / oldS.N : 0;
            if (xpShare < 0) xpShare = 0;
            // 目标健康人保留原有伤兵与经验，只增加一名健康新兵和按比例拆出的经验。
            Agg newS = new Agg { N = oldS.N - 1, W = oldS.W, X = oldS.X - xpShare };
            Agg newT = new Agg { N = oldT.N + 1, W = oldT.W, X = oldT.X + xpShare };
            if (newS.N < newS.W || newS.X < 0) { reason = "伤兵/经验守恒校验失败"; permanent = true; return false; }

            long goldCaptainBefore = captain != null ? captain.Gold : 0;
            long goldPlayerBefore = player != null ? player.Gold : 0;
            VeteranHistoryEntry added = null;
            int oldLastTransferDay = rec.LastFormationTransferDay;
            int oldTotalPlayerPaid = plan.TotalPlayerPaid;
            int oldDailySpentDay = plan.DailySpentDay;
            int oldDailySpentAmount = plan.DailySpentAmount;
            bool wrote = false;
            try
            {
                RosterChangeTracker.EnterHighLevel();
                wrote = true;
                // 1) 先增目标（健康 1 人 + 按比例拆出的经验）
                r.AddToCounts(target, 1, false, 0, xpShare, true, -1);
                // 2) 改个人兵种与履历
                rec.TroopId = task.ToTroopId;
                rec.LastFormationTransferDay = day;
                if (rec.History == null) rec.History = new List<VeteranHistoryEntry>();
                added = VeteranHistoryEntry.CreateFormationTransfer(day, task.FromTroopId, task.ToTroopId, task.TaskId);
                rec.History.Add(added);
                // 3) 最后减来源（健康 1 人，伤兵留在原兵种；经验减同份额）
                r.AddToCounts(source, -1, false, 0, -xpShare, true, -1);

                Agg chkS, chkT;
                if (!Read(r, source, out chkS) || !Read(r, target, out chkT)
                    || chkS.N != newS.N || chkS.W != newS.W || chkS.X != newS.X
                    || chkT.N != newT.N || chkT.W != newT.W || chkT.X != newT.X)
                    throw new InvalidOperationException("名册写入校验失败");
                long an, aw, ax;
                if (!Totals(r, out an, out aw, out ax)) throw new InvalidOperationException("名册汇总失败");
                if (an != tn || aw != tw || ax != tx) throw new InvalidOperationException("全队人数/伤兵/经验不守恒");
                int afterSrc = 0, afterDst = 0;
                foreach (var v in active)
                {
                    if (v.TroopId == task.FromTroopId) afterSrc++;
                    else if (v.TroopId == task.ToTroopId) afterDst++;
                }
                if (afterSrc != newS.N || afterDst != newT.N) throw new InvalidOperationException("写入后名册与勤务档案数量不符");

                // 4) 校验通过后扣款（不预付，结业时结清）。
                if (captainPay > 0 && captain != null)
                {
                    GiveGoldAction.ApplyBetweenCharacters(captain, null, captainPay, true);
                    if (captain.Gold != goldCaptainBefore - captainPay) throw new InvalidOperationException("侍从扣款校验失败");
                }
                if (playerPay > 0 && player != null)
                {
                    GiveGoldAction.ApplyBetweenCharacters(player, null, playerPay, true);
                    if (player.Gold != goldPlayerBefore - playerPay) throw new InvalidOperationException("玩家扣款校验失败");
                }
                task.CaptainPaid += captainPay;
                task.PlayerPaid += playerPay;
                task.Note = "";
                plan.Training.Remove(task);
                plan.DailySpentDay = day;
                plan.DailySpentAmount += playerPay;
                plan.TotalPlayerPaid += playerPay;
                bool showCaptainSelfPay = ctx != null && ctx.IsSquireParty;
                string payReport = FormationRules.PaymentReport(playerPay, captainPay, showCaptainSelfPay);
                // 逐人明细降到调试级（默认关闭）：正常日志只保留下面每“来源→目标”一组的汇总，
                // 需要追查单个士兵的任务/批次/单价时再开 MCM 调试日志。
                if (MeritDebug.MasterEnabled)
                {
                    MeritDebug.Log(FormationService.LogTag, string.Format(
                        "{0} 结业明细：{1} {2}→{3}，单价 {4} 第纳尔，{5}；任务 {6} 批次 {7}",
                        ctx.DisplayName, task.SoldierInstanceId, task.FromTroopId, task.ToTroopId,
                        task.UnitPrice, payReport, task.TaskId, task.ApprovalId));
                }
                AddCompletion(completionGroups, task, playerPay, captainPay);
                return true;
            }
            catch (Exception ex)
            {
                reason = "结业写入失败，已回滚：" + ex.Message;
                permanent = false;
                try
                {
                    // 回滚：恢复账目、履历、个人兵种与名册聚合。即便回滚失败也不能向上抛到游戏事件。
                    if (captain != null && captain.Gold != goldCaptainBefore)
                    {
                        long d = goldCaptainBefore - captain.Gold;
                        if (d > 0) GiveGoldAction.ApplyBetweenCharacters(null, captain, (int)d, true);
                    }
                    if (player != null && player.Gold != goldPlayerBefore)
                    {
                        long d = goldPlayerBefore - player.Gold;
                        if (d > 0) GiveGoldAction.ApplyBetweenCharacters(null, player, (int)d, true);
                    }
                    if (rec.TroopId == task.ToTroopId) rec.TroopId = task.FromTroopId;
                    if (added != null && rec.History != null) rec.History.Remove(added);
                    rec.LastFormationTransferDay = oldLastTransferDay;
                    plan.TotalPlayerPaid = oldTotalPlayerPaid;
                    plan.DailySpentDay = oldDailySpentDay;
                    plan.DailySpentAmount = oldDailySpentAmount;
                    Restore(r, target, oldT);
                    Restore(r, source, oldS);
                    Agg cs, ct;
                    if (!Read(r, source, out cs) || !Read(r, target, out ct)
                        || cs.N != oldS.N || cs.W != oldS.W || cs.X != oldS.X
                        || ct.N != oldT.N || ct.W != oldT.W || ct.X != oldT.X)
                        throw new InvalidOperationException("回滚后名册校验失败");
                    FormationService.Log(ctx.DisplayName + " 结业失败已回滚：" + ex.Message);
                }
                catch (Exception rex)
                {
                    permanent = true;
                    FormationService.SuspendWrites("结业回退未完成，请勿覆盖存档：" + rex.Message);
                    FormationService.Log("回退未完成，请勿保存，重新读档：" + rex);
                }
                return false;
            }
            finally
            {
                if (wrote) RosterChangeTracker.ExitHighLevel();
            }
        }

        /// <summary>结业时实际玩家应付超出已批准累计上限：生成补差授权申请（不重复建任务，只抬高上限）。</summary>
        private static void TryRequestTopUp(FormationPartyPlan plan, FormationTrainingTask task, int day, int authorizedCap, int playerPay, int captainPay, bool showCaptainSelfPay)
        {
            try
            {
                if (plan == null || task == null || FormationService.HasPendingApproval(plan)) return;
                if (day < plan.CapTopUpBlockedUntilDay) return;
                long remaining = 0;
                foreach (var t in plan.Training) if (t != null && !ReferenceEquals(t, task)) remaining += Math.Max(0, t.ExpectedPlayer - t.PlayerPaid);
                long needed = (long)plan.TotalPlayerPaid + playerPay + remaining;
                if (needed <= authorizedCap) return;
                int newCap = needed > int.MaxValue ? int.MaxValue : (int)needed;
                string id = "FA" + FormationStore.TakeNumber().ToString();
                var rec = new FormationApprovalRecord
                {
                    Id = id, CreatedDay = day, State = (int)FormationApprovalState.Pending,
                    PlayerCap = newCap, RequestedPlayerTotal = newCap, TotalPrice = 0, IsTopUp = true, TaskCount = 0,
                    Summary = string.Format("补差申请：{0} 结业实际需玩家支付 {1} 第纳尔{2}，超出已批准累计上限 {3} 第纳尔；新上限 {4} 第纳尔",
                        task.SoldierInstanceId, playerPay,
                        showCaptainSelfPay ? ("，侍从部队自费 " + captainPay + " 第纳尔") : "",
                        authorizedCap, newCap),
                };
                if (newCap <= FormationService.CurrentTuning().PlayerConfirmThreshold)
                {
                    rec.State = (int)FormationApprovalState.Approved;
                    rec.DecidedDay = day; rec.AutoApproved = true;
                    plan.AuthorizedPlayerCap = newCap;
                    plan.CapTopUpBlockedUntilDay = 0;
                    FormationService.Log(plan.DisplayName + " 补差自动批准 " + id + "：新累计上限 " + newCap);
                    FormationService.Say(plan.DisplayName + " 结业补差已自动批准，新累计上限 " + newCap + " 第纳尔。");
                }
                else
                {
                    plan.CapTopUpBlockedUntilDay = day + 1;
                    FormationService.Log(plan.DisplayName + " 待补差审批 " + id + "：" + rec.Summary);
                    FormationService.Say(plan.DisplayName + " 结业实际费用超出已批准上限，已生成补差申请，请批准或稍后。");
                }
                if (plan.Approvals == null) plan.Approvals = new List<FormationApprovalRecord>();
                plan.Approvals.Add(rec);
            }
            catch (Exception ex) { try { MeritModSubModule.LogError("FormationExecution.TryRequestTopUp异常", ex); } catch { } }
        }

        private static CharacterObject snapFind(MobileParty mp, string id)
        {
            try
            {
                if (mp == null || mp.MemberRoster == null) return null;
                for (int i = 0; i < mp.MemberRoster.Count; i++)
                {
                    var e = mp.MemberRoster.GetElementCopyAtIndex(i);
                    if (e.Character != null && e.Character.StringId == id) return e.Character;
                }
            }
            catch { }
            return null;
        }
    }
}
