using System;
using TaleWorlds.Engine.GauntletUI;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;
using TaleWorlds.ScreenSystem;

namespace MeritMod.UI
{
    /// <summary>
    /// 【批量晋升面板】Layer 管理器（照 `MeritPanelManager` 的写法：在当前 Screen 上叠 GauntletLayer）。
    /// </summary>
    public static class BatchPromotePanelManager
    {
        private static GauntletLayer _layer;
        private static BatchPromotePanelVM _vm;
        private static ScreenBase _hostScreen;

        public static bool IsOpen { get { return _layer != null; } }

        public static void Open()
        {
            if (IsOpen) return;
            try
            {
                _hostScreen = ScreenManager.TopScreen;
                if (_hostScreen == null)
                {
                    MeritModSubModule.LogError("BatchPromotePanelManager.Open: TopScreen 为 null", null);
                    return;
                }

                _vm = new BatchPromotePanelVM();
                _layer = new GauntletLayer("BatchPromotePanelLayer", 101, false);
                _layer.LoadMovie("BatchPromotePanel", _vm);
                _layer.IsFocusLayer = true;
                _layer.InputRestrictions.SetInputRestrictions(true, InputUsageMask.All);

                _hostScreen.AddLayer(_layer);
                ScreenManager.TrySetFocus(_layer);
                MeritModSubModule.LogInfo("批量晋升面板已打开");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("BatchPromotePanelManager.Open异常", ex);
                Cleanup();
            }
        }

        public static void Close()
        {
            if (!IsOpen) return;
            try
            {
                if (_hostScreen != null && _layer != null) _hostScreen.RemoveLayer(_layer);
                if (_layer != null)
                {
                    ScreenManager.TryLoseFocus(_layer);
                    _layer = null;
                }
                if (_vm != null) { _vm.OnFinalize(); _vm = null; }
                _hostScreen = null;
                MeritModSubModule.LogInfo("批量晋升面板已关闭");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("BatchPromotePanelManager.Close异常", ex);
                Cleanup();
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
