using System;
using System.Collections.Generic;
using System.Linq;

// 部队编制的纯计算内核：不读写游戏对象、不使用随机数，预览、评估和测试共用。
namespace MeritMod.Core.Formations
{
    public sealed class FormationPlanInput
    {
        public List<FormationSlot> Slots { get; set; } = new List<FormationSlot>();
        /// <summary>当前（或预计结业后）可编普通兵人数，含伤兵一次。</summary>
        public Dictionary<string, int> Counts { get; set; } = new Dictionary<string, int>(StringComparer.Ordinal);
        /// <summary>Counts 中受保护或已被在训任务占用的名额；它们仍计入比例，但不可作为新转训来源。</summary>
        public Dictionary<string, int> Unavailable { get; set; } = new Dictionary<string, int>(StringComparer.Ordinal);
        /// <summary>升级图：来源兵种 id → 直接升级目标 id。允许分叉、多父与环。</summary>
        public Dictionary<string, List<string>> UpgradeTargets { get; set; } = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        public Dictionary<string, int> Tiers { get; set; } = new Dictionary<string, int>(StringComparer.Ordinal);
        /// <summary>可选：同阶候选的平局排序（训练天数、换装费）。不提供时按兵种 id 稳定排序。</summary>
        public Func<string, string, int> TrainingDaysLookup { get; set; }
        public Func<string, string, int> TrainingCostLookup { get; set; }
    }

    public sealed class FormationRowResult
    {
        public string TroopId { get; set; } = "";
        public int Weight { get; set; }
        public int Minimum { get; set; }
        public int Target { get; set; }
        /// <summary>指定目标兵（兵种 id 与目标相同的现役兵）。</summary>
        public int OwnTarget { get; set; }
        /// <summary>同分支可正常升级到高位的高阶兵（他们仍计入原兵系，不降级）。</summary>
        public int HigherBranch { get; set; }
        /// <summary>可培养的前置兵（含能直接升级到目标的多阶前置）。</summary>
        public int Prerequisite { get; set; }
        /// <summary>本轮计划从编制外转入该兵系（转入的是同阶高阶分支，或升级树上的前置兵；前置兵实际匹配时按与来源同阶）。</summary>
        public int ConvertedIn { get; set; }
        /// <summary>新增转训前、但已含已批准队列的兵系人数。</summary>
        public int CurrentFamily { get { return OwnTarget + HigherBranch + Prerequisite; } }
        /// <summary>按本轮计划结业后的预计兵系人数。</summary>
        public int ExpectedFamily { get { return CurrentFamily + ConvertedIn; } }
        public int CurrentGap { get { return Math.Max(0, Target - CurrentFamily); } }
        public int RemainingGap { get { return Math.Max(0, Target - ExpectedFamily); } }
    }

    public sealed class FormationMove
    {
        public string FromTroopId { get; set; } = "";
        public string ToTroopId { get; set; } = "";
        public string ForSlotTroopId { get; set; } = "";
        public int Count { get; set; }
    }

    public sealed class FormationPlanResult
    {
        public bool Feasible { get; set; } = true;
        public bool BelowMinimums { get; set; }
        public int Total { get; set; }
        public int TargetTotal { get; set; }
        public int MinimumTotal { get; set; }
        /// <summary>新增转训前已不符合兵系配额的现役兵数（含超额目标兵、超额前置兵与编制外兵）。</summary>
        public int OverflowBeforeMoves { get; set; }
        public int Converted { get; set; }
        /// <summary>本轮能匹配的转训做完后仍无同阶去向的人数。</summary>
        public int Unmatched { get; set; }
        /// <summary>最大相对偏差（×100，保留小数），按新增转训前的兵系人数计算。</summary>
        public double MaxDeviationBeforePercent { get; set; }
        public double MaxDeviationAfterPercent { get; set; }
        public List<FormationRowResult> Rows { get; set; } = new List<FormationRowResult>();
        public List<FormationMove> Moves { get; set; } = new List<FormationMove>();
        public Dictionary<string, int> Targets { get; set; } = new Dictionary<string, int>(StringComparer.Ordinal);
        public Dictionary<string, int> CurrentFamily { get; set; } = new Dictionary<string, int>(StringComparer.Ordinal);
        public Dictionary<string, int> ExpectedFamily { get; set; } = new Dictionary<string, int>(StringComparer.Ordinal);
    }

