using System;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ViewModelCollection.Encyclopedia.Pages;
using TaleWorlds.Core.ViewModelCollection.Generic;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// Patch EncyclopediaHeroPageVM.RefreshValues
    /// 侍从的百科身份显示从"领主"改为"侍从"
    /// 同时覆盖左侧名字下方的KingdomRankText和右侧Stats列表中的职业项
    /// 只改显示层，不改Occupation枚举（保持Lord避免原生逻辑出错）
    /// </summary>
    [HarmonyPatch(typeof(EncyclopediaHeroPageVM), "RefreshValues")]
    internal static class EncyclopediaHeroPagePatch
    {
        private static FieldInfo _heroField;

        private static void Postfix(EncyclopediaHeroPageVM __instance)
        {
            try
            {
                if (_heroField == null)
                {
                    _heroField = typeof(EncyclopediaHeroPageVM).GetField("_hero",
                        BindingFlags.NonPublic | BindingFlags.Instance);
                }
                if (_heroField == null) return;

                var hero = _heroField.GetValue(__instance) as Hero;
                if (hero == null) return;

                if (!SquireManager.IsSquire(hero)) return;

                // 1. 左侧名字下方的头衔文本
                __instance.KingdomRankText = "侍从";

                // 2. 右侧Stats列表中的职业/身份项（遍历找到值为"领主"的项）
                MBBindingList<StringPairItemVM> stats = __instance.Stats;
                if (stats != null)
                {
                    foreach (var item in stats)
                    {
                        if (item != null && item.Value == "领主")
                        {
                            item.Value = "侍从";
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("EncyclopediaHeroPagePatch异常", ex);
            }
        }
    }
}
