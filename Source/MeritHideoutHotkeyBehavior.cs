using System;
using Helpers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 藏兵洞热键逻辑（2026-09-16）。
    ///
    /// ⚠️ 本类**不再**注册 `CampaignEvents.TickEvent` —— 实测那是死事件（详见
    ///   `MeritHideoutHotkeyPatch` 的类注释）。每帧驱动改由 `CampaignEventDispatcher.Tick`
    ///   的 Harmony Postfix 提供，它每帧调用下面的 `HotkeyTick(dt)`。
    ///
    /// 键位：
    ///   · **Alt+H** 主键（H 在原生地图上没有绑定，不会被原生抢）
    ///   · Alt+P 也认 —— 但 P 是原生「打开部队」键且原生不看修饰键，
    ///     所以按 Alt+P 时原生会先把部队界面打开；本类检测到后**请求关掉它**，
    ///     置 `_pendingOpen`，等下一帧界面真关了再打开藏兵洞。
    ///
    /// 门控 `MeritModSettings.Instance.EnableHideout` **默认关闭**，放在最前。
    /// </summary>
    internal sealed class MeritHideoutHotkeyBehavior : CampaignBehaviorBase
    {
        private static float _diagTimer;
        private static bool _pendingOpen;

        public override void RegisterEvents()
        {
            MeritModSubModule.LogInfo("[藏兵洞] 热键已就绪：每帧由 CampaignEventDispatcher.Tick 补丁驱动，键位 Alt+H / Alt+P");
        }

        public override void SyncData(IDataStore dataStore)
        {
            MeritHideoutManager.SyncData(dataStore);
        }

        /// <summary>每帧调用（由 MeritHideoutHotkeyPatch 的 Postfix 驱动）</summary>
        public static void HotkeyTick(float dt)
        {
            try
            {
                // ── 诊断心跳（每 15 秒一行，刻意放在门控**之前**）──
                // ① 没有心跳        → 补丁没挂上 / Campaign.Tick 没跑
                // ② 有心跳但开关=关  → MCM 开关没读到
                // ③ 有心跳且开关=开 但按键无反应 → 按键检测问题
                _diagTimer += dt;
                if (_diagTimer >= 15f)
                {
                    _diagTimer = 0f;
                    bool sw = MeritModSettings.Instance != null && MeritModSettings.Instance.EnableHideout;
                    MeritModSubModule.LogInfo(string.Format(
                        "[藏兵洞] 心跳：每帧驱动运行中，MCM开关={0}，部队界面开着={1}",
                        sw ? "开" : "关", PartyScreenSession.IsOpen));
                }

                // ① 关界面落盘 / 清标志 —— 不受 MCM 开关影响，先做
                MeritHideoutManager.Tick();

                // ② MCM 门控（默认关闭）
                if (MeritModSettings.Instance == null || !MeritModSettings.Instance.EnableHideout)
                {
                    _pendingOpen = false;
                    return;
                }

                // ③ 藏兵洞自己开着 → 不做任何事
                if (MeritHideoutManager.IsOpening) return;

                bool altDown = Input.IsKeyDown(InputKey.LeftAlt) || Input.IsKeyDown(InputKey.RightAlt);
                bool wantOpen = altDown && (Input.IsKeyPressed(InputKey.H) || Input.IsKeyPressed(InputKey.P));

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

                // ④ 上一帧请求的延迟打开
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
