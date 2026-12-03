using System;
using System.Collections.Generic;
using System.Linq;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.ViewModelCollection;
using TaleWorlds.Library;
using TaleWorlds.Core;
using TaleWorlds.Core.ViewModelCollection.ImageIdentifiers;
using TaleWorlds.Core.ViewModelCollection.Selector;

namespace MeritMod.UI
{
    /// <summary>调度台只保留选择与显示，所有动作交给共享服务。</summary>
    public class SquireCommandPanelVM : ViewModel
    {
        private string _selectedId;
        private string _countText = "";
        private string _detailText = "请选择侍从";
        private string _feedbackText = "";
        private int _filterIndex;   // 0=全部侍从，1=带队侍从
        private CampaignOptionSelectorVM _filterSelector;
        private MBBindingList<SquireCommandItemVM> _squires = new MBBindingList<SquireCommandItemVM>();
        [DataSourceProperty] public MBBindingList<SquireCommandItemVM> Squires { get => _squires; set { _squires = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string CountText { get => _countText; set { _countText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string DetailText { get => _detailText; set { _detailText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string FeedbackText { get => _feedbackText; set { _feedbackText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public CampaignOptionSelectorVM FilterSelector { get => _filterSelector; set { _filterSelector = value; OnPropertyChanged(); } }
        private string _menu = "Main";
        [DataSourceProperty] public bool IsMainMenu => _menu == "Main";
        [DataSourceProperty] public bool IsOrdersMenu => _menu == "Orders";
        [DataSourceProperty] public bool IsAttackMenu => _menu == "Attack";
        [DataSourceProperty] public bool IsDefenseMenu => _menu == "Defense";
        [DataSourceProperty] public bool IsRecruitMenu => _menu == "Recruit";
        [DataSourceProperty] public bool IsSubMenu => !IsMainMenu;
        [DataSourceProperty] public string MenuTitle => IsMainMenu ? "侍从管理" : IsOrdersMenu ? "行动指令" : IsAttackMenu ? "进攻指令" : IsDefenseMenu ? "防守指令" : "募兵指令";
        private void SetMenu(string menu)
        {
            _menu = menu;
            foreach (string property in new[] { nameof(IsMainMenu), nameof(IsOrdersMenu), nameof(IsAttackMenu), nameof(IsDefenseMenu), nameof(IsRecruitMenu), nameof(IsSubMenu), nameof(MenuTitle) }) OnPropertyChanged(property);
        }
        public void ExecuteOrders() { SetMenu("Orders"); }
        public void ExecuteAttackMenu() { SetMenu("Attack"); }
        public void ExecuteDefenseMenu() { SetMenu("Defense"); }
        public void ExecuteRecruitMenu() { SetMenu("Recruit"); }
        public bool GoBack()
        {
            if (IsMainMenu) return false;
            SetMenu(IsOrdersMenu ? "Main" : "Orders");
            return true;
        }
        public void ExecuteBack() { GoBack(); }
        public SquireCommandPanelVM()
        {
            FilterSelector = new CampaignOptionSelectorVM(
                new List<string> { "全部侍从", "带队侍从" }, 0, OnFilterSelected);
            Refresh();
        }

        private void OnFilterSelected(SelectorVM<SelectorItemVM> selector)
        {
            _filterIndex = selector != null ? selector.SelectedIndex : 0;
            Refresh();
        }
        public Hero SelectedHero => string.IsNullOrEmpty(_selectedId) ? null : SquireManager.GetSquireByStringId(_selectedId)?.GetHero();
        public void Refresh()
        {
            try
            {
                var list = new MBBindingList<SquireCommandItemVM>();
                int total = 0;
                foreach (SquireInfo info in SquireManager.Squires.ToArray())
                {
                    Hero hero = info?.GetHero();
                    if (hero == null || !hero.IsAlive || !SquireManager.IsSquire(hero)) continue;
                    total++;

                    // 与 Select() 的“是否独立带队”同出口，别另写一套判据。
                    if (_filterIndex == 1 && SquireFollowBehavior.GetIndependentParty(info) == null) continue;
                    list.Add(new SquireCommandItemVM(info, Select));
                }
                Squires = list;
                if (string.IsNullOrEmpty(_selectedId) || !list.Any(x => x.HeroId == _selectedId))
                    _selectedId = list.FirstOrDefault()?.HeroId;
                CountText = string.Format("侍从 {0}/{1} 人；独立带队 {2}/{3}", list.Count, total,
                    SquireRank.GetCurrentSquirePartyCount(), SquireRank.GetSquirePartyCapacity());
                Select(_selectedId);
            }
            catch (Exception ex) { MeritModSubModule.LogError("侍从调度刷新失败", ex); FeedbackText = "刷新失败，请查看运行日志"; }
        }
        private void Select(string id)
        {
            _selectedId = id;
            foreach (var item in Squires) item.IsSelected = item.HeroId == id;
            SquireInfo info = string.IsNullOrEmpty(id) ? null : SquireManager.GetSquireByStringId(id);
            Hero hero = info?.GetHero();
            if (hero == null) { DetailText = "没有可调度的侍从"; return; }
            MobileParty party = SquireFollowBehavior.GetIndependentParty(info);
            string status = hero.IsPrisoner ? "被俘" : info.PendingRebuild ? "待重建" :
                !string.IsNullOrEmpty(info.StationedHallId) ? "荣军院驻留" : party == null ? "未独立带队" : SquirePartyBrain.GetStateShortText(info);
            string troops = party == null ? "兵力：无独立部队" : string.Format("兵力：健康 {0} / 伤兵 {1} / 上限 {2}\n俘虏：{3}/{4}",
                party.Party.NumberOfHealthyMembers, party.Party.NumberOfWoundedTotalMembers,
                party.Party.PartySizeLimit, party.PrisonRoster.TotalManCount, party.Party.PrisonerSizeLimit);
            string job = SquireRecruitPartyService.HasActiveJob(hero) ? "募兵任务 " + SquireRecruitPartyService.DescribeProgress(hero) :
                info.PartyMode == SquirePartyMode.Raid ? "待劫掠村庄 " + (info.RaidQueueIds?.Count ?? 0) :
                info.PartyMode == SquirePartyMode.Assassinate ? "斩首目标：" + (info.AssassinateTargetName ?? "未指定") : "无募兵/劫掠/斩首进度";
            DetailText = string.Format("{0} · {1}\n状态：{2}\n{3}\n{4}\n自动募兵：{5}\n{6}",
                hero.Name, SquireRank.GetRankName(hero), status, troops, job, info.AutoRecruit ? "开" : "关",
                party == null ? "组建部队后可下达独立行动指令" : SquirePartyBrain.GetCommandSnapshot(party));
        }
        private void Order(string action)
        {
            Hero hero = SelectedHero;
            string reason = SquireCommandService.GetBlockedReason(hero, action);
            if (!string.IsNullOrEmpty(reason)) { FeedbackText = reason; MeritModSubModule.LogInfo("[侍从调度] 未执行：" + action + "｜" + reason); return; }
            bool ok = SquireCommandService.Execute(hero, action);
            FeedbackText = ok ? "指令已受理；目标选择取消时不改变原任务" : "指令未执行，请查看提示与运行日志";
            Refresh();
        }
        public void SetFeedback(string text) { FeedbackText = text; }
        public void ExecuteFollow() { Order("Follow"); }
        public void ExecuteRecall() { Order("Recall"); }
        public void ExecuteCancel() { Order("Cancel"); }
        public void ExecutePatrol() { Order("Patrol"); }
        public void ExecuteGarrison() { Order("Garrison"); }
        public void ExecuteRaid() { Order("Raid"); }
        public void ExecuteHarass() { Order("Harass"); }
        public void ExecuteAssassinate() { Order("Assassinate"); }
        public void ExecuteAutoRecruit() { Order("AutoRecruit"); }
        public void ExecuteRecruitPrefs() { Order("RecruitPrefs"); }
        public void ExecuteRecruit() { Order("Recruit"); }
        public void ExecuteCreate() { SquireCommandPanelManager.RequestNative(SelectedHero, "Create"); }
        public void ExecuteDisband() { SquireCommandPanelManager.RequestNative(SelectedHero, "Disband"); }
        public void ExecuteTroops() { SquireCommandPanelManager.RequestNative(SelectedHero, "Troops"); }
        public void ExecuteEquipment() { SquireCommandPanelManager.RequestNative(SelectedHero, "Equipment"); }
        public void ExecuteRefresh() { Refresh(); }
        public void ExecuteClose() { SquireCommandPanelManager.Close(); }
    }

    public class SquireCommandItemVM : ViewModel
    {
        private readonly Action<string> _select;
        private bool _selected;
        public string HeroId { get; }
        private string _text;
        private string _titleText;
        private string _infoText;
        [DataSourceProperty] public CharacterImageIdentifierVM Portrait { get; private set; }
        [DataSourceProperty] public string Text { get => _text; set { _text = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string TitleText { get => _titleText; private set { _titleText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string InfoText { get => _infoText; private set { _infoText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public bool IsSelected { get => _selected; set { _selected = value; OnPropertyChanged(); } }
        public SquireCommandItemVM(SquireInfo info, Action<string> select)
        {
            HeroId = info.HeroStringId;
            _select = select;
            Hero h = info.GetHero();
            Portrait = new CharacterImageIdentifierVM(CharacterCode.CreateFrom(h.CharacterObject));
            MobileParty p = SquireFollowBehavior.GetIndependentParty(info);
            TitleText = string.Format("{0} · {1}", h?.Name, SquireRank.GetRankName(h));
            InfoText = string.Format("{0}{1}",
                h != null && h.IsPrisoner ? "被俘" : info.PendingRebuild ? "待重建" : p == null ? "未带队" : SquirePartyBrain.GetStateShortText(info),
                p == null ? "" : string.Format("  {0}/{1}", p.MemberRoster.TotalManCount, p.Party.PartySizeLimit));
            Text = TitleText + "\n" + InfoText;
        }
        public void ExecuteSelect() { _select(HeroId); }
    }
}
