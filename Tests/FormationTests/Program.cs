using System;
using System.Collections.Generic;
using System.Linq;
using MeritMod.Core.Formations;

class Program
{
    static int checks = 0;
    static void Check(bool ok, string message)
    {
        checks++;
        if (!ok) throw new Exception("ASSERT FAILED: " + message);
    }
    static string S(int[] a) => string.Join("/", a);
    static FormationPlanInput Input(
        (string id, int w, int min)[] slots,
        (string id, int n)[] counts,
        (string from, string to)[] edges = null,
        (string id, int tier)[] tiers = null,
        (string id, int n)[] unavailable = null)
    {
        var input = new FormationPlanInput();
        foreach (var s in slots) input.Slots.Add(new FormationSlot { TroopId = s.id, Weight = s.w, Minimum = s.min });
        foreach (var c in counts) input.Counts[c.id] = c.n;
        if (edges != null) foreach (var e in edges)
        {
            if (!input.UpgradeTargets.TryGetValue(e.from, out var list)) input.UpgradeTargets[e.from] = list = new List<string>();
            list.Add(e.to);
        }
        if (tiers != null) foreach (var t in tiers) input.Tiers[t.id] = t.tier;
        if (unavailable != null) foreach (var u in unavailable) input.Unavailable[u.id] = u.n;
        return input;
    }

    static void Main()
    {
        TestAllocation();
        TestPlanExamples();
        TestTriggerExamples();
        TestPricingAndTime();
        TestTrainingLifecycle();
        TestRecruitPlanner();
        TestRecruitBudget();
        TestRandom();
        Console.WriteLine("FormationTests OK: " + checks + " checks");
    }

    static void TestAllocation()
    {
        var s = new[] { 4, 2, 2, 2 }.Select(w => new FormationSlot { TroopId = "t" + w, Weight = w }).ToList();
        bool below;
        var t = FormationEngine.AllocateTargets(s, 100, out below);
        Check(!below && S(t) == "40/20/20/20", "4:2:2:2@100 -> " + S(t));
        var t80 = FormationEngine.AllocateTargets(s, 80, out below);
        Check(!below && S(t80) == "32/16/16/16", "2:1:1:1@80 -> " + S(t80));

        var s2 = new[] { 5, 3, 1 }.Select(w => new FormationSlot { TroopId = "t" + w, Weight = w }).ToList();
        Check(S(FormationEngine.AllocateTargets(s2, 4, out below)) == "3/1/0", "5:3:1@4");
        Check(S(FormationEngine.AllocateTargets(s2, 5, out below)) == "3/2/0", "5:3:1@5");
        Check(S(FormationEngine.AllocateTargets(s2, 6, out below)) == "3/2/1", "5:3:1@6");
        Check(S(FormationEngine.AllocateTargets(s2, 3, out below)) == "2/1/0", "5:3:1@3");

        // 扩编只增席、缩编只撤最后席位
        var prev = new int[3];
        for (int n = 1; n <= 200; n++)
        {
            var cur = FormationEngine.AllocateTargets(s2, n, out below);
            Check(cur.Sum() == n, "seats sum at " + n);
            for (int i = 0; i < 3; i++) Check(cur[i] >= prev[i], "monotonic at " + n);
            prev = cur;
        }

        // 最低人数与席位叠加（从最低人数开始）
        var s3 = new[]
        {
            new FormationSlot { TroopId = "a", Weight = 1, Minimum = 3 },
            new FormationSlot { TroopId = "b", Weight = 1, Minimum = 0 },
        };
        Check(S(FormationEngine.AllocateTargets(s3, 4, out below)) == "3/1", "min base 3/1");
        Check(S(FormationEngine.AllocateTargets(s3, 5, out below)) == "3/2", "min base 3/2");
        Check(S(FormationEngine.AllocateTargets(s3, 3, out below)) == "3/0", "min base 3/0");
        FormationEngine.AllocateTargets(s3, 2, out below);
        Check(below, "total below sum minimum");

        // 重复/非法权重被规范化
        var norm = FormationEngine.NormalizeSlots(new List<FormationSlot> {
            new FormationSlot { TroopId = "a", Weight = 0 },
            new FormationSlot { TroopId = "a", Weight = 5 },
            new FormationSlot { TroopId = "", Weight = 2 },
            new FormationSlot { TroopId = "b", Weight = 2, Minimum = -3 },
        });
        Check(norm.Count == 2 && norm[0].TroopId == "a" && norm[0].Weight == 1 && norm[1].Minimum == 0, "normalize slots");
    }

