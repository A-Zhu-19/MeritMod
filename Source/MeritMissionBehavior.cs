using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace MeritMod.Core
{
    /// <summary>
    /// 实战MissionBehavior
    /// 参考ProwessMod KillStatMissionBehavior：OnAgentRemoved实时记录到私有session，
    /// OnBattleEnded时Flush到CurrentBattle，避免直接写共享状态导致的重复/丢失
    /// </summary>
    public class MeritMissionBehavior : MissionLogic
    {
        public override MissionBehaviorType BehaviorType => MissionBehaviorType.Logic;

        /// <summary>本场战斗各兵种击杀数（私有session，OnAgentRemoved写入，OnBattleEnded flush）</summary>
        private readonly Dictionary<string, int> _sessionKills = new Dictionary<string, int>();

        /// <summary>本场战斗各兵种阵亡数（私有session）</summary>
        private readonly Dictionary<string, int> _sessionDeaths = new Dictionary<string, int>();

        /// <summary>本场战斗各兵种斩杀敌将：troopId -> List<lordName>（仅实际战斗）</summary>
        private readonly Dictionary<string, List<string>> _sessionLordKills = new Dictionary<string, List<string>>();

        /// <summary>本场战斗侍从（英雄）击杀数：hero.StringId -> kills</summary>
        private readonly Dictionary<string, int> _sessionHeroKills = new Dictionary<string, int>();

        /// <summary>本场战斗侍从（英雄）斩将：hero.StringId -> List<lordName></summary>
        private readonly Dictionary<string, List<string>> _sessionHeroLordKills = new Dictionary<string, List<string>>();

        /// <summary>队长带队击杀：阵型队长(侍从)heroId -> 本场其小队击杀数</summary>
        private readonly Dictionary<string, int> _sessionCaptainKills = new Dictionary<string, int>();

        /// <summary>本场担任过玩家方阵型队长的侍从 heroId（不要求有击杀）</summary>
        private readonly HashSet<string> _sessionCaptainBattles = new HashSet<string>();

        /// <summary>英雄映射缓存（CharacterObject -> Hero），避免每次击杀遍历AliveHeroes</summary>
        private readonly Dictionary<BasicCharacterObject, Hero> _heroCache = new Dictionary<BasicCharacterObject, Hero>();
        private bool _heroCacheInitialized = false;

        /// <summary>已处理的Agent引用，防止OnAgentRemoved重复触发</summary>
        private readonly HashSet<Agent> _processedAgents = new HashSet<Agent>();

        /// <summary>探针：限制局内击杀诊断日志条数</summary>
        private int _probeCount = 0;
        /// <summary>原始OnAgentRemoved触发计数（最前置探针）</summary>
        private int _rawProbe = 0;

        public MeritMissionBehavior()
        {
            MeritDebug.Log("Mission挂载探针", "MeritMissionBehavior 被构造");
        }

        /// <summary>
        /// 模块 H-3：驱动荣军院巡逻队的队形（内部按 0.2s 节流，只在村庄场景、且队里有人时才干活）。
        /// ⚠️ 全程 try-catch —— 这里在 Mission 每帧热路径上，任何异常都不能往外抛。
        /// </summary>
        public override void OnMissionTick(float dt)
        {
            try
            {
                base.OnMissionTick(dt);
                MeritHallPatrolService.TickFormation(dt);
            }
            catch { }
        }

        public override void OnBehaviorInitialize()
        {
            base.OnBehaviorInitialize();

            try
            {
                MeritDebug.Log("Mission挂载探针", string.Format("OnBehaviorInitialize: Field={0}, Siege={1}, Sally={2}, Naval={3}",
                    Mission.Current != null && Mission.Current.IsFieldBattle,
                    Mission.Current != null && Mission.Current.IsSiegeBattle,
                    Mission.Current != null && Mission.Current.IsSallyOutBattle,
                    Mission.Current != null && Mission.Current.IsNavalBattle));
                if (Mission.Current == null) return;
                // 不在此处用 IsFieldBattle 等战斗类型早退：本方法在 Mission.AfterStart 极早阶段执行，
                // 此时战斗类型标志可能尚未置位（野战 land_raid 实测仍为 False）。非战斗场景本就不会触发
                // OnAgentRemoved/OnBattleEnded，战斗过滤交给运行时事件；这里只负责尽早建战场数据与英雄缓存，
                // 若此刻还拿不到 MapEvent，则延迟到首次 OnAgentRemoved 时懒建立。
                EnsureBattleReady();
            }
            catch (System.Exception ex)
            {
                MeritModSubModule.LogError("MeritMissionBehavior.OnBehaviorInitialize异常", ex);
            }
        }

        public override void OnBattleEnded()
        {
            base.OnBattleEnded();
            MeritDebug.Log("Mission挂载探针", "OnBattleEnded 触发");
            FlushSession("OnBattleEnded");
        }

        public override void OnMissionResultReady(MissionResult result)
        {
            base.OnMissionResultReady(result);
            FlushSession("OnMissionResultReady");
        }

        /// <summary>
        /// 把本场session的击杀/阵亡写入CurrentBattle
        /// 参考ProwessMod FlushSessionKills
        /// </summary>
        private void FlushSession(string source)
        {
            try
            {
                // 先收集本场玩家方阵型队长（不依赖击杀：0击杀当队长也要计带队次数）
                CollectCaptainBattles();

                // 早退判断必须把侍从击杀/斩将、队长带队也算上
                if (_sessionKills.Count == 0 && _sessionDeaths.Count == 0
                    && _sessionHeroKills.Count == 0 && _sessionHeroLordKills.Count == 0
                    && _sessionCaptainKills.Count == 0 && _sessionCaptainBattles.Count == 0)
                {
                    MeritDebug.Log("实战Mission", source + "：本场无击杀/阵亡/侍从/队长记录");
                    return;
                }

                if (MeritDataManager.CurrentBattle != null)
                {
                    foreach (var kv in _sessionKills)
                    {
                        if (kv.Value > 0)
                        {
                            for (int i = 0; i < kv.Value; i++)
                                MeritDataManager.CurrentBattle.AddKill(kv.Key);
                        }
                    }
                    foreach (var kv in _sessionLordKills)
                    {
                        if (kv.Value != null && kv.Value.Count > 0)
                        {
                            foreach (string lordName in kv.Value)
                                MeritDataManager.CurrentBattle.AddLordKill(kv.Key, lordName);
                        }
                    }
                    foreach (var kv in _sessionDeaths)
                    {
                        if (kv.Value > 0)
                        {
                            for (int i = 0; i < kv.Value; i++)
                                MeritDataManager.CurrentBattle.AddDeath(kv.Key);
                        }
                    }

                    // 侍从（英雄）击杀写入CurrentBattle
                    foreach (var kv in _sessionHeroKills)
                    {
                        if (kv.Value > 0)
                        {
                            MeritDataManager.CurrentBattle.AddHeroKill(kv.Key, kv.Value);
                            var lordKills = _sessionHeroLordKills.TryGetValue(kv.Key, out var lk) ? lk : new List<string>();
                            foreach (string lordName in lordKills)
                                MeritDataManager.CurrentBattle.AddHeroLordKill(kv.Key, lordName);
                        }
                    }

                    // 队长带队：次数 + 小队击杀写入 CurrentBattle
                    foreach (string cid in _sessionCaptainBattles)
                        MeritDataManager.CurrentBattle.MarkCaptainBattle(cid);
                    foreach (var kv in _sessionCaptainKills)
                        if (kv.Value > 0)
                            MeritDataManager.CurrentBattle.AddCaptainKill(kv.Key, kv.Value);

                    int totalKills = _sessionKills.Values.Sum();
                    int totalDeaths = _sessionDeaths.Values.Sum();
                    int totalHeroKills = _sessionHeroKills.Values.Sum();
                    MeritDebug.Log("实战Mission", string.Format(
                        "{0} Flush: 击杀{1}人({2}种), 阵亡{3}人({4}种), 侍从击杀{5}人({6}个)",
                        source, totalKills, _sessionKills.Count, totalDeaths, _sessionDeaths.Count, totalHeroKills, _sessionHeroKills.Count));
                    foreach (var kv in _sessionKills)
                        MeritDebug.Log("实战击杀", string.Format("  {0}: {1}人", kv.Key, kv.Value));
                    foreach (var kv in _sessionDeaths)
                        MeritDebug.Log("实战阵亡", string.Format("  {0}: {1}人", kv.Key, kv.Value));
                    foreach (var kv in _sessionHeroKills)
                        MeritDebug.Log("侍从击杀", string.Format("  {0}: {1}人", kv.Key, kv.Value));
                }
            }
            catch (System.Exception ex)
            {
                MeritModSubModule.LogError("MeritMissionBehavior.FlushSession异常", ex);
            }
            finally
            {
                _sessionKills.Clear();
                _sessionDeaths.Clear();
                _sessionLordKills.Clear();
                _sessionHeroKills.Clear();
                _sessionHeroLordKills.Clear();
                _sessionCaptainKills.Clear();
                _sessionCaptainBattles.Clear();
                _processedAgents.Clear();
            }
        }

        /// <summary>遍历玩家方常规阵型，把担任队长的侍从记入本场队长集合（带队次数依据，0击杀也计）</summary>
        private void CollectCaptainBattles()
        {
            try
            {
                if (Mission.Current == null) return;
                CollectFromTeam(Mission.Current.PlayerTeam);
                CollectFromTeam(Mission.Current.PlayerAllyTeam);
            }
            catch (System.Exception ex)
            {
                MeritModSubModule.LogError("CollectCaptainBattles异常", ex);
            }
        }

        private void CollectFromTeam(Team team)
        {
            if (team == null) return;
            foreach (Formation f in team.FormationsIncludingEmpty)
            {
                Agent cap = f != null ? f.Captain : null;
                if (cap == null || !cap.IsHero) continue;
                // 只认玩家主力里的侍从当队长；独立带队走"领军"线，不在此统计
                if (GetTrackedPartyKey(cap) != MeritDataManager.PlayerPartyLocation) continue;
                Hero h = GetHeroFromAgentCached(cap);
                if (h != null && SquireManager.IsSquire(h) && !string.IsNullOrEmpty(h.StringId))
                    _sessionCaptainBattles.Add(h.StringId);
            }
        }

        /// <summary>
        /// 幂等地确保战场数据(CurrentBattle)与英雄缓存就绪。OnBehaviorInitialize 与首次 OnAgentRemoved 都会调用。
        /// </summary>
        private void EnsureBattleReady()
        {
            if (Campaign.Current == null) return;
            if (MeritDataManager.CurrentBattle == null)
            {
                MapEvent playerMapEvent = FindPlayerMapEvent();
                if (playerMapEvent != null)
                {
                    MeritDataManager.BeginBattle(playerMapEvent);
                    MeritDebug.Log("实战Mission", "战场数据已从MapEvent初始化(EnsureBattleReady)");
                }
            }
            if (!_heroCacheInitialized) BuildHeroCache();
        }

        /// <summary>
        /// 构建英雄缓存（CharacterObject -> Hero），避免每次击杀遍历AliveHeroes
        /// </summary>
        private void BuildHeroCache()
        {
            _heroCache.Clear();
            if (Campaign.Current == null) return;

            foreach (Hero hero in Campaign.Current.AliveHeroes)
            {
                if (hero != null && hero.CharacterObject != null && !_heroCache.ContainsKey(hero.CharacterObject))
                {
                    _heroCache[hero.CharacterObject] = hero;
                }
            }
            _heroCacheInitialized = true;
        }

        private Hero GetHeroFromAgentCached(Agent agent)
        {
            if (agent == null || agent.Character == null) return null;
            if (!_heroCacheInitialized) BuildHeroCache();
            if (_heroCache.TryGetValue(agent.Character, out Hero hero))
                return hero;
            return null;
        }

        public override void OnAgentRemoved(Agent affectedAgent, Agent affectorAgent,
            AgentState agentState, KillingBlow blow)
        {
            base.OnAgentRemoved(affectedAgent, affectorAgent, agentState, blow);

            try
            {
                // 最前置探针：任何过滤之前，确认引擎是否把移除事件分发到本behavior
                if (_rawProbe < 60)
                {
                    _rawProbe++;
                    MeritDebug.Log("原始移除", string.Format("OnAgentRemoved触发 state={0}, 击杀者null={1}, 被杀null={2}, MissionNull={3}",
                        agentState, affectorAgent == null, affectedAgent == null, Mission.Current == null));
                }

                if (Mission.Current == null) return;
                // 首次击杀时兜底建立战场数据/英雄缓存（防止 OnBehaviorInitialize 时机过早拿不到 MapEvent）
                EnsureBattleReady();

                // 只统计被击杀或击晕的（战斗结算中的击杀数包含击晕）
                if (agentState != AgentState.Killed && agentState != AgentState.Unconscious)
                    return;

                // 坐骑不是士兵：砍敌马不计击杀、我方马被打死不计阵亡（否则局内阵亡会比MapEvent精确阵亡多出马匹数）
                if (affectedAgent != null && affectedAgent.IsMount) return;

                // 去重：同一Agent只处理一次
                if (affectedAgent != null && _processedAgents.Contains(affectedAgent))
                    return;
                if (affectedAgent != null)
                    _processedAgents.Add(affectedAgent);

                // ──探针：定位局内击杀为何没进session（限前40条）──
                if (_probeCount < 40 && affectorAgent != null)
                {
                    _probeCount++;
                    string pOrig = affectorAgent.Origin != null ? affectorAgent.Origin.GetType().Name : "null";
                    string pKey = GetTrackedPartyKey(affectorAgent) ?? "null";
                    MeritDebug.Log("击杀探针", string.Format(
                        "state={0}, 击杀者IsHero={1}, Origin={2}, PartyKey={3}, 击杀者玩家方={4}, 阵亡者IsHero={5}, 阵亡者玩家方={6}, 击杀者队={7}, 玩家队={8}, 盟友队={9}",
                        agentState, affectorAgent.IsHero, pOrig, pKey, IsAgentOnPlayerSide(affectorAgent),
                        affectedAgent != null && affectedAgent.IsHero,
                        affectedAgent != null && IsAgentOnPlayerSide(affectedAgent),
                        affectorAgent.Team != null ? affectorAgent.Team.TeamIndex.ToString() : "null",
                        Mission.Current.PlayerTeam != null ? Mission.Current.PlayerTeam.TeamIndex.ToString() : "null",
                        Mission.Current.PlayerAllyTeam != null ? Mission.Current.PlayerAllyTeam.TeamIndex.ToString() : "null"));
                }

                // 统计阵亡：仅真正属于玩家主力的非英雄士兵（家族带队部队走分桶，驻军/其他盟军不计入玩家档案）
                if (affectedAgent != null &&
                    !affectedAgent.IsHero &&
                    GetTrackedPartyKey(affectedAgent) == MeritDataManager.PlayerPartyLocation)
                {
                    string troopId = affectedAgent.Character?.StringId;
                    if (!string.IsNullOrEmpty(troopId))
                    {
                        if (_sessionDeaths.ContainsKey(troopId))
                            _sessionDeaths[troopId]++;
                        else
                            _sessionDeaths[troopId] = 1;
                    }
                }

                // 统计击杀：仅玩家主力的非英雄士兵击杀/击晕敌人（家族带队部队走分桶，互不吃战果）
                if (affectorAgent != null &&
                    !affectorAgent.IsHero &&
                    GetTrackedPartyKey(affectorAgent) == MeritDataManager.PlayerPartyLocation &&
                    affectedAgent != null &&
                    !IsAgentOnPlayerSide(affectedAgent))
                {
                    string killerTroopId = affectorAgent.Character?.StringId;
                    if (!string.IsNullOrEmpty(killerTroopId))
                    {
                        if (_sessionKills.ContainsKey(killerTroopId))
                            _sessionKills[killerTroopId]++;
                        else
                            _sessionKills[killerTroopId] = 1;

                        // 斩将：被击杀的是敌方英雄（领主/族长等）
                        if (affectedAgent.IsHero && affectedAgent.Character != null)
                        {
                            string lordName = affectedAgent.Character.Name?.ToString() ?? "未知敌将";
                            if (!_sessionLordKills.ContainsKey(killerTroopId))
                                _sessionLordKills[killerTroopId] = new List<string>();
                            _sessionLordKills[killerTroopId].Add(lordName);
                            MeritDebug.Log("斩将", string.Format("  {0} 斩杀 {1}", killerTroopId, lordName));
                        }
                    }
                }

                // 统计侍从（英雄）击杀：玩家方英雄击杀/击晕敌人
                if (affectorAgent != null &&
                    affectorAgent.IsHero &&
                    IsAgentOnPlayerSide(affectorAgent) &&
                    affectedAgent != null &&
                    !IsAgentOnPlayerSide(affectedAgent))
                {
                    Hero killerHero = GetHeroFromAgentCached(affectorAgent);
                    if (killerHero != null && SquireManager.IsSquire(killerHero) &&
                        GetTrackedPartyKey(affectorAgent) == MeritDataManager.PlayerPartyLocation)
                    {
                        string heroId = killerHero.StringId;
                        if (!string.IsNullOrEmpty(heroId))
                        {
                            if (_sessionHeroKills.ContainsKey(heroId))
                                _sessionHeroKills[heroId]++;
                            else
                                _sessionHeroKills[heroId] = 1;

                            // 侍从斩将
                            if (affectedAgent.IsHero && affectedAgent.Character != null)
                            {
                                string lordName = affectedAgent.Character.Name?.ToString() ?? "未知敌将";
                                if (!_sessionHeroLordKills.ContainsKey(heroId))
                                    _sessionHeroLordKills[heroId] = new List<string>();
                                _sessionHeroLordKills[heroId].Add(lordName);
                                MeritDebug.Log("侍从斩将", string.Format("  {0} 斩杀 {1}", killerHero.Name, lordName));
                            }
                        }
                    }
                }

                // 队长带队击杀：击杀者所在阵型的队长若为玩家主力里的侍从，则该小队击杀记到队长头上
                if (affectorAgent != null && affectedAgent != null && !IsAgentOnPlayerSide(affectedAgent))
                {
                    try
                    {
                        Formation capFormation = affectorAgent.Formation;
                        Agent capAgent = capFormation != null ? capFormation.Captain : null;
                        if (capAgent != null && capAgent.IsHero && IsAgentOnPlayerSide(capAgent)
                            && affectorAgent.Team != null && capAgent.Team == affectorAgent.Team
                            && GetTrackedPartyKey(capAgent) == MeritDataManager.PlayerPartyLocation)
                        {
                            Hero capHero = GetHeroFromAgentCached(capAgent);
                            if (capHero != null && SquireManager.IsSquire(capHero) && !string.IsNullOrEmpty(capHero.StringId))
                            {
                                string cid = capHero.StringId;
                                if (_sessionCaptainKills.ContainsKey(cid)) _sessionCaptainKills[cid]++;
                                else _sessionCaptainKills[cid] = 1;
                            }
                        }
                    }
                    catch { /* 阵型/队长取值失败不影响主统计 */ }
                }

                // ── 家族带队部队（同伴/侍从）按所属部队精确分桶；玩家主部队仍走上面_session通道 ──
                string killerPartyKey = GetTrackedPartyKey(affectorAgent);
                string victimPartyKey = GetTrackedPartyKey(affectedAgent);

                // 家族部队非英雄士兵击杀（敌人须在玩家方对立面）
                if (affectorAgent != null && !affectorAgent.IsHero &&
                    MeritDataManager.IsClanPartyLocation(killerPartyKey) &&
                    affectedAgent != null && !IsAgentOnPlayerSide(affectedAgent))
                {
                    string killerTroop = affectorAgent.Character?.StringId;
                    if (!string.IsNullOrEmpty(killerTroop))
                    {
                        var bucket = MeritDataManager.GetOrCreateLiveBucket(killerPartyKey);
                        if (bucket != null)
                        {
                            bucket.AddKill(killerTroop);
                            if (affectedAgent.IsHero && affectedAgent.Character != null)
                                bucket.AddLordKill(killerTroop, affectedAgent.Character.Name?.ToString() ?? "未知敌将");
                        }
                    }
                }

                // 家族部队非英雄士兵阵亡
                if (affectedAgent != null && !affectedAgent.IsHero &&
                    MeritDataManager.IsClanPartyLocation(victimPartyKey))
                {
                    string deadTroop = affectedAgent.Character?.StringId;
                    if (!string.IsNullOrEmpty(deadTroop))
                        MeritDataManager.GetOrCreateLiveBucket(victimPartyKey)?.AddDeath(deadTroop);
                }

                // 家族带队队长（侍从）个人击杀
                if (affectorAgent != null && affectorAgent.IsHero &&
                    MeritDataManager.IsClanPartyLocation(killerPartyKey) &&
                    affectedAgent != null && !IsAgentOnPlayerSide(affectedAgent))
                {
                    Hero hk = GetHeroFromAgentCached(affectorAgent);
                    if (hk != null && SquireManager.IsSquire(hk) && !string.IsNullOrEmpty(hk.StringId))
                    {
                        var bucket = MeritDataManager.GetOrCreateLiveBucket(killerPartyKey);
                        if (bucket != null)
                        {
                            bucket.AddHeroKill(hk.StringId);
                            if (affectedAgent.IsHero && affectedAgent.Character != null)
                                bucket.AddHeroLordKill(hk.StringId, affectedAgent.Character.Name?.ToString() ?? "未知敌将");
                        }
                    }
                }
            }
            catch (System.Exception ex)
            {
                MeritModSubModule.LogError("MeritMissionBehavior.OnAgentRemoved异常", ex);
            }
        }

        /// <summary>
        /// 判断Agent是否属于玩家方（含友军）——用于击杀统计（友军击杀也算入玩家，多点击杀是好的）
        /// </summary>
        private bool IsAgentOnPlayerSide(Agent agent)
        {
            if (agent?.Team == null) return false;
            return agent.Team == Mission.Current.PlayerTeam ||
                   agent.Team == Mission.Current.PlayerAllyTeam;
        }

        /// <summary>
        /// 取Agent所属可追踪部队的位置键：玩家主力=player_party，家族带队部队=clanparty:队长id，其余=null
        /// </summary>
        private static string GetTrackedPartyKey(Agent agent)
        {
            try
            {
                if (agent?.Origin == null) return null;
                // 兼容两种Origin：单一部队=PartyAgentOrigin；玩家战斗编队=PartyGroupAgentOrigin（实战玩家方常见）。
                // 两者都公开 PartyBase Party，但接口 IAgentOriginBase 未声明 Party，需按具体类型分别取，禁止只认PartyAgentOrigin。
                PartyBase pb = null;
                if (agent.Origin is TaleWorlds.CampaignSystem.AgentOrigins.PartyAgentOrigin paOrigin)
                    pb = paOrigin.Party;
                else if (agent.Origin is TaleWorlds.CampaignSystem.AgentOrigins.PartyGroupAgentOrigin pgOrigin)
                    pb = pgOrigin.Party;
                if (pb == null) return null;
                MobileParty mp = pb.MobileParty;
                if (mp == null) return null;
                if (mp == MobileParty.MainParty) return MeritDataManager.PlayerPartyLocation;
                if (MeritDataManager.IsPlayerClanLedParty(mp) && mp.LeaderHero != null)
                    return MeritDataManager.GetClanPartyLocationId(mp.LeaderHero);
                return null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 判断Agent是否属于玩家主部队（不含友军）——用于阵亡统计，避免友军阵亡被扣除到玩家档案
        /// 城池战斗同样适用：玩家指挥的驻军IsUnderPlayersCommand=true，友军=false
        /// </summary>
        private bool IsAgentUnderPlayerCommand(Agent agent)
        {
            if (agent?.Origin == null) return false;
            return agent.Origin.IsUnderPlayersCommand;
        }

        /// <summary>
        /// 从MapEventManager查找玩家参与的MapEvent
        /// </summary>
        private MapEvent FindPlayerMapEvent()
        {
            var mapEvents = Campaign.Current?.MapEventManager?.MapEvents;
            if (mapEvents == null) return null;

            foreach (MapEvent mapEvent in mapEvents)
            {
                if (mapEvent.IsPlayerMapEvent && !mapEvent.IsFinalized)
                    return mapEvent;
            }
            return null;
        }
    }
}
