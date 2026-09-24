using System.Collections.Generic;
using System.Linq;
using MeritMod.Core;
using TaleWorlds.Core;
using TaleWorlds.Core.ViewModelCollection.ImageIdentifiers;
using TaleWorlds.Library;

namespace MeritMod.UI
{
    /// <summary>
    /// 老兵履历面板VM
    /// </summary>
    public class MeritHistoryVM : ViewModel
    {
        private string _veteranName;
        private string _veteranInfo;
        private bool _isVisible;
        private MBBindingList<HistoryItemVM> _historyList;
        private CharacterImageIdentifierVM _portrait;
        private string _totalKillsText;
        private string _battleCountText;
        private string _promotionCountText;
        private string _greatFeatText;
        private string _greatMeritDetailText;
        private string _leadKillsText;
        private string _leadDeathsText;
        private string _leadBattleCountText;
        private string _captainKillsText;
        private string _captainBattleCountText;

        [DataSourceProperty]
        public string VeteranName
        {
            get => _veteranName;
            set { _veteranName = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string VeteranInfo
        {
            get => _veteranInfo;
            set { _veteranInfo = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public bool IsVisible
        {
            get => _isVisible;
            set { _isVisible = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public MBBindingList<HistoryItemVM> HistoryList
        {
            get => _historyList;
            set { _historyList = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public CharacterImageIdentifierVM Portrait
        {
            get => _portrait;
            set { _portrait = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string TotalKillsText
        {
            get => _totalKillsText;
            set { _totalKillsText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string BattleCountText
        {
            get => _battleCountText;
            set { _battleCountText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string PromotionCountText
        {
            get => _promotionCountText;
            set { _promotionCountText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string GreatFeatText
        {
            get => _greatFeatText;
            set { _greatFeatText = value; OnPropertyChanged(); }
        }

        /// <summary>
        /// 【巨大战功明细行】`巨大战功 3（斩将 1 先登 1 陷阵 0 夺旗 1）` —— 履历界面**另起一行**单独显示。
        /// ⚠️ 不能塞进上排那四个统计格：那些格子是**固定 110/120px 宽**，这串文本约 294px 会被截断。
        /// </summary>
        [DataSourceProperty]
        public string GreatMeritDetailText
        {
            get => _greatMeritDetailText;
            set { _greatMeritDetailText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string LeadKillsText
        {
            get => _leadKillsText;
            set { _leadKillsText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string LeadDeathsText
        {
            get => _leadDeathsText;
            set { _leadDeathsText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string LeadBattleCountText
        {
            get => _leadBattleCountText;
            set { _leadBattleCountText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string CaptainKillsText
        {
            get => _captainKillsText;
            set { _captainKillsText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string CaptainBattleCountText
        {
            get => _captainBattleCountText;
            set { _captainBattleCountText = value; OnPropertyChanged(); }
        }

        public MeritHistoryVM()
        {
            HistoryList = new MBBindingList<HistoryItemVM>();
            IsVisible = false;
        }

        public void Show(VeteranItemVM veteran)
        {
            if (veteran == null || veteran.Record == null) return;

            VeteranName = veteran.TroopName;
            VeteranInfo = string.Format("{0}  |  {1}  |  {2}",
                veteran.KillText, veteran.ServiceText, veteran.StatusText);

            // 头像
            if (veteran.Character != null)
                Portrait = new CharacterImageIdentifierVM(CharacterCode.CreateFrom(veteran.Character));
            else
                Portrait = null;

            // 统计
            var record = veteran.Record;
            TotalKillsText = string.Format("总击杀 {0}", record.TotalKills);
            int battleCount = record.BattleCount;
            int promotionCount = record.History?.Count(h => h.EntryType == 1) ?? 0;
            BattleCountText = string.Format("参战 {0} 次", battleCount);
            PromotionCountText = string.Format("晋升 {0} 次", promotionCount);
            GreatFeatText = string.Format("斩将 {0} 员", record.TotalLordKills);
            // 巨大战功明细（另起一行显示）：总次数 + 四项分项
            GreatMeritDetailText = string.Format("巨大战功 {0}（斩将 {1} 先登 {2} 陷阵 {3} 夺旗 {4}）",
                record.GreatMeritCount, record.TotalLordKills,
                record.FirstOverWallCount, record.BreakFormationCount, record.CaptureBannerCount);
            int leadBattleCount = record.LeadBattleCount;
            LeadKillsText = string.Format("领军击杀 {0}", record.LeadKills);
            LeadBattleCountText = string.Format("领军战斗 {0} 次", leadBattleCount);
            LeadDeathsText = string.Format("领军伤亡 {0}", record.LeadDeaths);
            CaptainKillsText = string.Format("带队击杀 {0}", record.CaptainKills);
            CaptainBattleCountText = string.Format("队长带队 {0} 次", record.CaptainBattleCount);
            MeritDebug.Log("履历面板", string.Format("统计设置: {0}, {1}, {2}, {3} | {4}", TotalKillsText, BattleCountText, PromotionCountText, GreatFeatText, GreatMeritDetailText));

            HistoryList.Clear();
            // 履历按天数倒序（最近的在前）
            var history = veteran.Record.History;
            if (history != null)
            {
                for (int i = history.Count - 1; i >= 0; i--)
                {
                    HistoryList.Add(new HistoryItemVM(history[i]));
                }
            }

            IsVisible = true;
        }

        public void Hide()
        {
            IsVisible = false;
        }

        public void ExecuteClose()
        {
            Hide();
        }
    }
}
