using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.AgentOrigins;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.Core;

namespace MeritMod.Core
{
    /// <summary>
    /// 荣军院巡逻队：玩家进村时，在**村庄场景里**站出 1 位贵族头人 + 4 位驻军（优先高阶，不足补民兵）。
    ///
    /// 机制（全部照抄原生，零 Harmony 补丁）：
    ///   · 原生 `CommonVillagersCampaignBehavior.cs:84` 就是在 `village_center` 这个 Location 上
    ///     `AddLocationCharacters(...)` 生成村民的 —— 我们走**同一个 Location**。
    ///   · `MissionAgentHandler.SpawnLocationCharacters` 遍历的正是
    ///     `CampaignMission.Current.Location.GetCharacterList()`（`MissionAgentHandler.cs:554`）
    ///     ⇒ **只要在 Mission 打开之前把角色加进 Location，原生就会自动生成 Agent**
    ///       （我们项目 `MeritHallTavernService` 已用同款机制，注释也记了这条）。
    ///   · 走动 = 复用原生行为工厂 **`AddWandererBehaviors`**（`BehaviorSets` 里加的是 `WalkingBehavior`，
    ///     也就是村民逛村子用的那个）。⚠️ **不要**用 `AddPatrollingGuardBehaviors` —— 它加的是
    ///     `PatrollingGuardBehavior`，**需要巡逻路线数据**，而村庄的 `npc_common` 只是闲逛点、没有巡逻线
    ///     ⇒ 人会站着不动（2026-09-15 实测）。落点 tag 用村民同款的 `npc_common`（村庄场景必然有这个点）。
    ///
    /// 注入时机：村庄菜单初始化时（`MeritHallMenuBehavior.OnAfterGameMenuInitialized`，我们已有的钩子），
    ///   即"玩家点进村之前"。每次刷新**先撤掉上次加的**再加，避免在常驻 Location 里堆积。
    ///
    /// ⚠️ 存档影响：**无** —— 全是运行时场景对象（`LocationCharacter`），不进存档。
    /// </summary>
    internal static class MeritHallPatrolService
    {
        private const string VillageCenterId = "village_center";

        /// <summary>落点 tag：用村民同款的 `npc_common`（村庄场景必然存在这个 usable point）</summary>
        private const string PatrolSpawnTag = "npc_common";

        /// <summary>除队长外的人数（维护者拍板：一共 5 人）</summary>
        private const int EscortCount = 4;

        /// <summary>我们往 Location 里加过的角色（用于下次刷新时先撤掉，避免堆积）</summary>
        private static readonly List<LocationCharacter> _added = new List<LocationCharacter>();

        /// <summary>上一次刷新对应的据点 StringId（换村时先清旧村）</summary>
        private static string _lastSettlementId;

        /// <summary>
        /// 刷新巡逻队（村庄菜单初始化时调用）。重复调用安全：先撤旧的再加新的。
        /// </summary>
        public static void Refresh(Settlement s)
        {
            try
            {
                ClearAll();

                if (s == null || s.LocationComplex == null) return;
                if (!MeritHallManager.IsMeritHall(s)) return;

                Location loc = s.LocationComplex.GetLocationWithId(VillageCenterId);
                if (loc == null) return;

                int placed = 0;

                // ① 队长：贵族头人（用他本人的 CharacterObject）
                Hero captain = FindNobleCaptain(s);
                if (captain != null && captain.CharacterObject != null)
                {
                    if (AddOne(loc, captain.CharacterObject, true)) placed++;
                }

                // ② 4 位：优先高阶驻军，不足用民兵补
                List<CharacterObject> escort = PickEscort(s, EscortCount);
                for (int i = 0; i < escort.Count; i++)
                {
                    if (AddOne(loc, escort[i], false)) placed++;
                }

                _lastSettlementId = s.StringId;
                MeritDebug.Log("荣军院", string.Format("{0} 村庄场景巡逻队：队长={1}，队员 {2} 人，共放置 {3} 人（落点 tag={4}）",
                    s.StringId,
                    captain != null ? captain.StringId : "无",
                    escort.Count, placed, PatrolSpawnTag));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallPatrolService.Refresh异常", ex);
            }
        }

