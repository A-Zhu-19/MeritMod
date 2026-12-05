using System;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Core.ViewModelCollection.ImageIdentifiers;
using TaleWorlds.Library;

namespace MeritMod.UI
{
    /// <summary>
    /// 战团折叠头 ViewModel：整条行点击选中/切换展开，下方挂载现代英雄风格的多侍从成员控件。
    /// </summary>
    public class WarbandGroupVM : ViewModel
    {
        private readonly Action<string> _onSelectWarband;
        private bool _isExpanded;
        private bool _isSelected;
        private string _wbName;
        private string _leaderText;
        private string _headerTitle;
        private string _headerSub;
        private MBBindingList<WarbandMemberItemVM> _members = new MBBindingList<WarbandMemberItemVM>();

        public string WarbandId { get; }

        [DataSourceProperty] public bool IsExpanded
        {
            get => _isExpanded;
            set
            {
                if (_isExpanded != value)
                {
                    _isExpanded = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(ExpandGlyph));
                    UpdateHeaderTitle();
                }
            }
        }
        [DataSourceProperty] public bool IsSelected { get => _isSelected; set { _isSelected = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string ExpandGlyph => _isExpanded ? "▼" : "▶";
        [DataSourceProperty] public string HeaderTitle { get => _headerTitle; private set { _headerTitle = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string HeaderSub { get => _headerSub; private set { _headerSub = value; OnPropertyChanged(); } }
        [DataSourceProperty] public MBBindingList<WarbandMemberItemVM> Members { get => _members; set { _members = value; OnPropertyChanged(); } }

        public WarbandGroupVM(SquireWarband wb, bool expanded, string selectedWarbandId, string selectedMemberId,
            Action<string> onSelectWarband, Action<string, string> onSelectMember)
        {
            WarbandId = wb.WarbandId;
            _onSelectWarband = onSelectWarband;
            _isExpanded = expanded;
            _isSelected = selectedWarbandId == wb.WarbandId;

            Hero leader = !string.IsNullOrEmpty(wb.LeaderHeroId) ? MeritDataManager.FindBoundHero(wb.LeaderHeroId) : null;
            string leaderText = leader != null
                ? string.Format("{0}({1})", leader.Name, SquireRank.GetRankName(leader))
                : "暂无队长";
            int cap = WarbandManager.GetCapacity(wb);
            int subCount = wb.MemberHeroIds != null ? wb.MemberHeroIds.Count : 0;
            int healthy, wounded, limit, activeParties;
            WarbandManager.GetStrengthSummary(wb, out healthy, out wounded, out limit, out activeParties);

            _wbName = wb.Name;
            _leaderText = leader != null ? leader.Name.ToString() : "暂无队长";
            UpdateHeaderTitle();
            HeaderSub = string.Format("下属 {0}/{1} 人｜在阵 {2} 人（{3}支带队）｜战绩 {4}战{5}胜",
                subCount, cap, healthy, activeParties, wb.TotalBattles, wb.TotalWins);

            if (leader != null)
            {
                Members.Add(new WarbandMemberItemVM(wb.WarbandId, leader, true,
                    selectedWarbandId == wb.WarbandId && selectedMemberId == leader.StringId,
                    onSelectMember));
            }
            if (wb.MemberHeroIds != null)
            {
                for (int i = 0; i < wb.MemberHeroIds.Count; i++)
                {
                    Hero mh = MeritDataManager.FindBoundHero(wb.MemberHeroIds[i]);
                    if (mh == null) continue;
                    Members.Add(new WarbandMemberItemVM(wb.WarbandId, mh, false,
                        selectedWarbandId == wb.WarbandId && selectedMemberId == mh.StringId,
                        onSelectMember));
                }
            }
        }

        private void UpdateHeaderTitle()
        {
            HeaderTitle = string.Format("{0} {1}（队长：{2}）", _isExpanded ? "▼" : "▶", _wbName, _leaderText);
        }

        public void ExecuteSelect()
        {
            _onSelectWarband?.Invoke(WarbandId);
        }

        public override void OnFinalize()
        {
            base.OnFinalize();
            if (_members != null)
            {
                foreach (var m in _members) { try { m?.OnFinalize(); } catch { } }
                _members.Clear();
            }
        }
    }

    /// <summary>
    /// 战团折叠头下方的侍从成员控件（与 HeroMeritPanel 现代英雄 UI 控件对齐）。
    /// </summary>
    public class WarbandMemberItemVM : ViewModel
    {
        private readonly string _warbandId;
        private readonly Action<string, string> _onSelect;
        private bool _isSelected;
        private string _titleText;
        private string _killText;
        private string _subText;
        private string _rightTopText;
        private string _rightBottomText;

        public string HeroId { get; }
        public bool IsLeaderRole { get; }

        [DataSourceProperty] public CharacterImageIdentifierVM Portrait { get; private set; }
        [DataSourceProperty] public string TitleText { get => _titleText; private set { _titleText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string KillText { get => _killText; private set { _killText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string SubText { get => _subText; private set { _subText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string RightTopText { get => _rightTopText; private set { _rightTopText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string RightBottomText { get => _rightBottomText; private set { _rightBottomText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public bool IsSelected { get => _isSelected; set { _isSelected = value; OnPropertyChanged(); } }

        public WarbandMemberItemVM(string warbandId, Hero hero, bool isLeader, bool selected, Action<string, string> onSelect)
        {
            _warbandId = warbandId;
            HeroId = hero.StringId;
            IsLeaderRole = isLeader;
            _isSelected = selected;
            _onSelect = onSelect;

            if (hero.CharacterObject != null)
                Portrait = new CharacterImageIdentifierVM(CharacterCode.CreateFrom(hero.CharacterObject));

            SquireInfo info = SquireManager.GetSquireByHero(hero);
            MobileParty party = info != null ? SquireFollowBehavior.GetIndependentParty(info) : null;
            int merit = SquireRank.GetSquireMerit(hero);
            string roleTag = isLeader ? "【队长】" : "【队员】";
            TitleText = string.Format("{0} {1}", roleTag, hero.Name);
            KillText = string.Format("{0} · 战功 {1}", SquireRank.GetRankName(hero), merit);
            SubText = party == null
                ? "尚未独立带队"
                : (isLeader ? "领衔：" + SquirePartyBrain.GetStateShortText(info) : "战团三角阵随行");

            RightTopText = party == null ? "无部队"
                : string.Format("{0}/{1} 人", party.Party.NumberOfHealthyMembers, party.Party.PartySizeLimit);
            RightBottomText = hero.IsPrisoner ? "被俘"
                : (info != null && info.PendingRebuild) ? "待重建"
                : party == null ? "主队中" : "带队中";
        }

        public void ExecuteSelect()
        {
            _onSelect?.Invoke(_warbandId, HeroId);
        }
    }
}
