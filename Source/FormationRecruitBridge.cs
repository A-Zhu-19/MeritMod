using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using M = MeritMod.Core.MeritDataManager;

namespace MeritMod.Core.Formations
{
    /// <summary>
    /// 自动募兵与统一编制的接线：
    ///  · 未保存新配置前（LegacySaved=false）继续走旧 SquireRecruitPrefStore + 原选兵算法；
    ///  · 首次保存新配置后，按同一份编制配额分兵种召募（目标兵种为上限），不再走 PickTroop/TopOfTree。
    ///  · 统一编制的队伍跳过 TrimToRatio（裁遣散），旧任务交付保留。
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

        private static HashSet<string> GetRecruitableIds(SquireInfo info)
        {
            try
            {
                if (info == null) return null;
                SquireRecruitSourcePool.Stats stats;
                var pool = SquireRecruitSourcePool.Build(info, false, out stats);
                return pool != null ? pool.RealSourceIds : null;
            }
            catch { return null; }
        }

        /// <summary>
        /// 目标兵种本身可招就招目标；暂不可招时在真正可招募的前置兵里选能沿升级到目标、阶级最高的那个。
        /// 不把仅可整编的兵种当成可自动招募兵种。
        /// </summary>
        private static CharacterObject ChooseRecruitTroop(SquireInfo info, string targetId, HashSet<string> recruitable)
        {
            try
            {
                var target = FormationCatalog.Find(targetId);
                if (target == null || !FormationCatalog.IsValid(target)) return null;
                if (recruitable == null) return target;
                if (recruitable.Contains(targetId)) return target;
                CharacterObject best = null; int bestTier = -1;
                foreach (var id in FormationCatalog.Upgrades.Keys)
                {
                    if (string.IsNullOrEmpty(id) || !recruitable.Contains(id)) continue;
                    if (!FormationCatalog.Reachable(id, targetId)) continue;
                    var c = FormationCatalog.Find(id);
                    if (c == null || !FormationCatalog.IsValid(c)) continue;
                    int tier;
                    if (!FormationCatalog.Tiers.TryGetValue(id, out tier)) tier = 0;
                    if (tier > bestTier) { best = c; bestTier = tier; }
                }
                return best;
            }
            catch { return null; }
        }

        /// <summary>统一编制下是否还有可招募的缺口（按本批最多 upTo 人计算新配额）。非统一编制返回 true（不拦截旧逻辑）。</summary>
        public static bool HasPotentialRecruitGap(SquireInfo info, MobileParty mp, int upTo)
        {
            try
            {
                var plan = info != null ? FindPlanForHero(info.HeroStringId) : null;
                if (!IsUnified(plan)) return true;
                if (mp == null || upTo <= 0) return false;
                var snap = FormationService.Snapshot(mp, plan.PartyKey);
                Dictionary<string, int> projected, unavailable; string error;
                if (!FormationService.BuildProjected(snap, plan, out projected, out unavailable, out error)) return true;
                var slots = FormationEngine.NormalizeSlots(plan.Slots);
                var curRows = FormationEngine.Plan(new FormationPlanInput
                {
                    Slots = slots, Counts = projected, Unavailable = unavailable,
                    UpgradeTargets = FormationCatalog.Upgrades, Tiers = FormationCatalog.Tiers,
                });
                bool below;
                var newTargets = FormationEngine.AllocateTargets(slots, curRows.Total + upTo, out below);
                if (below) return true;
                var recruitable = GetRecruitableIds(info);
                for (int i = 0; i < slots.Count; i++)
                {
                    int family = i < curRows.Rows.Count ? curRows.Rows[i].CurrentFamily : 0;
                    if (newTargets[i] > family)
                    {
                        var troop = ChooseRecruitTroop(info, slots[i].TroopId, recruitable);
                        if (troop != null) return true;
                    }
                }
                return false;
            }
            catch { return true; }
        }

        /// <summary>供 SquirePartyBrain 的产地圈选择使用新编制目标；旧规则阶段返回 null。</summary>
        public static List<KeyValuePair<string, int>> GetAutoRecruitPrefs(SquireInfo info)
        {
            if (info == null) return null;
            var plan = FindPlanForHero(info.HeroStringId);
            if (!IsUnified(plan)) return null;
            var result = new List<KeyValuePair<string, int>>();
            foreach (var s in plan.Slots)
            {
                if (s == null || string.IsNullOrEmpty(s.TroopId)) continue;
                result.Add(new KeyValuePair<string, int>(s.TroopId, s.Weight));
            }
            return result;
        }