    public sealed class FormationTriggerResult
    {
        public bool Triggered { get; set; }
        public bool BelowMinimumTotal { get; set; }
        public bool BelowRowMinimum { get; set; }
        public bool OverflowExceeded { get; set; }
        public bool RelativeExceeded { get; set; }
        public List<string> Reasons { get; set; } = new List<string>();

        public override string ToString()
        {
            return Reasons.Count == 0 ? "无需触发" : string.Join("；", Reasons.ToArray());
        }
    }

    public static class FormationEngine
    {
        public const int DefaultRelativePercent = 20;
        public const int DefaultOverflowLimit = 20;
        public const int DefaultPlayerConfirmThreshold = 10000;
        public const int DefaultBaseTrainingDays = 1;
        public const int DefaultDailySkillGap = 25;
        public const int DefaultBaseExchangeRatePercent = 50;
        public const int DefaultNobleExtraDays = 2;
        public const int DefaultNobleExtraCostPercent = 50;
        public const int DefaultLeadershipCapPercent = 30;
        public const int DefaultManagementCapPercent = 20;

        /// <summary>
        /// 逐席分配法：从各行最低人数开始分剩余席位，每席给 权重 ÷ (2 × 当前名额 + 1) 最大的行。
        /// 同一兵系扩编只增席、缩编只撤最后一席；权重不变时不会出现最大余数法的“扩编反丢席”。
        /// </summary>
        public static int[] AllocateTargets(IList<FormationSlot> slots, int total, out bool belowMinimumTotal)
        {
            belowMinimumTotal = false;
            int n = slots == null ? 0 : slots.Count;
            var targets = new int[n];
            if (n == 0) return targets;
            if (total < 0) total = 0;

            long minSum = 0;
            for (int i = 0; i < n; i++)
            {
                int minimum = Math.Max(0, slots[i] == null ? 0 : slots[i].Minimum);
                targets[i] = minimum;
                minSum += minimum;
            }
            if (minSum > total)
            {
                belowMinimumTotal = true;
                Array.Clear(targets, 0, targets.Length);
                return targets;
            }

            int allocated = (int)minSum;
            while (allocated < total)
            {
                int best = -1;
                for (int i = 0; i < n; i++)
                {
                    if (slots[i] == null) continue;
                    int w = Math.Max(1, slots[i].Weight);
                    if (best < 0) { best = i; continue; }
                    int bw = Math.Max(1, slots[best].Weight);
                    // w/(2*ti+1) > bw/(2*tb+1)，用 long 交叉相乘避免浮点误差；同分按固定行序。
                    long left = (long)w * (2L * targets[best] + 1);
                    long right = (long)bw * (2L * targets[i] + 1);
                    if (left > right) best = i;
                }
                if (best < 0) break;
                targets[best]++;
                allocated++;
            }
            return targets;
        }

        /// <summary>预算目标人数（不接触游戏对象）。旧模板缺最低人数视作 0。</summary>
        public static Dictionary<string, int> ComputeTargets(IList<FormationSlot> slots, int total, out bool belowMinimumTotal)
        {
            var order = NormalizeSlots(slots);
            var arr = AllocateTargets(order, total, out belowMinimumTotal);
            var result = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < order.Count; i++) result[order[i].TroopId] = arr[i];
            return result;
        }

