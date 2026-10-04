using System;
using TaleWorlds.Core;

namespace MeritMod.Core
{
    /// <summary>
    /// 【界面收尾工具】—— 把"大地图上盖着的界面"关掉，让玩家真的回到大地图。
    ///
    /// ⚠️ 为什么需要它（维护者 2026-10-04 实测报的：「结婚和分封都关闭了对话，但没有回到大地图，
    ///   而是留在部队或者家族界面」）：
    ///   侍从对话可以从**部队界面**（部队页点侍从）或**家族界面**（家族页点成员）里发起；
    ///   对话关掉之后**底下那个界面还在** ⇒ 玩家看到的是"部队 / 家族界面"，以为"没回到大地图"
    ///   （婚礼过场也会被压在它底下）。
    ///
    /// ⚠️ 两个界面**走的是两套体系**，必须分别处理（都有反编译实证）：
    ///   · **部队界面** = `PartyState` ⇒ 用原生 `Helpers.PartyScreenHelper.CloseScreen(true)`
    ///     （public；`isForced: true` = 强制关，不弹"有未确认的操作"的询问）。
    ///     ⚠️ 它内部只走 `ClosePartyPresentation` ⇒ **管不到家族界面**；
    ///   · **家族界面** = **`GameState`（`ClanState`）驱动** ⇒ 原生自己关它就是
    ///     `GauntletClanScreen.CloseClanScreen()`（`GauntletClanScreen.cs:214-218`）：
    ///     `Game.Current.GameStateManager.PopState();`
    ///     ⇒ 我们走**同一条路**。⚠️ 不是 `ScreenManager.PopScreen()` —— 那弹的是 Screen 层，动不了 GameState。
    ///
    /// ⚠️ 加界面**必须先确认栈顶就是家族界面**（`ActiveState` 类型名匹配），否则会误弹别人的 GameState
    ///   （比如把 `MapState` 弹掉 = 大地图直接没了）。
    /// ⚠️ 全程 try-catch 且**绝不抛**：关不掉界面属于"体验问题"，不该阻断成婚 / 分封
    ///   （失败留 `LogError`，绝不静默）。本方法**幂等**：不在那些界面时什么都不做。
    /// </summary>
    internal static class MeritScreenHelper
    {
        /// <summary>把大地图上盖着的**部队界面 / 家族界面**都关掉（幂等）</summary>
        public static void CloseMapOverlays()
        {
            // ① 部队界面（原生辅助；它只认 PartyState ⇒ 家族界面不归它管）
            try
            {
                Helpers.PartyScreenHelper.CloseScreen(true);
                MeritModSubModule.LogInfo("[界面] 已请求关闭部队界面");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("界面收尾：关闭部队界面失败（可能仍停留在部队界面）", ex);
            }

            // ② 家族界面（GameState 驱动 ⇒ 用 GameStateManager.PopState，与原生 `CloseClanScreen` 同路）
            try
            {
                TaleWorlds.Core.GameStateManager gsm = (Game.Current != null) ? Game.Current.GameStateManager : null;
                TaleWorlds.Core.GameState active = (gsm != null) ? gsm.ActiveState : null;
                if (active != null && IsClanState(active.GetType().Name))
                {
                    gsm.PopState();
                    MeritModSubModule.LogInfo("[界面] 已请求关闭家族界面（回到大地图）");
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("界面收尾：关闭家族界面失败（可能仍停留在家族界面）", ex);
            }
        }

        /// <summary>
        /// 当前 GameState 是不是"家族界面"（`ClanState`）。
        /// ⚠️ 按**类型名**匹配而不是直接引类型：家族界面在 NavalDLC 下有派生类，
        ///   直接引类型会把某个 DLC 变成编译期依赖。
        /// </summary>
        private static bool IsClanState(string typeName)
        {
            if (string.IsNullOrEmpty(typeName)) return false;
            return typeName.IndexOf("ClanState", StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
