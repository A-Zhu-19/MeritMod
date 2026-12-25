using System;
using System.Collections.Generic;
using MeritMod.Core.Formations;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>「部队编制 · 待办」独立界面：集中展示所有队伍的待审批转训申请并逐条批准/稍后/拒绝。</summary>
    public class FormationTodoPanelVM : ViewModel
    {
        private MBBindingList<FormationTodoItemVM> _items = new MBBindingList<FormationTodoItemVM>();
        private string _summaryText = "";
        private string _feedbackText = "";
        private bool _hasItems;

        [DataSourceProperty] public MBBindingList<FormationTodoItemVM> Items { get => _items; private set { _items = value; OnPropertyChanged("Items"); } }
        [DataSourceProperty] public string SummaryText { get => _summaryText; set { if (value != _summaryText) { _summaryText = value; OnPropertyChanged("SummaryText"); } } }
        [DataSourceProperty] public string FeedbackText { get => _feedbackText; set { if (value != _feedbackText) { _feedbackText = value; OnPropertyChanged("FeedbackText"); } } }
        [DataSourceProperty] public bool HasItems { get => _hasItems; private set { if (value != _hasItems) { _hasItems = value; OnPropertyChanged("HasItems"); OnPropertyChanged("IsEmpty"); } } }
        [DataSourceProperty] public bool IsEmpty { get { return !_hasItems; } }

        public FormationTodoPanelVM()
        {
            Refresh();
        }

        public void Refresh()
        {
            try
            {
                var list = new MBBindingList<FormationTodoItemVM>();
                var parties = FormationStore.Data.Parties;
                if (parties != null)
                {
                    foreach (var plan in parties)
                    {
                        if (plan == null) continue;
                        var rec = FormationService.LatestPending(plan);
                        if (rec == null) continue;
                        string name = plan.DisplayName;
                        try
                        {
                            var ctx = FormationParties.FindByKey(plan.PartyKey);
                            if (ctx != null && !string.IsNullOrEmpty(ctx.DisplayName)) name = ctx.DisplayName;
                        }
                        catch { }
                        if (string.IsNullOrEmpty(name)) name = plan.PartyKey ?? "?";
                        string detail = string.Format("审批号 {0} · 申请日 {1} · 玩家承诺上限 {2} · 任务 {3} 人",
                            rec.Id, rec.CreatedDay, rec.PlayerCap, rec.TaskCount);
                        list.Add(new FormationTodoItemVM(this, plan.PartyKey ?? "", name, rec.Summary ?? "", detail));
                    }
                }
                Items = list;
                HasItems = list.Count > 0;
                SummaryText = list.Count > 0
                    ? string.Format("共有 {0} 项待审批转训申请。批准时重新校验名册、保护与报价；余额和安全写入条件仍在实际结业时复核。", list.Count)
                    : "当前没有待审批转训申请。";
                FeedbackText = "";
            }
            catch (Exception ex) { MeritModSubModule.LogError("FormationTodoPanelVM.Refresh异常", ex); }
        }

        private void RefreshMain()
        {
            try { MeritMod.UI.SquireRecruitPrefPanelManager.RefreshView(); } catch { }
        }

        public void Approve(string partyKey)
        {
            try
            {
                var ctx = FormationParties.FindByKey(partyKey);
                var plan = FormationStore.FindParty(partyKey);
                if (ctx == null || plan == null) { FeedbackText = "该队伍当前不可用，未执行批准。"; return; }
                bool ok = FormationService.ApprovePending(ctx, plan);
                string result = plan.LastSummary;
                Refresh();
                FeedbackText = ok
                    ? "已批准，已加入训练队列；回到大地图且队伍安全时推进。"
                    : "未批准：" + (string.IsNullOrEmpty(result) ? "审批明细已变化或自动整编已关闭。" : result);
                RefreshMain();
            }
            catch (Exception ex) { MeritModSubModule.LogError("FormationTodoPanelVM.Approve异常", ex); }
        }

        public void Postpone(string partyKey)
        {
            try
            {
                var ctx = FormationParties.FindByKey(partyKey);
                var plan = FormationStore.FindParty(partyKey);
                if (ctx == null || plan == null) { FeedbackText = "该队伍当前不可用，未执行稍后处理。"; return; }
                FormationService.PostponePending(ctx, plan);
                Refresh();
                FeedbackText = "已稍后处理，下一游戏日重新评估。";
                RefreshMain();
            }
            catch (Exception ex) { MeritModSubModule.LogError("FormationTodoPanelVM.Postpone异常", ex); }
        }

        public void Reject(string partyKey)
        {
            try
            {
                var ctx = FormationParties.FindByKey(partyKey);
                var plan = FormationStore.FindParty(partyKey);
                if (ctx == null || plan == null) { FeedbackText = "该队伍当前不可用，未执行拒绝。"; return; }
                FormationService.RejectPending(ctx, plan);
                Refresh();
                FeedbackText = "已拒绝本次申请，7 日后重新评估。";
                RefreshMain();
            }
            catch (Exception ex) { MeritModSubModule.LogError("FormationTodoPanelVM.Reject异常", ex); }
        }

        public void ExecuteRefresh() { Refresh(); }

        public void ExecuteClose()
        {
            try { MeritMod.UI.FormationTodoPanelManager.Close(); }
            catch (Exception ex) { MeritModSubModule.LogError("FormationTodoPanelVM.ExecuteClose异常", ex); }
        }
    }

    public class FormationTodoItemVM : ViewModel
    {
        private readonly FormationTodoPanelVM _owner;

        public FormationTodoItemVM(FormationTodoPanelVM owner, string partyKey, string name, string summary, string detail)
        {
            _owner = owner;
            PartyKey = partyKey ?? "";
            NameText = string.IsNullOrEmpty(name) ? "?" : name;
            SummaryText = summary ?? "";
            DetailText = detail ?? "";
        }

        public string PartyKey { get; private set; }
        [DataSourceProperty] public string NameText { get; private set; }
        [DataSourceProperty] public string SummaryText { get; private set; }
        [DataSourceProperty] public string DetailText { get; private set; }

        public void ExecuteApprove() { if (_owner != null) _owner.Approve(PartyKey); }
        public void ExecutePostpone() { if (_owner != null) _owner.Postpone(PartyKey); }
        public void ExecuteReject() { if (_owner != null) _owner.Reject(PartyKey); }
    }
}