    static void TestPlanExamples()
    {
        // 80骑、10弓、10步，骑弓各半：满员没有补员名额，严格整编要安排 30 骑 + 10 步转弓。
        var p = FormationEngine.Plan(Input(
            new[] { ("cav", 1, 0), ("arch", 1, 0) },
            new[] { ("cav", 80), ("arch", 10), ("inf", 10) },
            tiers: new[] { ("cav", 5), ("arch", 5), ("inf", 5) }));
        Check(p.Targets["cav"] == 50 && p.Targets["arch"] == 50, "80/10/10 targets");
        Check(p.Converted == 40 && p.Unmatched == 0, "80/10/10 converted " + p.Converted + " unmatched " + p.Unmatched);
        Check(p.Moves.Any(m => m.FromTroopId == "cav" && m.ToTroopId == "arch" && m.Count == 30), "cav30->arch");
        Check(p.Moves.Any(m => m.FromTroopId == "inf" && m.ToTroopId == "arch" && m.Count == 10), "inf10->arch");
        Check(p.ExpectedFamily["cav"] == 50 && p.ExpectedFamily["arch"] == 50, "80/10/10 expected");

        // T5 弓兵目标，兵系含 T3/T5；4 名 T3 只能转成 T3 前置弓兵，2 名 T4 待匹配。
        var q = FormationEngine.Plan(Input(
            new[] { ("archer_t5", 1, 0) },
            new[] { ("other_t3", 4), ("other_t4", 2) },
            edges: new[] { ("archer_t3", "archer_t5") },
            tiers: new[] { ("archer_t3", 3), ("archer_t5", 5), ("other_t3", 3), ("other_t4", 4) }));
        Check(q.Converted == 4 && q.Unmatched == 2, "same-tier placeholder converted/unmatched");
        Check(q.Moves.Count == 1 && q.Moves[0].FromTroopId == "other_t3" && q.Moves[0].ToTroopId == "archer_t3", "t3 placeholder destination");
        Check(q.Rows[0].RemainingGap == 2, "t5 remaining gap 2");
        Check(q.MaxDeviationBeforePercent == 100.0, "t5 full gap deviation");

        // 共享前置兵：5 名 T2 同时可升两个 T3 目标，只计一次（3+2），不产生转训。
        var r = FormationEngine.Plan(Input(
            new[] { ("a_t3", 1, 0), ("b_t3", 1, 0) },
            new[] { ("shared_t2", 5) },
            edges: new[] { ("shared_t2", "a_t3"), ("shared_t2", "b_t3") },
            tiers: new[] { ("shared_t2", 2), ("a_t3", 3), ("b_t3", 3) }));
        Check(r.CurrentFamily.Values.Sum() == 5 && r.Moves.Count == 0 && r.Unmatched == 0, "shared prerequisite counted once");
        Check(r.CurrentFamily["a_t3"] + r.CurrentFamily["b_t3"] == 5, "shared assigned rows");

        // 同支高阶兵继续计入原兵系，不降级。
        var h = FormationEngine.Plan(Input(
            new[] { ("archer_t3", 1, 0) },
            new[] { ("archer_t5", 5) },
            edges: new[] { ("archer_t3", "archer_t5") },
            tiers: new[] { ("archer_t3", 3), ("archer_t5", 5) }));
        Check(h.Moves.Count == 0 && h.Rows[0].HigherBranch == 5 && h.Rows[0].OwnTarget == 0, "higher same-branch retained");
        Check(h.CurrentFamily["archer_t3"] == 5 && h.OverflowBeforeMoves == 0, "higher counted in family");

        // 超额目标兵进入转训（只处理编制外是错的）。
        var e = FormationEngine.Plan(Input(
            new[] { ("a_t4", 1, 0), ("b_t4", 1, 0) },
            new[] { ("a_t4", 5) },
            tiers: new[] { ("a_t4", 4), ("b_t4", 4) }));
        Check(e.Targets["a_t4"] == 3 && e.Targets["b_t4"] == 2, "excess targets 3/2");
        Check(e.Converted == 2 && e.Moves.Any(m => m.FromTroopId == "a_t4" && m.ToTroopId == "b_t4" && m.Count == 2), "excess target converted");
        Check(e.Rows[0].OwnTarget == 3, "own target capped at quota");

        // 受保护兵仍占名额，但不可作为转出来源。
        var prot = FormationEngine.Plan(Input(
            new[] { ("a_t4", 1, 0), ("b_t4", 1, 0) },
            new[] { ("a_t4", 5) },
            tiers: new[] { ("a_t4", 4), ("b_t4", 4) },
            unavailable: new[] { ("a_t4", 2) }));
        Check(prot.Converted == 0 && prot.Unmatched == 2 && prot.Rows[1].RemainingGap == 2, "protected blocks source");
        Check(prot.Rows[0].OwnTarget == 3, "protected still counts");

        // 最低各 95，实际各 90，外加 20 个编制外：未过 20 人上限但低于最低人数，应触发。
        var low = FormationEngine.Plan(Input(
            new[] { ("a", 1, 95), ("b", 1, 95) },
            new[] { ("a", 90), ("b", 90), ("x", 20) },
            tiers: new[] { ("a", 3), ("b", 3), ("x", 3) }));
        var tr = FormationEngine.CheckTrigger(low, low.Rows.Select(x => new FormationSlot { TroopId = x.TroopId, Weight = x.Weight, Minimum = x.Minimum }).ToList(), 20, 20);
        Check(tr.Triggered && tr.BelowRowMinimum && !tr.OverflowExceeded, "row minimum triggers: " + tr);
    }

