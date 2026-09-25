using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.AgentOrigins;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace MeritMod.Core
{
    /// <summary>
    /// 【老兵身份层】把"战场上的某个 Agent"绑到"档案里的某位老兵"。
    ///
    /// ⚠️⚠️ **为什么必须新做这一层**（反编译 + 现有代码实证）：
    ///   本项目**从来没有** Agent ↔ 档案的对应关系 —— 采集侧只按兵种聚合（`MeritMissionBehavior` 用
    ///   `agent.Character.StringId` 当 troopId 存计数），结算侧才在池子里**随机撒**战果
    ///   （`MeritDataManager.ProcessKillsRealistic`：`Veterans.Where(IsAlive && !IsPromoted && TroopId==x && LocationId==y)`
    ///   然后 `_rng.Next(pool.Count)`）。⇒ "战场上第 3 个巴旦木精锐弓手是谁"在系统里没有答案。
    ///   头衔的**头顶标记**与**光环 buff** 都要先认出"这个兵是老兵"，因此本类是第一块地基。
    ///
    /// 【口径（与结算池完全一致，勿另立标准）】池子判据照抄 `MeritDataManager.ProcessKillsRealistic`：
    ///   `IsAlive && !IsPromoted && TroopId == troopId && LocationId == MeritDataManager.PlayerPartyLocation`，
    ///   并按 **战功降序** 取 ⇒ "高战功老兵优先在场上"，可解释、可日志。
    ///
    /// 【生命周期】每场战斗建一次（`Mission` 实例作标记）；`OnAgentRemoved` 即时摘除单个；
    ///   战后由 `MeritTitleAuraBehavior` 统一 `Clear()`。**绝不跨场复用**（Agent 是每场新实例）。
    /// </summary>
    public static class MeritVeteranBinder
    {
        /// <summary>Agent → 老兵档案（每场战斗一份）</summary>
        private static readonly Dictionary<Agent, VeteranRecord> _bound = new Dictionary<Agent, VeteranRecord>();

        /// <summary>集合版本号：绑定表任何变化都 +1（供名牌 provider 判断要不要重建标记，避免每帧比对）</summary>
        private static int _version;

        /// <summary>本表是为哪个 Mission 建的（Mission 实例变了 ⇒ 重建，天然支持连打两场）</summary>
        private static Mission _builtFor;

        /// <summary>只读遍历用（不要改它）</summary>
        public static Dictionary<Agent, VeteranRecord> Pairs
        {
            get { return _bound; }
        }

        public static int Count
        {
            get { return _bound.Count; }
        }

        public static int Version
        {
            get { return _version; }
        }

        /// <summary>清空（战后 / 卸载时调；幂等）</summary>
        public static void Clear()
        {
            try
            {
                if (_bound.Count > 0)
                {
                    MeritDebug.Log("头衔", string.Format("[头衔] 身份层已清空（本场绑定过 {0} 名）", _bound.Count));
                }
                _bound.Clear();
                _builtFor = null;
                _version++;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("老兵身份层：清空异常", ex);
            }
        }

        /// <summary>单个 Agent 阵亡/移除时即时摘除（避免留下悬挂引用与陈旧标记）</summary>
        public static void RemoveAgent(Agent agent)
        {
            try
            {
                if (agent == null) return;
                if (_bound.Remove(agent)) _version++;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("老兵身份层：摘除异常", ex);
            }
        }

        public static bool TryGet(Agent agent, out VeteranRecord record)
        {
            record = null;
            if (agent == null) return false;
            return _bound.TryGetValue(agent, out record);
        }

        public static bool IsBoundVeteran(Agent agent)
        {
            return agent != null && _bound.ContainsKey(agent);
        }

        /// <summary>
        /// 幂等建立本场绑定表。**可以在任何时机调用**（名牌 provider 的 CreateMarkers、光环行为的首个 tick 都会调），
        /// 因为 `OnBehaviorInitialize` 太早（那时 Agent 还没生成）。
        /// </summary>
        /// <returns>是否绑上了至少一名老兵</returns>
        public static bool EnsureBuilt()
        {
            try
            {
                Mission mission = Mission.Current;
                if (mission == null) return false;

                // 同一场只建一次（Mission 实例变了 = 新的一场 ⇒ 重建）
                if (_builtFor == mission) return _bound.Count > 0;

                _bound.Clear();
                _builtFor = mission;
                _version++;

                // 只在战斗/部署里做（村庄、酒馆、藏身处这类场景没有"老兵上阵"可言）
                if (mission.Mode != MissionMode.Battle && mission.Mode != MissionMode.Deployment)
                    return false;

                MeritMod.MeritModSettings cfg = MeritMod.MeritModSettings.Instance;
                if (cfg != null && !cfg.MeritTitleSystemEnabled) return false;

                int cap = cfg != null ? cfg.MeritTitleMaxVeteransPerBattle : 10;
                if (cap <= 0) return false;
                if (cap > 50) cap = 50;   // 硬上限：标记与光环都要控量，别让玩家把整队都标满

                List<VeteranRecord> all = MeritDataManager.Veterans;
                if (all == null || all.Count == 0) return false;

                // ① 收集场上**玩家主队**的普通兵 Agent，按兵种分组
                //    ⚠️ Origin 有两种实现（单一部队 / 战斗编队），判据照抄 MeritMissionBehavior.GetTrackedPartyKey
                Dictionary<string, List<Agent>> byTroop = new Dictionary<string, List<Agent>>();
                var agents = mission.Agents;
                for (int i = 0; i < agents.Count; i++)
                {
                    Agent a = agents[i];
                    if (a == null || !a.IsActive() || !a.IsHuman) continue;
                    if (a.Character == null || a.Character.IsHero) continue;     // 英雄有自己的档案体系，不走这里
                    if (GetPlayerPartyKey(a) != MeritDataManager.PlayerPartyLocation) continue;

                    string troopId = a.Character.StringId;
                    if (string.IsNullOrEmpty(troopId)) continue;

                    List<Agent> list;
                    if (!byTroop.TryGetValue(troopId, out list))
                    {
                        list = new List<Agent>();
                        byTroop[troopId] = list;
                    }
                    list.Add(a);
                }
                if (byTroop.Count == 0)
                {
                    MeritDebug.Log("头衔", "[头衔] 本场没有属于玩家主队的普通兵 Agent，身份层为空");
                    return false;
                }

                // ② 每个兵种按战功降序取（与结算池同序），最多 cap 名
                int boundTotal = 0;
                List<string> picked = new List<string>();
                foreach (KeyValuePair<string, List<Agent>> kv in byTroop)
                {
                    if (boundTotal >= cap) break;

                    string troopId = kv.Key;
                    List<VeteranRecord> pool = all
                        .Where(v => v != null && v.IsAlive && !v.IsPromoted
                                    && v.TroopId == troopId
                                    && v.LocationId == MeritDataManager.PlayerPartyLocation)
                        .OrderByDescending(v => v.MeritScore)
                        .ThenByDescending(v => v.TotalKills)
                        .ToList();
                    if (pool.Count == 0) continue;

                    int take = pool.Count;
                    if (take > kv.Value.Count) take = kv.Value.Count;
                    if (take > cap - boundTotal) take = cap - boundTotal;
                    if (take <= 0) continue;

                    for (int i = 0; i < take; i++)
                    {
                        _bound[kv.Value[i]] = pool[i];
                        boundTotal++;

                        // 日志给人的看：头衔 + 称号/角色名 + 中文兵种名（而不是内部 id）
                        if (picked.Count < 12) picked.Add(MeritTitleService.DescribeVeteran(pool[i]));
                    }
                }

                _version++;
                if (boundTotal <= 0)
                {
                    MeritDebug.Log("头衔", string.Format(
                        "[头衔] 本场没认出老兵：场上主队有 {0} 个兵种，但档案里没有能对上的（在役、未晋升、位置=player_party）",
                        byTroop.Count));
                    return false;
                }

                MeritDebug.Log("头衔", string.Format(
                    "[头衔] 本场认出 {0} 位老兵（上限 {1}）：{2}{3}",
                    boundTotal, cap, string.Join("、", picked.ToArray()),
                    picked.Count < boundTotal ? "…" : ""));
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("老兵身份层：建立异常", ex);
                return false;
            }
        }

        /// <summary>
        /// 取 Agent 所属的"可追踪部队位置键"：玩家主队 = `player_party`，其余一律 null（本层只认主队）。
        /// ⚠️ 判据与 `MeritMissionBehavior.GetTrackedPartyKey` 完全一致（两种 Origin 都要认，
        ///    玩家方实战常见的是 `PartyGroupAgentOrigin`）。
        /// </summary>
        private static string GetPlayerPartyKey(Agent agent)
        {
            try
            {
                if (agent == null || agent.Origin == null) return null;

                PartyBase pb = null;
                PartyAgentOrigin paOrigin = agent.Origin as PartyAgentOrigin;
                if (paOrigin != null) pb = paOrigin.Party;
                else
                {
                    PartyGroupAgentOrigin pgOrigin = agent.Origin as PartyGroupAgentOrigin;
                    if (pgOrigin != null) pb = pgOrigin.Party;
                }
                if (pb == null) return null;

                MobileParty mp = pb.MobileParty;
                if (mp == null) return null;
                return mp == MobileParty.MainParty ? MeritDataManager.PlayerPartyLocation : null;
            }
            catch
            {
                return null;
            }
        }
    }
}
