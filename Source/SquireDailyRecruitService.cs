using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 【每日巡检补员】每个侍从队每天补一次兵，**最多 10 人／次**，补到接近队伍上限即停。
    /// 口径（维护者定）：只受「募兵开关」和「队伍上限」影响；钱从**侍从金库**按原生档位扣。
    /// ⚠️ 与「募兵指令」互不替代：指令是玩家点名要某个兵、快速补一批；这里是日常托底。
    /// ⚠️ 补进来的兵必须走 `MeritDataManager.AddTroops` 建档，否则履历里是凭空出现。
    /// </summary>
    internal static class SquireDailyRecruitService
    {
        private const string LogTag = "巡检补员";

        /// <summary>每次巡检最多补多少人</summary>
        private const int DailyCap = 10;

        /// <summary>每天调一次（由日 tick 驱动）</summary>
        internal static void DailyTick()
        {
            try
            {
                if (!MeritModSettings.SquireSystemOn) return;
                List<SquireInfo> all = SquireManager.Squires;
                if (all == null) return;
                for (int i = 0; i < all.Count; i++)
                {
                    try { TickOne(all[i]); }
                    catch (Exception one) { MeritModSubModule.LogError("巡检补员：单队异常", one); }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("巡检补员异常", ex);
            }
        }

        private static void TickOne(SquireInfo info)
        {
            if (info == null) return;
            if (!info.AutoRecruit) return;                       // 只看募兵开关

            MobileParty mp = SquireFollowBehavior.GetIndependentParty(info);
            if (mp == null || !mp.IsActive) return;
            Hero leader = mp.LeaderHero;
            if (leader == null || leader.IsDead) return;
            if (mp.MapEvent != null) return;                     // 不在战斗里补

            int limit = 0, current = 0;
            try
            {
                limit = mp.Party.PartySizeLimit;
                current = mp.Party.NumberOfAllMembers;
            }
            catch { return; }

            int room = limit - current;
            if (room <= 0) return;
            int want = room < DailyCap ? room : DailyCap;        // 补到接近上限，但一次最多 10

            CharacterObject troop = PickTroop(info, mp);
            if (troop == null) return;

            int unit = 0;
            try { unit = Campaign.Current.Models.PartyWageModel.GetTroopRecruitmentCost(troop, null).RoundedResultNumber; }
            catch { }

            int canAfford = want;
            if (unit > 0)
            {
                canAfford = leader.Gold / unit;
                if (canAfford > want) canAfford = want;
            }
            if (canAfford <= 0)
            {
                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                    "{0} 的侍从队没钱补员了（每人 {1} 第纳尔，现有 {2}）。",
                    leader.Name != null ? leader.Name.ToString() : leader.StringId, unit, leader.Gold)));
                MeritDebug.Log(LogTag, string.Format("[巡检补员] 缺钱：{0} 现有 {1} < 单价 {2}",
                    leader.Name != null ? leader.Name.ToString() : leader.StringId, leader.Gold, unit));
                return;
            }

            int total = unit * canAfford;
            try
            {
                if (total > 0) GiveGoldAction.ApplyBetweenCharacters(leader, null, total, true);
            }
            catch (Exception gex) { MeritModSubModule.LogError("巡检补员：扣款异常", gex); }

            try
            {
                mp.MemberRoster.AddToCounts(troop, canAfford);
                MeritDataManager.AddTroops(troop.StringId, canAfford, mp.StringId, "侍从巡检补员",
                    MeritDataManager.GetCurrentDay());
            }
            catch (Exception aex) { MeritModSubModule.LogError("巡检补员：加兵/建档异常", aex); }

            MeritDebug.Log(LogTag, string.Format(
                "[巡检补员] {0} 补 {1} 人（{2}）× {3} = {4} 第纳尔｜队内 {5}/{6}",
                leader.Name != null ? leader.Name.ToString() : leader.StringId,
                canAfford, troop.Name != null ? troop.Name.ToString() : troop.StringId, unit, total, current + canAfford, limit));
        }

        /// <summary>
        /// 按玩家设的**比例**挑一个兵种（「已持有 ÷ 权重」最小的那棵树优先）。
        /// 没设偏好 ⇒ 退回该文化的基础兵。
        /// </summary>
        private static CharacterObject PickTroop(SquireInfo info, MobileParty mp)
        {
            try
            {
                List<KeyValuePair<string, int>> prefs = SquireRecruitPrefStore.Get(info.HeroStringId);
                if (prefs == null || prefs.Count == 0)
                {
                    Hero leader = mp != null ? mp.LeaderHero : null;
                    return leader != null && leader.Culture != null ? leader.Culture.BasicTroop : null;
                }

                // 统计队里每个偏好树已持有多少
                var held = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < prefs.Count; i++)
                {
                    if (!string.IsNullOrEmpty(prefs[i].Key)) held[prefs[i].Key] = 0;
                }
                if (held.Count == 0) return null;

                foreach (TroopRosterElement el in mp.MemberRoster.GetTroopRoster())
                {
                    if (el.Character == null) continue;
                    string key = TreeKeyOf(el.Character);
                    if (key != null && held.ContainsKey(key)) held[key] += el.Number;
                }

                // 选「持有 ÷ 权重」最小的树
                string bestKey = null;
                float bestRatio = float.MaxValue;
                for (int i = 0; i < prefs.Count; i++)
                {
                    string key = prefs[i].Key;
                    if (string.IsNullOrEmpty(key) || !held.ContainsKey(key)) continue;
                    int w = SquireRecruitPrefStore.ClampWeight(prefs[i].Value);
                    float ratio = (float)held[key] / (float)(w > 0 ? w : 1);
                    if (ratio < bestRatio) { bestRatio = ratio; bestKey = key; }
                }
                if (bestKey == null) return null;

                return FindTroopByTreeKey(bestKey);
            }
            catch { }
            return null;
        }

        /// <summary>兵种的升级树键（与偏好表同口径：叶子集合里的第一个）</summary>
        private static string TreeKeyOf(CharacterObject troop)
        {
            try
            {
                if (troop == null) return null;
                string[] ids = MeritDataManager.GetTreeIds(troop.StringId);
                return ids != null && ids.Length > 0 ? ids[0] : null;
            }
            catch { }
            return null;
        }

        /// <summary>
        /// 树键 → 该树的代表兵种 = **这条升级链上位阶最高的那个**。
        /// ⚠️ 以前返回「第一个命中的基础兵」，也就是树根（例：具装骑兵那条线返回禁卫新兵），
        ///    玩家要的是链顶的那个，所以必须比 Tier 取最大。
        /// </summary>
        private static CharacterObject FindTroopByTreeKey(string treeKey)
        {
            try
            {
                if (string.IsNullOrEmpty(treeKey)) return null;
                CharacterObject best = null;
                int bestTier = -1;
                foreach (CharacterObject c in CharacterObject.All)
                {
                    if (c == null || !c.IsBasicTroop) continue;
                    if (!string.Equals(TreeKeyOf(c), treeKey, StringComparison.Ordinal)) continue;
                    int tier = 0;
                    try { tier = c.Tier; } catch { continue; }
                    if (tier > bestTier) { bestTier = tier; best = c; }
                }
                return best;
            }
            catch { }
            return null;
        }
    }
}
