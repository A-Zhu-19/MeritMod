using System;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using MeritMod.Core;   // MeritHallTavernService / MeritDebug 都在这个命名空间

namespace MeritMod
{
    /// <summary>
    /// 酒馆里「跟着玩家进来的英雄」要穿民用 —— 原生的规则在村庄里会给他们军用，还会骑马。
    ///
    /// 【问题】原生 `HeroAgentSpawnCampaignBehavior.CreateLocationCharacterForHero` 里：
    ///     useCivilianEquipment = !settlement.IsVillage;
    ///   ⇒ 城镇酒馆民用、**村庄酒馆军用**。荣军院的酒馆开在村庄里（`castle_village_*`），
    ///   于是玩家随行的同伴/侍从进酒馆时是作战装备、连马一起带进来。
    ///
    /// 【为什么可以事后改】`MissionAgentHandler.cs:867` 在**生成 Agent 时**才读
    ///   `.CivilianEquipment(locationCharacter.UseCivilianEquipment)` —— 这个开关此时还没被消费，
    ///   所以 Postfix 把它翻成 true 是生效的。
    ///
    /// 【范围】只在**我们正在摆酒馆**时翻（`MeritHallTavernService.PreparingTavern`），
    ///   村庄街道等其它场景维持原生行为 —— 不越界改全局。
    /// </summary>
    [HarmonyPatch(typeof(HeroAgentSpawnCampaignBehavior))]
    internal static class MeritHeroTavernEquipmentPatch
    {
        private static FieldInfo _useCivilianField;

        /// <summary>
        /// 找 `UseCivilianEquipment` 的私有 backing field。
        /// 先按 Roslyn 的自动属性约定（`＜Name＞k__BackingField`），
        /// 找不到再按「bool 类型 + 名字含 UseCivilianEquipment」宽松找 ——
        /// 属性是 `{ get; }` 只读自动属性，值只可能落在这一个字段上。
        /// </summary>
        private static FieldInfo FindUseCivilianField()
        {
            Type t = typeof(LocationCharacter);
            FieldInfo best = t.GetField("<UseCivilianEquipment>k__BackingField",
                BindingFlags.Instance | BindingFlags.NonPublic);
            if (best != null) return best;
            FieldInfo[] all = t.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i].FieldType == typeof(bool)
                    && all[i].Name.IndexOf("UseCivilianEquipment", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return all[i];
                }
            }
            return null;
        }

        [HarmonyPostfix]
        [HarmonyPatch("CreateLocationCharacterForHero")]
        private static void Postfix(LocationCharacter __result)
        {
            try
            {
                if (__result == null || __result.UseCivilianEquipment) return;

                // 判据用「正在为酒馆布置场景」这个动作，不用 Mission.Current / SceneName：
                // 本函数在 LocationCharactersAreReadyToSpawn 期间被调，那时 Mission 还没建。
                if (!MeritHallTavernService.PreparingTavern) return;

                // 入口证据：只要进了酒馆场景，每人打一条 —— 用来区分「patch 没挂上」和
                // 「英雄本来就民用、不需要改」。少了这一条，上一版就只能靠猜。
                MeritDebug.Log("酒馆", string.Format("酒馆场景英雄：{0}（民用={1}）",
                    __result.Character != null ? __result.Character.Name.ToString() : "?",
                    __result.UseCivilianEquipment));

                if (_useCivilianField == null)
                {
                    _useCivilianField = FindUseCivilianField();
                }
                if (_useCivilianField == null)
                {
                    MeritDebug.LogPermanent("酒馆", "改民用失败：找不到 UseCivilianEquipment 的 backing field");
                    return;
                }

                _useCivilianField.SetValue(__result, true);
                MeritDebug.Log("酒馆", string.Format(
                    "酒馆内英雄改民用：{0} —— 原生按村庄规则会给作战装备",
                    __result.Character != null ? __result.Character.Name.ToString() : "?"));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHeroTavernEquipmentPatch.Postfix异常", ex);
            }
        }
    }
}