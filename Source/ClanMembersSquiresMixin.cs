using System.Runtime.CompilerServices;
using Bannerlord.UIExtenderEx.Attributes;
using Bannerlord.UIExtenderEx.ViewModels;
using TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement;
using TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement.Categories;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 家族界面VM Mixin：通过[DataSourceProperty]暴露Squires和SquiresText
    /// 替代原来的GetProperty Harmony补丁+DynamicPropertyInfo方案
    /// 列表数据仍存在ClanMembersVMPatch的ConditionalWeakTable中
    /// </summary>
    [ViewModelMixin]
    public class ClanMembersSquiresMixin : BaseViewModelMixin<ClanMembersVM>
    {
        private static readonly ConditionalWeakTable<ClanMembersVM, MBBindingList<ClanLordItemVM>> _squiresLists
            = ClanMembersVMPatch.SquiresLists;

        public ClanMembersSquiresMixin(ClanMembersVM vm) : base(vm) { }

        [DataSourceProperty]
        public MBBindingList<ClanLordItemVM> Squires
        {
            get
            {
                return _squiresLists.GetOrCreateValue(ViewModel);
            }
        }

        [DataSourceProperty]
        public string SquiresText
        {
            get
            {
                var list = _squiresLists.GetOrCreateValue(ViewModel);
                return string.Format("侍从（{0}）", list.Count);
            }
        }
    }
}
