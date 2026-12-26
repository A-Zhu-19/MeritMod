using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using TaleWorlds.Library;
using M = MeritMod.Core.MeritDataManager;

namespace MeritMod.Core.Formations
{
    internal sealed class FormationRosterSnapshot
    {
        public Dictionary<string, int> Counts = new Dictionary<string, int>(StringComparer.Ordinal);
        public Dictionary<string, int> Healthy = new Dictionary<string, int>(StringComparer.Ordinal);
        public Dictionary<string, int> Protected = new Dictionary<string, int>(StringComparer.Ordinal);
        public Dictionary<string, CharacterObject> Units = new Dictionary<string, CharacterObject>(StringComparer.Ordinal);
        public List<VeteranRecord> Records = new List<VeteranRecord>();
    }

    /// <summary>
    /// 部队编制的运行时编排：日评估、审批、小时推进、配置保存、旧募兵权重迁移与日志。
    /// 所有触发与结算都会重验队伍、名册、记录与账户；异常在此吞掉并写日志，不能冒泡到游戏存读档。
    /// </summary>
    internal static class FormationService
    {
        private static readonly HashSet<string> PendingEval = new HashSet<string>(StringComparer.Ordinal);
        public const string LogTag = "部队整编";
        private static bool _writeSuspended;

        public static bool WritesSuspended { get { return _writeSuspended; } }

        public static void SuspendWrites(string reason)
        {
            _writeSuspended = true;
            try { Log("编制写入已暂停：" + reason); Say("编制写入已暂停，请检查日志并重新读档；回退完成前请勿覆盖存档。"); } catch { }
        }

        public static void Say(string message)
        {
            try { InformationManager.DisplayMessage(new InformationMessage("【部队整编】" + message)); } catch { }
        }

        public static void Log(string message)
        {
            try { MeritDebug.LogPermanent(LogTag, message); }
            catch { try { MeritModSubModule.LogError(LogTag + "日志异常：" + message, null); } catch { } }
        }

        /// <summary>规则参数读取入口。MCM 接入前先使用方案默认值。</summary>
        public static FormationTuning CurrentTuning()
        {
            try
            {
                var s = global::MeritMod.MeritModSettings.Instance;
                if (s == null) return new FormationTuning();
                return new FormationTuning
                {
                    RelativeTolerancePercent = s.FormationRelativeErrorPercent,
                    OverflowLimit = s.FormationOverflowLimit,
                    PlayerConfirmThreshold = s.FormationPlayerConfirmThreshold,
                    DailySpendCapEnabled = s.FormationDailySpendCapEnabled,
                    DailySpendCap = s.FormationDailySpendCap,
                    KeepBalanceEnabled = s.FormationKeepBalanceEnabled,
                    KeepBalance = s.FormationKeepBalance,
                    BaseExchangeRatePercent = s.FormationBaseExchangeRatePercent,
                    NobleExtraDays = s.FormationNobleExtraDays,
                    NobleExtraCostPercent = s.FormationNobleExtraCostPercent,
                    BaseAdaptationDays = s.FormationBaseAdaptationDays,
                    DailySkillGap = s.FormationDailySkillGap,
                    LeadershipTimeCapPercent = s.FormationLeadershipTimeCapPercent,
                    ManagementDiscountCapPercent = s.FormationManagementDiscountCapPercent,
                };
            }
            catch { return new FormationTuning(); }
        }

        public static void ResetForNewGame()
        {
            FormationStore.Clear();
            FormationCatalog.Invalidate();
            PendingEval.Clear();
            _writeSuspended = false;
        }

        public static void AuditAfterLoad()
        {
            try
            {
                FormationCatalog.Invalidate();
                PendingEval.Clear();
                _writeSuspended = false;
                FormationStore.Normalize(FormationStore.Data);
                if (FormationStore.Corrupt)
                {
                    Log("读档审计：编制存档分片存在但无法解码/反序列化；已保留原分片并停止自动写入");
                    Say("编制存档数据损坏，已停止自动整编与写入，请保留当前存档并检查日志。");
                    return;
                }
                MigrateLegacyPrefs();
                SanitizeNonRegularData();
                MigrateTemplateSelectionOnce();
                int templateCount = FormationStore.Data.Templates != null ? FormationStore.Data.Templates.Count : 0;
                int partyCount = FormationStore.Data.Parties != null ? FormationStore.Data.Parties.Count : 0;
                int trainingCount = 0, pendingCount = 0;
                if (FormationStore.Data.Parties != null)
                    foreach (var p in FormationStore.Data.Parties)
                    {
                        if (p == null) continue;
                        if (p.Training != null) trainingCount += p.Training.Count;
                        if (p.Approvals != null) pendingCount += p.Approvals.Count(a => a != null && a.State == (int)FormationApprovalState.Pending);
                    }
                Log(string.Format("读档审计：模板 {0} 个，队伍方案 {1} 个，在训 {2} 项，待审批 {3} 项", templateCount, partyCount, trainingCount, pendingCount));
            }
            catch (Exception ex) { try { MeritModSubModule.LogError("FormationService.AuditAfterLoad异常", ex); } catch { } }
        }

        private static void MigrateLegacyPrefs()
        {
            try
            {
                foreach (var ctx in FormationParties.All())
                {
                    if (ctx.Leader == null) continue;
                    var info = ctx.Squire;
                    try { if (info == null) info = SquireManager.GetSquireByHero(ctx.Leader); } catch { }
                    if (info == null) continue;
                    var existing = FormationStore.FindParty(ctx.Key);
                    if (existing != null && existing.LeaderHeroId == ctx.Leader.StringId) continue;
                    if (existing != null) continue;
                    var prefs = SquireRecruitPrefStore.Get(ctx.Leader.StringId);
                    var plan = new FormationPartyPlan
                    {
                        PartyKey = ctx.Key, LeaderHeroId = ctx.Leader.StringId, DisplayName = ctx.DisplayName,
                        AutoEnabled = false, LegacyImported = true, LegacySaved = false,
                    };
                    if (prefs != null)
                    {
                        foreach (var kv in prefs)
                        {
                            if (string.IsNullOrEmpty(kv.Key)) continue;
                            var troop = FormationCatalog.Find(kv.Key);
                            if (troop == null || !FormationCatalog.IsValid(troop)) continue;
                            if (plan.Slots.Any(s => s.TroopId == kv.Key)) continue;
                            plan.Slots.Add(new FormationSlot { TroopId = kv.Key, Weight = SquireRecruitPrefStore.ClampWeight(kv.Value), Minimum = 0 });
                        }
                    }
                    FormationStore.Data.Parties.Add(plan);
                    Log(string.Format("旧募兵偏好迁移：{0}，{1} 种，自动整编关闭；首次保存前沿用旧权重", ctx.DisplayName, plan.Slots.Count));
                }
            }
            catch (Exception ex) { try { MeritModSubModule.LogError("FormationService.MigrateLegacyPrefs异常", ex); } catch { } }
        }

