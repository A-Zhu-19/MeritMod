using System.Reflection;
using HarmonyLib;

namespace MeritMod.Core
{
    /// <summary>
    /// 海战 DLC（NavalDLC）主线换兵冻结补丁（反射弱引用，不硬引用 NavalDLC.dll）。
    ///
    /// 反编译证实：NavalDLC.Storyline.CampaignBehaviors.NavalStorylineCampaignBehavior.OnActivityChanged(bool)
    ///   true  → CacheTroopsAndShips()：把玩家全部兵/俘虏/船缓存并从玩家部队移走（之后改塞剧情兵）；
    ///   false → ClearRosters() + GetTroopsAndShipsFromCache()：清剧情兵并把玩家兵原样归还。
    /// 上述操作走 MemberRoster.AddToCounts/AddToCountsAtIndex/Clear，绕过本 Mod 的入队补丁，
    /// 若不冻结，玩家老兵会在剧情期间的对账中被误判为整队阵亡/遣散。
    ///
    /// 因不能硬依赖 NavalDLC 程序集（未装 DLC 的玩家会加载失败），这里按类型名字符串查找、手动 Patch；
    /// 类型/方法找不到时安全跳过。由 MeritModSubModule 在 PatchAll 后调用 Apply。
    /// </summary>
    public static class NavalStorylineFreezePatch
    {
        private const string BehaviorTypeName =
            "NavalDLC.Storyline.CampaignBehaviors.NavalStorylineCampaignBehavior";
        private const string TargetMethodName = "OnActivityChanged";

        /// <summary>
        /// 进入海战剧情（newState=true）：Prefix 执行，此时 Cache 尚未移走玩家兵，先抓指纹并冻结
        /// </summary>
        public static void EnterPrefix(bool newState)
        {
            if (!newState) return;
            try
            {
                int day = MeritDataManager.GetCurrentDay();
                var fp = TroopFreezeGuard.BuildTrackedFingerprint();
                TroopFreezeGuard.EnterFreeze(TroopFreezeGuard.FreezeReason.NavalDlc, fp, day);
            }
            catch (System.Exception ex)
            {
                MeritModSubModule.LogError("海战冻结-进入异常", ex);
            }
        }

        /// <summary>
        /// 退出海战剧情（newState=false）：Postfix 执行，此时玩家兵已原样归还，解除冻结
        /// </summary>
        public static void ExitPostfix(bool newState)
        {
            if (newState) return;
            try
            {
                TroopFreezeGuard.ExitFreeze("NavalDLC.OnActivityChanged(false)");
            }
            catch (System.Exception ex)
            {
                MeritModSubModule.LogError("海战冻结-退出异常", ex);
            }
        }

        /// <summary>按名字符串手动注册补丁；未安装 NavalDLC 时安全跳过</summary>
        public static void Apply(Harmony harmony)
        {
            try
            {
                System.Type type = AccessTools.TypeByName(BehaviorTypeName);
                if (type == null)
                {
                    MeritModSubModule.LogInfo("未检测到 NavalDLC，跳过海战主线换兵冻结补丁");
                    return;
                }
                MethodInfo target = AccessTools.Method(type, TargetMethodName);
                if (target == null)
                {
                    MeritModSubModule.LogInfo("NavalDLC 存在但未找到 " + TargetMethodName + "，跳过海战冻结补丁");
                    return;
                }

                var prefix = new HarmonyMethod(typeof(NavalStorylineFreezePatch).GetMethod(nameof(EnterPrefix)));
                var postfix = new HarmonyMethod(typeof(NavalStorylineFreezePatch).GetMethod(nameof(ExitPostfix)));
                harmony.Patch(target, prefix: prefix, postfix: postfix);
                MeritModSubModule.LogInfo("海战主线换兵冻结补丁已注册：" + BehaviorTypeName + "." + TargetMethodName);
            }
            catch (System.Exception ex)
            {
                MeritModSubModule.LogError("海战冻结补丁注册失败", ex);
            }
        }
    }
}
