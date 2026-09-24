using System.Linq;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Core.ViewModelCollection.ImageIdentifiers;
using TaleWorlds.Library;

namespace MeritMod.UI
{
    /// <summary>
    /// 老兵列表项VM —— 头像 + 兵种名 + 击杀数 + 服役天数 + 入伍地 + 状态
    /// </summary>
    public class VeteranItemVM : ViewModel
    {
        private string _troopName;
        private string _killText;
        private string _serviceText;
        private string _originText;
        private string _statusText;
        private bool _isAlive;
        private bool _isSelected;

        public VeteranRecord Record { get; }
        public CharacterObject Character { get; }

        private CharacterImageIdentifierVM _portrait;
        [DataSourceProperty]
        public CharacterImageIdentifierVM Portrait
        {
            get => _portrait;
            set { _portrait = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string TroopName
        {
            get => _troopName;
            set { _troopName = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string KillText
        {
            get => _killText;
            set { _killText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string ServiceText
        {
            get => _serviceText;
            set { _serviceText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string OriginText
        {
            get => _originText;
            set { _originText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string StatusText
        {
            get => _statusText;
            set { _statusText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public bool IsAlive
        {
            get => _isAlive;
            set { _isAlive = value; OnPropertyChanged(); OnPropertyChanged(nameof(IsDead)); }
        }

        [DataSourceProperty]
        public bool IsDead => !_isAlive;

        [DataSourceProperty]
        public bool IsSelected
        {
            get => _isSelected;
            set { _isSelected = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public bool IsVeteran => Record != null && Record.IsVeteran;

        [DataSourceProperty]
        public bool IsNamed => Record != null && Record.IsNamed;

        public VeteranItemVM(VeteranRecord record, CharacterObject character)
        {
            Record = record;
            Character = character;

            Portrait = new CharacterImageIdentifierVM(CharacterCode.CreateFrom(character));
            string baseName = character.Name?.ToString() ?? record.TroopId;

            // 已晋升的侍从：**直接显示他的英雄名**（晋升时定下的「称号 + 角色名」）
            // ⚠️ 绝不能再套「（兵种）」—— 那会变成「铁壁 李四（铁壁 李四）」这种自我重复
            string squireName = (record.IsPromoted && !string.IsNullOrEmpty(record.BoundHeroStringId))
                ? GetSquireName(record.BoundHeroStringId)
                : null;

            if (!string.IsNullOrEmpty(squireName))
            {
                TroopName = squireName;
            }
            else
            {
                TroopName = string.IsNullOrEmpty(record.DisplayName)
                    ? baseName
                    : string.Format("{0}（{1}）", record.DisplayName, baseName);
            }
            // 「巨大战功」= 斩将 + 先登 + 陷阵 + 夺旗的**总次数**（明细在履历界面另起一行；此处宽度只有 ~236px，不能展开）
            KillText = string.Format("战功 {0} | 击杀 {1} 巨大战功 {2}", record.MeritScore, record.TotalKills, record.GreatMeritCount);
            ServiceText = string.Format("服役 {0} 天", record.ServiceDays);
            OriginText = record.OriginText ?? "未知";
            IsAlive = record.IsAlive;
            IsSelected = false;
            StatusText = record.IsAlive
                ? string.Format("招募于 {0}", MeritDataManager.FormatDay(record.EnlistDay))
                : record.IsDismissed
                    ? string.Format("遣散于 {0}", MeritDataManager.FormatDay(record.DismissDay ?? 0))
                    : string.Format("阵亡于 {0}", MeritDataManager.FormatDay(record.DeathDay ?? 0));
        }

        public virtual void ExecuteSelect()
        {
            MeritPanelVM.Current?.SelectVeteran(this);
        }

        /// <summary>
        /// 从Record刷新显示（重命名后调用）
        /// </summary>
        public void RefreshFromRecord()
        {
            string baseName = Character.Name?.ToString() ?? Record.TroopId;
            string squireName = (Record.IsPromoted && !string.IsNullOrEmpty(Record.BoundHeroStringId))
                ? GetSquireName(Record.BoundHeroStringId)
                : null;

            if (!string.IsNullOrEmpty(squireName))
            {
                TroopName = squireName;   // 侍从直接用自己的英雄名，不套括号
                return;
            }

            TroopName = string.IsNullOrEmpty(Record.DisplayName)
                ? baseName
                : string.Format("{0}（{1}）", Record.DisplayName, baseName);
        }

        /// <summary>通过StringId查找侍从Hero并返回名字</summary>
        private static string GetSquireName(string heroStringId)
        {
            try
            {
                var hero = Hero.Find(heroStringId);
                return hero?.Name?.ToString();
            }
            catch { return null; }
        }
    }
}
