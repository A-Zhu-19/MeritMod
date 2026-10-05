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
    ///   战斗职位的**头顶标记**与**光环 buff** 都要先认出"这个兵是老兵"，因此本类是第一块地基。
    ///
    /// 【口径（与结算池完全一致，勿另立标准）】池子判据照抄 `MeritDataManager.ProcessKillsRealistic`：
    ///   `IsAlive && !IsPromoted && TroopId == troopId && LocationId == MeritDataManager.PlayerPartyLocation`，
    ///   并按 **战功降序** 取 ⇒ "高战功老兵优先在场上"，可解释、可日志。
    ///
    /// 【生命周期】每场战斗建一次（`Mission` 实例作标记）；`OnAgentRemoved` 即时摘除单个；
    ///   战后由 `MeritCombatRoleAuraBehavior` 统一 `Clear()`。**绝不跨场复用**（Agent 是每场新实例）。
    ///
    /// ⚠️⚠️ **必须"重试到成功"（2026-09-25 实测踩坑，勿回退）**：
    ///   `Mission.AfterStart` 之后**约 1 秒内 Agent 还没生成**（实测指纹：我们扫的时候场上 0 人，
    ///   引擎 100ms 后才开始 `GetRandomBodyPropertyForTroop::Unique troop index …`）
    ///   ⇒ 第一版写成"建一次就记下 mission、失败也不重试"，结果**整场都认不出老兵**（标记与光环全空）。
    ///   现在：每 1 秒重试一次，直到成功；连续 N 次没进展就停，`NotifyAgentSpawned()`（由行为的
    ///   `OnAgentBuild` 调）会把它唤醒 ⇒ 后续增援/晚生成也能被认出来。
    /// ⚠️ **可增长**：每次重试只绑"还没绑的 Agent + 还没用过的档案"，所以分批生成的部队会陆续被认出，
    ///   不会因为第一次只看见 3 个人就永远只认 3 个。
    /// </summary>
    public static class MeritVeteranBinder
    {
        /// <summary>Agent → 老兵档案（每场战斗一份）</summary>
        private static readonly Dictionary<Agent, VeteranRecord> _bound = new Dictionary<Agent, VeteranRecord>();

        /// <summary>已经用掉的档案（防止同一条档案被绑到两个兵身上）</summary>
        private static readonly HashSet<VeteranRecord> _used = new HashSet<VeteranRecord>();

        /// <summary>集合版本号：绑定表任何变化都 +1（供名牌层判断要不要重建标记，避免每帧比对）</summary>
        private static int _version;

        /// <summary>本表是为哪个 Mission 建的（Mission 实例变了 ⇒ 重建，天然支持连打两场）</summary>
        private static Mission _builtFor;

        /// <summary>重试节流（毫秒）：Agent 生成前的那几秒**必须**反复试，但不能每帧扫全场</summary>
        private const int RetryIntervalMs = 1000;

        /// <summary>连续几次"一点都没认出来"就停止扫描（有兵生成时会被 `NotifyAgentSpawned` 唤醒）</summary>
        private const int MaxIdleAttempts = 3;

        private static int _lastAttemptTick;
        private static int _idleAttempts;
        private static bool _loggedNoAgents;
        private static bool _loggedSanityCap;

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

        /// <summary>有新的 Agent 生成（由行为的 `OnAgentBuild` 调）⇒ 允许再扫一轮</summary>
        public static void NotifyAgentSpawned()
        {
            _idleAttempts = 0;
            _lastAttemptTick = 0;
        }

        /// <summary>清空（战后 / 卸载时调；幂等）</summary>
        public static void Clear()
        {
            try
            {
                if (_bound.Count > 0)
                {
                    MeritDebug.Log("职位", string.Format("[职位] 身份层已清空（本场认出过 {0} 位老兵）", _bound.Count));
                }
                _bound.Clear();
                _used.Clear();
                _builtFor = null;
                _idleAttempts = 0;
                _lastAttemptTick = 0;
                _loggedNoAgents = false;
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

                // Mission 实例变了 = 新的一场 ⇒ 全部重置（天然支持连打两场）
                if (_builtFor != mission)
                {
                    _bound.Clear();
                    _used.Clear();
                    _builtFor = mission;
                    _idleAttempts = 0;
                    _lastAttemptTick = 0;
                    _loggedNoAgents = false;
                    _version++;
                }

                // 已经稳定了（连续几次没进展）⇒ 不再扫；有兵生成时 `NotifyAgentSpawned` 会唤醒
                if (_idleAttempts >= MaxIdleAttempts) return _bound.Count > 0;

                // 重试节流：Agent 生成前那几秒要反复试，但不能每帧扫全场
                int now = Environment.TickCount;
                if (_lastAttemptTick != 0 && (now - _lastAttemptTick) < RetryIntervalMs)
                    return _bound.Count > 0;
                _lastAttemptTick = now;

                // 只在战斗/部署里做（村庄、酒馆、藏身处这类场景没有"老兵上阵"可言）
                if (mission.Mode != MissionMode.Battle && mission.Mode != MissionMode.Deployment)
                {
                    _idleAttempts++;
                    return _bound.Count > 0;
                }

                MeritMod.MeritModSettings cfg = MeritMod.MeritModSettings.Instance;
                if (cfg != null && !cfg.MeritCombatRoleSystemEnabled)
                {
                    _idleAttempts++;
                    return _bound.Count > 0;
                }

                // ⭐ 2026-09-26 维护者拍板：「**老兵可以有无数个**」⇒ 这里不再有"每场最多标记的老兵数"上限，
                //    场上**认得出多少就绑多少**（原来的 MCM 选项已删）。只留一条**保险丝**防极端情况：
                const int SanityMaxBound = 400;

                List<VeteranRecord> all = MeritDataManager.Veterans;
                if (all == null || all.Count == 0)
                {
                    _idleAttempts++;
                    return _bound.Count > 0;
                }

                int before = _bound.Count;
                int fieldSoldiers = 0;   // 场上我方普通兵 Agent 总数（日志用：说清"筛掉了多少还没到老兵门槛的兵"）

                // ① 收集场上**玩家主队**、且**还没绑过**的普通兵 Agent，按兵种分组
                //    ⚠️ Origin 有两种实现（单一部队 / 战斗编队），判据照抄 MeritMissionBehavior.GetTrackedPartyKey
                Dictionary<string, List<Agent>> byTroop = new Dictionary<string, List<Agent>>();
                // ⭐ 英雄 Agent（= 我们自己的侍从/英雄）：单独收一份，供下面"继承战斗职位的侍从"分支认人（2026-09-26 维护者拍板）
                Dictionary<string, Agent> heroAgents = new Dictionary<string, Agent>();
                var agents = mission.Agents;
                for (int i = 0; i < agents.Count; i++)
                {
                    Agent a = agents[i];
                    if (a == null || !a.IsActive() || !a.IsHuman) continue;
                    // 英雄不进普通兵那条路（他没有"兵种池"），但**要收进 heroAgents**：侍从继承的战斗职位靠他落地
                    if (a.Character != null && a.Character.IsHero)
                    {
                        if (!_bound.ContainsKey(a))
                        {
                            string hid = a.Character.StringId;
                            if (!string.IsNullOrEmpty(hid)) heroAgents[hid] = a;
                            try
                            {
                                // ⚠️ `HeroObject` 在 `CharacterObject` 上（`BasicCharacterObject` 没有）⇒ 必须先转
                                TaleWorlds.CampaignSystem.CharacterObject co = a.Character as TaleWorlds.CampaignSystem.CharacterObject;
                                TaleWorlds.CampaignSystem.Hero hh = co != null ? co.HeroObject : null;
                                if (hh != null && !string.IsNullOrEmpty(hh.StringId)) heroAgents[hh.StringId] = a;
                            }
                            catch { }
                        }
                        continue;
                    }
                    if (a.Character == null) continue;
                    if (_bound.ContainsKey(a)) continue;                        // 已经认过了（支持分批生成）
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
                    fieldSoldiers++;
                }

                if (byTroop.Count == 0 && heroAgents.Count == 0)
                {
                    // ⚠️ 只报一次：Agent 生成前的那几秒会连续走到这里，逐秒刷屏会把日志埋掉
                    if (!_loggedNoAgents && _bound.Count == 0)
                    {
                        _loggedNoAgents = true;
                        MeritDebug.Log("职位", "[职位] 场上暂时还没有我方普通兵（Agent 可能还在生成），1 秒后自动重试…");
                    }
                    _idleAttempts++;
                    return _bound.Count > 0;
                }

                // ② 每个兵种按战功降序取（与结算池同序）—— **数量不限**，只有保险丝 SanityMaxBound
                int newly = 0;
                List<string> picked = new List<string>();
                foreach (KeyValuePair<string, List<Agent>> kv in byTroop)
                {
                    if (before + newly >= SanityMaxBound) break;   // 保险丝（正常永不触发）

                    string troopId = kv.Key;
                    // ⭐⭐ 2026-09-27 修（维护者报「所有士兵头上都有绿色圈」）：
                    //    本层的判据是**照抄结算池**（`IsAlive && !IsPromoted && TroopId == x && LocationId == player_party`）的，
                    //    但结算池的口径是「**全士兵建档**」（每个兵都有档案、战后按兵种随机撒战果）⇒ 直接拿来当"谁是老兵"用，
                    //    结果就是**主队里每个兵都被认成老兵**、人人头上一个绿点。
                    //    ⇒ 标记/光环要的是「**老兵**（`IsVeteran` = 战功 ≥ 1000）**或持有职位者**」：
                    //      · 老兵 ⇒ 绿点；· 持有职位 ⇒ 金点（有衔的老兵/侍从就算战功不到 1000 也必须绑，否则任命对他就静默失效）。
                    List<VeteranRecord> pool = all
                        .Where(v => v != null && v.IsAlive && !v.IsPromoted
                                    && (v.IsVeteran || !string.IsNullOrEmpty(v.TitleKindId))
                                    && v.TroopId == troopId
                                    && v.LocationId == MeritDataManager.PlayerPartyLocation
                                    && !_used.Contains(v))          // 同一条档案不会绑到两个兵身上
                        .OrderByDescending(v => v.MeritScore)
                        .ThenByDescending(v => v.TotalKills)
                        .ToList();
                    if (pool.Count == 0) continue;

                    int take = pool.Count;
                    if (take > kv.Value.Count) take = kv.Value.Count;
                    int room = SanityMaxBound - (before + newly);   // 保险丝（正常情况下永远够用）
                    if (take > room) take = room;
                    if (take <= 0)
                    {
                        if (!_loggedSanityCap)
                        {
                            _loggedSanityCap = true;
                            MeritModSubModule.LogInfo("[职位] 老兵数量触到保险丝 " + SanityMaxBound
                                + "（极罕见；本场只处理前 " + SanityMaxBound + " 位，标记与光环照常）");
                        }
                        break;
                    }

                    for (int i = 0; i < take; i++)
                    {
                        _bound[kv.Value[i]] = pool[i];
                        _used.Add(pool[i]);
                        newly++;

                        // 日志给人的看：战斗职位 + 称号/角色名 + 中文兵种名（而不是内部 id）
                        if (picked.Count < 12) picked.Add(MeritCombatRoleService.DescribeVeteran(pool[i]));
                    }
                }

                // ③ ⭐ 侍从（已晋升的持有职位者）：维护者 2026-09-26 拍板「晋升继承战斗职位 + 照常生效 + 照旧占名额」。
                //    侍从在场上就是**英雄 Agent**，按 `BoundHeroStringId`（= 英雄自己的 StringId）认人。
                //    ⚠️ 只绑"**带战斗职位**"的侍从：没战斗职位的侍从不挂标记、也不给光环（与在役老兵同一口径）。
                int newlySquires = 0;
                List<string> squirePicked = new List<string>();
                for (int i = 0; i < all.Count; i++)
                {
                    if (before + newly + newlySquires >= SanityMaxBound) break;   // 保险丝
                    VeteranRecord rec = all[i];
                    if (rec == null || !rec.IsPromoted || !rec.IsAlive) continue;
                    if (string.IsNullOrEmpty(rec.TitleKindId)) continue;          // 没战斗职位 ⇒ 不绑
                    if (string.IsNullOrEmpty(rec.BoundHeroStringId)) continue;
                    if (_used.Contains(rec)) continue;                            // 同一条档案只绑一个人

                    Agent heroAgent;
                    if (!heroAgents.TryGetValue(rec.BoundHeroStringId, out heroAgent)) continue;   // 本人不在场上
                    if (heroAgent == null || !heroAgent.IsActive()) continue;
                    if (_bound.ContainsKey(heroAgent)) continue;

                    _bound[heroAgent] = rec;
                    _used.Add(rec);
                    newlySquires++;
                    if (squirePicked.Count < 12) squirePicked.Add(MeritCombatRoleService.DescribeVeteran(rec));
                }

                if (newly <= 0 && newlySquires <= 0)
                {
                    // 场上有我方兵、但档案池里没有能对上的（例如刚上任的新兵种还没建档）
                    if (!_loggedNoAgents && _bound.Count == 0)
                    {
                        _loggedNoAgents = true;
                        MeritDebug.Log("职位", string.Format(
                            "[职位] 本场没认出人：场上我方 {0} 个兵种、英雄 {1} 位，都没有能对上的档案（在役老兵需位置=主队；侍从需带衔且本人到场）",
                            byTroop.Count, heroAgents.Count));
                    }
                    _idleAttempts++;
                    return _bound.Count > 0;
                }

                _version++;
                _idleAttempts = 0;
                if (newly > 0)
                {
                    MeritDebug.Log("职位", string.Format(
                        "[职位] 认出 {0} 位老兵（本场累计 {1}；场上我方普通兵 {2} 位，其余还没到老兵门槛/没战斗职位）：{3}{4}",
                        newly, _bound.Count, fieldSoldiers, string.Join("、", picked.ToArray()),
                        picked.Count < newly ? "…" : ""));
                }
                if (newlySquires > 0)
                {
                    MeritDebug.Log("职位", string.Format(
                        "[职位] 另有 {0} 位侍从**继承**了战斗职位并照常生效（本场累计绑定 {1} 人）：{2}",
                        newlySquires, _bound.Count, string.Join("、", squirePicked.ToArray())));
                }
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
