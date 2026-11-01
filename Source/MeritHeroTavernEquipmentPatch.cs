using System;
using HarmonyLib;
using TaleWorlds.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.AgentOrigins;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using MeritMod.Core;   // MeritHallTavernService / MeritDebug

namespace MeritMod
{
    /// <summary>
    /// 酒馆里「跟着玩家进来的英雄」要穿民用 —— 原生规则在村庄里会给他们作战装备，还会骑马。
    ///
    /// 【问题】原生 `HeroAgentSpawnCampaignBehavior.CreateLocationCharacterForHero`：
    ///     useCivilianEquipment = !settlement.IsVillage;
    ///   ⇒ 城镇酒馆民用、**村庄酒馆军用**。荣军院酒馆开在村庄（`castle_village_*`），
    ///   玩家随行的同伴/侍从进酒馆时就是作战装备、连马一起带进来。
    ///
    /// 【为什么不能只翻 UseCivilianEquipment】
    ///   实测：日志确认已把该开关翻成 true，画面依旧是板甲 + 马。
    ///   装备来源是 `MissionAgentHandler.SpawnWanderingAgentWithInitialFrame` 里的
    ///   `locationCharacter.GetAgentBuildData()` —— 也就是**构造 LocationCharacter 时传进去的
    ///   那个 AgentData**；只改开关改不回来源。
    ///   ⇒ 这里按驻守侍从那条**已验证能出民用**的路重建：
    ///     `SimpleAgentOrigin` + `_settlement` 骨架 + `NoHorses` + `useCivilianEquipment: true`；
    ///     站位点 / 行为委托 / 关系 / 是否固定位置全部沿用原生给的那个。
    ///
    /// 【范围】只在**我们正在摆酒馆**时动手（`MeritHallTavernService.PreparingTavern`），
    ///   村庄街道等其它场景维持原生行为。
    /// </summary>
    [HarmonyPatch(typeof(HeroAgentSpawnCampaignBehavior))]
    internal static class MeritHeroTavernEquipmentPatch
    {
        [HarmonyPostfix]
        [HarmonyPatch("CreateLocationCharacterForHero")]
        private static void Postfix(Hero hero, ref LocationCharacter __result)
        {
            try
            {
                if (__result == null || hero == null) return;

                // 判据用「正在为酒馆布置场景」这个动作，不用 Mission.Current / SceneName：
                // 本函数在 LocationCharactersAreReadyToSpawn 期间被调，那时 Mission 还没建。
                if (!MeritHallTavernService.PreparingTavern) return;

                // 入口证据：进了酒馆场景每人一条 —— 用来区分「patch 没挂上」与「本来就民用」。
                MeritDebug.Log("酒馆", string.Format("酒馆场景英雄：{0}（民用={1}）",
                    hero.Name, __result.UseCivilianEquipment));

                if (__result.UseCivilianEquipment) return;   // 本来就民用，不动

                Monster monster = FaceGen.GetMonsterWithSuffix(hero.CharacterObject.Race, "_settlement");
                AgentData agentData = new AgentData(new SimpleAgentOrigin(hero.CharacterObject))
                    .Monster(monster)
                    .NoHorses(noHorses: true);

                LocationCharacter rebuilt = new LocationCharacter(
                    agentData,
                    __result.AddBehaviors,
                    __result.SpecialTargetTag,
                    __result.FixedLocation,
                    __result.CharacterRelation,
                    null,
                    true);

                __result = rebuilt;
                MeritDebug.Log("酒馆", string.Format(
                    "酒馆内英雄重建为民用：{0}（站位点 {1}）—— 原生按村庄规则会给作战装备",
                    hero.Name, rebuilt.SpecialTargetTag ?? "<默认>"));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHeroTavernEquipmentPatch.Postfix异常", ex);
            }
        }
    }
}
