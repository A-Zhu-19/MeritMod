using System;
using TaleWorlds.Engine.GauntletUI;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;
using TaleWorlds.ScreenSystem;

namespace MeritMod.UI
{
    /// <summary>
    /// 侍从档案面板Layer管理器：叠加GauntletLayer加载SquireArchivePanel movie
    /// </summary>
    public static class SquireArchivePanelManager
    {
        private static GauntletLayer _layer;
        private static SquireArchivePanelVM _vm;
        private static ScreenBase _hostScreen;

        public static bool IsOpen => _layer != null;

        public static void Open()
        {
            if (IsOpen) return;
            try
            {
                _hostScreen = ScreenManager.TopScreen;
                if (_hostScreen == null)
                {
                    MeritModSubModule.LogError("SquireArchivePanelManager.Open: TopScreen为null", null);
                    return;
                }

                _vm = new SquireArchivePanelVM();
                _layer = new GauntletLayer("SquireArchivePanelLayer", 101, false);
                _layer.LoadMovie("SquireArchivePanel", _vm);
                _layer.IsFocusLayer = true;
                _layer.InputRestrictions.SetInputRestrictions(true, InputUsageMask.All);

                _hostScreen.AddLayer(_layer);
                ScreenManager.TrySetFocus(_layer);

                MeritModSubModule.LogInfo("侍从档案面板已打开");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireArchivePanelManager.Open异常", ex);
                Cleanup();
            }
        }

        public static void Close()
        {
            if (!IsOpen) return;
            try
            {
                if (_hostScreen != null && _layer != null)
                    _hostScreen.RemoveLayer(_layer);
                if (_layer != null)
                {
                    ScreenManager.TryLoseFocus(_layer);
                    _layer = null;
                }
                _vm?.OnFinalize();
                _vm = null;
                _hostScreen = null;
                MeritModSubModule.LogInfo("侍从档案面板已关闭");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireArchivePanelManager.Close异常", ex);
                Cleanup();
            }
        }

        public static void Tick(float dt)
        {
            if (!IsOpen) return;
            if (Input.IsKeyPressed(InputKey.Escape))
            {
                if (_vm?.History != null && _vm.History.IsVisible)
                    _vm.History.ExecuteClose();
                else
                    Close();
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
