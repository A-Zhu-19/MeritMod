namespace MeritMod.Core.Formations
{
    /// <summary>
    /// 训练任务所在士兵的状态快照。由 FormationExecution 从 VeteranRecord / FormationPartyPlan 填充；
    /// 本文件不引用游戏程序集，便于离线回归。
    /// </summary>
    public struct FormationTrainingState
    {
        public bool RecordExists;
        public bool ActiveInParty;
        public bool TroopChanged;
        public bool IsProtected;
        public bool IsRecruitJobReserved;
        public bool TemplateChanged;
        public bool IsDead;
        public bool IsDismissed;
        public bool IsPromoted;
        public bool IsHeroArchive;
        public bool Transferred;
    }

    public enum FormationTrainingInvalidity
    {
        None = 0,
        Dead,
        Dismissed,
        Promoted,
        HeroArchive,
        Transferred,
        TroopChanged,
        Protected,
        RecruitJobReserved,
        TemplateChanged,
        LeftOrMissing,
    }

    /// <summary>
    /// 整编训练任务生命周期判定：训练期间士兵阵亡、被遣散、晋升、调离、原生升级（兵种变化）或受保护时，
    /// 原任务失效并释放预算；绝不让另一名士兵继承同一任务的进度。
    /// </summary>
    public static class FormationLifecycle
    {
        public static FormationTrainingInvalidity ClassifyTrainingTask(FormationTrainingState state)
        {
            if (!state.RecordExists) return FormationTrainingInvalidity.LeftOrMissing;
            if (!state.ActiveInParty)
            {
                if (state.IsDead) return FormationTrainingInvalidity.Dead;
                if (state.IsDismissed) return FormationTrainingInvalidity.Dismissed;
                if (state.IsPromoted) return FormationTrainingInvalidity.Promoted;
                if (state.IsHeroArchive) return FormationTrainingInvalidity.HeroArchive;
                if (state.Transferred) return FormationTrainingInvalidity.Transferred;
                return FormationTrainingInvalidity.LeftOrMissing;
            }
            // 活跃档案仍在本队：先看兵种（原生升级/已转训），再看保护与模板修订。
            if (state.TroopChanged) return FormationTrainingInvalidity.TroopChanged;
            if (state.IsProtected) return FormationTrainingInvalidity.Protected;
            if (state.IsRecruitJobReserved) return FormationTrainingInvalidity.RecruitJobReserved;
            if (state.TemplateChanged) return FormationTrainingInvalidity.TemplateChanged;
            return FormationTrainingInvalidity.None;
        }

        /// <summary>取消日志与界面提示使用的原因文本；None 返回空串。</summary>
        public static string CancelReason(FormationTrainingInvalidity invalidity)
        {
            switch (invalidity)
            {
                case FormationTrainingInvalidity.Dead: return "士兵已阵亡";
                case FormationTrainingInvalidity.Dismissed: return "士兵已遣散";
                case FormationTrainingInvalidity.Promoted: return "士兵已晋升侍从";
                case FormationTrainingInvalidity.HeroArchive: return "士兵已转入英雄档案";
                case FormationTrainingInvalidity.Transferred: return "士兵已调离本队";
                case FormationTrainingInvalidity.TroopChanged: return "士兵兵种已变化（已升级或已转训）";
                case FormationTrainingInvalidity.Protected: return "士兵已受整编保护";
                case FormationTrainingInvalidity.RecruitJobReserved: return "士兵为已付清募兵任务保留（待交付）";
                case FormationTrainingInvalidity.TemplateChanged: return "模板已变更";
                case FormationTrainingInvalidity.LeftOrMissing: return "士兵档案已离队或缺失";
                default: return "";
            }
        }
    }
}