        /// <summary>handled=false 表示不归统一编制管（旧权重/无模板/未迁移），调用方继续原逻辑。</summary>
        public static int TryAutoFill(MobileParty mp, SquireInfo info, int want, string trigger, string placeName, out bool handled)
        {
            handled = false;
            try
            {
                var plan = FindPlanForHero(info != null ? info.HeroStringId : null);
                if (!IsUnified(plan)) return 0;
                handled = true;
                if (mp == null || info == null || !mp.IsActive || want <= 0) return 0;
                if (FormationStore.Corrupt || FormationService.WritesSuspended) return 0;
                var ctx = FormationParties.Resolve(mp);
                if (ctx == null || ctx.Party == null) return 0;
                var leader = mp.LeaderHero;
                if (leader == null || leader.IsDead || !SquireManager.IsSquire(leader)) return 0;
                if (mp.MapEvent != null || mp.SiegeEvent != null) return 0;
                int limit = mp.Party.PartySizeLimit;
                int current = mp.Party.NumberOfAllMembers;
                int room = Math.Min(want, Math.Max(0, limit - current));
                if (room <= 0) return 0;
                var snap = FormationService.Snapshot(mp, plan.PartyKey);
                Dictionary<string, int> projected, unavailable; string error;
                if (!FormationService.BuildProjected(snap, plan, out projected, out unavailable, out error))
                {
                    FormationService.Log("[募兵] 编制募兵跳过：" + error);
                    return 0;
                }
                var slots = FormationEngine.NormalizeSlots(plan.Slots);
                var currentRows = FormationEngine.Plan(new FormationPlanInput
                {
                    Slots = slots, Counts = projected, Unavailable = unavailable,
                    UpgradeTargets = FormationCatalog.Upgrades, Tiers = FormationCatalog.Tiers,
                });
                bool below;
                var newTargets = FormationEngine.AllocateTargets(slots, currentRows.Total + room, out below);
                if (below) return 0;
                var gaps = new int[slots.Count];
                int gapSum = 0;
                for (int i = 0; i < slots.Count; i++)
                {
                    int family = i < currentRows.Rows.Count ? currentRows.Rows[i].CurrentFamily : 0;
                    gaps[i] = Math.Max(0, newTargets[i] - family);
                    gapSum += gaps[i];
                }
                if (gapSum <= 0) return 0;
                int seats = Math.Min(room, gapSum);
                // 每次给剩余缺口最大的一行一席（同分按模板顺序）——同批不会整批只招同一种兵。
                var take = new int[slots.Count];
                for (int s = 0; s < seats; s++)
                {
                    int best = -1, bestGap = 0;
                    for (int i = 0; i < slots.Count; i++)
                    {
                        int left = gaps[i] - take[i];
                        if (left > bestGap) { bestGap = left; best = i; }
                    }
                    if (best < 0) break;
                    take[best]++;
                }
                int totalAdded = 0;
                var recruitables = GetRecruitableIds(info);
                for (int i = 0; i < slots.Count; i++)
                {
                    if (take[i] <= 0) continue;
                    var troop = ChooseRecruitTroop(info, slots[i].TroopId, recruitables);
                    if (troop == null || !FormationCatalog.IsValid(troop))
                    {
                        FormationService.Log("[募兵] 编制募兵跳过无法招募的兵种：" + slots[i].TroopId);
                        continue;
                    }
                    int n = take[i];
                    mp.AddElementToMemberRoster(troop, n);
                    string origin = string.IsNullOrEmpty(placeName) ? "募兵" : ("募兵（" + placeName + "）");
                    try
                    {
                        M.AddTroops(troop.StringId, n, M.GetClanPartyLocationId(leader), origin, M.GetCurrentDay());
                    }
                    catch (Exception aex) { try { MeritModSubModule.LogError("编制募兵：建档异常", aex); } catch { } }
                    int unit = SquireVirtualRecruit.UnitPrice(troop);
                    int paid = 0;
                    if (unit > 0)
                    {
                        for (int k = 0; k < n; k++)
                        {
                            int before = leader.Gold;
                            try { GiveGoldAction.ApplyBetweenCharacters(leader, null, unit, true); }
                            catch (Exception gex) { try { MeritModSubModule.LogError("编制募兵：扣款异常", gex); } catch { } break; }
                            paid += before - leader.Gold;
                        }
                    }
                    totalAdded += n;
                    FormationService.Log(string.Format("[募兵] 编制募兵 {0} 在 {1} 补 {2} 人（{3}）× {4} = 实扣 {5}｜金库 {6}｜{7}",
                        leader.Name != null ? leader.Name.ToString() : leader.StringId,
                        string.IsNullOrEmpty(placeName) ? "野外" : placeName, n,
                        troop.Name != null ? troop.Name.ToString() : troop.StringId, unit, paid, leader.Gold, trigger));
                }
                return totalAdded;
            }
            catch (Exception ex)
            {
                try { MeritModSubModule.LogError("FormationRecruitBridge.TryAutoFill异常", ex); } catch { }
                return 0;
            }
        }
    }
}
