using System;
using System.Collections.Generic;
using MeritMod.Core;
using TaleWorlds.Engine.GauntletUI;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;
using TaleWorlds.ScreenSystem;

namespace MeritMod.UI
{
    /// <summary>
    /// 可复用人员选择小面板的 Layer 管理器（层序 104，叠在调度台 103 之上）。
    /// </summary>
    public static class SquirePickerPanelManager
    {
        private const int PanelLayerOrder = 104;

        private static GauntletLayer _layer;
        private static SquirePickerPanelVM _vm;
        private static ScreenBase _hostScreen;
        private static GauntletMovieIdentifier _movie;
        private static Action _onCancelCb;

        public static bool IsOpen => _layer != null;

        public static void Open(string title, string desc, List<SquirePickerOption> options,
            int minSelect, int maxSelect, string confirmText, Action<List<string>> onConfirm, Action onCancel = null, bool enableSquireFilter = false)
        {
            if (IsOpen) Close(true);
            try
            {
                _hostScreen = ScreenManager.TopScreen;
                if (_hostScreen == null)
                {
                    MeritModSubModule.LogError("SquirePickerPanelManager.Open: TopScreen为null", null);
                    return;
                }

                _onCancelCb = onCancel;
                _vm = new SquirePickerPanelVM(title, desc, options, minSelect, maxSelect, confirmText, onConfirm, onCancel, enableSquireFilter);
                _layer = new GauntletLayer("SquirePickerPanelLayer", PanelLayerOrder, false);
                _movie = _layer.LoadMovie("SquirePickerPanel", _vm);
                _layer.IsFocusLayer = true;
                _layer.InputRestrictions.SetInputRestrictions(true, InputUsageMask.All);

                _hostScreen.AddLayer(_layer);
                ScreenManager.TrySetFocus(_layer);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquirePickerPanelManager.Open异常", ex);
                Cleanup();
            }
        }

        public static void HandleEscape()
        {
            var cb = _onCancelCb;
            Close(true);
            cb?.Invoke();
        }

        public static void Close(bool fromCancel)
        {
            if (!IsOpen) return;
            try
            {
                if (_hostScreen != null && _layer != null)
                {
                    try { _hostScreen.RemoveLayer(_layer); } catch { }
                }
                if (_layer != null)
                {
                    ScreenManager.TryLoseFocus(_layer);
                    if (_movie != null)
                    {
                        try { _layer.ReleaseMovie(_movie); } catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquirePickerPanelManager.Close异常", ex);
            }
            finally
            {
                try { _vm?.OnFinalize(); } catch { }
                Cleanup();
                if (SquireCommandPanelManager.IsOpen)
                {
                    SquireCommandPanelManager.RefreshView();
                    SquireCommandPanelManager.RestoreFocus();
                }
            }
        }

        private static void Cleanup()
        {
            _movie = null;
            _layer = null;
            _vm = null;
            _hostScreen = null;
            _onCancelCb = null;
        }
    }
}
