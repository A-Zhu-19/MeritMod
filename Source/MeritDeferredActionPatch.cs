using System;
using HarmonyLib;
using TaleWorlds.CampaignSystem;

namespace MeritMod.Core
{
    /// <summary>
    /// 「下一帧待办」的**每帧驱动**（2026-10-04）。
    ///
    /// ⚠️ 挂 `Campaign.Tick()`（`internal void Tick()`）而不是 `CampaignEvents.TickEvent`：
    ///   后者在 v1.4.8 上**实测从不派发**（`SquireFollowTickPatch` 的血泪史），
    ///   而 `Campaign.Tick()` 是**每帧无条件**被调用的（暂停也驱动）。
    ///
    /// ⚠️⚠️ **但它只在"场景之外"**（2026-10-04 深夜实证）：`Campaign.Tick` 在 Mission
    ///   （对话 tableau / 战斗场景）期间**根本不跑** ⇒ 只靠本补丁时，队列会整段冻结
    ///   （日志：入队到执行差 **8 秒 / 52 秒**）。
    ///   ⇒ **第二条驱动** = `MeritMissionBehavior.OnMissionTick()`（管场景内）。两条互补，缺一不可。
    ///   细节 → `MeritDeferredAction` 的类注释。
    ///
    /// ⚠️ 本补丁**不带任何开关门控** —— 它只负责"把排队的重活挪出 UI 回调栈"，
    ///   与侍从 / 附庸 / 荣军院各系统的总开关无关（那些开关只管各自的业务）。
    /// ⚠️ 这是**每帧**方法：Postfix 只做一次"队列空否"判断 ⇒ 热路径零成本；
    ///   异常**只报一次后自停**，绝不每帧刷屏。
    /// ⚠️ 挂载方式：主入口是 `HarmonyInstance.PatchAll(Assembly.GetExecutingAssembly())`
    ///   ⇒ 带 `[HarmonyPatch]` 的类**自动挂载**，不需要在主入口里额外登记。
    /// </summary>
    [HarmonyPatch(typeof(Campaign), "Tick")]
    internal static class MeritDeferredActionPatch
    {
        private static bool _disabled;

        private static void Postfix()
        {
            if (_disabled) return;
            try
            {
                MeritDeferredAction.RunPending();
            }
            catch (Exception ex)
            {
                _disabled = true;
                MeritModSubModule.LogError("下一帧待办 Patch 异常（为防每帧刷屏，已停用后续尝试）", ex);
            }
        }
    }
}
