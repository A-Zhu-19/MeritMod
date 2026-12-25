using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using MeritMod.Core.Formations;

namespace MeritMod.Core
{
    /// <summary>
    /// 【虚空补兵】唯一内核。结构照抄原生 `RecruitmentCampaignBehavior.CheckRecruiting`（原生 CheckRecruiting）：
    /// ① 资格 ② 人数门槛 ③ 选兵 ④ 付钱 ⑤ 入队 —— 只把 ③ 换成虚空生成、④ 换成「扣到 0」、⑤ 去掉清槽。
    ///
    /// ⚠️ 兵的来源与村子无关：不读 `VolunteerTypes`、不清槽、不看关系。
    /// ⚠️ 建档位置统一挂 `clanparty:&lt;队长Id&gt;`（与原生 `OnTroopRecruited` 口径一致），村名只进 origin 文案。
    /// ⚠️ 指令募兵（下单已付清）传 `paidByJob = true`，执行期不扣钱；自动募兵/每日兜底传 false，逐兵扣到 0 为止。
    /// </summary>
    internal static class SquireVirtualRecruit
    {
        /// <summary>单批上限（每村每次最多补几个）</summary>
        internal const int BatchCap = 10;

        private const string LogTag = "募兵";

        /// <summary>树键 → 该树 Tier 最大的兵（虚空补兵给「链顶」，不是树根）。兵种定义全局一致，跨战役可复用。</summary>
        private static readonly Dictionary<string, CharacterObject> _topOfTree =
            new Dictionary<string, CharacterObject>(StringComparer.Ordinal);

        /// <summary>原生招募单价口径：buyer 传 null（不吃 perk）。报价 / 内核 / 巡检三处共用。</summary>
        internal static int UnitPrice(CharacterObject troop)
        {
            try
            {
                if (troop == null) return 0;
                if (Campaign.Current == null || Campaign.Current.Models == null) return 0;
                return Campaign.Current.Models.PartyWageModel
                    .GetTroopRecruitmentCost(troop, null).RoundedResultNumber;
            }
            catch { return 0; }
        }

        /// <summary>虚空补兵唯一出口。返回实际补了几人（0 = 没补）。</summary>
        internal static int TryFill(MobileParty party, SquireInfo info, int want,
            CharacterObject forcedTroop, bool paidByJob, string trigger, string placeName)
        {
            try
            {
                if (party == null || info == null || !party.IsActive) return 0;
                if (want <= 0) return 0;
                if (!MeritModSettings.SquireSystemOn) return 0;

                Hero leader = party.LeaderHero;
                if (leader == null || leader.IsDead) return 0;
                if (!SquireManager.IsSquire(leader)) return 0;
                if (party.MapEvent != null || party.SiegeEvent != null) return 0;
                // ⚠️ 军团内照样补兵：这里不加 Army 闸（原 TryAutoRecruit 只排战斗/围城；
                //    加了军团闸会让侍从在军团里静默停工，而返回 0 会被上游记成「无兵员」误导排查）。

                // ② 人数门槛（照抄原生 (人数+0.5)/上限 ≤ 1 的等价判断）
                int limit = party.Party.PartySizeLimit;
                int current = party.Party.NumberOfAllMembers;
                int room = limit - current;
                if (room <= 0) return 0;

                int n = want;
                if (n > BatchCap) n = BatchCap;
                if (n > room) n = room;
                if (n <= 0) return 0;

                // ③ 统一编制：首次保存新配置后按编制配额分兵种招募；任务指定兵种与已付款任务仍走原逻辑。
                if (forcedTroop == null && !paidByJob)
                {
                    bool handledByFormation;
                    int formationAdded = FormationRecruitBridge.TryAutoFill(party, info, n, trigger, placeName, out handledByFormation);
                    if (handledByFormation) return formationAdded;
                }
                // ③ 选兵：任务指定兵种优先；否则虚空生成
                CharacterObject troop = forcedTroop != null ? forcedTroop : PickTroop(info, party);
                if (troop == null) return 0;

                // ⑤ 入队 + 建档（不清槽）。⚠️ 先加兵、后扣钱：加兵失败就一分不扣。
                party.AddElementToMemberRoster(troop, n);
                string origin = string.IsNullOrEmpty(placeName) ? "募兵" : ("募兵（" + placeName + "）");
                try
                {
                    MeritDataManager.AddTroops(troop.StringId, n, MeritDataManager.GetClanPartyLocationId(leader),
                        origin, MeritDataManager.GetCurrentDay());
                }
                catch (Exception aex) { MeritModSubModule.LogError("虚空补兵：建档异常", aex); }

                // ④ 付钱：paidByJob（指令下单已付清）⇒ 不扣；否则每补一个扣一次单价。
                //    `GiveGoldAction` 内部按 min(金库, 金额) clamp ⇒ 天然「扣到 0 为止」，不产生负债、不记账。
                //    `paid` 记**实扣**（补前金库 − 补后金库），日志不写理论值，免得验收时按日志核金库对不上。
                int unit = UnitPrice(troop);
                int paid = 0;
                if (!paidByJob && unit > 0)
                {
                    for (int i = 0; i < n; i++)
                    {
                        int before = leader.Gold;
                        try { GiveGoldAction.ApplyBetweenCharacters(leader, null, unit, true); }
                        catch (Exception gex)
                        {
                            try { MeritModSubModule.LogError("虚空补兵：扣款异常", gex); } catch { }
                            break;
                        }
                        paid += before - leader.Gold;
                    }
                }

                MeritDebug.LogPermanent(LogTag, paidByJob
                    ? string.Format("[募兵] 虚空补兵 {0} 在 {1} 补 {2} 人（{3}）｜下单已付，执行期不扣钱｜{4}",
                        leader.Name != null ? leader.Name.ToString() : leader.StringId,
                        string.IsNullOrEmpty(placeName) ? "野外" : placeName, n,
                        troop.Name != null ? troop.Name.ToString() : troop.StringId, trigger)
                    : string.Format("[募兵] 虚空补兵 {0} 在 {1} 补 {2} 人（{3}）× {4} = 实扣 {5}｜金库 {6}｜{7}",
                        leader.Name != null ? leader.Name.ToString() : leader.StringId,
                        string.IsNullOrEmpty(placeName) ? "野外" : placeName, n,
                        troop.Name != null ? troop.Name.ToString() : troop.StringId,
                        unit, paid, leader.Gold, trigger));
                return n;
            }
            catch (Exception ex)
            {
                try { MeritModSubModule.LogError("SquireVirtualRecruit.TryFill异常", ex); } catch { }
                return 0;
            }
        }

