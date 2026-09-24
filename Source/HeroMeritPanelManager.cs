using System;
using TaleWorlds.Engine.GauntletUI;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;
using TaleWorlds.ScreenSystem;

namespace MeritMod.UI
{
    /// <summary>
    /// 【英雄功勋】面板 Layer 管理器 —— 做法与 `SquireArchivePanelManager` 完全一致
    /// （同一套 GauntletLayer 生命周期：Open 叠层 / Close 卸层 / Tick 处理 Esc）。
    /// </summary>
    public static class HeroMeritPanelManager
    {
        private static GauntletLayer _layer;
        private static HeroMeritPanelVM _vm;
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
                    MeritModSubModule.LogError("HeroMeritPanelManager.Open: TopScreen为null", null);
                    return;
                }

                _vm = new HeroMeritPanelVM();
                _layer = new GauntletLayer("HeroMeritPanelLayer", 101, false);
                _layer.LoadMovie("HeroMeritPanel", _vm);
                _layer.IsFocusLayer = true;
                _layer.InputRestrictions.SetInputRestrictions(true, InputUsageMask.All);

                _hostScreen.AddLayer(_layer);
                ScreenManager.TrySetFocus(_layer);

                MeritModSubModule.LogInfo("英雄功勋面板已打开");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("HeroMeritPanelManager.Open异常", ex);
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
                MeritModSubModule.LogInfo("英雄功勋面板已关闭");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("HeroMeritPanelManager.Close异常", ex);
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
