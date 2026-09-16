using System;
using HarmonyLib;
using TaleWorlds.CampaignSystem;

namespace MeritMod.Core
{
    /// <summary>
    /// 藏兵洞热键的**每帧驱动**（2026-09-16）。
    ///
    /// 【为什么不用 CampaignEvents.TickEvent —— 实测它是个死事件】
    ///   现场日志：behavior 的注册日志打出来了，但心跳日志 0 行 ⇒ `OnTick` 一次都没被调用。
    ///   反编译核对根因（`CampaignEventDispatcher.cs:1044`）：
    ///     `_eventReceivers` 是 `campaignStarter.AddBehavior(...)` 注册进来的 **behavior 实例数组**，
    ///     `Tick` 只对这些实例调 `receiver.Tick(dt)`；
    ///     而 `CampaignEvents.TickEvent` 的 `Invoke` 写在 `CampaignEvents.Tick(float)`（单例的 override）里，
    ///     **那个单例并不在 `_eventReceivers` 数组里** ⇒ `_tickEvent` 永远没人 Invoke。
    ///   （项目里 `SquireFollowBehavior.cs:28` 也挂了同一个事件，同理无效。）
    ///
    /// 【改用】给 `CampaignEventDispatcher.Tick` 打 Postfix —— 它由 `Campaign.Tick()` 每帧直接调用
    ///   （`Campaign.cs:964: CampaignEventDispatcher.Instance.Tick(_dt)`），是**确定会跑**的地方。
    ///
    /// ⚠️ 挂载方式：`[HarmonyPatch]` 特性（与项目里 `RosterAddToCountsAtIndexPatch` 同一套机制）。
    ///   这是 campaign 层的每帧派发方法，**不是** VM 构造函数、也不是渲染/引擎热路径
    ///   ⇒ 不触发铁律第 9 条那个风险（那条针对的是"模块加载期 patch VM 类型与引擎热方法"）。
    ///
    /// ⚠️ 异常只报一次：本补丁每帧都会跑，若一直抛异常会把 rgl_log 刷爆。
    /// </summary>
    [HarmonyPatch(typeof(CampaignEventDispatcher), "Tick")]
    internal static class MeritHideoutHotkeyPatch
    {
        private static bool _disabled;

        private static void Postfix(float dt)
        {
            if (_disabled) return;
            try
            {
                MeritHideoutHotkeyBehavior.HotkeyTick(dt);
            }
            catch (Exception ex)
            {
                _disabled = true;
                MeritModSubModule.LogError("藏兵洞热键Patch异常（为防刷屏，已停用后续每帧尝试）", ex);
            }
        }
    }
}
