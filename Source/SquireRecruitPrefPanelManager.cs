using System;
using MeritMod.Core;
using MeritMod.Core.Formations;
using TaleWorlds.Engine.GauntletUI;
using TaleWorlds.Library;
using TaleWorlds.ScreenSystem;

namespace MeritMod.UI
{
    /// <summary>「部队编制」面板 Layer 管理器（复用原自动募兵·兵种与比例面板）。</summary>
    public static class SquireRecruitPrefPanelManager
    {
        private const int TopLayerOrder = 1_000_000;
        private static GauntletLayer _layer;
        private static RecruitPrefGlobalLayer _global;
        private static MeritMod.Core.SquireRecruitPrefPanelVM _vm;
        private static bool _modalSuspended;

        public static bool IsOpen { get { return _layer != null; } }

        /// <summary>
        /// 从全局层（TopLayerOrder=1000000）调用游戏原生 TextInquiryData 时，
        /// 原生弹窗会被我们的 GauntletLayer 盖住（截图反馈：发布修订/套用确认看不到）。
        /// 这里先短暂卸载全局层并让出焦点，弹窗确认或取消后再把同一层装回去；
        /// VM / 草稿 / 滚动状态全部保留，不重开面板。
        /// </summary>
        public static void ShowNativeInquiry(TextInquiryData data)
        {
            if (data == null) return;
            if (_layer == null || _global == null || _modalSuspended)
            {
                InformationManager.ShowTextInquiry(data, false, false);
                return;
            }
            bool resumed = false;
            Action resume = () => { if (resumed) return; resumed = true; ResumeAfterModal(); };
            TextInquiryData wrapped;
            try
            {
                wrapped = new TextInquiryData(
                    data.TitleText, data.Text, data.IsAffirmativeOptionShown, data.IsNegativeOptionShown,
                    data.AffirmativeText, data.NegativeText,
                    new Action<string>(s =>
                    {
                        try { if (data.AffirmativeAction != null) data.AffirmativeAction(s); }
                        finally { resume(); }
                    }),
                    new Action(() =>
                    {
                        try { if (data.NegativeAction != null) data.NegativeAction(); }
                        finally { resume(); }
                    }),
                    data.IsInputObfuscated, data.TextCondition, data.SoundEventPath, data.DefaultInputText);
            }
            catch (Exception ex)
            {
                try { MeritModSubModule.LogError("SquireRecruitPrefPanelManager.ShowNativeInquiry包装异常", ex); } catch { }
                return;
            }
            try
            {
                try { FormationService.Log("[弹窗] 暂停编制层，显示原生框：" + (data.TitleText ?? "?")); } catch { }
                SuspendForModal();
                InformationManager.ShowTextInquiry(wrapped, false, false);
            }
            catch
            {
                resume();
                throw;
            }
        }

        private static void SuspendForModal()
        {
            if (_modalSuspended) return;
            _modalSuspended = true;
            try { ScreenManager.TryLoseFocus(_layer); } catch { }
            // 只停用层，绝不 RemoveGlobalLayer(默认 finalizeLayer:true) —— 那会 HandleFinalize 掉层，之后无法复用。
            // 与游戏自带 GauntletQueryManager 显示原生弹窗时使用同一套 SetSuspendLayer 语义。
            try { ScreenManager.SetSuspendLayer(_layer, true); } catch { }
        }

        private static void ResumeAfterModal()
        {
            if (!_modalSuspended) return;
            _modalSuspended = false;
            if (_layer == null || _global == null) return;
            try
            {
                ScreenManager.SetSuspendLayer(_layer, false);
                ScreenManager.TrySetFocus(_layer);
                try { FormationService.Log("[弹窗] 原生框结束，恢复编制层"); } catch { }
            }
            catch (Exception ex)
            {
                try { MeritModSubModule.LogError("SquireRecruitPrefPanelManager.ResumeAfterModal异常", ex); } catch { }
            }
        }

