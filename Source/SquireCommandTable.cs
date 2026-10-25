using System;
using System.Collections.Generic;

namespace MeritMod.Core
{
    /// <summary>指令按**性质**分三族（合流的核心：以前只有一串字符串，没有性质）。</summary>
    public enum SquireCommandKind
    {
        /// <summary>纯指令：改 <see cref="SquirePartyMode"/> 或弹目标选择窗。</summary>
        Behavior = 0,
        /// <summary>开关：改 <see cref="SquireInfo"/> 上的布尔或打开偏好面板。</summary>
        Toggle = 1,
        /// <summary>界面：推一个原生界面。</summary>
        Screen = 2,
    }

    /// <summary>目标选择的种类（决定弹哪个 picker）。</summary>
    public enum SquireTargetKind
    {
        None = 0,
        /// <summary>定居点（巡逻 / 驻守只列玩家自己的据点）。</summary>
        Settlement = 1,
        /// <summary>敌方据点（烧村 / 袭扰）。</summary>
        EnemyFort = 2,
        /// <summary>敌方领主（斩首）。</summary>
        EnemyLord = 3,
        /// <summary>兵种多选（招募）。</summary>
        TroopPicker = 4,
    }

    /// <summary>「募兵任务在跑」时对本指令的态度。</summary>
    public enum RecruitJobPolicy
    {
        /// <summary>放行（只有「中止」）。</summary>
        Allow = 0,
        /// <summary>按「募兵类指令」拒绝（那句"手上的募兵任务还没结束"）。</summary>
        BlockAsJobAction = 1,
        /// <summary>按「其它指令」拒绝（那句"正在募兵途中，先中止募兵"）。</summary>
        BlockAsOtherAction = 2,
    }

    /// <summary>
    /// 一条指令的完整规格。**以前这些信息散在三个方法的手写条件里**：
    ///   · 「要不要独立部队」—— `GetBlockedReason` 里那条 14 项 `||` 串；
    ///   · 「弹哪个选择窗」—— `SquireCommandService.Execute` 的 switch；
    ///   · 「要不要推原生界面」—— `OpenNative` 的 switch；
    ///   · 「城内限制对谁生效」—— 另一条 4 项 `||` 串。
    /// 现在每行一条指令，全部列在一处。
    /// ⚠️ `Action` 仍复用 `SquireCommandService` 的字符串常量 —— 那是**面板与对话共用的既有协议**，
    ///   本轮合流**不改任何字符串值**（改了就是改玩家可见协议）。
    /// </summary>
    public sealed class SquireCommandSpec
    {
        /// <summary>指令串（复用 `SquireCommandService` 的公开常量）。</summary>
        public string Action;

        /// <summary>中文名 —— **只用于日志 / 诊断**，⛔ 不是玩家可见文案的真源。</summary>
        public string Label;

        public SquireCommandKind Kind;

        /// <summary>要不要弹目标选择窗、弹哪个。</summary>
        public SquireTargetKind Target;

        /// <summary>是否需要「该侍从有自己的独立部队」。</summary>
        public bool NeedsParty;

        /// <summary>击溃重建待重整（`PendingRebuild`）期间是否仍然允许（目前只有「召回」）。</summary>
        public bool AllowWhenPendingRebuild;

        /// <summary>「募兵任务在跑」时的态度。</summary>
        public RecruitJobPolicy RecruitPolicy;

        /// <summary>是否受「城内不推原生界面」限制（`MainInSettlement`）。</summary>
        public bool BlockedInSettlement;

        /// <summary>是否走 `SquireCommandService.OpenNative`（否则走 `Execute`）。</summary>
        public bool ViaOpenNative;

        /// <summary>是否受「组建」那条专属判据约束（位阶 ≥1 + 编制名额 + 已在主队）。</summary>
        public bool IsCreateParty;

        internal SquireCommandSpec(string action, string label, SquireCommandKind kind,
            SquireTargetKind target, bool needsParty, RecruitJobPolicy recruitPolicy,
            bool allowWhenPendingRebuild = false, bool blockedInSettlement = false,
            bool viaOpenNative = false, bool isCreateParty = false)
        {
            Action = action;
            Label = label;
            Kind = kind;
            Target = target;
            NeedsParty = needsParty;
            RecruitPolicy = recruitPolicy;
            AllowWhenPendingRebuild = allowWhenPendingRebuild;
            BlockedInSettlement = blockedInSettlement;
            ViaOpenNative = viaOpenNative;
            IsCreateParty = isCreateParty;
        }
    }

