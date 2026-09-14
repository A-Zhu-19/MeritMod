using System.Runtime.CompilerServices;
using Bannerlord.UIExtenderEx.Attributes;
using Bannerlord.UIExtenderEx.ViewModels;
using TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 家族界面-部队右侧详情 Mixin：向 ClanPartyItemVM 暴露侍从状态文本 SquireStateText / SquireStateVisible。
    /// 原生“部队行为(进攻/防守/中立)下拉”对侍从隐藏，改由本状态文本显示“跟随/巡逻/驻守/劫掠/待命 + 自动募兵开关”。
    /// 数据存 ConditionalWeakTable，由 ClanPartiesVMPatch.ItemRefreshValuesPostfix 填充。
    /// </summary>
    [ViewModelMixin]
    public class ClanPartyItemSquireMixin : BaseViewModelMixin<ClanPartyItemVM>
    {
        public static readonly ConditionalWeakTable<ClanPartyItemVM, StateBag> Bags
            = new ConditionalWeakTable<ClanPartyItemVM, StateBag>();

        public class StateBag
        {
            public bool Visible;
            public string Text = "";
        }

        public ClanPartyItemSquireMixin(ClanPartyItemVM vm) : base(vm) { }

        [DataSourceProperty]
        public bool SquireStateVisible => Bags.GetOrCreateValue(ViewModel).Visible;

        [DataSourceProperty]
        public string SquireStateText => Bags.GetOrCreateValue(ViewModel).Text;
    }
}
