using System.Runtime.CompilerServices;
using Bannerlord.UIExtenderEx.Attributes;
using Bannerlord.UIExtenderEx.ViewModels;
using TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement.Categories;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 家族界面-部队页签 Mixin：向 `ClanPartiesVM` 暴露 `ClanVassals` / `ClanVassalsText`
    /// （「附庸家族」折叠头，2026-10-03 骑士领 MVP 第二步）。
    ///
    /// 与 `ClanPartiesSquireMixin` 同款：列表本体存在 `ConditionalWeakTable`（随 VM 回收），
    /// 数据由 `ClanPartiesVMPatch.RefreshPartiesListPostfix` 在刷新时填充。
    /// ⚠️ 折叠头的 XML 注入写在 `ClanPartiesSquirePrefabExtensions.cs` 里（**同一批 Children**）——
    ///   不是独立文件：XPath 锚点必须与侍从折叠头同批注入，否则会依赖"扩展应用顺序"（不可靠）。
    /// </summary>
    [ViewModelMixin]
    public class ClanVassalMixin : BaseViewModelMixin<ClanPartiesVM>
    {
        /// <summary>每个 `ClanPartiesVM` 实例对应的附庸家族列表</summary>
        public static readonly ConditionalWeakTable<ClanPartiesVM, MBBindingList<VassalClanItemVM>> VassalLists
            = new ConditionalWeakTable<ClanPartiesVM, MBBindingList<VassalClanItemVM>>();

        public ClanVassalMixin(ClanPartiesVM vm) : base(vm) { }

        /// <summary>附庸家族列表（数据由 ClanPartiesVMPatch 填）</summary>
        [DataSourceProperty]
        public MBBindingList<VassalClanItemVM> ClanVassals
        {
            get { return VassalLists.GetOrCreateValue(ViewModel); }
        }

        /// <summary>折叠头标题（带条数，与"侍从部队（N）"同款写法）</summary>
        [DataSourceProperty]
        public string ClanVassalsText
        {
            get { return string.Format("附庸家族（{0}）", VassalLists.GetOrCreateValue(ViewModel).Count); }
        }
    }
}