        private static readonly Regex LegacyPaymentSummaryRegex = new Regex(
            @"(\d+) 人同阶转训，(\d+) 人暂无同阶去向；总价 (\d+)，队长承担 (\d+)，本批玩家承担 (\d+)，累计玩家承诺 (\d+)",
            RegexOptions.Compiled);
        private static readonly Regex SelfPayClauseRegex = new Regex("，侍从部队自费 \\d+ 第纳尔", RegexOptions.Compiled);

        /// <summary>旧版摘要用“队长承担 / 实付玩家”等措辞，读档时统一成两侧金额的表述（保留数字与后缀）。</summary>
        private static string UpgradeLegacyPaymentSummary(string text)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf("队长承担", StringComparison.Ordinal) < 0) return text;
            return LegacyPaymentSummaryRegex.Replace(text, m =>
                m.Groups[1].Value + " 人同阶转训，" + m.Groups[2].Value + " 人暂无同阶去向；总价 " + m.Groups[3].Value
                + " 第纳尔，本批玩家承担 " + m.Groups[5].Value + " 第纳尔，侍从部队自费 " + m.Groups[4].Value
                + " 第纳尔，累计玩家承诺 " + m.Groups[6].Value + " 第纳尔");
        }

        /// <summary>
        /// v0.6.22 的界面语义迁移（仅执行一次，FormationSaveData.Version 1 → 2）：
        /// 1) 旧版已有模板关联的队伍全部改为“模板: 未选择”，已设兵种与在训进度原样保留；
        /// 2) 旧版付款摘要改写成“玩家承担 / 侍从部队自费 … 第纳尔”。
        /// 新版本之后主动选模板保存得到的跟随关系不会再被清除。
        /// </summary>
        private static void MigrateTemplateSelectionOnce()
        {
            try
            {
                var data = FormationStore.Data;
                if (data == null || data.Version >= 2) return;
                int detached = 0, rewritten = 0;
                if (data.Parties != null)
                {
                    foreach (var p in data.Parties)
                    {
                        if (p == null) continue;
                        bool isSquire = false;
                        try
                        {
                            var pctx = FormationParties.FindByKey(p.PartyKey);
                            isSquire = pctx != null ? pctx.IsSquireParty
                                : (p.DisplayName ?? "").StartsWith("侍从", StringComparison.Ordinal);
                        }
                        catch { }
                        if (!string.IsNullOrEmpty(p.TemplateId))
                        {
                            p.TemplateId = "";
                            p.AppliedTemplateRevision = 0;
                            detached++;
                        }
                        string newLast = UpgradeLegacyPaymentSummary(p.LastSummary);
                        if (!isSquire && !string.IsNullOrEmpty(newLast)) newLast = SelfPayClauseRegex.Replace(newLast, "");
                        if (!ReferenceEquals(newLast, p.LastSummary) && newLast != p.LastSummary) { p.LastSummary = newLast; rewritten++; }
                        if (p.Approvals != null)
                            foreach (var a in p.Approvals)
                            {
                                if (a == null) continue;
                                string newSum = UpgradeLegacyPaymentSummary(a.Summary);
                                if (!isSquire && !string.IsNullOrEmpty(newSum)) newSum = SelfPayClauseRegex.Replace(newSum, "");
                                if (newSum != a.Summary) { a.Summary = newSum; rewritten++; }
                            }
                    }
                }
                data.Version = 2;
                Log(string.Format("界面迁移 v2：已有模板选择的 {0} 支队伍改为未选择（保留已设兵种与训练）；改写旧付款摘要 {1} 条", detached, rewritten));
            }
            catch (Exception ex) { try { MeritModSubModule.LogError("FormationService.MigrateTemplateSelectionOnce异常", ex); } catch { } }
        }

        /// <summary>
        /// v0.6.21 起编制只允许正规军（Occupation.Soldier）。
        /// 读档时清理旧版留下的山贼/雇佣兵/商队护卫槽位、在训任务和待审批申请：
        /// 移除的槽位与任务不写名册、不扣款；被影响的队伍 Revision+1 并请求重新评估。
        /// 找不到对象的未知旧 ID 不在槽位中删除（留给界面提示手动移除），但失效任务/审批按不可执行清理。
        /// </summary>
        private static void SanitizeNonRegularData()
        {
            try
            {
                var data = FormationStore.Data;
                if (data == null) return;
                if (!FormationCatalog.IsReady()) { Log("非正规兵种清理跳过：游戏对象尚未就绪"); return; }
                var day = M.GetCurrentDay();
                var droppedIds = new HashSet<string>(StringComparer.Ordinal);
                int tplDropped = 0, slotDropped = 0, tasksDropped = 0, pendingSuperseded = 0, affectedPlans = 0;

                if (data.Templates != null)
                {
                    foreach (var tpl in data.Templates)
                    {
                        if (tpl == null || tpl.Slots == null || tpl.Slots.Count == 0) continue;
                        var dropped = new List<string>();
                        var clean = FormationCatalog.FilterNonRegularSlots(tpl.Slots, dropped);
                        if (dropped.Count == 0) continue;
                        foreach (var id in dropped) droppedIds.Add(id);
                        tplDropped += dropped.Count;
                        tpl.Slots = clean;
                    }
                }

                if (data.Parties != null)
                {
                    foreach (var p in data.Parties)
                    {
                        if (p == null) continue;
                        bool changed = false;

                        if (p.Slots != null && p.Slots.Count > 0)
                        {
                            var dropped = new List<string>();
                            var clean = FormationCatalog.FilterNonRegularSlots(p.Slots, dropped);
                            if (dropped.Count > 0)
                            {
                                foreach (var id in dropped) droppedIds.Add(id);
                                slotDropped += dropped.Count;
                                p.Slots = clean;
                                changed = true;
                                Log(string.Format("非正规兵种清理：{0} 移除槽位 {1}", p.DisplayName ?? p.PartyKey, string.Join("、", dropped.ToArray())));
                            }
                        }

                        if (p.Training != null && p.Training.Count > 0)
                        {
                            for (int i = p.Training.Count - 1; i >= 0; i--)
                            {
                                var task = p.Training[i];
                                if (task == null) continue;
                                if (FormationCatalog.IsValidId(task.FromTroopId) && FormationCatalog.IsValidId(task.ToTroopId)) continue;
                                Log(string.Format("非正规兵种清理：{0} 取消在训 {1} {2}→{3}，释放预算",
                                    p.DisplayName ?? p.PartyKey, task.SoldierInstanceId, task.FromTroopId, task.ToTroopId));
                                p.Training.RemoveAt(i);
                                tasksDropped++;
                                changed = true;
                            }
                        }

                        if (p.Approvals != null)
                        {
                            foreach (var a in p.Approvals)
                            {
                                if (a == null || a.State != (int)FormationApprovalState.Pending || a.IsTopUp) continue;
                                bool invalid = false;
                                if (a.ProposedTasks != null)
                                {
                                    foreach (var t in a.ProposedTasks)
                                    {
                                        if (t == null || !FormationCatalog.IsValidId(t.FromTroopId) || !FormationCatalog.IsValidId(t.ToTroopId))
                                        {
                                            invalid = true;
                                            break;
                                        }
                                    }
                                }
                                if (!invalid) continue;
                                a.State = (int)FormationApprovalState.Superseded;
                                a.DecidedDay = day;
                                pendingSuperseded++;
                                changed = true;
                                Log(string.Format("非正规兵种清理：{0} 作废待审批 {1}（含非正规兵种报价）", p.DisplayName ?? p.PartyKey, a.Id));
                            }
                        }

                        if (changed)
                        {
                            // 迁移清理不递增 Revision：否则仍在训的合法任务会因 PlanRevision 不符被一并取消。
                            // 旧版遗留下来的非正规兵种槽位/任务/待办已经单独移除，合法任务与进度保持不动。
                            p.NextEvaluateDay = day;
                            p.LastEvaluateDay = -1;
                            p.LastSummary = "已移除非正规兵种配置，等待重新评估";
                            affectedPlans++;
                            if (p.AutoEnabled) RequestEvaluate(p.PartyKey);
                        }
                    }
                }

                if (tplDropped + slotDropped + tasksDropped + pendingSuperseded > 0)
                {
                    Log(string.Format("非正规兵种清理完成：模板槽位 {0}、队伍槽位 {1}、在训任务 {2}、待审批 {3}、受影响队伍 {4}；兵种：{5}",
                        tplDropped, slotDropped, tasksDropped, pendingSuperseded, affectedPlans, string.Join("、", droppedIds.ToArray())));
                }
            }
            catch (Exception ex) { try { MeritModSubModule.LogError("FormationService.SanitizeNonRegularData异常", ex); } catch { } }
        }

        public static bool ShouldUseLegacyRecruitRules(FormationPartyPlan plan)
        {
            return plan != null && plan.LegacyImported && !plan.LegacySaved;
        }

        public static FormationPartyPlan FindPlanFor(FormationPartyContext ctx)
        {
            if (ctx == null || ctx.Leader == null) return null;
            var plan = FormationStore.FindParty(ctx.Key);
            if (plan == null) return null;
            if (!string.IsNullOrEmpty(plan.LeaderHeroId) && plan.LeaderHeroId != ctx.Leader.StringId) return null;
            return plan;
        }

        public static FormationRosterSnapshot Snapshot(MobileParty mp, string partyKey)
        {
            var snap = new FormationRosterSnapshot();
            if (mp == null || mp.MemberRoster == null) return snap;
            var r = mp.MemberRoster;
            for (int i = 0; i < r.Count; i++)
            {
                TroopRosterElement el;
                try { el = r.GetElementCopyAtIndex(i); } catch { continue; }
                var c = el.Character;
                if (c == null || el.Number <= 0) continue;
                if (!FormationCatalog.IsValid(c)) continue;
                string id = c.StringId;
                snap.Counts[id] = (snap.Counts.TryGetValue(id, out int n) ? n : 0) + el.Number;
                int healthy = Math.Max(0, el.Number - el.WoundedNumber);
                snap.Healthy[id] = (snap.Healthy.TryGetValue(id, out int hn) ? hn : 0) + healthy;
                snap.Units[id] = c;
            }
        var records = ActiveRecords(partyKey);
        snap.Records = records;
        string leaderHeroId = null;
        try { if (mp != null && mp.LeaderHero != null) leaderHeroId = mp.LeaderHero.StringId; } catch { }
        foreach (var v in records)
        {
            if (v == null || string.IsNullOrEmpty(v.TroopId)) continue;
            bool jobReserved = !string.IsNullOrEmpty(leaderHeroId) && SquireRecruitPartyService.IsSoldierReservedByRecruitJob(leaderHeroId, v);
            if (!IsProtectedVeteran(v) && !jobReserved) continue;
            snap.Protected[v.TroopId] = (snap.Protected.TryGetValue(v.TroopId, out int p) ? p : 0) + 1;
        }
            return snap;
        }

        public static List<VeteranRecord> ActiveRecords(string partyKey)
        {
            var result = new List<VeteranRecord>();
            try
            {
                var all = M.Veterans;
                if (all == null || string.IsNullOrEmpty(partyKey)) return result;
                foreach (var v in all)
                {
                    if (v == null || !v.IsAlive || v.IsPromoted || v.IsHeroMeritArchive) continue;
                    if (!string.IsNullOrEmpty(v.BoundHeroStringId) || string.IsNullOrEmpty(v.InstanceId)) continue;
                    if (v.LocationId != partyKey) continue;
                    result.Add(v);
                }
            }
            catch (Exception ex) { try { MeritModSubModule.LogError("FormationService.ActiveRecords异常", ex); } catch { } }
            return result;
        }

        /// <summary>一次扫描 M.Veterans 按队伍分组（大地图小时推进用；避免每队各扫一遍全量老兵）。</summary>
        public static Dictionary<string, List<VeteranRecord>> ActiveRecordsByParty()
        {
            var map = new Dictionary<string, List<VeteranRecord>>(StringComparer.Ordinal);
            try
            {
                var all = M.Veterans;
                if (all == null) return map;
                foreach (var v in all)
                {
                    if (v == null || !v.IsAlive || v.IsPromoted || v.IsHeroMeritArchive) continue;
                    if (!string.IsNullOrEmpty(v.BoundHeroStringId) || string.IsNullOrEmpty(v.InstanceId)) continue;
                    if (string.IsNullOrEmpty(v.LocationId)) continue;
                    List<VeteranRecord> list;
                    if (!map.TryGetValue(v.LocationId, out list)) map[v.LocationId] = list = new List<VeteranRecord>();
                    list.Add(v);
                }
            }
            catch (Exception ex) { try { MeritModSubModule.LogError("FormationService.ActiveRecordsByParty异常", ex); } catch { } }
            return map;
        }

        public static bool IsProtectedVeteran(VeteranRecord v)
        {
            if (v == null) return false;
            bool named = v.IsNamed || !string.IsNullOrEmpty(v.CustomName);
            bool combatRole = !string.IsNullOrEmpty(v.TitleKindId);
            return FormationProtection.IsProtected(v.FormationProtection, named, combatRole ? 1 : 0);
        }

        /// <summary>同一队伍出现重复 InstanceId 的个人档案时不得选人，整队跳过评估/结业。</summary>
        internal static bool HasDuplicateActiveRecordIds(IEnumerable<VeteranRecord> records)
        {
            if (records == null) return false;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var v in records)
            {
                if (v == null) continue;
                if (!seen.Add(v.InstanceId ?? "")) return true;
            }
            return false;
        }

        public static void SetProtection(VeteranRecord v, int mode)
        {
            if (v == null) return;
            v.FormationProtection = mode == FormationProtection.ManualProtect ? FormationProtection.ManualProtect
                : mode == FormationProtection.ManualUnprotect ? FormationProtection.ManualUnprotect : FormationProtection.Auto;
        }

        private static void ProcessPendingEvaluations()
        {
            if (_writeSuspended) return;
            if (!FormationParties.IsMapIdle() || PendingEval.Count == 0) return;
            var keys = PendingEval.ToList();
            // 一次建映射：待评估队伍多时避免每个 key 重新走 FormationParties.All() 的 O(P²) 扫描。
            var ctxByKey = new Dictionary<string, FormationPartyContext>(StringComparer.Ordinal);
            foreach (var c in FormationParties.All())
                if (c != null && !string.IsNullOrEmpty(c.Key) && !ctxByKey.ContainsKey(c.Key)) ctxByKey[c.Key] = c;
            foreach (var key in keys)
            {
                try
                {
                    FormationPartyContext ctx;
                    if (string.IsNullOrEmpty(key) || !ctxByKey.TryGetValue(key, out ctx)) ctx = null;
                    var plan = ctx != null ? FindPlanFor(ctx) : null;
                    if (plan == null || !plan.AutoEnabled) { PendingEval.Remove(key); continue; }
                    if (!FormationParties.IsPartySafe(ctx)) continue;
                    PendingEval.Remove(key);
                    EvaluateParty(ctx, plan, false);
                }
                catch (Exception ex)
                {
                    PendingEval.Remove(key);
                    try { MeritModSubModule.LogError("FormationService.ProcessPendingEvaluations异常", ex); } catch { }
                }
            }
        }

        public static void RequestEvaluate(string partyKey)
        {
            if (string.IsNullOrEmpty(partyKey) || FormationStore.Corrupt) return;
            PendingEval.Add(partyKey);
        }

        public static void DailyTick()
        {
            if (FormationStore.Corrupt || _writeSuspended) return;
            try
            {
                var plans = FormationStore.Data != null ? FormationStore.Data.Parties : null;
                if (plans == null || plans.Count == 0) return;
                int day = M.GetCurrentDay();
                foreach (var plan in plans)
                {
                    if (plan == null || !plan.AutoEnabled) continue;
                    if (string.IsNullOrEmpty(plan.PartyKey)) continue;
                    if (HasPendingApproval(plan)) continue;
                    if (day < plan.NextEvaluateDay || day <= plan.LastEvaluateDay) continue;
                    PendingEval.Add(plan.PartyKey);
                }
                ProcessPendingEvaluations();
            }
            catch (Exception ex) { try { MeritModSubModule.LogError("FormationService.DailyTick异常", ex); } catch { } }
        }

        public static void HourlyTick()
        {
            if (FormationStore.Corrupt || _writeSuspended) return;
            try
            {
                if (!FormationParties.IsMapIdle()) return;
                if (PendingEval.Count > 0) ProcessPendingEvaluations();

                // 大地图性能：先看有没有真正需要维护的编制（在训任务）；没有训练时不做任何老兵扫描。
                var plans = FormationStore.Data != null ? FormationStore.Data.Parties : null;
                if (plans == null || plans.Count == 0) return;
                var trainingPlans = new List<FormationPartyPlan>();
                var activePlans = new List<FormationPartyPlan>();
                for (int i = 0; i < plans.Count; i++)
                {
                    var p = plans[i];
                    if (p == null || p.Training == null || p.Training.Count == 0) continue;
                    trainingPlans.Add(p);
                    // AutoEnabled 只控制自动评估/新任务；已批准的在训任务仍继续推进，仅最低人数暂停态跳过。
                    if (p.PausedForMinimum) continue;
                    activePlans.Add(p);
                }
                if (trainingPlans.Count == 0) return;

                int day = M.GetCurrentDay();
                // 全量老兵只扫一次并按队伍分组：后续每队的 ActiveRecords 复杂度从 O(V) 降为 O(该队记录)。
                var recordsByParty = ActiveRecordsByParty();

                // 先对全部有在训任务的方案做失效清理：即使自动整编已关闭、因最低人数暂停，或队伍暂不满足推进条件，
                // 阵亡/遣散/升级/调离等已发生的人员变化也不能让失效任务继续占用队列与预算。
                foreach (var plan in trainingPlans)
                {
                    List<VeteranRecord> records;
                    recordsByParty.TryGetValue(plan.PartyKey ?? "", out records);
                    try { FormationExecution.ReconcileInvalidTasks(plan, records); }
                    catch (Exception one)
                    {
                        Log("清理失效转训异常：" + (plan.PartyKey ?? "?") + "：" + one.Message);
                        try { MeritModSubModule.LogError("FormationExecution失效清理异常", one); } catch { }
                    }
                }
                if (activePlans.Count == 0) return;

                var ctxByKey = new Dictionary<string, FormationPartyContext>(StringComparer.Ordinal);
                foreach (var ctx in FormationParties.All())
                    if (ctx != null && !string.IsNullOrEmpty(ctx.Key) && !ctxByKey.ContainsKey(ctx.Key)) ctxByKey[ctx.Key] = ctx;
                var sw = Stopwatch.StartNew();
                foreach (var plan in activePlans)
                {
                    FormationPartyContext ctx;
                    if (string.IsNullOrEmpty(plan.PartyKey) || !ctxByKey.TryGetValue(plan.PartyKey, out ctx) || ctx == null) continue;
                    if (!string.IsNullOrEmpty(plan.LeaderHeroId) && (ctx.Leader == null || plan.LeaderHeroId != ctx.Leader.StringId)) continue;
                    if (!FormationParties.IsPartySafe(ctx)) continue;
                    List<VeteranRecord> records;
                    recordsByParty.TryGetValue(plan.PartyKey, out records);
                    try { FormationExecution.AdvanceAndSettle(ctx, plan, day, records); }
                    catch (Exception one) { Log("推进/结算异常：" + ctx.DisplayName + "：" + one.Message); try { MeritModSubModule.LogError("FormationExecution异常", one); } catch { } }
                }
                sw.Stop();
                if (sw.ElapsedMilliseconds >= 25)
                    Log(string.Format("[性能] 编制小时推进耗时 {0} ms：{1} 队有训练，档案按队一次分组", sw.ElapsedMilliseconds, trainingPlans.Count));
            }
            catch (Exception ex) { try { MeritModSubModule.LogError("FormationService.HourlyTick异常", ex); } catch { } }
        }

        public static bool HasPendingApproval(FormationPartyPlan plan)
        {
            return plan != null && plan.Approvals != null && plan.Approvals.Any(a => a != null && a.State == (int)FormationApprovalState.Pending);
        }

        public static FormationApprovalRecord LatestPending(FormationPartyPlan plan)
        {
            if (plan == null || plan.Approvals == null) return null;
            for (int i = plan.Approvals.Count - 1; i >= 0; i--)
                if (plan.Approvals[i] != null && plan.Approvals[i].State == (int)FormationApprovalState.Pending) return plan.Approvals[i];
            return null;
        }

        /// <summary>
        /// 立即校验并清理指定方案的在训队列（阵亡、遣散、升级/兵种变化、调离、晋升、受保护、模板修订等）。
        /// 不依赖自动整编开关或暂停状态；用于打开编制面板、待办/评估前及外部状态变化后的即时校正。
        /// </summary>
        public static int ReconcileTrainingQueue(FormationPartyPlan plan)
        {
            if (plan == null || plan.Training == null || plan.Training.Count == 0 || FormationStore.Corrupt || _writeSuspended) return 0;
            try
            {
                return FormationExecution.ReconcileInvalidTasks(plan, ActiveRecords(plan.PartyKey));
            }
            catch (Exception ex)
            {
                try { MeritModSubModule.LogError("FormationService.ReconcileTrainingQueue异常", ex); } catch { }
                return 0;
            }
        }

        private static void ValidateTasks(FormationPartyPlan plan, FormationRosterSnapshot snap, int day)
        {
            if (plan == null || plan.Training == null || plan.Training.Count == 0) return;
            FormationExecution.ReconcileInvalidTasks(plan, snap != null ? snap.Records : null);
        }

        internal static bool BuildProjected(FormationRosterSnapshot snap, FormationPartyPlan plan,
            out Dictionary<string, int> projected, out Dictionary<string, int> unavailable, out string error,
            bool includeTraining = true)
        {
            error = null;
            projected = new Dictionary<string, int>(snap.Counts, StringComparer.Ordinal);
            unavailable = new Dictionary<string, int>(snap.Protected, StringComparer.Ordinal);
            if (!includeTraining) return true;
            if (plan.Training == null) return true;
            foreach (var t in plan.Training)
            {
                if (t == null) continue;
                if (t.Status != (int)FormationTrainingStatus.Training && t.Status != (int)FormationTrainingStatus.ReadyWaitingFunds) continue;
                int from = projected.TryGetValue(t.FromTroopId, out int fn) ? fn : 0;
                if (from <= 0) { error = "预计转出人数不足：" + t.FromTroopId; return false; }
                projected[t.FromTroopId] = from - 1;
                if (projected[t.FromTroopId] == 0) projected.Remove(t.FromTroopId);
                projected[t.ToTroopId] = (projected.TryGetValue(t.ToTroopId, out int tn) ? tn : 0) + 1;
                unavailable[t.ToTroopId] = (unavailable.TryGetValue(t.ToTroopId, out int un) ? un : 0) + 1;
            }
            return true;
        }

        private static void SupersedePending(FormationPartyPlan plan)
        {
            if (plan.Approvals == null) return;
            foreach (var a in plan.Approvals) if (a != null && a.State == (int)FormationApprovalState.Pending) a.State = (int)FormationApprovalState.Superseded;
        }

        private static int CaptainAvailable(FormationPartyContext ctx, FormationPartyPlan plan)
        {
            if (ctx == null || ctx.IsPlayerMain) return 0;
            if (!ctx.IsSquireParty) return 0; // 玩家家族分队暂按与玩家共用钱包处理，不虚构独立余额。
            try
            {
                Hero leader = ctx.Leader;
                if (leader == null) return 0;
                long committed = GetUnpaidCaptainCommitment(plan);
                long avail = leader.Gold - committed;
                return avail > int.MaxValue ? int.MaxValue : avail <= 0 ? 0 : (int)avail;
            }
            catch { return 0; }
        }

        /// <summary>
        /// 方案中所有在训任务尚未支付的侍从金库承诺（ExpectedCaptain - CaptainPaid 的正数之和）。
        /// 自动真实募兵只能使用扣除该承诺后的可支配金库，避免抢走整编结业资金。
        /// </summary>
        public static long GetUnpaidCaptainCommitment(FormationPartyPlan plan)
        {
            long committed = 0;
            try
            {
                if (plan != null && plan.Training != null)
                    foreach (var t in plan.Training)
                        if (t != null) committed += Math.Max(0, t.ExpectedCaptain - t.CaptainPaid);
            }
            catch { }
            return committed;
        }

        private static int ExistingPlayerUnpaid(FormationPartyPlan plan)
        {
            long sum = 0;
            if (plan.Training != null) foreach (var t in plan.Training) if (t != null) sum += Math.Max(0, t.ExpectedPlayer - t.PlayerPaid);
            return sum > int.MaxValue ? int.MaxValue : (int)sum;
        }

        private static string UnitsText(FormationPlanResult res)
        {
            try
            {
                return string.Join("、", res.Moves.Where(m => m.Count > 0)
                    .Select(m => (CatalogName(m.FromTroopId) + "→" + CatalogName(m.ToTroopId) + " " + m.Count)).ToArray());
            }
            catch { return ""; }
        }

        public static string CatalogName(string id)
        {
            var c = FormationCatalog.Find(id);
            try { if (c != null && c.Name != null) return c.Name.ToString(); } catch { }
            return id ?? "?";
        }

        /// <summary>评估日志用：逐行给出目标、现有人数构成、本轮转入与缺口，便于排查配比/匹配。</summary>
        internal static string DescribeRows(FormationPlanResult res)
        {
            if (res == null || res.Rows == null || res.Rows.Count == 0) return "无行";
            var sb = new System.Text.StringBuilder();
            foreach (var r in res.Rows)
            {
                if (sb.Length > 0) sb.Append(" | ");
                sb.AppendFormat("{0}:目标{1} 现有{2}(同种{3} 高阶{4} 前置{5} 本轮入{6}) 剩缺{7} 最低{8}",
                    r.TroopId, r.Target, r.CurrentFamily, r.OwnTarget, r.HigherBranch, r.Prerequisite,
                    r.ConvertedIn, r.RemainingGap, r.Minimum);
            }
            return sb.ToString();
        }

        /// <summary>日志与屏幕提示用时长文本。</summary>
        public static string DurationText(int hours)
        {
            if (hours <= 0) return "0时";
            int days = hours / 24, rest = hours % 24;
            if (days > 0) return rest > 0 ? string.Format("{0}天{1}时", days, rest) : string.Format("{0}天", days);
            return string.Format("{0}时", rest);
        }

        /// <summary>核心评估。只在 plan.AutoEnabled 且安全时调用；force 用于保存配置后的再次评估。</summary>
        public static void EvaluateParty(FormationPartyContext ctx, FormationPartyPlan plan, bool force)
        {
            if (ctx == null || plan == null || FormationStore.Corrupt || _writeSuspended) return;
            if (!plan.AutoEnabled) return;
            var tuning = CurrentTuning();
            int day = M.GetCurrentDay();
            if (!force)
            {
                if (HasPendingApproval(plan)) return;
                if (day < plan.NextEvaluateDay) return;
            }
            else if (HasPendingApproval(plan)) SupersedePending(plan);
            if (!FormationParties.SafeForFormationWrite(ctx)) return;
            var snap = Snapshot(ctx.Party, plan.PartyKey);
            if (HasDuplicateActiveRecordIds(snap.Records))
            {
                plan.LastSummary = "个人档案 InstanceId 重复，整队跳过评估";
                Log(ctx.DisplayName + " " + plan.LastSummary);
                return;
            }
            ValidateTasks(plan, snap, day);
            Dictionary<string, int> projected, unavailable; string error;
            if (!BuildProjected(snap, plan, out projected, out unavailable, out error))
            {
                plan.LastSummary = "无法评估：" + error;
                Log(ctx.DisplayName + " 评估中止：" + error);
                return;
            }
            var input = new FormationPlanInput
            {
                Slots = plan.Slots.Select(s => s.Clone()).ToList(),
                Counts = projected, Unavailable = unavailable,
                UpgradeTargets = FormationCatalog.Upgrades, Tiers = FormationCatalog.Tiers,
            };
            // 同阶候选平局：可按可用报价的训练小时/换装费排序（失败时回落稳定 ID）。
            input.TrainingDaysLookup = (fromId, toId) =>
            {
                try
                {
                    var f = FormationCatalog.Find(fromId); var t = FormationCatalog.Find(toId);
                    int h, c; string why;
                    return FormationCatalog.TryQuote(f, t, ctx.Leader != null ? ctx.Leader.CharacterObject : null, tuning, out h, out c, out why) ? h : int.MaxValue;
                }
                catch { return int.MaxValue; }
            };
            input.TrainingCostLookup = (fromId, toId) =>
            {
                try
                {
                    var f = FormationCatalog.Find(fromId); var t = FormationCatalog.Find(toId);
                    int h, c; string why;
                    return FormationCatalog.TryQuote(f, t, ctx.Leader != null ? ctx.Leader.CharacterObject : null, tuning, out h, out c, out why) ? c : int.MaxValue;
                }
                catch { return int.MaxValue; }
            };
            var res = FormationEngine.Plan(input);
            var trigger = FormationEngine.CheckTrigger(res, plan.Slots, tuning.RelativeTolerancePercent, tuning.OverflowLimit);
            try
            {
                Log(string.Format("[评估] {0} | 总人数{1} 目标合计{2} 编制外{3} 本轮可转{4} 待匹配{5} 最大相对偏差{6:F1}% | 参数 相对容差{7}% 编制外上限{8} | 触发={9} | 行：{10}",
                    ctx.DisplayName, res.Total, res.TargetTotal, res.OverflowBeforeMoves, res.Converted, res.Unmatched,
                    res.MaxDeviationBeforePercent, tuning.RelativeTolerancePercent, tuning.OverflowLimit,
                    trigger.Triggered ? trigger.ToString() : "无", DescribeRows(res)));
            }
            catch { }
            plan.LastEvaluateDay = day;
            plan.NextEvaluateDay = day + 1;
            plan.PausedForMinimum = trigger.BelowMinimumTotal;

            if (!trigger.Triggered)
            {
                plan.LastSummary = string.Format("已符合容差：总人数 {0}，最大相对偏差 {1:F1}%", res.Total, res.MaxDeviationBeforePercent);
                return;
            }
            if (trigger.BelowMinimumTotal)
            {
                plan.LastSummary = "等待补员：合格人数低于各行最低人数之和，已保留训练进度并暂停推进";
                Log(ctx.DisplayName + " " + plan.LastSummary);
                Say(ctx.DisplayName + " 等待补员：最低人数不足，转训与扣款已暂停，保留进度。");
                return;
            }
            if (res.Moves.Count == 0)
            {
                plan.LastSummary = string.Format("需要整编但无同阶去向：待匹配 {0} 人；请调整模板或等待正常升级", res.Unmatched);
                Log(ctx.DisplayName + " 评估：" + plan.LastSummary + "；触发：" + trigger);
                Say(ctx.DisplayName + " 需要整编，但 " + res.Unmatched + " 人暂无同阶去向，已列为待匹配。");
                return;
            }

            // 从可动士兵档案里按战功/击杀从低到高、实例 ID 稳定排序，锁定具体人选。
            var reserved = new HashSet<string>(StringComparer.Ordinal);
            foreach (var t in plan.Training) if (t != null) reserved.Add(t.SoldierInstanceId ?? "");
            var pools = new Dictionary<string, List<VeteranRecord>>(StringComparer.Ordinal);
            foreach (var v in snap.Records)
            {
                if (v == null || reserved.Contains(v.InstanceId)) continue;
                if (IsProtectedVeteran(v)) continue;
                if (SquireRecruitPartyService.IsSoldierReservedByRecruitJob(ctx.Leader != null ? ctx.Leader.StringId : null, v)) continue;
                List<VeteranRecord> list;
                if (!pools.TryGetValue(v.TroopId, out list)) pools[v.TroopId] = list = new List<VeteranRecord>();
                list.Add(v);
            }
            foreach (var key in pools.Keys.ToList())
                pools[key].Sort((a, b) =>
                {
                    int c = a.TotalKills.CompareTo(b.TotalKills);
                    return c != 0 ? c : string.CompareOrdinal(a.InstanceId, b.InstanceId);
                });
            var proposed = new List<FormationTrainingTask>();
            var failures = new List<string>();
            int order = plan.Training.Count;
            foreach (var move in res.Moves)
            {
                if (move.Count <= 0) continue;
                List<VeteranRecord> pool;
                if (!pools.TryGetValue(move.FromTroopId, out pool) || pool.Count < move.Count)
                {
                    failures.Add(string.Format("档案与名册不符：{0} 需要 {1} 人但可用档案 {2}", move.FromTroopId, move.Count, pool == null ? 0 : pool.Count));
                    continue;
                }
                var srcObj = snap.Units.TryGetValue(move.FromTroopId, out var sc) ? sc : FormationCatalog.Find(move.FromTroopId);
                var dstObj = snap.Units.TryGetValue(move.ToTroopId, out var dc) ? dc : FormationCatalog.Find(move.ToTroopId);
                int hours, cost; string why;
                if (!FormationCatalog.TryQuote(srcObj, dstObj, ctx.Leader != null ? ctx.Leader.CharacterObject : null, tuning, out hours, out cost, out why))
                {
                    failures.Add(string.Format("报价失败：{0}→{1}：{2}", CatalogName(move.FromTroopId), CatalogName(move.ToTroopId), why));
                    continue;
                }
                int tier = dstObj != null ? dstObj.Tier : 0;
                for (int k = 0; k < move.Count; k++)
                {
                    var v = pool[k];
                    proposed.Add(new FormationTrainingTask
                    {
                        TaskId = "FT" + FormationStore.TakeNumber().ToString(),
                        SoldierInstanceId = v.InstanceId,
                        FromTroopId = move.FromTroopId, ToTroopId = move.ToTroopId,
                        Tier = tier, UnitPrice = cost, TotalHours = hours, TrainedHours = 0,
                        Status = (int)FormationTrainingStatus.Training, Order = order++,
                        CreatedDay = day, PlanRevision = plan.Revision,
                    });
                }
                pool.RemoveRange(0, move.Count);
            }
            if (failures.Count > 0)
            {
                plan.LastSummary = "整编报价未完成：" + string.Join("；", failures.ToArray());
                Log(ctx.DisplayName + " " + plan.LastSummary);
                Say(ctx.DisplayName + "：部分转训未报价（" + failures[0] + "），未安排任何扣款。");
                return;
            }
            if (proposed.Count == 0)
            {
                plan.LastSummary = "需要整编但没有可执行方案";
                return;
            }

            int totalPrice = proposed.Sum(t => t.UnitPrice);
            int batchHours = proposed.Max(t => Math.Max(0, t.TotalHours));
            string durationText = DurationText(batchHours);
            int captainPool = CaptainAvailable(ctx, plan);
            int captainCommit = Math.Min(captainPool, totalPrice);
            int playerNew = totalPrice - captainCommit;
            int rem = captainCommit;
            foreach (var t in proposed)
            {
                int c = Math.Min(t.UnitPrice, rem);
                t.ExpectedCaptain = c; t.ExpectedPlayer = t.UnitPrice - c; rem -= c;
            }
            int existingPlayer = ExistingPlayerUnpaid(plan);
            long requestedLong = (long)plan.TotalPlayerPaid + existingPlayer + playerNew;
            int requestedPlayerTotal = requestedLong > int.MaxValue ? int.MaxValue : (int)requestedLong;
            bool needConfirm = FormationRules.NeedsConfirmation(requestedPlayerTotal, tuning.PlayerConfirmThreshold);
            bool capTrigger = false, keepTrigger = false;
            if (tuning.DailySpendCapEnabled)
            {
                int spent = 0;
                foreach (var p0 in FormationStore.Data.Parties)
                    if (p0 != null && p0.DailySpentDay == day) spent += p0.DailySpentAmount;
                long eff = (long)spent + playerNew;
                if (eff > tuning.DailySpendCap) { needConfirm = true; capTrigger = true; }
            }
            if (tuning.KeepBalanceEnabled)
            {
                try
                {
                    Hero main = Hero.MainHero;
                    if (main != null && main.Gold - playerNew < tuning.KeepBalance) { needConfirm = true; keepTrigger = true; }
                }
                catch { }
            }
            bool showCaptainSelfPay = ctx.IsSquireParty;
            string selfPayPart = showCaptainSelfPay ? ("，侍从部队自费 " + captainCommit + " 第纳尔") : "";
            string summary = string.Format("{0} 人同阶转训，{1} 人暂无同阶去向；总价 {2} 第纳尔，本批玩家承担 {3} 第纳尔{4}，累计玩家承诺 {5} 第纳尔",
                proposed.Count, res.Unmatched, totalPrice, playerNew, selfPayPart, requestedPlayerTotal);
            summary += "；预计耗时 " + durationText;
            if (needConfirm)
            {
                string approvalId = "FA" + FormationStore.TakeNumber().ToString();
                foreach (var t in proposed) t.ApprovalId = approvalId;
                var rec = new FormationApprovalRecord
                {
                    Id = approvalId, CreatedDay = day, State = (int)FormationApprovalState.Pending,
                    PlayerCap = requestedPlayerTotal, TotalPrice = totalPrice, RequestedPlayerTotal = requestedPlayerTotal,
                    Summary = summary, AutoApproved = false, TaskCount = proposed.Count, ProposedTasks = proposed,
                };
                if (plan.Approvals == null) plan.Approvals = new List<FormationApprovalRecord>();
                plan.Approvals.Add(rec);
                string why = capTrigger ? "触及每日支出上限" : keepTrigger ? "会低于保留余额" : "玩家承担超过确认阈值";
                plan.LastSummary = summary + "｜待玩家确认（" + why + "）";
                Log(ctx.DisplayName + " 待审批 " + approvalId + "：" + plan.LastSummary + "；转向：" + UnitsText(res));
                Say(ctx.DisplayName + " 已生成转训申请：" + proposed.Count + " 人，预计耗时 " + durationText
                    + "，本批玩家承担 " + playerNew + " 第纳尔" + selfPayPart + "，累计玩家承诺 " + requestedPlayerTotal + " 第纳尔（" + why + "）。请在待办中审批。");
                try { MeritMod.UI.FormationTodoPanelManager.NotifyPendingCreated(approvalId); } catch { }
                return;
            }
            string approvedId = "FA" + FormationStore.TakeNumber().ToString();
            foreach (var t in proposed) t.ApprovalId = approvedId;
            var approved = new FormationApprovalRecord
            {
                Id = approvedId, CreatedDay = day, State = (int)FormationApprovalState.Approved,
                DecidedDay = day, PlayerCap = requestedPlayerTotal, TotalPrice = totalPrice,
                RequestedPlayerTotal = requestedPlayerTotal, Summary = summary, AutoApproved = true,
                TaskCount = proposed.Count, ProposedTasks = new List<FormationTrainingTask>(),
            };
            if (plan.Approvals == null) plan.Approvals = new List<FormationApprovalRecord>();
            plan.Approvals.Add(approved);
            plan.AuthorizedPlayerCap = requestedPlayerTotal;
            plan.Training.AddRange(proposed);
            plan.LastSummary = summary + "｜已自动批准";
            Log(ctx.DisplayName + " 自动批准 " + approvedId + "：" + plan.LastSummary + "；转向：" + UnitsText(res));
            Say(ctx.DisplayName + " 已安排 " + proposed.Count + " 人同阶转训，预计耗时 " + durationText + "，" + res.Unmatched + " 人无同阶去向。总价 " + totalPrice + " 第纳尔，本批玩家承担 " + playerNew + " 第纳尔" + selfPayPart + "，已自动批准。");
        }

        /// <summary>
        /// 批准待办。审批只改审批状态与训练队列，不写名册、不扣款，因此不要求 MapState 在前台：
        /// 从部队界面打开编制/待办时 PartyScreenSession.IsOpen=true，旧的 SafeForFormationWrite 判定会让主队永远无法批准。
        /// 真正的结业写入与扣款仍只在 HourlyTick 的 IsMapIdle + IsPartySafe 窗口内执行。
        /// </summary>
        public static bool ApprovePending(FormationPartyContext ctx, FormationPartyPlan plan)
        {
            try
            {
                if (ctx == null || plan == null || FormationStore.Corrupt) return false;
                var rec = LatestPending(plan);
                if (rec == null) return false;
                if (!plan.AutoEnabled)
                {
                    plan.LastSummary = "自动整编已关闭，无法批准本次申请；请先开启「自动整编」并保存。";
                    Log(ctx.DisplayName + " 无法批准 " + rec.Id + "：自动整编已关闭");
                    Say(ctx.DisplayName + "：" + plan.LastSummary);
                    return false;
                }
                var snap = Snapshot(ctx.Party, plan.PartyKey);
                var byId = new Dictionary<string, VeteranRecord>(StringComparer.Ordinal);
                bool bad = false;
                string badWhy = null;
                foreach (var v in snap.Records) { if (!byId.ContainsKey(v.InstanceId)) byId[v.InstanceId] = v; }
                int day = M.GetCurrentDay();
                var tuning = CurrentTuning();
                var proposed = rec.ProposedTasks ?? new List<FormationTrainingTask>();
                foreach (var t in proposed)
                {
                    if (t == null) { bad = true; badWhy = "任务记录为空"; break; }
                    VeteranRecord v;
                    if (!byId.TryGetValue(t.SoldierInstanceId ?? "", out v) || v.TroopId != t.FromTroopId) { bad = true; badWhy = "士兵档案或兵种已变化"; break; }
                    if (IsProtectedVeteran(v)) { bad = true; badWhy = "士兵已受整编保护"; break; }
                    if (SquireRecruitPartyService.IsSoldierReservedByRecruitJob(ctx.Leader != null ? ctx.Leader.StringId : null, v)) { bad = true; badWhy = "士兵为已付清募兵任务保留（待交付）"; break; }
                    int hours, cost; string why;
                    var src = FormationCatalog.Find(t.FromTroopId); var dst = FormationCatalog.Find(t.ToTroopId);
                    if (!FormationCatalog.TryQuote(src, dst, ctx.Leader != null ? ctx.Leader.CharacterObject : null, tuning, out hours, out cost, out why) || hours != t.TotalHours || cost != t.UnitPrice)
                    { bad = true; badWhy = why ?? "报价已变化"; break; }
                }
                if (bad)
                {
                    rec.State = (int)FormationApprovalState.Superseded;
                    plan.LastSummary = "审批明细已变化，已作废原申请并将在安全时重新评估（" + (badWhy ?? "明细变化") + "）";
                    plan.NextEvaluateDay = day;
                    RequestEvaluate(ctx.Key);
                    Log(ctx.DisplayName + " 审批明细变化（" + (badWhy ?? "明细变化") + "），作废 " + rec.Id + " 并重新评估");
                    Say(ctx.DisplayName + "：原转训申请已失效并作废，将重新评估。");
                    return false;
                }
                rec.State = (int)FormationApprovalState.Approved;
                rec.DecidedDay = day;
                plan.AuthorizedPlayerCap = rec.PlayerCap;
                plan.CapTopUpBlockedUntilDay = 0;
                int approvedHours = 0;
                foreach (var at in proposed) if (at != null && at.TotalHours > approvedHours) approvedHours = at.TotalHours;
                if (proposed.Count > 0)
                {
                    plan.Training.AddRange(proposed);
                    rec.ProposedTasks = new List<FormationTrainingTask>();
                }
                plan.LastSummary = "玩家已批准 " + rec.Id + "：" + rec.Summary;
                plan.NextEvaluateDay = day + 1;
                Log(ctx.DisplayName + " 批准 " + rec.Id + "：" + rec.Summary);
                if (rec.IsTopUp)
                    Say(ctx.DisplayName + " 已批准补差申请，玩家累计承担上限提高至 " + rec.PlayerCap + " 第纳尔。");
                else
                    Say(ctx.DisplayName + " 已批准转训申请，预计耗时 " + DurationText(approvedHours) + "，将在回到大地图且队伍安全时开始训练。");
                return true;
            }
            catch (Exception ex) { try { MeritModSubModule.LogError("FormationService.ApprovePending异常", ex); } catch { } return false; }
        }

        public static void PostponePending(FormationPartyContext ctx, FormationPartyPlan plan)
        {
            var rec = LatestPending(plan);
            if (rec == null) return;
            int day = M.GetCurrentDay();
            rec.State = (int)FormationApprovalState.Postponed;
            rec.DecidedDay = day;
            plan.NextEvaluateDay = day + 1;
            if (rec.IsTopUp) plan.CapTopUpBlockedUntilDay = day + 1;
            Log((ctx != null ? ctx.DisplayName : plan.DisplayName) + " 稍后处理 " + rec.Id + "，下一游戏日重评");
            Say("已稍后处理，本日不再提醒；下一游戏日重新评估。");
        }

        public static void RejectPending(FormationPartyContext ctx, FormationPartyPlan plan)
        {
            var rec = LatestPending(plan);
            if (rec == null) return;
            int day = M.GetCurrentDay();
            rec.State = (int)FormationApprovalState.Rejected;
            rec.DecidedDay = day;
            plan.NextEvaluateDay = day + 7;
            if (rec.IsTopUp) plan.CapTopUpBlockedUntilDay = day + 7;
            Log((ctx != null ? ctx.DisplayName : plan.DisplayName) + " 拒绝本次 " + rec.Id + "，7 个游戏日后重评");
            Say("已拒绝本次转训申请，7 个游戏日后重新评估。");
        }

        private static bool SameSlots(List<FormationSlot> a, List<FormationSlot> b)
        {
            if (a == null || b == null) return (a == null ? 0 : a.Count) == (b == null ? 0 : b.Count);
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (a[i].TroopId != b[i].TroopId || a[i].Weight != b[i].Weight || a[i].Minimum != b[i].Minimum) return false;
            return true;
        }

        /// <summary>保存草稿并触发下一次安全时机评估。修改模板时取消所有未完成项（UI 需先确认）。</summary>
        public static bool ApplyConfig(FormationPartyContext ctx, FormationPartyPlan plan,
            List<FormationSlot> slots, bool autoEnabled, bool cancelTrainingOnSlotChange = true)
        {
            if (ctx == null || plan == null || FormationStore.Corrupt) return false;
            var droppedNonRegular = new List<string>();
            var normalized = FormationCatalog.FilterNonRegularSlots(slots, droppedNonRegular);
            if (droppedNonRegular.Count > 0)
            {
                Log(ctx.DisplayName + " 保存时剔除正规军以外的兵种槽位："
                    + string.Join("、", droppedNonRegular.Distinct().ToArray()));
            }
            bool slotsChanged = !SameSlots(plan.Slots, normalized);
            bool autoChanged = plan.AutoEnabled != autoEnabled;
            int day = M.GetCurrentDay();
            if (slotsChanged)
            {
                if (cancelTrainingOnSlotChange && plan.Training != null && plan.Training.Count > 0)
                {
                    int n = plan.Training.Count;
                    plan.Training.Clear();
                    SupersedePending(plan);
                    Log(ctx.DisplayName + " 修改模板，取消 " + n + " 个未完成转训并释放预算");
                    Say(ctx.DisplayName + " 模板已修改，取消了 " + n + " 个未完成转训并释放预算。");
                }
                plan.Slots = normalized;
                plan.Revision++;
                plan.LegacySaved = true;
                plan.LastSavedDay = day;
                plan.LastSummary = "模板已保存，等待下一次安全时机评估";
            }
            if (plan.LegacyImported && !plan.LegacySaved) plan.LegacySaved = true;
            plan.AutoEnabled = autoEnabled;
            try
            {
                Log(string.Format("保存配置：{0} | 自动整编={1} | 修订={2} | 槽位变化={3} | 自动开关变化={4} | 槽位：{5}",
                    ctx.DisplayName, autoEnabled ? "开" : "关", plan.Revision, slotsChanged, autoChanged,
                    string.Join(",", normalized.Select(s => string.Format("{0}:权重{1}:最低{2}", s.TroopId, s.Weight, s.Minimum)).ToArray())));
            }
            catch { }
            if (slotsChanged || autoChanged)
            {
                plan.LastSavedDay = day;
                if (autoEnabled)
                {
                    plan.NextEvaluateDay = day;
                    plan.LastEvaluateDay = -1;
                    RequestEvaluate(ctx.Key);
                }
                else SupersedePending(plan);
            }
            return true;
        }
    }
}