        /// <summary>按侍从档案打开：解析为当前带队的侍从独立部队上下文。</summary>
        public static void Open(SquireInfo info)
        {
            try
            {
                if (info == null)
                {
                    MeritModSubModule.LogError("SquireRecruitPrefPanelManager.Open: 侍从档案为 null", null);
                    return;
                }
                FormationPartyContext ctx = null;
                try
                {
                    var h = info.GetHero();
                    if (h != null && h.PartyBelongedTo != null) ctx = FormationParties.Resolve(h.PartyBelongedTo);
                }
                catch { }
                if (ctx == null)
                {
                    MeritModSubModule.LogError("SquireRecruitPrefPanelManager.Open: 侍从当前没有可编制的独立部队", null);
                    return;
                }
                OpenContext(ctx);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPrefPanelManager.Open异常", ex);
                Cleanup();
            }
        }

        public static void OpenByHero(TaleWorlds.CampaignSystem.Hero squireHero)
        {
            try
            {
                if (squireHero == null) return;
                var info = SquireManager.GetSquireByHero(squireHero);
                if (info == null)
                {
                    MeritModSubModule.LogError(string.Format(
                        "SquireRecruitPrefPanelManager.OpenByHero: {0} 不是侍从", squireHero.StringId), null);
                    return;
                }
                Open(info);
            }
            catch (Exception ex) { MeritModSubModule.LogError("SquireRecruitPrefPanelManager.OpenByHero异常", ex); }
        }

        /// <summary>按队伍键打开：主队、侍从独立部队或玩家家族分队。</summary>
        public static void OpenTeam(string teamKey)
        {
            try
            {
                if (IsOpen) Close();
                var ctx = FormationParties.FindByKey(teamKey);
                if (ctx == null)
                {
                    MeritModSubModule.LogError("SquireRecruitPrefPanelManager.OpenTeam: 找不到可编制队伍 " + teamKey, null);
                    return;
                }
                OpenContext(ctx);
            }
            catch (Exception ex) { MeritModSubModule.LogError("SquireRecruitPrefPanelManager.OpenTeam异常", ex); Cleanup(); }
        }

        private static void OpenContext(FormationPartyContext ctx)
        {
            if (IsOpen) return;
            try
            {
                _vm = new MeritMod.Core.SquireRecruitPrefPanelVM(ctx);
                _layer = new GauntletLayer("SquireRecruitPrefPanelLayer", TopLayerOrder, false);
                _layer.LoadMovie("SquireRecruitPrefPanel", _vm);
                _layer.IsFocusLayer = true;
                _layer.InputRestrictions.SetInputRestrictions(true, InputUsageMask.All);
                _global = new RecruitPrefGlobalLayer(_layer);
                ScreenManager.AddGlobalLayer(_global, true);
                ScreenManager.TrySetFocus(_layer);
                MeritDebug.Log("募兵", "[部队编制] 打开编制面板：" + (ctx.DisplayName ?? "?"));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPrefPanelManager.OpenContext异常", ex);
                Cleanup();
                throw;
            }
        }

        public static void Close()
        {
            if (!IsOpen) return;
            try
            {
                string heroName = _vm != null ? (_vm.SquireNameText ?? "") : "";
                MeritDebug.Log("募兵", "[部队编制] 关闭编制面板：" + heroName);
                if (_global != null) ScreenManager.RemoveGlobalLayer(_global);
                if (_layer != null) ScreenManager.TryLoseFocus(_layer);
            }
            catch (Exception ex) { MeritModSubModule.LogError("SquireRecruitPrefPanelManager.Close异常", ex); }
            finally { Cleanup(); }
        }

        /// <summary>待办等子界面关闭后把焦点还给编制面板。</summary>
        public static void RestoreFocus()
        {
            try { if (_layer != null && !_modalSuspended) ScreenManager.TrySetFocus(_layer); } catch { }
        }

        /// <summary>待办界面完成批准/稍后/拒绝后刷新编制面板上的队列与待办数量。</summary>
        public static void RefreshView()
        {
            try { if (_vm != null) _vm.Refresh(); } catch { }
        }

        private static void Cleanup()
        {
            _layer = null;
            _global = null;
            _vm = null;
            _modalSuspended = false;
        }

        private sealed class RecruitPrefGlobalLayer : GlobalLayer
        {
            public RecruitPrefGlobalLayer(GauntletLayer layer) { Layer = layer; }
        }
    }
}
