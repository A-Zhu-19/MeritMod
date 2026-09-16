using System;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Engine.GauntletUI;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;
using TaleWorlds.ScreenSystem;

namespace MeritMod.UI
{
    /// <summary>
    /// 荣军院产业面板的 Layer 管理器：叠加 GauntletLayer 加载 `MeritIndustryPanel` movie。
    /// 做法照抄项目现成的 `TavernPanelManager`（同一套 Layer 生命周期）。
    /// ⚠️ movie 名 = 部署副本 `MeritMod\GUI\Prefabs\` 里的面板 XML 文件名（**不带**版本后缀）。
    /// </summary>
    public static class MeritIndustryPanelManager
    {
        private static GauntletLayer _layer;
        private static MeritMod.Core.MeritIndustryPanelVM _vm;
        private static ScreenBase _hostScreen;

        public static bool IsOpen { get { return _layer != null; } }

        public static void Open(Settlement s)
        {
            if (IsOpen) return;
            try
            {
                if (s == null)
                {
                    MeritModSubModule.LogError("MeritIndustryPanelManager.Open: 据点为 null", null);
                    return;
                }

                _hostScreen = ScreenManager.TopScreen;
                if (_hostScreen == null)
                {
                    MeritModSubModule.LogError("MeritIndustryPanelManager.Open: TopScreen为null", null);
                    return;
                }

                _vm = new MeritMod.Core.MeritIndustryPanelVM(s);
                _layer = new GauntletLayer("MeritIndustryPanelLayer", 101, false);
                _layer.LoadMovie("MeritIndustryPanel", _vm);
                _layer.IsFocusLayer = true;
                _layer.InputRestrictions.SetInputRestrictions(true, InputUsageMask.All);

                _hostScreen.AddLayer(_layer);
                ScreenManager.TrySetFocus(_layer);

                MeritModSubModule.LogInfo("荣军院产业面板已打开");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritIndustryPanelManager.Open异常", ex);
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
                MeritModSubModule.LogInfo("荣军院产业面板已关闭");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritIndustryPanelManager.Close异常", ex);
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
