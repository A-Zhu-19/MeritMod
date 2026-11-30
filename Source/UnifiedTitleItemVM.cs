using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.UI
{
    /// <summary>
    /// 统一称呼面板的一行 —— **直接复用侍从控件** `VeteranItemVM`（头像 / 名字 / 战功 / 出身 / 服役），
    /// 只多两样：`IsChecked`（勾选）与 `CurrentTitle`（当前称呼，维护者要求的参考列）。
    /// </summary>
    public class UnifiedTitleItemVM : VeteranItemVM
    {
        public SquireInfo Info { get; private set; }

        private bool _isChecked;

        public UnifiedTitleItemVM(SquireInfo info, VeteranRecord record, CharacterObject character)
            : base(record, character)
        {
            Info = info;
        }

        [DataSourceProperty]
        public bool IsChecked
        {
            get { return _isChecked; }
            set
            {
                if (_isChecked == value) return;
                _isChecked = value;
                OnPropertyChanged(nameof(IsChecked));
            }
        }

        /// <summary>当前称呼（空 ⇒ 显示"默认称呼"）。</summary>
        [DataSourceProperty]
        public string CurrentTitle
        {
            get
            {
                string t = Info != null ? Info.PlayerTitle : null;
                return string.IsNullOrEmpty(t) ? (SquireInfo.DefaultPlayerTitle + "（默认）") : t;
            }
        }

        public override void ExecuteSelect()
        {
            var vm = UnifiedTitlePanelVM.Current;
            if (vm != null) vm.ToggleItem(this);
        }
    }
}