    static FormationTriggerResult TriggerFor(int[] counts, int a, int b, int c, int d)
    {
        var input = Input(new[] { ("a", 4, 0), ("b", 2, 0), ("c", 2, 0), ("d", 2, 0) },
            new[] { ("a", counts[0]), ("b", counts[1]), ("c", counts[2]), ("d", counts[3]) },
            tiers: new[] { ("a", 3), ("b", 3), ("c", 3), ("d", 3) });
        var p = FormationEngine.Plan(input);
        return FormationEngine.CheckTrigger(p, input.Slots, a, b);
    }

    static void TestTriggerExamples()
    {
        // 4:2:2:2 @100 => 40/20/20/20
        Check(!TriggerFor(new[] { 40, 20, 20, 20 }, 20, 20, 20, 0).Triggered, "no change at target");
        Check(!TriggerFor(new[] { 44, 16, 20, 20 }, 20, 20, 20, 0).Triggered, "44/16 equals 20% threshold");
        var t = TriggerFor(new[] { 45, 15, 20, 20 }, 20, 20, 20, 0);
        Check(t.Triggered && t.RelativeExceeded, "45/15 triggers: " + t);

        // 独立边界：200 人目标各 100，实际各 90 外加 20 人（分守 3:1 影响后）不触发；外加 21 人触发。
        // 这里用 4:2:2:2 的窄化例子另测「等于上限不触发」：目标 50/50，实际 40/40 + 20 人。
        var p20 = FormationEngine.Plan(Input(new[] { ("a", 1, 0), ("b", 1, 0) },
            new[] { ("a", 40), ("b", 40), ("x", 20) }, tiers: new[] { ("a", 3), ("b", 3), ("x", 3) }));
        Check(p20.OverflowBeforeMoves == 20, "overflow before moves 20: " + p20.OverflowBeforeMoves);

        // 独立边界：200 人目标各 100，实际各 90 外加 20 人不触发；外加 21 人仅由「编制外人数」触发。
        var b20in = Input(new[] { ("a", 1, 0), ("b", 1, 0) },
            new[] { ("a", 90), ("b", 90), ("x", 20) }, tiers: new[] { ("a", 3), ("b", 3), ("x", 3) });
        var b20 = FormationEngine.Plan(b20in);
        var b20tr = FormationEngine.CheckTrigger(b20, b20in.Slots, 20, 20);
        Check(b20.Targets["a"] == 100 && b20.Targets["b"] == 100, "200 total -> 100/100");
        Check(b20.OverflowBeforeMoves == 20 && !b20tr.Triggered, "overflow 20 equals limit, relative 18.18% -> no trigger: " + b20tr);
        var b21in = Input(new[] { ("a", 1, 0), ("b", 1, 0) },
            new[] { ("a", 89), ("b", 90), ("x", 21) }, tiers: new[] { ("a", 3), ("b", 3), ("x", 3) });
        var b21 = FormationEngine.Plan(b21in);
        var b21tr = FormationEngine.CheckTrigger(b21, b21in.Slots, 20, 20);
        Check(b21.Total == 200 && b21.Targets["a"] == 100 && b21.Targets["b"] == 100, "89/90 + 21 => total 200, targets 100/100");
        Check(b21.OverflowBeforeMoves == 21 && b21tr.Triggered && b21tr.OverflowExceeded && !b21tr.RelativeExceeded, "overflow 21 triggers only overflow: " + b21tr);

        // 各行最低 95、实际各 90：相对偏差 10% 未过 20% 但每行低于最低人数仍触发。
        var min95in = Input(new[] { ("a", 1, 95), ("b", 1, 95) },
            new[] { ("a", 90), ("b", 90), ("x", 20) }, tiers: new[] { ("a", 3), ("b", 3), ("x", 3) });
        var min95 = FormationEngine.Plan(min95in);
        var min95tr = FormationEngine.CheckTrigger(min95, min95in.Slots, 20, 20);
        Check(min95tr.Triggered && min95tr.BelowRowMinimum && !min95tr.RelativeExceeded, "min 95 with 90 triggers by row minimum: " + min95tr);
        // 65/35 should trigger.
        Check(TriggerFor(new[] { 65, 35, 0, 0 }, 20, 20, 20, 0).Triggered, "65/35 triggers");

        // 最低人数总和不足：暂停提示而不是按相对误差。
        var lowTotal = FormationEngine.Plan(Input(new[] { ("a", 1, 95), ("b", 1, 95) },
            new[] { ("a", 60), ("b", 40) }, tiers: new[] { ("a", 3), ("b", 3) }));
        var ltr = FormationEngine.CheckTrigger(lowTotal, lowTotal.Rows.Select(x => new FormationSlot { TroopId = x.TroopId, Weight = x.Weight, Minimum = x.Minimum }).ToList(), 20, 20);
        Check(ltr.BelowMinimumTotal && lowTotal.Converted == 0 && lowTotal.BelowMinimums, "below total minimum pauses");

        // 空队未设最低人数：跳过。
        var empty = FormationEngine.Plan(Input(new[] { ("a", 1, 0) }, new (string, int)[0], tiers: new[] { ("a", 3) }));
        Check(!FormationEngine.CheckTrigger(empty, empty.Rows.Select(x => new FormationSlot { TroopId = x.TroopId, Weight = x.Weight, Minimum = x.Minimum }).ToList(), 20, 20).Triggered, "empty skips");
    }

