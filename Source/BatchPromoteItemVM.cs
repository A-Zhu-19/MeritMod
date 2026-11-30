using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.UI
{
    /// <summary>
    /// 批量晋升面板的一行：继承 `VeteranItemVM`（复用名字/战功/头像那套绑定），
    /// 只把"点选"改成**切换勾选**，并多一个 `IsChecked` 给母本画勾。
    /// </summary>
    public class BatchPromoteItemVM : VeteranItemVM
    {
        private bool _isChecked;

        public BatchPromoteItemVM(VeteranRecord record, CharacterObject character) : base(record, character) { }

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

        public override void ExecuteSelect()
        {
            var vm = BatchPromotePanelVM.Current;
            if (vm != null) vm.ToggleItem(this);
        }
    }
}
