using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 藏兵洞热键与生命周期（2026-09-16）。
    ///
    /// · `CampaignEvents.TickEvent` 每帧触发（项目先例：`SquireFollowBehavior.OnTick`）；
    /// · `Input.IsKeyPressed(InputKey.P)` + `IsKeyDown(LeftAlt/RightAlt)`
    ///   （项目先例：`MeritPanelManager.cs:97` 用 `Input.IsKeyPressed(InputKey.Escape)`；
    ///     `InputKey.LeftAlt` / `RightAlt` 已在 `TaleWorlds.InputSystem.dll` 元数据里核实存在）；
    /// · MCM 门控 `MeritModSettings.Instance.EnableHideout`，**默认关闭**，且门控放在最前面
    ///   （避免关着的时候还去读按键）。
    ///
    /// ⚠️ `MeritHideoutManager.Tick()` 放在门控**之前**调用：
    ///   万一玩家在界面开着的时候把 MCM 开关关掉，也必须把数据落盘、把标志清干净，
    ///   否则 `IsOpening` 会一直挂着，污染护民队/驻军的位置解析。
    /// </summary>
    internal sealed class MeritHideoutHotkeyBehavior : CampaignBehaviorBase
    {
        public override void RegisterEvents()
        {
            CampaignEvents.TickEvent.AddNonSerializedListener(this, OnTick);
        }

        public override void SyncData(IDataStore dataStore)
        {
            MeritHideoutManager.SyncData(dataStore);
        }

        private void OnTick(float dt)
        {
            try
            {
                // ① 关界面落盘 / 清标志 —— 不受 MCM 开关影响，先做
                MeritHideoutManager.Tick();

                // ② 门控（默认关闭）
                if (MeritModSettings.Instance == null || !MeritModSettings.Instance.EnableHideout) return;

                // ③ 已经在藏兵洞界面、或别的部队界面开着 → 不响应热键（防叠加、防冲突）
                if (MeritHideoutManager.IsOpening) return;
                if (PartyScreenSession.IsOpen) return;

                // ④ Alt + P
                if (!Input.IsKeyPressed(InputKey.P)) return;
                if (!Input.IsKeyDown(InputKey.LeftAlt) && !Input.IsKeyDown(InputKey.RightAlt)) return;

                MeritHideoutManager.OpenScreen();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("藏兵洞热键异常", ex);
            }
        }
    }
}
