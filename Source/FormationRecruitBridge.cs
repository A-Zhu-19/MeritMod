using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem.Party;

namespace MeritMod.Core.Formations
{
    /// <summary>
    /// 自动募兵与统一编制的接线：
    ///  · 未保存新配置前（LegacySaved=false）仍按旧规则，由 `SquireVillageRecruit` 招真实村庄志愿者；
    ///  · 首次保存新配置后，按同一份编制配额计算各行缺口，并只从当前村庄实际非空志愿者槽位中匹配候选；
    ///  · 统一编制队伍跳过 TrimToRatio（裁遣散），旧任务交付保留。
    /// 不再使用“目标兵种可从升级树推出”作为可招募依据，也不在这里直接生成兵种。
    /// </summary>
    internal static class FormationRecruitBridge
    {
        public static FormationPartyPlan FindPlanForHero(string leaderHeroId)
        {
            if (string.IsNullOrEmpty(leaderHeroId) || FormationStore.Corrupt) return null;
            foreach (var p in FormationStore.Data.Parties)
                if (p != null && p.LeaderHeroId == leaderHeroId) return p;
            return null;
        }

        public static bool IsUnified(FormationPartyPlan plan)
        {
            return plan != null && !FormationService.ShouldUseLegacyRecruitRules(plan)
                && plan.Slots != null && plan.Slots.Count > 0;
        }

        public static bool ShouldSkipTrim(SquireInfo info)
        {
            if (info == null) return false;
            return IsUnified(FindPlanForHero(info.HeroStringId));
        }

        public static bool IsUnifiedFor(SquireInfo info)
        {
            return info != null && IsUnified(FindPlanForHero(info.HeroStringId));
        }

        /// <summary>统一编制下是否还有兵种配额缺口（不判断世界/村庄里当下有没有志愿者；实际村池由真实招募内核判断）。</summary>
        public static bool HasPotentialRecruitGap(SquireInfo info, MobileParty mp, int autoRecruitTarget)
        {
            try
            {
                var plan = info != null ? FindPlanForHero(info.HeroStringId) : null;
                if (!IsUnified(plan)) return true;
                if (mp == null || autoRecruitTarget <= 0) return false;
                List<string> slotTroopIds; int[] gaps; string error;
                if (!TryBuildUnifiedBatch(mp, plan, autoRecruitTarget, out slotTroopIds, out gaps, out error)) return true;
                for (int i = 0; i < gaps.Length; i++) if (gaps[i] > 0) return true;
                return false;
            }
            catch { return true; }
        }

        /// <summary>
        /// 供 SquirePartyBrain 的产地圈选择使用新编制目标；旧规则阶段返回 null。
        /// 给了队伍与自动募兵目标人数时，按完整目标配额只返回当前仍有正缺口的目标行（整编在途中改变缺口后，
        /// 自动募兵不再继续为已填满的兵种树去更远的村）；无法计算时回退全部模板目标。
        /// </summary>
        public static List<KeyValuePair<string, int>> GetAutoRecruitPrefs(SquireInfo info, MobileParty mp = null, int autoRecruitTarget = 0)
        {
            if (info == null) return null;
            var plan = FindPlanForHero(info.HeroStringId);
            if (!IsUnified(plan)) return null;
            var result = new List<KeyValuePair<string, int>>();
            if (mp != null && autoRecruitTarget > 0)
            {
                try
                {
                    List<string> slotTroopIds; int[] gaps; string error;
                    if (TryBuildUnifiedBatch(mp, plan, autoRecruitTarget, out slotTroopIds, out gaps, out error))
                    {
                        var normalized = FormationEngine.NormalizeSlots(plan.Slots);
                        for (int i = 0; i < normalized.Count && i < gaps.Length; i++)
                        {
                            var s = normalized[i];
                            if (s == null || string.IsNullOrEmpty(s.TroopId) || gaps[i] <= 0) continue;
                            result.Add(new KeyValuePair<string, int>(s.TroopId, s.Weight));
                        }
                        if (result.Count > 0) return result;
                    }
                }
                catch { }
                result.Clear();
            }
            foreach (var s in plan.Slots)
            {
                if (s == null || string.IsNullOrEmpty(s.TroopId)) continue;
                result.Add(new KeyValuePair<string, int>(s.TroopId, s.Weight));
            }
            return result;
        }

        /// <summary>
        /// 按自动募兵目标人数计算各兵种总配额：以 AllocateTargets(slots, autoRecruitTarget) 得到完整目标，
        /// 再减当前名册+在训投影的各行 CurrentFamily，得到各行总缺口。
        /// 每批最多 10 人只作为实际选人上限（由 AssignCandidates 的 maxCount 控制），不再参与比例计算。
        /// 返回 false 时 error 为无法评估/最低人数不足等原因。
        /// </summary>
        internal static bool TryBuildUnifiedBatch(MobileParty mp, FormationPartyPlan plan, int autoRecruitTarget,
            out List<string> slotTroopIds, out int[] gaps, out string error)
        {
            slotTroopIds = null; gaps = null; error = null;
            if (mp == null || plan == null || autoRecruitTarget <= 0) { error = "无效自动募兵目标人数"; return false; }
            var snap = FormationService.Snapshot(mp, plan.PartyKey);
            Dictionary<string, int> projected, unavailable;
            // 只有最低人数暂停态下 Training 任务才不推进；AutoEnabled=false 只停止自动评估/新任务，
            // 已有在训任务仍会继续结业，因此自动募兵仍把它们计入未来完成投影，避免重复招募。
            // 最低人数暂停时自动募兵只按当前实际名册规划缺口与选人，不把暂停任务当作即将到队的目标兵。
            bool includeTraining = FormationRules.IsTrainingProgressActive(plan.PausedForMinimum);
            if (!FormationService.BuildProjected(snap, plan, out projected, out unavailable, out error, includeTraining)) return false;
            var slots = FormationEngine.NormalizeSlots(plan.Slots);
            if (slots == null || slots.Count == 0) { error = "编制槽位为空"; return false; }
            var currentRows = FormationEngine.Plan(new FormationPlanInput
            {
                Slots = slots, Counts = projected, Unavailable = unavailable,
                UpgradeTargets = FormationCatalog.Upgrades, Tiers = FormationCatalog.Tiers,
            });
            bool below;
            var newTargets = FormationEngine.AllocateTargets(slots, autoRecruitTarget, out below);
            if (below) { error = "编制最低人数不足"; return false; }
            slotTroopIds = new List<string>(slots.Count);
            gaps = new int[slots.Count];
            for (int i = 0; i < slots.Count; i++)
            {
                slotTroopIds.Add(slots[i] != null ? (slots[i].TroopId ?? "") : "");
                int family = i < currentRows.Rows.Count ? currentRows.Rows[i].CurrentFamily : 0;
                gaps[i] = Math.Max(0, newTargets[i] - family);
            }
            return true;
        }
    }
}
