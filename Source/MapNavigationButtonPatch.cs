using HarmonyLib;
using TaleWorlds.CampaignSystem.ViewModelCollection.Map.MapBar;

namespace MeritMod
{
    /// <summary>
    /// 大地图导航栏按钮补丁（当前静默）。
    /// 大地图底部"士兵功勋"按钮已改由部队界面右侧面板内的按钮承担，故不再向导航栏插入任何项。
    /// 保留Harmony标注与空Postfix：行为等同于不插入；日后若要恢复大地图按钮，在此重新实现即可。
    /// </summary>
    [HarmonyPatch(typeof(MapNavigationVM), "RefreshValues")]
    public static class MapNavigationButtonPatch
    {
        static void Postfix(MapNavigationVM __instance)
        {
            // 故意留空：大地图士兵按钮已静默，由部队界面内按钮替代
        }
    }
}