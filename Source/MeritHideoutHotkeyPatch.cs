using System;
using HarmonyLib;
using TaleWorlds.CampaignSystem;

namespace MeritMod.Core
{
    /// <summary>
    /// 藏兵洞热键的**每帧驱动**（2026-09-16）。
    ///
    /// 【为什么要打这个补丁 —— 两次踩坑的最终结论】
    ///   ① `CampaignEvents.TickEvent`：**死事件**。`CampaignEventDispatcher.Tick` 只遍历
    ///      `_eventReceivers`（= `AddBehavior` 注册进来的 behavior 实例数组）调 `receiver.Tick(dt)`，
    ///      而该事件的 Invoke 写在 `CampaignEvents.Tick`（单例的 override）里，
    ///      **单例不在那个数组里** ⇒ 永久不触发（实测：注册日志有、心跳 0 行）。
    ///   ② 退而求其次挂 `CampaignEventDispatcher.Tick`：能跑，但它被 `Campaign.Tick()` 包在
    ///      `if (_dt > 0f || CurrentTickCount < 3)` 里 ⇒ **游戏暂停（`_dt == 0`）时整条链不派发**，
    ///      表现为"时间流逝时 Alt+H 能开、暂停时按不动"（维护者实测）。
    ///
    /// 【现行方案】改挂 `Campaign.Tick()` 本身 —— 该方法是**每帧无条件**被调用的
    ///   （`internal void Tick()`，内部才有 `if (_dt > 0)` 分支；`_tickData.Tick()` 等都在无条件段），
    ///   所以暂停时照样驱动。
    ///
    /// ⚠️ 挂载走 `[HarmonyPatch]` 特性（`MeritModSubModule.cs:83` 的 `PatchAll` 自动扫描），
    ///   与项目里 `RosterAddToCountsAtIndexPatch` 同一套机制。
    /// ⚠️ Postfix 只做轻量判断，且异常**只报一次后自停** —— 这是每帧方法，不能让异常把日志刷爆。
    /// </summary>
    [HarmonyPatch(typeof(Campaign), "Tick")]
    internal static class MeritHideoutHotkeyPatch
    {
        private static bool _disabled;

        private static void Postfix()
        {
            if (_disabled) return;
            try
            {
                MeritHideoutHotkeyBehavior.HotkeyTick();
            }
            catch (Exception ex)
            {
                _disabled = true;
                MeritModSubModule.LogError("藏兵洞热键Patch异常（为防每帧刷屏，已停用后续尝试）", ex);
            }
        }
    }
}