    static void TestPricingAndTime()
    {
        // 原生招募价 600，基础费率 50%：300；贵族 +50%：450；基础 4 天 + 贵族 2 天 = 6 天。
        int normalFee = FormationRules.ExchangeRate(600, 50, false, 50, 0, 20);
        Check(normalFee == 300, "normal fee 300 -> " + normalFee);
        int nobleFee = FormationRules.ExchangeRate(600, 50, true, 50, 0, 20);
        Check(nobleFee == 450, "noble fee 450 -> " + nobleFee);
        int days = FormationRules.TrainingDays(0, 1, 2);
        Check(days == 3, "base adaptation + noble extra: " + days);
        Check(FormationRules.TrainingDays(74, 25, 2) == 6, "ceil 74/25=3 +1+2");
        // 统御、专项、管理均 300：6 天基础 -> 30% 缩短 -> 101 小时；450 * (1 - 20%) = 360。
        int hours = FormationRules.TrainingHours(6 * 24, 300, FormationRules.SpecialtyScore(300, 300, 300, 0.5, 0.3, 0.2, false), 30);
        Check(hours == 101, "6d capperd => 101h -> " + hours);
        int cappedFee = FormationRules.ExchangeRate(600, 50, true, 50, 300, 20);
        Check(cappedFee == 360, "capped noble fee 360 -> " + cappedFee);
        // 至少 24h；超过 300 的技能封顶；缺副武器重新归一。
        Check(FormationRules.TrainingHours(1, 300, 1.0, 30) == 24, "min one day");
        Check(FormationRules.NormalizedF(350) == 1.0 && FormationRules.NormalizedF(-5) == 0.0, "skill clamp");
        Check(Math.Abs(FormationRules.SpecialtyScore(300, 300, 300, 0.5, 0.3, 0.2, false) - (0.5 * 1 + 0.3 * 1) / 0.8) < 1e-9, "missing secondary renormalizes");
        // 花费播报必须同时写清“玩家实付”和“侍从部队自费”，负数按 0 保护。
            string payReport = FormationRules.PaymentReport(70, 164);
            Check(payReport == "玩家实付 70 第纳尔，侍从部队自费 164 第纳尔", "payment report wording: " + payReport);
            Check(FormationRules.PaymentReport(70, 164, false) == "玩家实付 70 第纳尔", "main party payment report hides squire self-pay");
            Check(FormationRules.PaymentReport(-3, -2) == "玩家实付 0 第纳尔，侍从部队自费 0 第纳尔", "payment report clamp");
    }

