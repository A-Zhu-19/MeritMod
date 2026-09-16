using System;
using Helpers;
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
            // 诊断：确认 behavior 真的注册上了（否则日志里连一行都不会有）
            MeritModSubModule.LogInfo("[藏兵洞] 热键 behavior 已注册：监听 TickEvent，键位 Alt+H / Alt+P");
        }

        private float _diagTimer;

        public override void SyncData(IDataStore dataStore)
        {
            MeritHideoutManager.SyncData(dataStore);
        }

        /// <summary>
        /// 延迟打开标志：按 Alt+P 时原生会**同时**把部队界面打开（原生检测 P 键不看修饰键），
        /// 我们的 tick 在同帧稍后才跑 ⇒ 直接开会被 `PartyScreenSession.IsOpen` 挡掉。
        /// 所以先请求关掉原生界面，等下一帧界面真关了再开藏兵洞。
        /// </summary>
        private static bool _pendingOpen;

        private void OnTick(float dt)
        {
            try
            {
                // ── 诊断心跳（每 15 秒一行，刻意放在门控**之前**）──
                // 用途：把三种"没反应"分开 ——
                //   ① 日志里没有心跳       → TickEvent 没触发 / behavior 没注册
                //   ② 有心跳但 开关=关     → MCM 开关没读到（设置没保存 / 没生效）
                //   ③ 有心跳且 开关=开，但按键无反应 → 按键检测或界面时序问题
                _diagTimer += dt;
                if (_diagTimer >= 15f)
                {
                    _diagTimer = 0f;
                    bool sw = MeritModSettings.Instance != null && MeritModSettings.Instance.EnableHideout;
                    MeritModSubModule.LogInfo(string.Format(
                        "[藏兵洞] 心跳：tick 运行中，MCM开关={0}，部队界面开着={1}",
                        sw ? "开" : "关", PartyScreenSession.IsOpen));
                }

                // ① 关界面落盘 / 清标志 —— 不受 MCM 开关影响，先做
                MeritHideoutManager.Tick();

                // ② 门控（默认关闭）
                if (MeritModSettings.Instance == null || !MeritModSettings.Instance.EnableHideout)
                {
                    _pendingOpen = false;
                    return;
                }

                // ③ 藏兵洞自己开着 → 什么都不做
                if (MeritHideoutManager.IsOpening) return;

                bool altDown = Input.IsKeyDown(InputKey.LeftAlt) || Input.IsKeyDown(InputKey.RightAlt);

                // ④ 主键 Alt+H（H 在原生地图上没有绑定，不会与原生抢）；
                //    Alt+P 也认 —— 但它会先触发原生部队界面，走下面的"先关再开"路径。
                bool wantOpen = altDown
                    && (Input.IsKeyPressed(InputKey.H) || Input.IsKeyPressed(InputKey.P));

                if (wantOpen)
                {
                    if (PartyScreenSession.IsOpen)
                    {
                        // 原生界面正开着（Alt+P 的必然结果）→ 先请求关闭，下一帧再开藏兵洞
                        _pendingOpen = true;
                        try { PartyScreenHelper.CloseScreen(false); } catch { }
                        MeritDebug.Log("藏兵洞", "[藏兵洞] 检测到其它部队界面已打开（多半是 P 键触发了原生界面），已请求关闭，下一帧打开藏兵洞");
                    }
                    else
                    {
                        _pendingOpen = false;
                        MeritHideoutManager.OpenScreen();
                    }
                    return;
                }

                // ⑤ 上一帧请求的延迟打开：界面已关就补开
                if (_pendingOpen)
                {
                    if (PartyScreenSession.IsOpen) return;   // 还没关掉，继续等
                    _pendingOpen = false;
                    MeritHideoutManager.OpenScreen();
                }
            }
            catch (Exception ex)
            {
                _pendingOpen = false;
                MeritModSubModule.LogError("藏兵洞热键异常", ex);
            }
        }
    }
}
