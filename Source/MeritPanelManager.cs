using System;
using MeritMod.Core;
using TaleWorlds.Engine.GauntletUI;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;
using TaleWorlds.ScreenSystem;

namespace MeritMod.UI
{
    /// <summary>
    /// 士兵功勋面板的Layer管理器
    /// 在当前Screen上叠加GauntletLayer加载MeritPanel movie
    /// </summary>
    public static class MeritPanelManager
    {
        private static GauntletLayer _layer;
        private static MeritPanelVM _vm;
        private static ScreenBase _hostScreen;

        public static bool IsOpen => _layer != null;

        /// <summary>
        /// 打开面板
        /// </summary>
        public static void Open()
        {
            if (IsOpen) return;

            try
            {
                _hostScreen = ScreenManager.TopScreen;
                if (_hostScreen == null)
                {
                    MeritModSubModule.LogError("MeritPanelManager.Open: TopScreen为null", null);
                    return;
                }

                _vm = new MeritPanelVM();
                _layer = new GauntletLayer("MeritPanelLayer", 100, false);
                if (MeritDebug.MasterEnabled)
                {
                    MeritModSubModule.LogInfo("[调试][面板加载] 调用LoadMovie(\"MeritPanel\")...");
                }
                _layer.LoadMovie("MeritPanel", _vm);
                if (MeritDebug.MasterEnabled)
                {
                    MeritModSubModule.LogInfo("[调试][面板加载] LoadMovie完成，Layer已创建");
                }
                _layer.IsFocusLayer = true;
                _layer.InputRestrictions.SetInputRestrictions(true, InputUsageMask.All);

                _hostScreen.AddLayer(_layer);
                ScreenManager.TrySetFocus(_layer);

                MeritModSubModule.LogInfo("士兵功勋面板已打开");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritPanelManager.Open异常", ex);
                Cleanup();
            }
        }

        /// <summary>
        /// 关闭面板
        /// </summary>
        public static void Close()
        {
            if (!IsOpen) return;

            try
            {
                if (_hostScreen != null && _layer != null)
                {
                    _hostScreen.RemoveLayer(_layer);
                }

                if (_layer != null)
                {
                    ScreenManager.TryLoseFocus(_layer);
                    _layer = null;
                }

                _vm?.OnFinalize();
                _vm = null;
                _hostScreen = null;

                MeritModSubModule.LogInfo("士兵功勋面板已关闭");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritPanelManager.Close异常", ex);
                Cleanup();
            }
        }

        /// <summary>
        /// 每帧Tick（处理ESC关闭）
        /// </summary>
        public static void Tick(float dt)
        {
            if (!IsOpen) return;

            if (Input.IsKeyPressed(InputKey.Escape))
            {
                // 如果履历面板打开着，先关履历
                if (_vm?.History != null && _vm.History.IsVisible)
                {
                    _vm.History.ExecuteClose();
                }
                else
                {
                    Close();
                }
            }
        }

        private static void Cleanup()
        {
            _layer = null;
            _vm = null;
            _hostScreen = null;
        }
    }
}