        /// <summary>
        /// 选兵：偏好表按「持有 ÷ 权重」最小的树 → 该树链顶；无偏好 ⇒ 队长文化 `BasicTroop`。
        /// ⚠️ 偏好表存的键是**兵种 id**，这里统一折成**树键**再统计（旧巡检「兵种 id / 树键」两套键是 bug）。
        /// </summary>
        internal static CharacterObject PickTroop(SquireInfo info, MobileParty party)
        {
            try
            {
                if (info == null || party == null) return null;
                List<KeyValuePair<string, int>> prefs = SquireRecruitPrefStore.Get(info.HeroStringId);
                if (prefs != null && prefs.Count > 0)
                {
                    var treeWeight = new Dictionary<string, int>(StringComparer.Ordinal);
                    var order = new List<string>();
                    for (int i = 0; i < prefs.Count; i++)
                    {
                        string id = prefs[i].Key;
                        if (string.IsNullOrEmpty(id)) continue;
                        CharacterObject t = FindTroopById(id);
                        if (t == null) continue;
                        string key = TreeKeyOf(t);
                        if (string.IsNullOrEmpty(key)) continue;
                        if (!treeWeight.ContainsKey(key))
                        {
                            treeWeight[key] = SquireRecruitPrefStore.ClampWeight(prefs[i].Value);
                            order.Add(key);
                        }
                    }

                    if (order.Count > 0)
                    {
                        var held = new Dictionary<string, int>(StringComparer.Ordinal);
                        for (int i = 0; i < order.Count; i++) held[order[i]] = 0;
                        foreach (TroopRosterElement el in party.MemberRoster.GetTroopRoster())
                        {
                            if (el.Character == null) continue;
                            string k = TreeKeyOf(el.Character);
                            if (!string.IsNullOrEmpty(k) && held.ContainsKey(k)) held[k] += el.Number;
                        }

                        string bestKey = null;
                        float bestRatio = float.MaxValue;
                        for (int i = 0; i < order.Count; i++)
                        {
                            string k = order[i];
                            int w = treeWeight[k];
                            float ratio = (float)held[k] / (float)(w > 0 ? w : 1);
                            if (ratio < bestRatio) { bestRatio = ratio; bestKey = k; }
                        }
                        if (!string.IsNullOrEmpty(bestKey))
                        {
                            CharacterObject top = TopOfTree(bestKey);
                            if (top != null) return top;
                        }
                    }
                }

                // 无偏好 / 偏好全部失效 ⇒ 队长文化的基础兵
                Hero leader = party.LeaderHero;
                if (leader != null && leader.Culture != null) return leader.Culture.BasicTroop;
                return null;
            }
            catch { return null; }
        }

        /// <summary>兵种的升级树键 = `GetTreeIds` 的第一片叶子（与偏好面板同口径）。</summary>
        internal static string TreeKeyOf(CharacterObject troop)
        {
            try
            {
                if (troop == null) return null;
                string[] ids = MeritDataManager.GetTreeIds(troop.StringId);
                return ids != null && ids.Length > 0 ? ids[0] : null;
            }
            catch { return null; }
        }

        /// <summary>树键 → 该树 Tier 最大的兵（带缓存）。</summary>
        internal static CharacterObject TopOfTree(string treeKey)
        {
            try
            {
                if (string.IsNullOrEmpty(treeKey)) return null;
                CharacterObject cached;
                if (_topOfTree.TryGetValue(treeKey, out cached)) return cached;

                CharacterObject best = null;
                int bestTier = -1;
                foreach (CharacterObject c in CharacterObject.All)
                {
                    if (c == null || c.IsHero) continue;
                    string[] ids;
                    try { ids = MeritDataManager.GetTreeIds(c.StringId); } catch { continue; }
                    if (ids == null || ids.Length == 0) continue;
                    bool same = false;
                    for (int i = 0; i < ids.Length; i++)
                    {
                        if (!string.IsNullOrEmpty(ids[i]) && ids[i] == treeKey) { same = true; break; }
                    }
                    if (!same) continue;
                    int tier = 0;
                    try { tier = c.Tier; } catch { continue; }
                    if (tier > bestTier) { bestTier = tier; best = c; }
                }
                _topOfTree[treeKey] = best;
                return best;
            }
            catch { return null; }
        }

        private static CharacterObject FindTroopById(string troopId)
        {
            try
            {
                if (string.IsNullOrEmpty(troopId)) return null;
                return Game.Current.ObjectManager.GetObject<CharacterObject>(troopId);
            }
            catch { return null; }
        }
    }
}
