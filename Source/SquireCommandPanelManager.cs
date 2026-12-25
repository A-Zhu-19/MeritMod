using System;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.Core;
using TaleWorlds.Engine.GauntletUI;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;
using TaleWorlds.ScreenSystem;

namespace MeritMod.UI
{
    /// <summary>
    /// 【侍从调度台】面板的 Layer 管理器 —— 做法与 `SquireArchivePanelManager` 同构
    /// （同一套 GauntletLayer 生命周期：Open 叠层 / Close 卸层 / Tick 处理 Esc）。
    ///
    /// ⚠️ 层序 = 103：**必须高于**军务台 Hub(90) 与另外三个旧面板(100/101/102)，
    ///   这样从 Hub 点开时是"叠在 Hub 上"，关掉后露出 Hub。
    /// ⚠️ movie 名 = 部署副本 `MeritMod\GUI\Prefabs\` 里的面板 XML 文件名（**不带**版本后缀）。
    /// ⚠️ 本面板的指令**只调 `SquirePartyBrain` 的既有出口**（与对话同一条路），不自己写第二套逻辑；
    ///   态势是"打开时 + 每次下令后"刷新的**只读快照**，面板自己**不做每帧 tick**。
    /// </summary>
    public static class SquireCommandPanelManager
    {
        private const int PanelLayerOrder = 103;

        private static GauntletLayer _layer;
        private static SquireCommandPanelVM _vm;
        private static ScreenBase _hostScreen;
        private static GauntletMovieIdentifier _movie;
        private static bool _hadOverlay;
        private static SquireCommandPanelState _pendingReturn;
        private static string _pendingReturnKind = "";
        private static int _returnArmedAt;
        private static int _reopenStartedAt;

        public static void TickOverlay(bool overlay)
        {
            if (!IsOpen) { _hadOverlay = false; return; }
            if (_hadOverlay && !overlay) { RefreshView(); RestoreFocus(); }
            _hadOverlay = overlay;
        }

        public static bool IsOpen => _layer != null;

        public static void Open(SquireCommandPanelState restoreState = null)
        {
            if (IsOpen) return;

            try
            {
                _hostScreen = ScreenManager.TopScreen;
                if (_hostScreen == null)
                {
                    MeritModSubModule.LogError("SquireCommandPanelManager.Open: TopScreen为null", null);
                    return;
                }

                _vm = new SquireCommandPanelVM();
                if (restoreState != null) _vm.RestoreState(restoreState);
                _layer = new GauntletLayer("SquireCommandPanelLayer", PanelLayerOrder, false);
                _movie = _layer.LoadMovie("SquireCommandPanel", _vm);
                _layer.IsFocusLayer = true;
                _layer.InputRestrictions.SetInputRestrictions(true, InputUsageMask.All);

                _hostScreen.AddLayer(_layer);
                ScreenManager.TrySetFocus(_layer);

                MeritModSubModule.LogInfo(string.Format("[调度台] 侍从调度台已打开（层序={0}）", PanelLayerOrder));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireCommandPanelManager.Open异常", ex);
                Cleanup();
            }
        }

        public static void Close()
        {
            if (!IsOpen) return;

            try
            {
                if (_hostScreen != null && _layer != null)
                {
                    if (IsHostUsable()) _hostScreen.RemoveLayer(_layer);
                    else MeritModSubModule.LogError(
                        "SquireCommandPanelManager: 宿主 Screen 已失效 ⇒ 跳过 RemoveLayer，仅做句柄清理", null);
                }

                if (_layer != null)
                {
                    ScreenManager.TryLoseFocus(_layer);
                    if (_movie != null)
                    {
                        try { _layer.ReleaseMovie(_movie); }
                        catch (Exception ex) { MeritModSubModule.LogError("[调度台] ReleaseMovie异常", ex); }
                    }
                }

                _movie = null;
                _layer = null;

                try { _vm?.OnFinalize(); }
                catch (Exception ex) { MeritModSubModule.LogError("[调度台] VM.OnFinalize异常", ex); }
                _vm = null;
                _hostScreen = null;

                MeritModSubModule.LogInfo("[调度台] 侍从调度台已关闭");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireCommandPanelManager.Close异常", ex);
                Cleanup();
            }
        }