        /// <summary>去掉空行、重复兵种与非法值；空权重按 1、负最低人数按 0。保持原行序。</summary>
        public static List<FormationSlot> NormalizeSlots(IEnumerable<FormationSlot> slots)
        {
            var result = new List<FormationSlot>();
            if (slots == null) return result;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var raw in slots)
            {
                if (raw == null || string.IsNullOrWhiteSpace(raw.TroopId)) continue;
                if (!seen.Add(raw.TroopId)) continue;
                result.Add(new FormationSlot
                {
                    TroopId = raw.TroopId,
                    Weight = raw.Weight <= 0 ? 1 : raw.Weight,
                    Minimum = Math.Max(0, raw.Minimum),
                });
            }
            return result;
        }

        public static FormationPlanResult Plan(FormationPlanInput input)
        {
            if (input == null) throw new ArgumentNullException("input");
            var slots = NormalizeSlots(input.Slots);
            var counts = Positive(input.Counts);
            var unavailable = Positive(input.Unavailable);
            var upgrade = input.UpgradeTargets ?? new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var tiers = input.Tiers ?? new Dictionary<string, int>(StringComparer.Ordinal);

            var result = new FormationPlanResult { Total = counts.Values.Sum(), MinimumTotal = slots.Sum(s => s.Minimum) };
            var targets = AllocateTargets(slots, result.Total, out bool below);
            result.Feasible = !below;
            result.BelowMinimums = below;
            result.TargetTotal = targets.Sum();

            for (int i = 0; i < slots.Count; i++)
            {
                result.Rows.Add(new FormationRowResult
                {
                    TroopId = slots[i].TroopId, Weight = slots[i].Weight, Minimum = slots[i].Minimum, Target = targets[i],
                });
                result.Targets[slots[i].TroopId] = targets[i];
            }
            if (slots.Count == 0)
            {
                result.OverflowBeforeMoves = result.Total;
                result.Unmatched = result.Total;
                return result;
            }
            if (below)
            {
                // 最低人数不足：不强行分配，也不做新的转训。
                result.OverflowBeforeMoves = 0;
                result.Unmatched = 0;
                foreach (var row in result.Rows) { result.CurrentFamily[row.TroopId] = 0; result.ExpectedFamily[row.TroopId] = 0; }
                return result;
            }

            var forward = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var reverse = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var kv in upgrade)
            {
                if (kv.Key == null) continue;
                var list = new List<string>();
                if (kv.Value != null) foreach (var to in kv.Value)
                {
                    if (string.IsNullOrEmpty(to) || to == kv.Key) continue;
                    list.Add(to);
                    List<string> rev;
                    if (!reverse.TryGetValue(to, out rev)) reverse[to] = rev = new List<string>();
                    if (!rev.Contains(kv.Key)) rev.Add(kv.Key);
                }
                forward[kv.Key] = list;
            }
            var reachCache = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var id in AllIds(slots, counts, upgrade, tiers))
            {
                if (!reachCache.ContainsKey(id)) reachCache[id] = Reachable(id, forward, reverse, null);
            }
            // 目标的后代（高阶兵）与前驱（前置兵）。
            var descendantsOf = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            var ancestorsOf = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var s in slots)
            {
                descendantsOf[s.TroopId] = Reachable(s.TroopId, forward, null, null);
                ancestorsOf[s.TroopId] = Reachable(s.TroopId, null, reverse, null);
            }

            var remaining = new Dictionary<string, int>(counts, StringComparer.Ordinal);
            var rowOrder = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < slots.Count; i++) rowOrder[slots[i].TroopId] = i;
            var explicitTargetIds = new HashSet<string>(slots.Select(s => s.TroopId), StringComparer.Ordinal);

            // 1) 明确选中的兵种先计入自己的行（不超过目标名额；多出的留作超额来源）。
            for (int i = 0; i < slots.Count; i++)
            {
                var id = slots[i].TroopId;
                int take = Math.Min(remaining.TryGetValue(id, out int have) ? have : 0, targets[i]);
                if (take > 0) { result.Rows[i].OwnTarget = take; remaining[id] -= take; }
            }

            // 2) 同分支的高阶兵计入原兵系（不降级，优先于前置兵）。用带容量最大流在共享分支上做互斥归属。
            var highFlows = AllocateToRows(remaining, slots, targets,
                (rowIndex, troopId) => troopId != slots[rowIndex].TroopId
                    && descendantsOf[slots[rowIndex].TroopId].Contains(troopId)
                    && !explicitTargetIds.Contains(troopId),
                out int[] highRowUsed,
                alreadyUsed: result.Rows.Select(r => r.OwnTarget).ToArray());
            for (int i = 0; i < slots.Count; i++) result.Rows[i].HigherBranch = highRowUsed[i];
            foreach (var kv in highFlows) remaining[kv.Key] = Math.Max(0, remaining[kv.Key] - kv.Value);

            // 3) 再分配可培养的前置兵；共享前置兵同样用最大流保证一人只属一行。
            var prereqFlows = AllocateToRows(remaining, slots, targets,
                (rowIndex, troopId) => troopId != slots[rowIndex].TroopId
                    && !explicitTargetIds.Contains(troopId)
                    && ancestorsOf[slots[rowIndex].TroopId].Contains(troopId),
                out int[] lowRowUsed,
                alreadyUsed: result.Rows.Select(r => r.OwnTarget + r.HigherBranch).ToArray());
            for (int i = 0; i < slots.Count; i++) result.Rows[i].Prerequisite = lowRowUsed[i];
            foreach (var kv in prereqFlows) remaining[kv.Key] = Math.Max(0, remaining[kv.Key] - kv.Value);

            // 新增转训前的人数与偏差（已含由调用方投影进来的已批准队列）。
            int retained = 0;
            foreach (var row in result.Rows)
            {
                retained += row.CurrentFamily;
                result.CurrentFamily[row.TroopId] = row.CurrentFamily;
                result.ExpectedFamily[row.TroopId] = row.CurrentFamily;
            }
            result.OverflowBeforeMoves = Math.Max(0, result.Total - retained);
            result.MaxDeviationBeforePercent = MaxDeviation(result.Rows, targets, false);

            // 4) 严格配比：把编制外的可动兵按「同阶」匹配到仍有缺口的兵系。
            //    候选去路 = 该兵系目标本身 + 全部可用前置兵中阶级相同者；跨阶不自动转训。
            var sourceIds = new List<string>();
            foreach (var kv in remaining)
            {
                int protectedCount = unavailable.TryGetValue(kv.Key, out int u) ? u : 0;
                if (kv.Value - protectedCount > 0) sourceIds.Add(kv.Key);
            }
            sourceIds.Sort(StringComparer.Ordinal);
            var gap = result.Rows.Select(r => r.CurrentGap).ToArray();
            var candidateByRowSource = new Dictionary<string, Dictionary<string, List<string>>>(StringComparer.Ordinal);
            for (int i = 0; i < slots.Count; i++)
            {
                if (gap[i] <= 0) continue;
                string targetId = slots[i].TroopId;
                var map = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                foreach (var src in sourceIds)
                {
                    if (!tiers.TryGetValue(src, out int srcTier)) continue;
                    var dests = new List<string>();
                    foreach (var d in ancestorsOf[targetId])
                    {
                        if (d == src) continue;
                        // 已被单独设为目标的行优先遵守自己的归属，不作为别行的前置兵去向。
                        if (d != targetId && explicitTargetIds.Contains(d)) continue;
                        if (!tiers.TryGetValue(d, out int dt) || dt != srcTier) continue;
                        dests.Add(d);
                    }
                    if (dests.Count == 0) continue;
                    dests.Sort((a, b) => CompareDestination(a, b, targetId, input, src));
                    map[src] = dests;
                }
                if (map.Count > 0) candidateByRowSource[targetId] = map;
            }

            // 先最大化能填缺口的人数（最大流），再为每条流挑选最合适的同阶去向。
            var convNet = new FlowNetwork(2 + sourceIds.Count + slots.Count);
            int cs = 0, ct = convNet.N - 1;
            var srcNode = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < sourceIds.Count; i++)
            {
                string id = sourceIds[i]; srcNode[id] = 1 + i;
                int movable = remaining[id] - (unavailable.TryGetValue(id, out int u) ? u : 0);
                if (movable > 0) convNet.AddEdge(cs, 1 + i, movable);
            }
            var convEdges = new FlowNetwork.Edge[sourceIds.Count, slots.Count];
            for (int si = 0; si < sourceIds.Count; si++)
            {
                string src = sourceIds[si];
                for (int ri = 0; ri < slots.Count; ri++)
                {
                    if (gap[ri] <= 0) continue;
                    Dictionary<string, List<string>> map;
                    if (!candidateByRowSource.TryGetValue(slots[ri].TroopId, out map)) continue;
                    if (!map.ContainsKey(src)) continue;
                    int rowNode = 1 + sourceIds.Count + ri;
                    convEdges[si, ri] = convNet.AddEdge(srcNode[src], rowNode, remaining[src] - (unavailable.TryGetValue(src, out int u) ? u : 0));
                }
            }
            var rowUsedConv = new int[slots.Count];
            // 不设单独的缺口行容量边：以承诺的缺口数作为行的隐含容量，按边逐条扣除（见下）。
            // 为严格控制行容量，这里逐行加一个到汇点的边，并用剩余缺口作为容量。
            for (int ri = 0; ri < slots.Count; ri++)
            {
                if (gap[ri] > 0 && candidateByRowSource.ContainsKey(slots[ri].TroopId))
                    convNet.AddEdge(1 + sourceIds.Count + ri, ct, gap[ri]);
            }
            // 注意：上面的边添加顺序在 AddEdge 后行索引即固定；重新计算一次容量矩阵式最大流会修改边。
            // 我们冻结行节点索引，最大流后直接读 convEdges 的原始容量与剩余容量即可。
            convNet.MaxFlow(cs, ct);
            for (int si = 0; si < sourceIds.Count; si++)
            {
                string src = sourceIds[si];
                for (int ri = 0; ri < slots.Count; ri++)
                {
                    var e = convEdges[si, ri];
                    if (e == null) continue;
                    int flow = e.Original - e.Cap;
                    if (flow <= 0) continue;
                    rowUsedConv[ri] += flow;
                }
            }
            // 按确定的行序把流分配到具体同阶去向（优先目标本身，其次训练天数/费用更低的前置兵）。
            for (int si = 0; si < sourceIds.Count; si++)
            {
                string src = sourceIds[si];
                int left = 0;
                for (int ri = 0; ri < slots.Count; ri++)
                {
                    var e = convEdges[si, ri];
                    if (e != null) left += e.Original - e.Cap;
                }
                if (left <= 0) continue;
                for (int ri = 0; ri < slots.Count && left > 0; ri++)
                {
                    var e = convEdges[si, ri];
                    if (e == null) continue;
                    int flow = e.Original - e.Cap;
                    if (flow <= 0) continue;
                    string slotId = slots[ri].TroopId;
                    var dests = candidateByRowSource[slotId][src];
                    string dest = dests[0];
                    result.Moves.Add(new FormationMove { FromTroopId = src, ToTroopId = dest, ForSlotTroopId = slotId, Count = flow });
                    result.Rows[ri].ConvertedIn += flow;
                    left -= flow;
                }
            }
            result.Converted = rowUsedConv.Sum();
            result.Unmatched = Math.Max(0, result.Total - retained - result.Converted);
            result.MaxDeviationAfterPercent = MaxDeviation(result.Rows, targets, true);
            foreach (var row in result.Rows) result.ExpectedFamily[row.TroopId] = row.ExpectedFamily;
            return result;
        }

        /// <summary>把剩余兵种按行容量分配到各行，返回每个兵种实际占用的名额。</summary>
        private static Dictionary<string, int> AllocateToRows(Dictionary<string, int> remaining,
            List<FormationSlot> slots, int[] targets, Func<int, string, bool> allowed,
            out int[] rowUsed, int[] alreadyUsed = null)
        {
            var ids = new List<string>();
            foreach (var kv in remaining) if (kv.Value > 0) ids.Add(kv.Key);
            ids.Sort(StringComparer.Ordinal);
            var rowUsedLocal = new int[slots.Count];
            var result = new Dictionary<string, int>(StringComparer.Ordinal);
            if (ids.Count == 0) { rowUsed = rowUsedLocal; return result; }

            var net = new FlowNetwork(2 + ids.Count + slots.Count);
            int s = 0, t = net.N - 1;
            var edgeBySrcRow = new FlowNetwork.Edge[ids.Count, slots.Count];
            for (int i = 0; i < ids.Count; i++) net.AddEdge(s, 1 + i, remaining[ids[i]]);
            for (int i = 0; i < ids.Count; i++)
            {
                for (int r = 0; r < slots.Count; r++)
                {
                    if (!allowed(r, ids[i])) continue;
                    edgeBySrcRow[i, r] = net.AddEdge(1 + i, 1 + ids.Count + r, remaining[ids[i]]);
                }
            }
            for (int r = 0; r < slots.Count; r++)
            {
                int cap = targets[r] - (alreadyUsed == null ? 0 : alreadyUsed[r]) - rowUsedLocal[r];
                if (cap > 0) net.AddEdge(1 + ids.Count + r, t, cap);
            }
            net.MaxFlow(s, t);
            for (int i = 0; i < ids.Count; i++)
            {
                int used = 0;
                for (int r = 0; r < slots.Count; r++)
                {
                    var e = edgeBySrcRow[i, r];
                    if (e == null) continue;
                    int f = e.Original - e.Cap;
                    if (f > 0) { rowUsedLocal[r] += f; used += f; }
                }
                if (used > 0) result[ids[i]] = used;
            }
            rowUsed = rowUsedLocal;
            return result;
        }

        private static int CompareDestination(string a, string b, string targetId, FormationPlanInput input, string sourceId)
        {
            bool ad = a == targetId, bd = b == targetId;
            if (ad != bd) return ad ? -1 : 1;
            int daysA = 0, daysB = 0, costA = 0, costB = 0;
            try { if (input.TrainingDaysLookup != null) { daysA = input.TrainingDaysLookup(sourceId, a); daysB = input.TrainingDaysLookup(sourceId, b); } } catch { }
            if (daysA != daysB) return daysA.CompareTo(daysB);
            try { if (input.TrainingCostLookup != null) { costA = input.TrainingCostLookup(sourceId, a); costB = input.TrainingCostLookup(sourceId, b); } } catch { }
            if (costA != costB) return costA.CompareTo(costB);
            return string.CompareOrdinal(a, b);
        }

        private static double MaxDeviation(List<FormationRowResult> rows, int[] targets, bool after)
        {
            double max = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                if (targets[i] <= 0) continue;
                int actual = after ? rows[i].ExpectedFamily : rows[i].CurrentFamily;
                double d = 100.0 * Math.Abs(actual - targets[i]) / targets[i];
                if (d > max) max = d;
            }
            return max;
        }

        public static FormationTriggerResult CheckTrigger(FormationPlanResult plan, IList<FormationSlot> slots,
            int relativePercent, int overflowLimit)
        {
            var r = new FormationTriggerResult();
            if (plan == null) return r;
            var norm = NormalizeSlots(slots);
            if (norm.Count == 0) return r;
            if (plan.Total == 0 && plan.MinimumTotal == 0) return r;
            if (plan.BelowMinimums || plan.Total < plan.MinimumTotal)
            {
                r.BelowMinimumTotal = true;
                r.Reasons.Add("合格人数低于各行最低人数之和");
                return r;
            }
            if (plan.Total == 0) return r;
            foreach (var row in plan.Rows)
            {
                if (row.CurrentFamily < row.Minimum)
                {
                    r.BelowRowMinimum = true;
                    r.Reasons.Add(string.Format("{0} 低于最低人数 {1}/{2}", row.TroopId, row.CurrentFamily, row.Minimum));
                }
            }
            if (plan.OverflowBeforeMoves > overflowLimit)
            {
                r.OverflowExceeded = true;
                r.Reasons.Add(string.Format("编制外 {0} 人超过上限 {1}", plan.OverflowBeforeMoves, overflowLimit));
            }
            foreach (var row in plan.Rows)
            {
                if (row.Target <= 0) continue;
                long left = 100L * Math.Abs((long)row.CurrentFamily - row.Target);
                long right = (long)Math.Max(0, relativePercent) * row.Target;
                if (left > right)
                {
                    r.RelativeExceeded = true;
                    r.Reasons.Add(string.Format("{0} 相对偏差 {1}% 超过 {2}%", row.TroopId,
                        Math.Round(100.0 * Math.Abs(row.CurrentFamily - row.Target) / row.Target, 1), relativePercent));
                }
            }
            r.Triggered = r.Reasons.Count > 0;
            return r;
        }

        private static Dictionary<string, int> Positive(Dictionary<string, int> src)
        {
            var d = new Dictionary<string, int>(StringComparer.Ordinal);
            if (src == null) return d;
            foreach (var kv in src) if (!string.IsNullOrEmpty(kv.Key) && kv.Value > 0) d[kv.Key] = kv.Value;
            return d;
        }

        private static IEnumerable<string> AllIds(List<FormationSlot> slots, Dictionary<string, int> counts,
            Dictionary<string, List<string>> upgrade, Dictionary<string, int> tiers)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var s in slots) ids.Add(s.TroopId);
            foreach (var kv in counts) ids.Add(kv.Key);
            foreach (var kv in tiers) ids.Add(kv.Key);
            foreach (var kv in upgrade) { ids.Add(kv.Key); if (kv.Value != null) foreach (var v in kv.Value) ids.Add(v); }
            return ids;
        }

        private static HashSet<string> Reachable(string start, Dictionary<string, List<string>> edges,
            Dictionary<string, List<string>> reverseEdges, object unused)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal) { start };
            var q = new Queue<string>();
            q.Enqueue(start);
            while (q.Count > 0)
            {
                string cur = q.Dequeue();
                List<string> next;
                if (edges == null ? !reverseEdges.TryGetValue(cur, out next) : !edges.TryGetValue(cur, out next)) continue;
                if (next == null) continue;
                for (int i = 0; i < next.Count; i++)
                {
                    string v = next[i];
                    if (!string.IsNullOrEmpty(v) && seen.Add(v)) q.Enqueue(v);
                }
            }
            return seen;
        }

        /// <summary>Edmonds–Karp 最大流（节点少、整数容量）。边保留 Original，可直接读原容量−残量得到流量。</summary>
        private sealed class FlowNetwork
        {
            internal sealed class Edge
            {
                public int To, Rev, Cap, Original;
            }
            private readonly List<Edge>[] _graph;
            public int N { get { return _graph.Length; } }
            public FlowNetwork(int n) { _graph = new List<Edge>[n]; for (int i = 0; i < n; i++) _graph[i] = new List<Edge>(); }
            public Edge AddEdge(int from, int to, int cap)
            {
                if (cap <= 0) return null;
                var f = new Edge { To = to, Cap = cap, Original = cap, Rev = _graph[to].Count };
                var r = new Edge { To = from, Cap = 0, Original = 0, Rev = _graph[from].Count };
                _graph[from].Add(f); _graph[to].Add(r);
                return f;
            }
            public int MaxFlow(int s, int t)
            {
                int total = 0;
                int n = _graph.Length;
                while (true)
                {
                    var parent = new int[n]; var pe = new int[n];
                    for (int i = 0; i < n; i++) { parent[i] = -1; }
                    parent[s] = s;
                    var q = new Queue<int>(); q.Enqueue(s);
                    while (q.Count > 0 && parent[t] < 0)
                    {
                        int u = q.Dequeue();
                        for (int i = 0; i < _graph[u].Count; i++)
                        {
                            var e = _graph[u][i];
                            if (e.Cap <= 0 || parent[e.To] >= 0) continue;
                            parent[e.To] = u; pe[e.To] = i; q.Enqueue(e.To);
                            if (e.To == t) break;
                        }
                    }
                    if (parent[t] < 0) break;
                    int flow = int.MaxValue;
                    for (int v = t; v != s; v = parent[v]) flow = Math.Min(flow, _graph[parent[v]][pe[v]].Cap);
                    for (int v = t; v != s; v = parent[v])
                    {
                        var e = _graph[parent[v]][pe[v]];
                        e.Cap -= flow;
                        _graph[v][e.Rev].Cap += flow;
                    }
                    total += flow;
                }
                return total;
            }
        }
    }
}
