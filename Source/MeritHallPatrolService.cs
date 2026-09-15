using System;
using System.Collections.Generic;
using SandBox.Missions.AgentBehaviors;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.AgentOrigins;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace MeritMod.Core
{
    /// <summary>
    /// 荣军院巡逻队：玩家进村时，在**村庄场景里**站出若干支小队 —— **每位贵族头人带一队**
    /// （1 位贵族头人 + 4 位驻军，优先高阶，不足补民兵），队员**跟着队长行进**。
    ///
    /// 机制（全部复用原生，零 Harmony 补丁）：
    ///   · 落点/生成：往 `village_center` 的 Location 加角色（和村民同一个 Location，
    ///     `CommonVillagersCampaignBehavior.cs:84`）；原生 `MissionAgentHandler.SpawnLocationCharacters`
    ///     会读 `CampaignMission.Current.Location.GetCharacterList()` 自动生成 Agent（项目内 `MeritHallTavernService` 同款）。
    ///   · 走动：行为工厂用 **`AddWandererBehaviors`**（加的是 `WalkingBehavior`，村民逛村子用的那个）。
    ///     ⚠️ **不要**用 `AddPatrollingGuardBehaviors` —— 它加的 `PatrollingGuardBehavior` 需要**巡逻路线数据**，
    ///     村庄的 `npc_common` 只是闲逛点、没有巡逻线 ⇒ 人会站着不动（2026-09-15 实测）。
    ///   · **成队**：队员在 `LocationCharacter.afterAgentCreated` 里调
    ///     `EscortAgentBehavior.AddEscortAgentBehavior(队员, 队长Agent, null)`（原生 public static 便利入口）
    ///     ⇒ 跟着队长走。队长自己用随机闲逛 ⇒ 视觉上就是"一队人在村里巡逻"。
    ///     ⚠️ 路线是**随机**的，不是固定绕圈 —— 固定绕圈需要 `PatrolAgentBehavior.SetDynamicPatrolArea(GameEntity)`，
    ///       而那要求场景里配好巡逻点实体，村庄没有（维护者 2026-09-15 选择接受随机路线）。
    ///
    /// ⚠️ 时序：本服务在**菜单里**（进村之前）跑，那时 Agent 还没生成；
    ///   所以用 `afterAgentCreated` 回调 + 一张"队长 LocationCharacter → 队长 Agent"的字典来延迟绑定，
    ///   并且**必须先加队长、后加他的队员**（原生按 `GetCharacterList()` 顺序生成）。
    ///
    /// ⚠️ 存档影响：**无** —— 全是运行时场景对象，不进存档。
    /// </summary>
    internal static class MeritHallPatrolService
    {
        private const string VillageCenterId = "village_center";
        private const string PatrolSpawnTag = "npc_common";
        private const int EscortPerSquad = 4;

        /// <summary>
        /// 巡逻队的速度上限倍数（**1.0 = 原速走路**，维护者 2026-09-15 拍板回到走路）。
        /// ⚠️ 速度由 `Agent.SetMaximumSpeedLimit(值, isMultiplier: true)` 控制；`WalkingBehavior` 本身**不管速度**
        ///   （它只有 SetIndoorWandering / SetOutdoorWandering / SetCustomWanderTarget 三个公开方法）。
        /// ⚠️ 想让他们跑起来就把这个数调大（1.8 试过、能跑，但维护者觉得走路更合适）。
        /// </summary>
        private const float PatrolSpeedMultiplier = 1.0f;

        private static readonly List<LocationCharacter> _added = new List<LocationCharacter>();
        private static readonly Dictionary<LocationCharacter, Agent> _captainAgents =
            new Dictionary<LocationCharacter, Agent>();
        private static string _lastSettlementId;

        /// <summary>刷新巡逻队（村庄菜单初始化时调用）。重复调用安全：先撤旧的再加新的。</summary>
        public static void Refresh(Settlement s)
        {
            try
            {
                ClearAll();

                if (s == null || s.LocationComplex == null) return;
                if (!MeritHallManager.IsMeritHall(s)) return;

                Location loc = s.LocationComplex.GetLocationWithId(VillageCenterId);
                if (loc == null) return;

                List<Hero> captains = FindNobleCaptains(s);
                if (captains.Count == 0)
                {
                    MeritDebug.Log("荣军院", string.Format("{0} 村庄场景巡逻队：暂无贵族头人，不生成小队", s.StringId));
                    _lastSettlementId = s.StringId;
                    return;
                }

                List<CharacterObject> pool = BuildEscortPool(s, captains.Count * EscortPerSquad);

                int squads = 0, placed = 0, idx = 0;
                for (int i = 0; i < captains.Count; i++)
                {
                    Hero cap = captains[i];
                    if (cap == null || cap.CharacterObject == null) continue;

                    // 队长：先加（队员要跟随他，生成顺序必须在前）
                    LocationCharacter captainLc = AddOne(loc, cap.CharacterObject, null);
                    if (captainLc == null) continue;
                    squads++; placed++;

                    // 本队 4 名队员
                    for (int k = 0; k < EscortPerSquad && idx < pool.Count; k++, idx++)
                    {
                        if (AddOne(loc, pool[idx], captainLc) != null) placed++;
                    }
                }

                _lastSettlementId = s.StringId;
                MeritDebug.Log("荣军院", string.Format(
                    "{0} 村庄场景巡逻队：{1} 支小队（贵族头人带队），共放置 {2} 人（每人 1 队长 + {3} 队员，落点 tag={4}）",
                    s.StringId, squads, placed, EscortPerSquad, PatrolSpawnTag));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallPatrolService.Refresh异常", ex);
            }
        }

        /// <summary>撤掉我们加过的所有角色（换村/重开菜单时用）</summary>
        public static void ClearAll()
        {
            if (_added.Count == 0 && _captainAgents.Count == 0) return;
            try
            {
                int removed = 0;
                for (int i = 0; i < _added.Count; i++)
                {
                    LocationCharacter lc = _added[i];
                    if (lc == null) continue;
                    try
                    {
                        Location loc = FindOwningLocation(lc);
                        if (loc != null) { loc.RemoveLocationCharacter(lc); removed++; }
                    }
                    catch { }
                }
                MeritDebug.Log("荣军院", string.Format("村庄场景巡逻队：已撤下 {0}/{1} 人", removed, _added.Count));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallPatrolService.ClearAll异常", ex);
            }
            finally
            {
                _added.Clear();
                _captainAgents.Clear();
                _lastSettlementId = null;
            }
        }

        // ─────────────────────── 内部 ───────────────────────

        /// <summary>该荣军院**全部**贵族头人（每人一支小队）</summary>
        private static List<Hero> FindNobleCaptains(Settlement s)
        {
            var result = new List<Hero>();
            try
            {
                List<SquireInfo> list = MeritHallManager.GetStationedHeadmen(s);
                for (int i = 0; i < list.Count; i++)
                {
                    SquireInfo info = list[i];
                    if (info == null || !info.IsNobleHeadman) continue;
                    Hero h = Hero.FindFirst(x => x != null && x.StringId == info.HeroStringId);
                    if (h != null && !result.Contains(h)) result.Add(h);
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallPatrolService.FindNobleCaptains异常", ex);
            }
            return result;
        }

        /// <summary>队员池：**优先高阶驻军**（按 Tier 降序），不足用**民兵**补满 want 个。</summary>
        private static List<CharacterObject> BuildEscortPool(Settlement s, int want)
        {
            var result = new List<CharacterObject>();
            try
            {
                MobileParty garrison = MeritHallGarrisonService.GetGarrison(s);
                if (garrison != null && garrison.MemberRoster != null)
                {
                    var pool = new List<CharacterObject>();
                    foreach (TroopRosterElement e in garrison.MemberRoster.GetTroopRoster())
                    {
                        if (e.Character == null || e.Character.IsHero || e.Number <= 0) continue;
                        if (!pool.Contains(e.Character)) pool.Add(e.Character);
                    }
                    pool.Sort((a, b) => b.Tier.CompareTo(a.Tier));   // 高阶在前
                    // 同一个兵种可重复入队（每队 4 人，人数优先）
                    int k = 0;
                    while (result.Count < want && pool.Count > 0)
                    {
                        result.Add(pool[k % pool.Count]);
                        k++;
                        if (k > want * 4) break;   // 保险丝
                    }
                }

                if (result.Count < want && s.Culture != null && s.Culture.MeleeMilitiaTroop != null)
                {
                    while (result.Count < want) result.Add(s.Culture.MeleeMilitiaTroop);
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallPatrolService.BuildEscortPool异常", ex);
            }
            return result;
        }

        /// <summary>
        /// 往 Location 里加一个角色。
        /// ⚠️ 骨架必须带 `_settlement` 后缀（定居点动作集绑在这个骨架上，原生同款见 `TavernEmployeesCampaignBehavior.cs:140`）。
        /// ⚠️ `afterAgentCreated` 里做两件事：队长登记自己的 Agent；队员查队长 Agent 并调用护送跟随。
        /// </summary>
        private static LocationCharacter AddOne(Location loc, CharacterObject co, LocationCharacter followCaptain)
        {
            try
            {
                if (loc == null || co == null) return null;

                // ⚠️ 必须全限定 `TaleWorlds.Core.FaceGen` —— 本文件同时 using 了 `TaleWorlds.MountAndBlade`，
                    //    裸写 `FaceGen` 会撞上 `TaleWorlds.MountAndBlade.FaceGen` 报 CS0104。
                Monster monster = TaleWorlds.Core.FaceGen.GetMonsterWithSuffix(co.Race, "_settlement");
                AgentData agentData = new AgentData(new PartyAgentOrigin(null, co)).Monster(monster);

                LocationCharacter self = null;
                var lc = new LocationCharacter(
                    agentData,
                    SandBoxManager.Instance.AgentBehaviorManager.AddWandererBehaviors,
                    PatrolSpawnTag,
                    false,                    // fixedLocation=false ⇒ 允许离开落点走动
                    LocationCharacter.CharacterRelations.Friendly,
                    null,                     // actionSetCode：null 由原生按性别/文化生成
                    false,                    // useCivilianEquipment=false ⇒ 军装
                    isFixedCharacter: false,
                    specialItem: null,
                    isHidden: false,
                    isVisualTracked: false,
                    overrideBodyProperties: true,
                    afterAgentCreated: agent =>
                    {
                        try
                        {
                            if (agent == null) return;
                            // ⚠️ 回调参数类型是接口 `IAgent`，而护送 API 要的是具体类 `Agent` ⇒ 显式转换
                            Agent a = (Agent)agent;

                            // 让巡逻队跑起来：把速度上限乘个系数（>1 时动画会自然切成跑）
                            try { a.SetMaximumSpeedLimit(PatrolSpeedMultiplier, true); } catch { }
                            if (followCaptain == null)
                            {
                                // 队长：登记自己，供本队队员查询
                                if (self != null) _captainAgents[self] = a;
                            }
                            else
                            {
                                // 队员：跟着队长走
                                Agent cap;
                                if (_captainAgents.TryGetValue(followCaptain, out cap) && cap != null)
                                {
                                    MakeFollow(a, cap);
                                }
                                else
                                {
                                    // 队长 Agent 还没生成（原生生成顺序若与加入顺序不一致就会走到这里）
                                    MeritDebug.Log("荣军院", "绑定跟随跳过：队员生成时队长 Agent 尚未就绪");
                                }
                            }
                        }
                        catch { }
                    },
                    forceSpawnOnSpecialTargetTag: false);

                self = lc;   // 闭包捕获的是变量，这里赋值后回调里能拿到
                loc.AddCharacter(lc);
                _added.Add(lc);
                return lc;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallPatrolService.AddOne异常（" + co.StringId + "）", ex);
                return null;
            }
        }

        /// <summary>
        /// 让 follower 跟着 target 走。
        ///
        /// ⚠️⚠️ **绝对不要**用 `EscortAgentBehavior.AddEscortAgentBehavior(owner, target, ...)` ——
        ///   那个静态方法内部把"被护送者"**硬编码成 `Agent.Main`（玩家）**：
        ///   `escortAgentBehavior.Initialize(Agent.Main, targetAgent, ...)`（`EscortAgentBehavior.cs:274-288`）。
        ///   传 `(队员, 队长)` 的实际效果是「**队员跟着玩家**、目的地是队长」
        ///   ⇒ 实测症状：队员追着玩家跑、队长被当成目标点占在原地（2026-09-15 维护者实测）。
        ///
        /// ✅ 正解是 `FollowAgentBehavior`：`SetTargetAgent(target)` + `SetScriptedBehavior`，
        ///   完全照抄原生 `SandBoxHelpers.MissionHelper.FollowAgent`（用 `GetActiveBehaviorGroup()` 而不是写死某个组名，
        ///   兼容性更好；原生 `ClanMemberRolesCampaignBehavior.FollowMainAgent` 也是同一套，只是写死了 `DailyBehaviorGroup`）。
        /// </summary>
        private static void MakeFollow(Agent follower, Agent target)
        {
            if (follower == null || target == null) return;
            try
            {
                // ⚠️ `CampaignAgentComponent` 在 `SandBox` 命名空间（`Sandbox\CampaignAgentComponent.cs:7`）——
                //    用全限定名，避免 `using SandBox;` 把一堆同名类型引进来造成歧义。
                var nav = follower.GetComponent<SandBox.CampaignAgentComponent>().AgentNavigator;
                if (nav == null) return;
                // ⚠️⚠️ 必须用**指定组** `GetBehaviorGroup<DailyBehaviorGroup>()`，
                //   **绝对不要**用 `GetActiveBehaviorGroup()`（原生 `SandBoxHelpers.MissionHelper.FollowAgent` 那样写）：
                //   本回调的运行时机是 `MissionAgentHandler.cs:887-890` ——
                //   `CreateAgentNavigator` → `AddBehaviors` → **才** `AfterAgentCreated`，
                //   那一刻行为组尚未被任务激活 ⇒ "活动组"取到 null，方法会静默返回（2026-09-15 实测：
                //   全程没有一条绑定日志，队伍各自闲逛）。原生 `ClanMemberRolesCampaignBehavior.FollowMainAgent`
                //   用的就是这个指定组写法，稳。
                var group = nav.GetBehaviorGroup<DailyBehaviorGroup>();
                if (group == null)
                {
                    MeritDebug.Log("荣军院", "绑定跟随失败：DailyBehaviorGroup 为空");
                    return;
                }

                var follow = group.GetBehavior<FollowAgentBehavior>();
                if (follow == null) follow = group.AddBehavior<FollowAgentBehavior>();
                group.SetScriptedBehavior<FollowAgentBehavior>();
                follow.SetTargetAgent(target);

                MeritDebug.Log("荣军院", string.Format("巡逻队：Agent {0} 开始跟随 Agent {1}",
                    follower.Index, target.Index));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallPatrolService.MakeFollow异常", ex);
            }
        }

        /// <summary>反查某个 LocationCharacter 现在挂在哪个 Location 上</summary>
        private static Location FindOwningLocation(LocationCharacter lc)
        {
            try
            {
                if (_lastSettlementId == null) return null;
                Settlement s = Settlement.Find(_lastSettlementId);
                if (s == null || s.LocationComplex == null) return null;
                Location loc = s.LocationComplex.GetLocationWithId(VillageCenterId);
                if (loc != null && loc.ContainsCharacter(lc)) return loc;
            }
            catch { }
            return null;
        }
    }
}
