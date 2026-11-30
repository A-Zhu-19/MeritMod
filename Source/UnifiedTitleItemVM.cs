using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.UI
{
    /// <summary>
    /// 统一称呼面板的一行：侍从名 + **当前称呼**（维护者要求"加上每个人当前的称呼作为参考"）+ 勾选。
    /// </summary>
    public class UnifiedTitleItemVM : ViewModel
    {
        public SquireInfo Info { get; private set; }

        private bool _isChecked;

        public UnifiedTitleItemVM(SquireInfo info) { Info = info; }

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

        [DataSourceProperty]
        public string HeroName
        {
            get
            {
                try
                {
                    if (Info == null || string.IsNullOrEmpty(Info.HeroStringId)) return "(未知)";
                    var hero = Game.Current != null && Game.Current.ObjectManager != null
                        ? Game.Current.ObjectManager.GetObject<Hero>(Info.HeroStringId) : null;
                    if (hero != null && hero.Name != null) return hero.Name.ToString();
                    return Info.HeroStringId;
                }
                catch { return Info != null && Info.HeroStringId != null ? Info.HeroStringId : "(未知)"; }
            }
        }

        [DataSourceProperty]
        public string CurrentTitle
        {
            get
            {
                string t = Info != null ? Info.PlayerTitle : null;
                return "当前称呼：" + (string.IsNullOrEmpty(t) ? SquireInfo.DefaultPlayerTitle + "（默认）" : t);
            }
        }

        public void ExecuteSelect()
        {
            var vm = UnifiedTitlePanelVM.Current;
            if (vm != null) vm.ToggleItem(this);
        }
    }
}
