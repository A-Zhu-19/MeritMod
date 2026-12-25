using System;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Engine.GauntletUI;
using TaleWorlds.Library;
using TaleWorlds.ScreenSystem;

namespace MeritMod.UI
{
    /// <summary>「部队编制 · 待办」独立界面的 Layer 管理器。位于编制面板之上，关闭时把焦点还回编制面板。</summary>
    public static class FormationTodoPanelManager
    {
        private const int TopLayerOrder = 1_000_100;
        private static GauntletLayer _layer;
        private static TodoGlobalLayer _global;
        private static MeritMod.Core.FormationTodoPanelVM _vm;
        private static bool _queuedAutoOpen;

        public static bool IsOpen { get { return _layer != null; } }

        public static void Open(bool fromNotification = false)
        {
            try
            {
                if (IsOpen) { RefreshView(); return; }
                _vm = new MeritMod.Core.FormationTodoPanelVM();
                _layer = new GauntletLayer("FormationTodoPanelLayer", TopLayerOrder, false);
                _layer.LoadMovie("FormationTodoPanel", _vm);
                _layer.IsFocusLayer = true;
                _layer.InputRestrictions.SetInputRestrictions(true, InputUsageMask.All);
                _global = new TodoGlobalLayer(_layer);
                ScreenManager.AddGlobalLayer(_global, true);
                ScreenManager.TrySetFocus(_layer);
                MeritModSubModule.LogInfo("[部队编制] 打开待办界面");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("FormationTodoPanelManager.Open异常", ex);
                Cleanup();
            }
        }

        /// <summary>
        /// 新待审批生成时的“待办弹窗”：由 FormationService 在安全评估窗口调用。
        /// 延时一帧再开，避免在 Campaign/Daily 事件栈里直接加层；若已有我方其它界面则只刷新不抢焦点。
        /// </summary>
        public static void NotifyPendingCreated(string approvalId)
        {
            try
            {
                if (IsOpen) { RefreshView(); return; }
                bool enabled = true;
                try { if (global::MeritMod.MeritModSettings.Instance != null) enabled = global::MeritMod.MeritModSettings.Instance.FormationTodoAutoPopup; } catch { }
                if (!enabled) return;
                if (_queuedAutoOpen) return;
                _queuedAutoOpen = true;
                MeritDeferredAction.Enqueue(() =>
                {
                    _queuedAutoOpen = false;
                    try
                    {
                        if (IsOpen) { RefreshView(); return; }
                        if (Campaign.Current == null) return;
                        if (MeritHubPanelManager.IsOpen || MeritHubPanelManager.HasOpenChild()) return;
                        if (SquireRecruitPrefPanelManager.IsOpen || SquirePickerPanelManager.IsOpen) return;
                        if (SquireCommandPanelManager.IsOpen) return;
                        if (InformationManager.IsAnyInquiryActive()) return;
                        Open(true);
                        MeritModSubModule.LogInfo("[部队编制] 新待审批 " + (approvalId ?? "?") + " → 自动弹出待办窗口");
                    }
                    catch (Exception ex) { MeritModSubModule.LogError("FormationTodoPanelManager.NotifyPendingCreated延迟打开异常", ex); }
                });
            }
            catch (Exception ex) { MeritModSubModule.LogError("FormationTodoPanelManager.NotifyPendingCreated异常", ex); }
        }

        public static void RefreshView()
        {
            try { if (IsOpen && _vm != null) _vm.Refresh(); } catch { }
        }

        public static void Close()
        {
            if (!IsOpen) return;
            try
            {
                if (_global != null) ScreenManager.RemoveGlobalLayer(_global);
                if (_layer != null) ScreenManager.TryLoseFocus(_layer);
            }
            catch (Exception ex) { MeritModSubModule.LogError("FormationTodoPanelManager.Close异常", ex); }
            finally
            {
                Cleanup();
                try { SquireRecruitPrefPanelManager.RestoreFocus(); } catch { }
            }
        }

        private static void Cleanup()
        {
            _layer = null;
            _global = null;
            _vm = null;
        }

        private sealed class TodoGlobalLayer : GlobalLayer
        {
            public TodoGlobalLayer(GauntletLayer layer) { Layer = layer; }
        }
    }
}
