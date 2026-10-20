using System;
using TaleWorlds.Engine.GauntletUI;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;
using TaleWorlds.ScreenSystem;

namespace MeritMod.UI
{
    /// <summary>
    /// 【领地管理】面板的 Layer 管理器（2026-10-15 新增）。
    ///
    /// 打开入口：军务台 Hub 第六张卡 → `MeritHubPanelVM.ExecuteOpenTerritory()` → 本类 `Open()`。
    /// ⚠️ 层序 **104**：Hub = 90、其余子面板 = 100/101/102/103（见 `MeritModSettings` 无关，纯约定）。
    ///
    /// ⚠️ 与 `MeritHubPanelManager` 的区别：本面板是**叶子面板**（不会再打开别的自建面板），
    ///   所以 Tick 里**不需要**"子面板跳变 ⇒ 还焦点"那套逻辑，只需要处理 ESC。
    ///   但两条硬规矩照旧（都是踩过的坑）：
    ///     ① **宿主 Screen 失效时绝不 `RemoveLayer`**（只清句柄）；
    ///     ② **卸层前必须 `ReleaseMovie`**，否则 `GauntletLayer.OnFinalize` 会 FailedAssert（句柄泄漏）。
    /// </summary>
    public static class TerritoryPanelManager
    {
        private const int PanelLayerOrder = 104;

        private static GauntletLayer _layer;
        private static TerritoryPanelVM _vm;
        private static ScreenBase _hostScreen;
        private static GauntletMovieIdentifier _movie;

        public static bool IsOpen => _layer != null;

        /// <summary>外界改了数据（如押送车队出发/归来）后要求面板重画</summary>
        public static void RefreshView()
        {
            try
            {
                if (!IsOpen || _vm == null) return;
                if (!IsHostUsable()) return;
                _vm.Refresh();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("TerritoryPanelManager.RefreshView异常", ex);
            }
        }

        public static void Open()
        {
            if (IsOpen)
            {
                try
                {
                    if (!IsHostUsable()) { Cleanup(); }
                    else { _vm.Refresh(); ScreenManager.TrySetFocus(_layer); return; }
                }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("TerritoryPanelManager.Open(已开着)异常", ex);
                    Cleanup();
                }
            }

            try
            {
                _hostScreen = ScreenManager.TopScreen;
                if (_hostScreen == null)
                {
                    MeritModSubModule.LogError("TerritoryPanelManager.Open: TopScreen为null", null);
                    return;
                }

                _vm = new TerritoryPanelVM();
                _layer = new GauntletLayer("TerritoryPanelLayer", PanelLayerOrder, false);
                _movie = _layer.LoadMovie("TerritoryPanel", _vm);
                _layer.IsFocusLayer = true;
                _layer.InputRestrictions.SetInputRestrictions(true, InputUsageMask.All);

                ScreenManager.OnPushScreen += OnScreenPushed;
                ScreenManager.OnPopScreen += OnScreenPopped;

                _hostScreen.AddLayer(_layer);
                ScreenManager.TrySetFocus(_layer);

                MeritModSubModule.LogInfo(string.Format(
                    "[领地管理] 面板已打开（层序={0}，宿主={1}）", PanelLayerOrder, _hostScreen.GetType().Name));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("TerritoryPanelManager.Open异常", ex);
                Cleanup();
            }
        }

        public static void Close()
        {
            if (!IsOpen) return;
            try
            {
                TearDownLayer();
                MeritModSubModule.LogInfo("[领地管理] 面板已关闭");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("TerritoryPanelManager.Close异常", ex);
                Cleanup();
            }
        }

        /// <summary>
        /// 每帧（由 `MeritModSubModule.OnApplicationTick` 调用）。
        /// ⚠️ ESC 的裁决权在调用方：只有 `canConsumeEscape == true`（= 没有原生 Inquiry 在吃 ESC）时才响应。
        /// </summary>
        public static void Tick(float dt, bool canConsumeEscape)
        {
            if (!IsOpen) return;
            try
            {
                if (canConsumeEscape && Input.IsKeyPressed(InputKey.Escape))
                    Close();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("TerritoryPanelManager.Tick异常（已自停，不再响应 ESC）", ex);
                Cleanup();
                MeritModSubModule.LogInfo("[领地管理] Tick 异常 ⇒ 已卸掉面板层，ESC 交还原生");
            }
        }

        private static void TearDownLayer()
        {
            try { ScreenManager.OnPushScreen -= OnScreenPushed; } catch { }
            try { ScreenManager.OnPopScreen -= OnScreenPopped; } catch { }

            if (_hostScreen != null && _layer != null)
            {
                if (!IsHostUsable())
                {
                    MeritModSubModule.LogError(
                        "TerritoryPanelManager: 宿主 Screen 已失效 ⇒ 跳过 RemoveLayer，仅做句柄清理", null);
                }
                else
                {
                    _hostScreen.RemoveLayer(_layer);
                }
            }

            if (_layer != null)
            {
                ScreenManager.TryLoseFocus(_layer);
                if (_movie != null)
                {
                    try { _layer.ReleaseMovie(_movie); }
                    catch (Exception ex) { MeritModSubModule.LogError("[领地管理] ReleaseMovie异常", ex); }
                }
            }

            _movie = null;
            _layer = null;

            try { _vm?.OnFinalize(); }
            catch (Exception ex) { MeritModSubModule.LogError("[领地管理] VM.OnFinalize异常", ex); }
            _vm = null;
            _hostScreen = null;
        }

        private static void Cleanup()
        {
            try { ScreenManager.OnPushScreen -= OnScreenPushed; } catch { }
            try { ScreenManager.OnPopScreen -= OnScreenPopped; } catch { }
            _movie = null;
            _layer = null;
            _vm = null;
            _hostScreen = null;
        }

        private static bool IsHostUsable()
        {
            try
            {
                if (_hostScreen == null) return false;
                if (_hostScreen.IsFinalized) return false;
                return true;
            }
            catch { return false; }
        }

        private static void OnScreenPushed(ScreenBase screen)
        {
            try
            {
                if (!IsOpen) return;
                MeritModSubModule.LogInfo("[领地管理] 有新界面压栈 ⇒ 先收起面板（防层残留）");
                Close();
            }
            catch (Exception ex) { MeritModSubModule.LogError("[领地管理] OnPushScreen 收尾异常", ex); }
        }

        private static void OnScreenPopped(ScreenBase screen)
        {
            try
            {
                if (!IsOpen) return;
                if (!ReferenceEquals(screen, _hostScreen)) return;
                MeritModSubModule.LogInfo("[领地管理] 宿主界面已弹出 ⇒ 卸掉面板层");
                Close();
            }
            catch (Exception ex) { MeritModSubModule.LogError("[领地管理] OnPopScreen 收尾异常", ex); }
        }
    }
}