        /// <summary>撤掉我们加过的所有角色（换村/重开菜单/离开时用）</summary>
        public static void ClearAll()
        {
            if (_added.Count == 0) return;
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
                _lastSettlementId = null;
            }
        }

        // ─────────────────────── 内部 ───────────────────────

        /// <summary>找该荣军院的贵族头人（第一位；没有则返回 null，此时只出驻军）</summary>
        private static Hero FindNobleCaptain(Settlement s)
        {
            try
            {
                List<SquireInfo> list = MeritHallManager.GetStationedHeadmen(s);
                for (int i = 0; i < list.Count; i++)
                {
                    SquireInfo info = list[i];
                    if (info == null || !info.IsNobleHeadman) continue;
                    Hero h = Hero.FindFirst(x => x != null && x.StringId == info.HeroStringId);
                    if (h != null) return h;
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallPatrolService.FindNobleCaptain异常", ex);
            }
            return null;
        }

        /// <summary>
        /// 挑队员：**优先高阶驻军**（按 `CharacterObject.Tier` 降序），不足 want 个时用**民兵**补满。
        /// ⚠️ 同一兵种只放一个（场景里要的是"看得见的几个人"，不是把花名册搬进去）。
        /// </summary>
        private static List<CharacterObject> PickEscort(Settlement s, int want)
        {
            var result = new List<CharacterObject>();
            try
            {
                // ① 驻军：按 Tier 降序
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
                    for (int i = 0; i < pool.Count && result.Count < want; i++) result.Add(pool[i]);
                }

                // ② 不够 → 民兵补满（用村庄文化的民兵兵种）
                if (result.Count < want && s.Culture != null)
                {
                    CharacterObject militia = s.Culture.MeleeMilitiaTroop;
                    if (militia != null && !result.Contains(militia))
                    {
                        while (result.Count < want) result.Add(militia);   // 同一个兵种可重复出镜
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallPatrolService.PickEscort异常", ex);
            }
            return result;
        }

        /// <summary>
        /// 往 Location 里加一个角色。
        /// ⚠️ 骨架必须带 `_settlement` 后缀（定居点动作集绑在这个骨架上，原生同款见 `TavernEmployeesCampaignBehavior.cs:140`）。
        /// ⚠️ 行为工厂用 `AddPatrollingGuardBehaviors`（会绕着走）；`fixedLocation: false` 才允许移动。
        /// </summary>
        private static bool AddOne(Location loc, CharacterObject co, bool isCaptain)
        {
            try
            {
                if (loc == null || co == null) return false;

                Monster monster = FaceGen.GetMonsterWithSuffix(co.Race, "_settlement");
                AgentData agentData = new AgentData(new PartyAgentOrigin(null, co)).Monster(monster);

                var lc = new LocationCharacter(
                    agentData,
                    // ⚠️ 必须用**村民同款**的 wander 行为：它加的是 `WalkingBehavior` —— 就是村民逛村子用的那个。
                    //   而 `AddPatrollingGuardBehaviors` 加的是 `PatrollingGuardBehavior`，那个**需要巡逻路线数据**
                    //   （城镇/城堡场景里配好的巡逻线），村庄的 `npc_common` 只是闲逛点、没有巡逻线
                    //   ⇒ 人会站在原地不动（2026-09-15 实测：5 个人都杵着，姿态和村民一样）。
                    SandBoxManager.Instance.AgentBehaviorManager.AddWandererBehaviors,
                    PatrolSpawnTag,          // npc_common（村民同款落点，村庄场景必然有）
                    false,                   // fixedLocation=false ⇒ 允许离开落点走动
                    LocationCharacter.CharacterRelations.Friendly,
                    null,                    // actionSetCode：null 由原生按性别/文化生成
                    false);                  // useCivilianEquipment=false ⇒ 军装（驻军/头人当然穿甲）

                loc.AddCharacter(lc);
                _added.Add(lc);
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallPatrolService.AddOne异常（" + co.StringId + "）", ex);
                return false;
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