    /// <summary>
    /// ⭐【指令合流的唯一真源】—— 「有哪些指令、每条要什么、走哪条路」全在这里。
    ///
    /// 【为什么要有它】以前同一件事在三个地方各写一份：
    ///   `GetBlockedReason` 里一条 14 项的 `||` 串 + `Execute` 的 switch + `OpenNative` 的 switch
    ///   ⇒ 加一条指令要改三处并手工对齐；而"哪些 action 对哪些状态合法"**没有单一判据**。
    ///
    /// 【零行为变化是硬约束】本表只是把既有判断**搬家**，判定顺序与拒绝文案一个字都不能变
    ///   （交接 §2.0bd 的判据就是：对同一批侍从，`GetBlockedReason` 的返回值逐条不变）。
    ///
    /// 【加一条新指令】加一个枚举外的常量 + 表里一行（`NeedsParty` / `Target` / `RecruitPolicy` /
    ///   `BlockedInSettlement` / `ViaOpenNative`），再在 `Execute` 或 `OpenNative` 加一个分支。
    ///   ⛔ 别在 `GetBlockedReason` 里再写新的 `action == Xxx` 串。
    /// </summary>
    public static class SquireCommandTable
    {
        // ⚠️ 顺序 = 「同类指令的阅读顺序」，**不是判定顺序**（判定顺序见 GetBlockedReason 的固定四段）。
        private static readonly List<SquireCommandSpec> _all = new List<SquireCommandSpec>
        {
            // ── 通用行为 ──
            new SquireCommandSpec(SquireCommandService.Follow, "跟随", SquireCommandKind.Behavior,
                SquireTargetKind.None, true, RecruitJobPolicy.BlockAsOtherAction),
            new SquireCommandSpec(SquireCommandService.Recall, "召回", SquireCommandKind.Behavior,
                SquireTargetKind.None, true, RecruitJobPolicy.BlockAsOtherAction, allowWhenPendingRebuild: true),
            new SquireCommandSpec(SquireCommandService.Cancel, "中止", SquireCommandKind.Behavior,
                SquireTargetKind.None, true, RecruitJobPolicy.Allow),

            // ── 防守（弹定居点单选窗，只列玩家自己的据点）──
            new SquireCommandSpec(SquireCommandService.Patrol, "巡逻", SquireCommandKind.Behavior,
                SquireTargetKind.Settlement, true, RecruitJobPolicy.BlockAsOtherAction),
            new SquireCommandSpec(SquireCommandService.Garrison, "驻守", SquireCommandKind.Behavior,
                SquireTargetKind.Settlement, true, RecruitJobPolicy.BlockAsOtherAction),

            // ── 进攻（弹敌方目标选择窗）──
            new SquireCommandSpec(SquireCommandService.Raid, "烧村", SquireCommandKind.Behavior,
                SquireTargetKind.EnemyFort, true, RecruitJobPolicy.BlockAsOtherAction),
            new SquireCommandSpec(SquireCommandService.Harass, "袭扰", SquireCommandKind.Behavior,
                SquireTargetKind.EnemyFort, true, RecruitJobPolicy.BlockAsOtherAction),
            new SquireCommandSpec(SquireCommandService.Assassinate, "斩首", SquireCommandKind.Behavior,
                SquireTargetKind.EnemyLord, true, RecruitJobPolicy.BlockAsOtherAction),

            // ── 募兵三件套（募兵任务在跑时，这三条按"募兵类"拒绝）──
            new SquireCommandSpec(SquireCommandService.AutoRecruit, "自动募兵开关", SquireCommandKind.Toggle,
                SquireTargetKind.None, true, RecruitJobPolicy.BlockAsJobAction),
            new SquireCommandSpec(SquireCommandService.RecruitPrefs, "募兵兵种偏好", SquireCommandKind.Toggle,
                SquireTargetKind.None, true, RecruitJobPolicy.BlockAsJobAction),
            new SquireCommandSpec(SquireCommandService.Recruit, "替我招募一批", SquireCommandKind.Screen,
                SquireTargetKind.TroopPicker, true, RecruitJobPolicy.BlockAsJobAction),

            // ── 推原生界面（城内限制只对这四条生效）──
            // ⚠️ Create 是唯一**不要求已有部队**的（它的目的就是建队）⇒ NeedsParty = false
            new SquireCommandSpec(SquireCommandService.Create, "组建部队", SquireCommandKind.Screen,
                SquireTargetKind.None, false, RecruitJobPolicy.BlockAsOtherAction,
                blockedInSettlement: true, viaOpenNative: true, isCreateParty: true),
            new SquireCommandSpec(SquireCommandService.Disband, "解散部队", SquireCommandKind.Screen,
                SquireTargetKind.None, true, RecruitJobPolicy.BlockAsOtherAction,
                blockedInSettlement: true, viaOpenNative: true),
            new SquireCommandSpec(SquireCommandService.Troops, "管理部队", SquireCommandKind.Screen,
                SquireTargetKind.None, true, RecruitJobPolicy.BlockAsOtherAction,
                blockedInSettlement: true, viaOpenNative: true),
            new SquireCommandSpec(SquireCommandService.Equipment, "管理装备", SquireCommandKind.Screen,
                SquireTargetKind.None, true, RecruitJobPolicy.BlockAsOtherAction,
                blockedInSettlement: true, viaOpenNative: true),
        };

        /// <summary>全部指令（只读遍历用）。</summary>
        public static IReadOnlyList<SquireCommandSpec> All { get { return _all; } }

        /// <summary>按 action 串找规格；**返回 null = 未知指令**（旧 `IsAllowed` 的等价物）。</summary>
        public static SquireCommandSpec Find(string action)
        {
            if (string.IsNullOrEmpty(action)) return null;
            for (int i = 0; i < _all.Count; i++)
                if (string.Equals(_all[i].Action, action, StringComparison.Ordinal)) return _all[i];
            return null;
        }

        /// <summary>是不是已知指令。</summary>
        public static bool IsKnown(string action)
        {
            return Find(action) != null;
        }
    }
}
