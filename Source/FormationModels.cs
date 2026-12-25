using System;
using System.Collections.Generic;

// 部队编制的纯数据模型。此文件不引用 TaleWorlds 类型，便于在无游戏 DLL 的环境下做离线测试。
// 存档序列化使用 Newtonsoft.Json（项目既有依赖）；字段只新增、不改名，读档按缺省值兼容旧档。
namespace MeritMod.Core.Formations
{
    [Serializable]
    public class FormationSlot
    {
        public string TroopId { get; set; } = "";
        public int Weight { get; set; } = 1;
        public int Minimum { get; set; } = 0;

        public FormationSlot Clone()
        {
            return new FormationSlot { TroopId = TroopId, Weight = Weight, Minimum = Minimum };
        }
    }

    [Serializable]
    public class FormationTemplate
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public int Revision { get; set; } = 1;
        public List<FormationSlot> Slots { get; set; } = new List<FormationSlot>();

        public FormationTemplate Clone()
        {
            var copy = new FormationTemplate { Id = Id, Name = Name, Revision = Revision };
            if (Slots != null) foreach (var s in Slots) if (s != null) copy.Slots.Add(s.Clone());
            return copy;
        }
    }

    public enum FormationTrainingStatus
    {
        Training = 1,
        ReadyWaitingFunds = 2,
    }

    [Serializable]
    public class FormationTrainingTask
    {
        public string TaskId { get; set; } = "";
        public string ApprovalId { get; set; } = "";
        public string SoldierInstanceId { get; set; } = "";
        public string FromTroopId { get; set; } = "";
        public string ToTroopId { get; set; } = "";
        public int Tier { get; set; }
        public int UnitPrice { get; set; }
        public int TotalHours { get; set; }
        public int TrainedHours { get; set; }
        public int Status { get; set; } = (int)FormationTrainingStatus.Training;
        public int Order { get; set; }
        public int CreatedDay { get; set; }
        public int PlanRevision { get; set; }
        public int CaptainPaid { get; set; }
        public int PlayerPaid { get; set; }
        public int ExpectedCaptain { get; set; }
        public int ExpectedPlayer { get; set; }
        public string Note { get; set; } = "";
    }

    public enum FormationApprovalState
    {
        Pending = 1,
        Approved = 2,
        Rejected = 3,
        Postponed = 4,
        Superseded = 5,
    }

    [Serializable]
    public class FormationApprovalRecord
    {
        public string Id { get; set; } = "";
        public int CreatedDay { get; set; }
        public int State { get; set; } = (int)FormationApprovalState.Pending;
        public int DecidedDay { get; set; }
        public int PlayerCap { get; set; }
        public int TotalPrice { get; set; }
        public int RequestedPlayerTotal { get; set; }
        public string Summary { get; set; } = "";
        public bool AutoApproved { get; set; }
        public int TaskCount { get; set; }
        /// <summary>超出已批准累计上限时的补差授权申请：批准后只抬高 AuthorizedPlayerCap，不新增任务。</summary>
        public bool IsTopUp { get; set; }
        /// <summary>待确认方案锁定的任务清单；玩家批准时原样转入 Training（届时再逐项重新校验）。</summary>
        public List<FormationTrainingTask> ProposedTasks { get; set; } = new List<FormationTrainingTask>();
    }

    [Serializable]
    public class FormationPartyPlan
    {
        public string PartyKey { get; set; } = "";
        public string LeaderHeroId { get; set; } = "";
        public bool AutoEnabled { get; set; }
        public int Revision { get; set; }
        public List<FormationSlot> Slots { get; set; } = new List<FormationSlot>();
        /// <summary>跟随的具名模板；为空表示使用本队自己的独立配置。</summary>
        public string TemplateId { get; set; } = "";
        public int AppliedTemplateRevision { get; set; }
        public List<FormationTrainingTask> Training { get; set; } = new List<FormationTrainingTask>();
        public List<FormationApprovalRecord> Approvals { get; set; } = new List<FormationApprovalRecord>();
        /// <summary>下一次允许自动评估的游戏日。稍后/拒绝后写此值，避免刷新面板或读档绕过等待。</summary>
        public int NextEvaluateDay { get; set; }
        public int LastEvaluateDay { get; set; } = -1;
        public int LastSavedDay { get; set; } = -1;
        /// <summary>旧 RecruitPrefs 是否已处理过（迁移后即使清空旧表也不会重复导入）。</summary>
        public bool LegacyImported { get; set; }
        public bool LegacySaved { get; set; }
        /// <summary>最近一次已知带队的英雄名（仅用于显示/日志，不参与归属判断）。</summary>
        public string DisplayName { get; set; } = "";
        public string LastSummary { get; set; } = "";
        public bool PausedForMinimum { get; set; }
        public int DailySpentDay { get; set; } = -1;
        public int DailySpentAmount { get; set; }
        /// <summary>本队累计已实际支付的玩家换装费（跨审批批次，全程累计用于授权上限复核）。</summary>
        public int TotalPlayerPaid { get; set; }
        /// <summary>玩家对本队最近一次已批准（含自动批准）方案的累计承担上限：已付 + 未付承诺。</summary>
        public int AuthorizedPlayerCap { get; set; }
        /// <summary>补差申请被拒绝/稍后后，再次自动生成申请的最早游戏日。</summary>
        public int CapTopUpBlockedUntilDay { get; set; }
    }

    [Serializable]
    public class FormationSaveData
    {
        /// <summary>存档格式/界面语义版本：v2 起模板一律“选中即跟随”，旧版 TemplateId 在读档时重置为未选择。</summary>
        public int Version { get; set; } = 2;
        public int NextNumber { get; set; } = 1;
        public List<FormationTemplate> Templates { get; set; } = new List<FormationTemplate>();
        public List<FormationPartyPlan> Parties { get; set; } = new List<FormationPartyPlan>();
    }

    /// <summary>老兵「禁止整编」的三态：0 自动（默认保护已赐名/已授战斗职位）、1 手动保护、2 手动解除。</summary>
    public static class FormationProtection
    {
        public const int Auto = 0;
        public const int ManualProtect = 1;
        public const int ManualUnprotect = 2;

        public static bool IsAutoProtected(bool named, int combatRoleCount)
        {
            return named || combatRoleCount > 0;
        }

        public static bool IsProtected(int mode, bool named, int combatRoleCount)
        {
            if (mode == ManualProtect) return true;
            if (mode == ManualUnprotect) return false;
            return IsAutoProtected(named, combatRoleCount);
        }
    }

    /// <summary>规则参数快照。默认值来自《部队编制整合方案》首版；MCM 可覆盖。</summary>
    public sealed class FormationTuning
    {
        public int RelativeTolerancePercent { get; set; } = 20;
        public int OverflowLimit { get; set; } = 20;
        public int PlayerConfirmThreshold { get; set; } = 10000;
        public bool DailySpendCapEnabled { get; set; }
        public int DailySpendCap { get; set; }
        public bool KeepBalanceEnabled { get; set; }
        public int KeepBalance { get; set; }
        public int BaseExchangeRatePercent { get; set; } = 50;
        public int NobleExtraDays { get; set; } = 2;
        public int NobleExtraCostPercent { get; set; } = 50;
        public int BaseAdaptationDays { get; set; } = 1;
        public int DailySkillGap { get; set; } = 25;
        public int LeadershipTimeCapPercent { get; set; } = 30;
        public int ManagementDiscountCapPercent { get; set; } = 20;
    }
}
