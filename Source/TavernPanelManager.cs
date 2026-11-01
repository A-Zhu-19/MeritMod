using System;
using TaleWorlds.Engine.GauntletUI;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;
using TaleWorlds.ScreenSystem;

namespace MeritMod.UI
{
    /// <summary>
    /// 荣军院面板 Layer 管理器：叠加 GauntletLayer 加载 TavernPanel movie。
    /// 做法照抄项目现成的 SquireArchivePanelManager（同一套 Layer 生命周期）。
    /// ⚠️ movie 名 = 部署副本里的面板 XML 文件名（不带版本后缀）。
    /// </summary>
    public static class TavernPanelManager
    {
        private static GauntletLayer _layer;
        private static TavernPanelVM _vm;
        private static ScreenBase _hostScreen;

        public static bool IsOpen { get { return _layer != null; } }

        /// <summary>打开「荣军院人手」面板。⚠️ 必须传**打开它的那一座院** ——
        /// 面板只列这座院的驻留者、只改这座院的岗位；不传院就没法界定范围（历史上因此出现过
        /// "在新院的面板里改到另一座院的岗位"）。</summary>
        public static void Open(TaleWorlds.CampaignSystem.Settlements.Settlement hall)
        {
            if (IsOpen) return;
            try
            {
                _hostScreen = ScreenManager.TopScreen;
                if (_hostScreen == null)
                {
                    MeritModSubModule.LogError("TavernPanelManager.Open: TopScreen为null", null);
                    return;
                }

                _vm = new TavernPanelVM(hall);
                _layer = new GauntletLayer("TavernPanelLayer", 101, false);
                _layer.LoadMovie("TavernPanel", _vm);
                _layer.IsFocusLayer = true;
                _layer.InputRestrictions.SetInputRestrictions(true, InputUsageMask.All);

                _hostScreen.AddLayer(_layer);
                ScreenManager.TrySetFocus(_layer);

                MeritModSubModule.LogInfo("荣军院面板已打开");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("TavernPanelManager.Open异常", ex);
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

                _vm = null;
                _hostScreen = null;
                MeritModSubModule.LogInfo("荣军院面板已关闭");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("TavernPanelManager.Close异常", ex);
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
