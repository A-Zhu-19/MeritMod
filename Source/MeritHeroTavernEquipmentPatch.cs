using System;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.CampaignSystem.CampaignBehaviors;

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
    /// 【范围】只在**酒馆场景**里翻（判 Mission.SceneName 含 "tavern"，与我们的开启日志同源），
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

                TaleWorlds.MountAndBlade.Mission mission = TaleWorlds.MountAndBlade.Mission.Current;
                if (mission == null) return;
                string scene = mission.SceneName;
                if (string.IsNullOrEmpty(scene) || scene.IndexOf("tavern", StringComparison.OrdinalIgnoreCase) < 0) return;

                if (_useCivilianField == null)
                {
                    _useCivilianField = FindUseCivilianField();
                }
                if (_useCivilianField == null)
                {
                    MeritModSubModule.LogError("[酒馆] 改民用失败：找不到 UseCivilianEquipment 的 backing field");
                    return;
                }

                _useCivilianField.SetValue(__result, true);
                MeritDebug.Log("酒馆", string.Format(
                    "酒馆内跟随者改民用：{0}（场景 {1}）—— 原生按村庄规则会给军用",
                    __result.Character != null ? __result.Character.Name.ToString() : "?", scene));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHeroTavernEquipmentPatch.Postfix异常", ex);
            }
        }
    }
}