    static void TestTrainingLifecycle()
    {
        FormationTrainingState Active() => new FormationTrainingState { RecordExists = true, ActiveInParty = true };
        FormationTrainingState Inactive() => new FormationTrainingState { RecordExists = true, ActiveInParty = false };
        string Reason(FormationTrainingState s) => FormationLifecycle.CancelReason(FormationLifecycle.ClassifyTrainingTask(s));

        Check(FormationLifecycle.ClassifyTrainingTask(Active()) == FormationTrainingInvalidity.None, "active same troop task valid");
        Check(Reason(Active()) == "", "valid task has no cancel reason");

        var s = Active(); s.TemplateChanged = true;
        Check(FormationLifecycle.ClassifyTrainingTask(s) == FormationTrainingInvalidity.TemplateChanged, "template revision invalidates task");
        Check(Reason(s) == "模板已变更", "template changed reason");

        s = Active(); s.IsProtected = true;
        Check(FormationLifecycle.ClassifyTrainingTask(s) == FormationTrainingInvalidity.Protected, "protection invalidates training");
        Check(Reason(s) == "士兵已受整编保护", "protected reason");

        s = Active(); s.IsRecruitJobReserved = true;
        Check(FormationLifecycle.ClassifyTrainingTask(s) == FormationTrainingInvalidity.RecruitJobReserved, "paid recruit job reservation blocks training source");
        Check(Reason(s) == "士兵为已付清募兵任务保留（待交付）", "recruit-job reserved reason");
        s = Active(); s.IsRecruitJobReserved = true; s.IsProtected = true;
        Check(FormationLifecycle.ClassifyTrainingTask(s) == FormationTrainingInvalidity.Protected, "protection precedence over job reservation");

        s = Active(); s.TroopChanged = true;
        Check(FormationLifecycle.ClassifyTrainingTask(s) == FormationTrainingInvalidity.TroopChanged, "native upgrade invalidates training");
        Check(Reason(s).Contains("兵种已变化") && Reason(s).Contains("升级"), "upgrade reason names troop change");

        // 活跃档案的优先级：兵种变化（升级/转训） > 受保护 > 模板修订。
        s = Active(); s.TroopChanged = true; s.IsProtected = true; s.TemplateChanged = true;
        Check(FormationLifecycle.ClassifyTrainingTask(s) == FormationTrainingInvalidity.TroopChanged, "troop change precedence");
        s = Active(); s.IsProtected = true; s.TemplateChanged = true;
        Check(FormationLifecycle.ClassifyTrainingTask(s) == FormationTrainingInvalidity.Protected, "protection precedence over template");

        s = Inactive(); s.IsDead = true;
        Check(FormationLifecycle.ClassifyTrainingTask(s) == FormationTrainingInvalidity.Dead, "dead soldier invalidates training");
        Check(Reason(s) == "士兵已阵亡", "dead reason");

        s = Inactive(); s.IsDismissed = true;
        Check(FormationLifecycle.ClassifyTrainingTask(s) == FormationTrainingInvalidity.Dismissed, "dismissed soldier invalidates training");
        Check(Reason(s) == "士兵已遣散", "dismissed reason");

        s = Inactive(); s.IsPromoted = true;
        Check(FormationLifecycle.ClassifyTrainingTask(s) == FormationTrainingInvalidity.Promoted, "promoted soldier invalidates training");
        Check(Reason(s) == "士兵已晋升侍从", "promoted reason");

        s = Inactive(); s.IsHeroArchive = true;
        Check(FormationLifecycle.ClassifyTrainingTask(s) == FormationTrainingInvalidity.HeroArchive, "hero archive invalidates training");
        Check(Reason(s) == "士兵已转入英雄档案", "hero archive reason");

        s = Inactive(); s.Transferred = true;
        Check(FormationLifecycle.ClassifyTrainingTask(s) == FormationTrainingInvalidity.Transferred, "transferred soldier invalidates training");
        Check(Reason(s) == "士兵已调离本队", "transferred reason");

        s = Inactive();
        Check(FormationLifecycle.ClassifyTrainingTask(s) == FormationTrainingInvalidity.LeftOrMissing, "unknown inactive soldier invalidates training");
        Check(Reason(s) == "士兵档案已离队或缺失", "left or missing reason");
        Check(FormationLifecycle.ClassifyTrainingTask(new FormationTrainingState { RecordExists = false }) == FormationTrainingInvalidity.LeftOrMissing, "missing record invalidates training");

        // 非活跃档案的优先级：阵亡 > 遣散 > 晋升 > 英雄档案 > 调离。
        s = Inactive(); s.IsDead = true; s.IsDismissed = true; s.IsPromoted = true; s.IsHeroArchive = true; s.Transferred = true;
        Check(FormationLifecycle.ClassifyTrainingTask(s) == FormationTrainingInvalidity.Dead, "dead precedence");
        s = Inactive(); s.IsDismissed = true; s.IsPromoted = true; s.IsHeroArchive = true; s.Transferred = true;
        Check(FormationLifecycle.ClassifyTrainingTask(s) == FormationTrainingInvalidity.Dismissed, "dismissed precedence");
        s = Inactive(); s.IsPromoted = true; s.IsHeroArchive = true; s.Transferred = true;
        Check(FormationLifecycle.ClassifyTrainingTask(s) == FormationTrainingInvalidity.Promoted, "promoted precedence");
        s = Inactive(); s.IsHeroArchive = true; s.Transferred = true;
        Check(FormationLifecycle.ClassifyTrainingTask(s) == FormationTrainingInvalidity.HeroArchive, "hero archive precedence");

        // 所有失效类型都有非空原因，避免取消日志出现空原因。
        foreach (FormationTrainingInvalidity inv in Enum.GetValues(typeof(FormationTrainingInvalidity)))
        {
            Check(inv == FormationTrainingInvalidity.None || !string.IsNullOrEmpty(FormationLifecycle.CancelReason(inv)), "reason exists for " + inv);
        }
    }

