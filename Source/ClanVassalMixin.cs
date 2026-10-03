using System.Runtime.CompilerServices;
using Bannerlord.UIExtenderEx.Attributes;
using Bannerlord.UIExtenderEx.ViewModels;
using TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 家族界面 Mixin（2026-10-03 改版）：从 `ClanPartiesVM` **上移到 `ClanManagementVM`**，
    /// 为「附庸家族」**顶层标签页**提供两样东西：
    /// · `ClanVassals`（子 VM，列表 + 详情）—— 内联进 `ClanScreen` 的附庸页用 `DataSource="{ClanVassals}"`；
    /// · `IsVassalsSelected`（页可见性）—— 标签按钮的 `IsSelected` 与页容器的 `IsVisible` 都用它。
    ///
    /// ⚠️ 为什么上移：附庸家族是**第五个子页**（原生四页 = 成员 / 部队 / 封地 / 其他），
    ///   子页的选中态与页容器都挂在 `ClanManagementVM` 上，Mixin 留在 `ClanPartiesVM` 就够不着。
    /// ⚠️ 数据由 `ClanScreenVassalTabPatch` 在**切到附庸页**与**界面 RefreshValues** 两处刷新。
    /// ⚠️ 页可见性只认**这一处状态**（`IsVassalsSelected`）——不再有第二份 `IsSelected`，
    ///   避免"两份状态口径分裂"（跨项目铁律）。
    /// ⚠️ 属性变化必须转发 `OnPropertyChanged` 到宿主 `ClanManagementVM`，否则标签高亮与页切换不重绘。
    /// </summary>
    [ViewModelMixin]
    public class ClanVassalMixin : BaseViewModelMixin<ClanManagementVM>
    {
        /// <summary>每个 `ClanManagementVM` 实例对应一份附庸页子 VM（随 VM 回收，不跨界面泄漏）</summary>
        private static readonly ConditionalWeakTable<ClanManagementVM, ClanVassalsVM> VassalVms
            = new ConditionalWeakTable<ClanManagementVM, ClanVassalsVM>();

        public ClanVassalMixin(ClanManagementVM vm) : base(vm) { }

        /// <summary>附庸家族页子 VM（惰性创建）</summary>
        [DataSourceProperty]
        public ClanVassalsVM ClanVassals
        {
            get { return GetVassalsVM(ViewModel); }
        }

        /// <summary>
        /// 「附庸家族」页是否被选中（标签高亮 + 页容器可见性）。
        /// ⚠️ **转发口**：真源是 `ClanVassalsVM.IsSelected`，这里不另存一份状态。
        /// ⚠️ 值变化必须转发 `OnPropertyChanged` 到宿主 `ClanManagementVM`，否则标签高亮与页切换不重绘。
        /// </summary>
        [DataSourceProperty]
        public bool IsVassalsSelected
        {
            get { return GetVassalsVM(ViewModel).IsSelected; }
            set { SetVassalsSelected(ViewModel, value); }
        }

        /// <summary>
        /// **改页选中态的唯一出口**（切页补丁 / 任何想切页的地方都走这里）：
        /// 改子 VM 的值 + 在宿主 VM 上发通知（缺一不可：只改值不通知 ⇒ 界面不重绘）。
        /// </summary>
        public static void SetVassalsSelected(ClanManagementVM vm, bool value)
        {
            if (vm == null) return;
            try
            {
                ClanVassalsVM sub = GetVassalsVM(vm);
                if (sub.IsSelected == value) return;
                sub.IsSelected = value;
                vm.OnPropertyChanged("IsVassalsSelected");
            }
            catch { }
        }

        /// <summary>取（必要时建）某家族界面 VM 的附庸页子 VM —— 切页补丁用这个</summary>
        public static ClanVassalsVM GetVassalsVM(ClanManagementVM vm)
        {
            return VassalVms.GetOrCreateValue(vm);
        }

        /// <summary>**只读**取附庸页子 VM：没有就返回 null（切页后缀用；不要在这里创建新实例）</summary>
        public static ClanVassalsVM PeekVassalsVM(ClanManagementVM vm)
        {
            try
            {
                ClanVassalsVM found;
                return VassalVms.TryGetValue(vm, out found) ? found : null;
            }
            catch { return null; }
        }
    }
}