        public static void RequestNative(Hero hero, string action)
        {
            string reason = SquireCommandService.GetBlockedReason(hero, action);
            if (!string.IsNullOrEmpty(reason))
            {
                _vm?.SetFeedback(reason);
                MeritModSubModule.LogInfo("[侍从调度] 原生管理未执行：" + action + "｜" + reason);
                return;
            }
            if (action == SquireCommandService.Disband)
            {
                InformationManager.ShowInquiry(new InquiryData("解散侍从部队",
                    "先接收需要的士兵；关闭交接界面后，剩余士兵就地遣散，侍从回到主队。确定继续？",
                    true, true, "继续", "取消", () => StartNative(hero, action),
                    () => { RefreshView(); RestoreFocus(); }), false);
            }
            else StartNative(hero, action);
        }

        private static void StartNative(Hero hero, string action)
        {
            try
            {
                string reason = SquireCommandService.GetBlockedReason(hero, action);
                if (!string.IsNullOrEmpty(reason)) { _vm?.SetFeedback(reason); return; }
                var state = Game.Current?.GameStateManager?.ActiveState;
                bool fromMap = state is MapState;
                bool returnableAction = action == SquireCommandService.Troops || action == SquireCommandService.Equipment;
                if (!(state is PartyState) && !(fromMap && returnableAction))
                {
                    _vm?.SetFeedback("当前不在部队界面，管理操作未执行。");
                    MeritModSubModule.LogInfo("[侍从调度] 原生管理未执行：ActiveState=" + state?.GetType().Name);
                    return;
                }
                // 管理士兵/管理装备：记录点击时的页面/选中项，原生界面确认或取消关闭后返回同一个调度台界面。
                var panelState = returnableAction && _vm != null ? _vm.CaptureState() : null;
                MeritHubPanelManager.CloseAll();
                Close();
                // 先让当前部队界面完成对账，避免 PartyScreenSession 被下一层覆盖。
                if (!fromMap) PartyScreenClosePatch.ForceClosePartyPresentation(true, false);
                MeritDeferredAction.Enqueue(() =>
                {
                    if (!fromMap && ReferenceEquals(Game.Current?.GameStateManager?.ActiveState, state))
                    {
                        MeritModSubModule.LogInfo("[侍从调度] 旧部队界面尚未退出，原生管理未执行：" + action);
                        InformationManager.DisplayMessage(new InformationMessage("部队界面尚未关闭，本次管理未执行。"));
                        return;
                    }
                    bool opened = SquireCommandService.OpenNative(hero, action);
                    if (opened && panelState != null)
                    {
                        _pendingReturn = panelState;
                        _pendingReturnKind = action;
                        _returnArmedAt = Environment.TickCount;
                        MeritModSubModule.LogInfo("[侍从调度] 已进入原生" + NativeActionLabel(action) + "界面；关闭后返回调度台");
                    }
                });
            }
            catch (Exception ex) { MeritModSubModule.LogError("侍从调度原生管理跳转失败", ex); }
        }

        private static string NativeActionLabel(string action)
        {
            return action == SquireCommandService.Equipment ? "管理装备" : (action == SquireCommandService.Troops ? "管理士兵" : action);
        }

        /// <summary>由 PartyScreenClosePatch.Postfix 调用；只有“从调度台进入管理士兵”这一次关闭才安排返回。</summary>
        public static void OnPartyScreenClosed(bool fromCancel)
        {
            if (_pendingReturn == null || _pendingReturnKind != SquireCommandService.Troops) return;
            BeginReopenAfterNative(fromCancel ? "取消" : "确认");
        }

        /// <summary>
        /// 由 InventoryVMFinalizePatch.Postfix 调用：管理装备界面关闭（确认或取消都走 OnFinalize）后返回调度台。
        /// 原生物品栏/仓库/交易等其它装备界面关闭时也会触发本回调，但 _pendingReturnKind 不是 Equipment 就直接忽略。
        /// </summary>
        public static void OnInventoryScreenClosed()
        {
            if (_pendingReturn == null || _pendingReturnKind != SquireCommandService.Equipment) return;
            BeginReopenAfterNative("关闭");
        }