    static void TestRecruitPlanner()
    {
        bool CanReach(string from, string to)
        {
            if (from == to) return true;
            // 简单链：任何 "*_low" 兵都可沿升级链到达对应 "*_high" 目标；shared 可到 a/high 与 b/high。
            if (from == "a_low" && to == "a_high") return true;
            if (from == "b_low" && to == "b_high") return true;
            if (from == "c_low" && to == "c_high") return true;
            if (from == "d_low" && to == "d_high") return true;
            if (from == "shared" && (to == "a_high" || to == "b_high")) return true;
            return false;
        }
        int CountSlot(int[] assignment, int slot)
        {
            int n = 0;
            for (int i = 0; i < assignment.Length; i++) if (assignment[i] == slot) n++;
            return n;
        }
        var slots = new[] { "a_high", "b_high", "c_high", "d_high" };

        // 四类 6 阶模板目标：村庄真实槽位只有各系低阶兵时，只能分配这些实际候选，绝不产生 6 阶目标。
        var candidates = new List<string>();
        for (int i = 0; i < 4; i++) candidates.Add("a_low");
        for (int i = 0; i < 2; i++) candidates.Add("b_low");
        for (int i = 0; i < 2; i++) candidates.Add("c_low");
        for (int i = 0; i < 2; i++) candidates.Add("d_low");
        var assigned = FormationRecruitPlanner.AssignCandidates(new[] { 4, 2, 2, 2 }, candidates, slots, CanReach, 10);
        Check(CountSlot(assigned, 0) == 4 && CountSlot(assigned, 1) == 2 && CountSlot(assigned, 2) == 2 && CountSlot(assigned, 3) == 2, "four targets consume only actual low-tier candidates");
        Check(Array.FindAll(assigned, x => x == -1).Length == 0, "all ten actual candidates selected");
        Check(!candidates.Contains("a_high") && !candidates.Contains("b_high"), "planner never invents target troops");

        // v0.6.35：比例按自动募兵目标人数算，不按本批 10 人算。目标 100 的完整缺口为 40/20/20/20 时，
        // A 村 10 个步兵可全数作为本批 10 人的上限选走，不再因“本批 10 人比例 4/2/2/2”只取 4 个。
        var tenInfantry = new List<string>();
        for (int i = 0; i < 10; i++) tenInfantry.Add("a_low");
        var fullQuota = FormationRecruitPlanner.AssignCandidates(new[] { 40, 20, 20, 20 }, tenInfantry, slots, CanReach, 10);
        Check(Array.FindAll(fullQuota, x => x >= 0).Length == 10 && CountSlot(fullQuota, 0) == 10,
            "full target quota lets batch cap 10 all be infantry");

        // 若完整目标只缺 2 步兵 1 弓兵，仍只取缺口允许的 2 步兵，不因村中有 10 个就超额。
        var almostFull = FormationRecruitPlanner.AssignCandidates(new[] { 2, 1, 0, 0 }, tenInfantry, slots, CanReach, 10);
        Check(Array.FindAll(almostFull, x => x >= 0).Length == 2 && CountSlot(almostFull, 0) == 2,
            "full target gaps still cap partial infantry quota");

        // 人数少于缺口/批上限时只能选实际存在的人；不能凑数。
        var onlyThree = new List<string> { "a_low", "b_low", "c_low" };
        var a3 = FormationRecruitPlanner.AssignCandidates(new[] { 4, 2, 2, 2 }, onlyThree, slots, CanReach, 10);
        Check(Array.FindAll(a3, x => x >= 0).Length == 3, "only actual volunteers are selected");
        Check(CountSlot(a3, 3) == 0, "no d troop invented when village lacks d");

        // 批上限生效：即使候选与缺口更多，也只取 maxCount。
        var many = new List<string>();
        for (int i = 0; i < 20; i++) many.Add("a_low");
        var capped = FormationRecruitPlanner.AssignCandidates(new[] { 9, 0, 0, 0 }, many, slots, CanReach, 3);
        Check(Array.FindAll(capped, x => x >= 0).Length == 3, "batch cap limits selected candidates");
        Check(CountSlot(capped, 0) == 3, "capped candidates assigned to eligible slot");

        // 共享前置：a_low 可填 a_high/b_high，带容量匹配应同时填满两个目标（简单贪心可能少一人）。
        var sharedCandidates = new List<string> { "shared", "a_low" };
        var sharedSlots = new[] { "a_high", "b_high" };
        var shared = FormationRecruitPlanner.AssignCandidates(new[] { 1, 1 }, sharedCandidates, sharedSlots, CanReach, 2);
        Check(CountSlot(shared, 0) == 1 && CountSlot(shared, 1) == 1, "shared prerequisite fills both rows via augmenting path");
        Check(shared[0] >= 0 && shared[1] >= 0, "both shared-row candidates selected");

        // 无可用候选、无缺口、非法/空输入都不异常、不生成。
        var none = FormationRecruitPlanner.AssignCandidates(new[] { 1, 1 }, new List<string> { "x" }, sharedSlots, (x, y) => false, 2);
        Check(Array.FindAll(none, x => x >= 0).Length == 0, "ineligible villagers selected zero");
        var zeroGap = FormationRecruitPlanner.AssignCandidates(new[] { 0, 0 }, sharedCandidates, sharedSlots, CanReach, 2);
        Check(Array.FindAll(zeroGap, x => x >= 0).Length == 0, "zero gaps select zero");
        var nullSafe = FormationRecruitPlanner.AssignCandidates(null, sharedCandidates, sharedSlots, CanReach, 2);
        Check(nullSafe.Length == 2 && Array.FindAll(nullSafe, x => x == -1).Length == 2, "null gaps return unassigned array");
        var mismatchSafe = FormationRecruitPlanner.AssignCandidates(new[] { 1 }, sharedCandidates, sharedSlots, CanReach, 2);
        Check(Array.FindAll(mismatchSafe, x => x == -1).Length == 2, "mismatched gaps/slots return unassigned array");
    }

