using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.Core;

namespace MeritMod.Core
{
    /// <summary>
    /// 补丁 CaravanConversationsCampaignBehavior.FindSuitableCompanionsToLeadCaravan
    /// 建立商队选择领导时，过滤掉侍从（侍从不能作为商队头领）。
    /// 原生无"更换商队领导"功能，解散后重建时同样走此候选列表，一并覆盖。
    /// </summary>
    [HarmonyPatch(typeof(CaravanConversationsCampaignBehavior), "FindSuitableCompanionsToLeadCaravan")]
    internal static class CaravanLeaderPatch
    {
        static void Postfix(ref List<CharacterObject> __result)
        {
            if (__result == null || __result.Count == 0) return;
            try
            {
                int removed = __result.RemoveAll(c => c != null && SquireManager.IsSquire(c));
                if (removed > 0)
                {
                    MeritDebug.Log("商队", string.Format("过滤{0}个侍从，不可作为商队头领", removed));
                }
            }
            catch (System.Exception ex)
            {
                MeritModSubModule.LogError("CaravanLeaderPatch.Postfix异常", ex);
            }
        }
    }
}