        private static void BeginReopenAfterNative(string how)
        {
            if (_pendingReturn == null) return;
            if (Environment.TickCount - _returnArmedAt > 60000)
            {
                _pendingReturn = null;
                _pendingReturnKind = "";
                return;
            }
            var st = _pendingReturn;
            string kind = _pendingReturnKind;
            _pendingReturn = null;
            _pendingReturnKind = "";
            _reopenStartedAt = Environment.TickCount;
            try
            {
                MeritModSubModule.LogInfo(string.Format("[侍从调度] 原生{0}界面已关闭（{1}），准备返回调度台",
                    NativeActionLabel(kind), how));
                MeritDeferredAction.Enqueue(() => TryReopenAfterNative(st, 0, kind));
            }
            catch (Exception ex) { MeritModSubModule.LogError("SquireCommandPanelManager.BeginReopenAfterNative异常", ex); }
        }

        private static void TryReopenAfterNative(SquireCommandPanelState st, int frames, string kind)
        {
            try
            {
                if (frames > 300 || Environment.TickCount - _reopenStartedAt > 8000)
                {
                    MeritModSubModule.LogInfo("[侍从调度] 返回调度台超时，未自动重开（可重新打开军务台）");
                    return;
                }
                if (MeritHubPanelManager.IsOpen || SquirePickerPanelManager.IsOpen || SquireRecruitPrefPanelManager.IsOpen
                    || MeritMod.UI.FormationTodoPanelManager.IsOpen)
                {
                    MeritModSubModule.LogInfo("[侍从调度] 已有其它界面打开，放弃自动返回调度台");
                    return;
                }
                var active = Game.Current?.GameStateManager?.ActiveState;
                // 等原生 PartyState / InventoryState 完全退栈后再重开，避免把调度台叠在正在关闭的原生界面之上。
                if (active is PartyState || active is InventoryState || active == null || ScreenManager.TopScreen == null
                    || InformationManager.IsAnyInquiryActive())
                {
                    MeritDeferredAction.Enqueue(() => TryReopenAfterNative(st, frames + 1, kind));
                    return;
                }
                Open(st);
                if (_vm != null)
                    _vm.SetFeedback(kind == SquireCommandService.Equipment
                        ? "已从管理装备返回；装备与部队状态已刷新。"
                        : "已从管理士兵返回；部队人数与名单已刷新。");
                if (IsOpen) MeritModSubModule.LogInfo("[侍从调度] 已返回点击“" + NativeActionLabel(kind) + "”的调度台界面");
                else MeritModSubModule.LogInfo("[侍从调度] 返回调度台失败（宿主 Screen 不可用）");
            }
            catch (Exception ex) { MeritModSubModule.LogError("SquireCommandPanelManager.TryReopenAfterNative异常", ex); }
        }

        public static void HandleEscape()
        {
            if (_vm?.GoBack() == true) return;
            Close();
        }

        public static void RestoreFocus()
        {
            if (_layer != null) ScreenManager.TrySetFocus(_layer);
        }

        /// <summary>刷新态势快照（面板打开后 / 每次下令后由 VM 自己调）</summary>
        public static void RefreshView()
        {
            try
            {
                if (_vm == null) return;
                if (!IsHostUsable()) return;
                _vm.Refresh();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireCommandPanelManager.RefreshView异常", ex);
            }
        }

        /// <summary>
        /// ⚠️ ESC 的处理权**不在这里**（由 `MeritModSubModule.OnApplicationTick` 的输入栈统一裁决）：
        /// 本类**没有** `Tick(float dt)`，也**不自行订阅** `Input.IsKeyPressed` ——
        /// 否则会出现"调度台的 ESC 与 Hub/原生各自的 ESC 同帧各关一次"。
        /// 关闭入口 = 面板右上 ✕（`ExecuteClose`）与调用方（Hub 的 `CloseChildren` / `CloseAll`）。
        /// </summary>
        private static void Cleanup()
        {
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
            catch
            {
                return false;
            }
        }
    }
}