    static void TestRecruitBudget()
    {
        Check(FormationRules.IsTrainingProgressActive(false), "auto-disabled approved tasks still progress (not paused)");
        Check(!FormationRules.IsTrainingProgressActive(true), "paused-for-minimum training does not progress");
        Check(FormationRules.SpendableGold(100, 0) == 100L, "no training reservation leaves all gold spendable");
        Check(FormationRules.SpendableGold(100, 30) == 70L, "unpaid captain training commitment is reserved");
        Check(FormationRules.SpendableGold(10, 30) == 0L, "reservation exceeding gold leaves zero spendable");
        Check(FormationRules.SpendableGold(100, -5) == 100L, "negative reservation ignored");
        Check(FormationRules.SpendableGold(0, 0) == 0L, "zero gold spendable zero");
        Check(FormationRules.SpendableGold(int.MaxValue, 1) == (long)int.MaxValue - 1L, "long reservation arithmetic does not overflow");
    }

    static void TestRandom()
    {
        var rnd = new Random(20261225);
        for (int iter = 0; iter < 3000; iter++)
        {
            int n = rnd.Next(1, 6);
            var tierCount = n + 3;
            // 造一个带环可能的升级图；同一层到相邻层为主。
            var ids = Enumerable.Range(0, tierCount).Select(i => "t" + i).ToArray();
            var tiers = ids.ToDictionary(id => id, id => int.Parse(id.Substring(1)) / 2 + 1);
            var slotIdx = Enumerable.Range(0, n).ToArray();
            var slots = slotIdx.Select(i => (id: ids[i], w: rnd.Next(1, 30), min: 0)).ToArray();
            var counts = ids.Select(id => (id, n: rnd.Next(0, 20))).ToArray();
            var edges = new List<(string, string)>();
            for (int i = 0; i < tierCount; i++)
                if (tiers[ids[i]] >= 2 && rnd.Next(2) == 0)
                {
                    int lo = rnd.Next(0, i);
                    edges.Add((ids[lo], ids[i]));
                }
            if (edges.Count == 0 && tierCount > 1) edges.Add((ids[0], ids[1]));
            var input = Input(slots, counts, edges.ToArray(), tiers.Select(kv => (kv.Key, kv.Value)).ToArray());
            var res = FormationEngine.Plan(input);
            int total = counts.Sum(c => c.n);
            Check(res.TargetTotal == total, "targets total at iter " + iter);
            int moved = res.Moves.Sum(m => m.Count);
            Check(moved == res.Converted, "move count matches at iter " + iter);
            Check(res.OverflowBeforeMoves + res.Rows.Sum(r => r.CurrentFamily) == total, "conservation retained at iter " + iter);
            Check(res.Converted + res.Unmatched == res.OverflowBeforeMoves, "converted+unmatched = overflow at iter " + iter);
            foreach (var m in res.Moves)
            {
                Check(m.Count > 0 && m.FromTroopId != m.ToTroopId, "valid move at iter " + iter);
                Check(input.Tiers[m.FromTroopId] == input.Tiers[m.ToTroopId], "same tier at iter " + iter);
                Check(m.ForSlotTroopId == m.ToTroopId || Reach(input, m.ToTroopId, m.ForSlotTroopId), "destination is goal or prerequisite at iter " + iter);
            }
            var row = res.Rows.FirstOrDefault(r => r.TroopId == res.Moves.FirstOrDefault()?.ForSlotTroopId);
            foreach (var r in res.Rows) { Check(r.ExpectedFamily <= r.Target, "row never over target at iter " + iter); Check(r.ExpectedFamily >= r.CurrentFamily, "expected >= current at iter " + iter); }

            // 重复求解同一预计名册不得再产生动作（稳定性/不重复转训）。
            var projected = new Dictionary<string, int>(input.Counts);
            foreach (var m in res.Moves)
            {
                projected[m.FromTroopId] = projected.TryGetValue(m.FromTroopId, out var f) ? f - m.Count : -m.Count;
                projected[m.ToTroopId] = projected.TryGetValue(m.ToTroopId, out var t2) ? t2 + m.Count : m.Count;
            }
            input.Counts = projected;
            var again = FormationEngine.Plan(input);
            Check(again.Moves.Count == 0, "repeat solve yields no moves at iter " + iter + " got " + again.Moves.Count);
            Check(again.Unmatched == res.Unmatched, "unmatched stable at iter " + iter + " " + again.Unmatched + " vs " + res.Unmatched);
            Check(again.Rows.Sum(r => r.CurrentFamily) == res.ExpectedFamily.Values.Sum(), "projected family stable at iter " + iter);
        }
    }

    static bool Reach(FormationPlanInput input, string from, string to)
    {
        var seen = new HashSet<string>();
        var q = new Queue<string>();
        q.Enqueue(from);
        while (q.Count > 0)
        {
            var x = q.Dequeue();
            if (x == to) return true;
            if (!input.UpgradeTargets.TryGetValue(x, out var list)) continue;
            foreach (var y in list) if (seen.Add(y)) q.Enqueue(y);
        }
        return false;
    }
}
