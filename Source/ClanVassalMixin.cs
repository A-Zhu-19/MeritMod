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
    ///
    /// ⚠️⚠️ 2026-10-03 晚 **修复（维护者实测：标签出来了但不亮、页也不显示）**：
    ///   `ClanManagementVM` **有派生类** —— NavalDLC 的 `NavalClanManagementVM : ClanManagementVM`
    ///   （`NavalDLC.ViewModelCollection.dll`，维护者**已启用**该 DLC），而 UIExtenderEx 的
    ///   `ViewModelComponent.InitializeMixinsForVMInstance` 是**按运行时精确类型**查 Mixin 表的
    ///   （`Mixins.TryGetValue(instance.GetType(), ...)`，**不是** `IsAssignableFrom`）⇒
    ///   宿主写成 `ClanManagementVM` 时，实际跑在 `NavalClanManagementVM` 实例上 ⇒
    ///   **Mixin 根本不会被创建 ⇒ 属性没注入 VM 的属性字典 ⇒ 静默失效（无任何报错）**。
    ///   ⇒ 两手一起上：① 本特性加 `handleDerived: true`（正统路径，覆盖"注册时已加载"的派生类）；
    ///     ② `ClanScreenVassalTabPatch` 里**直接接管 `ViewModel.GetPropertyValue/GetPropertyType`**
    ///     （不依赖注册时机 ⇒ 派生类/以后新增的派生类都能读到）。两处取值**同源**（都读这里的 `ClanVassalsVM`），不会口径分裂。
    /// </summary>
    [ViewModelMixin(null, true)]   // (refreshMethodName, handleDerived) —— 两个位置参数，规避与 (bool) 重载的歧义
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
        ///
        /// ⚠️ 通知**两个都发**：原生 VM 的选中态属性用的是 `OnPropertyChangedWithValue(value, name)`
        ///   （`ClanManagementVM.SetSelectedCategory` 里就是这么发的），而带值事件是 Gauntlet 做"值绑定"的通道；
        ///   只发 `OnPropertyChanged(name)` 在部分控件上不会重绘 ⇒ 两条都发，成本可忽略、覆盖面最大。
        /// </summary>
        public static void SetVassalsSelected(ClanManagementVM vm, bool value)
        {
            if (vm == null) return;
            try
            {
                ClanVassalsVM sub = GetVassalsVM(vm);
                if (sub.IsSelected == value) return;
                sub.IsSelected = value;
                vm.OnPropertyChanged(PropIsVassalsSelected);
                try { vm.OnPropertyChangedWithValue(value, PropIsVassalsSelected); } catch { }
            }
            catch { }
        }

        /// <summary>页选中态属性名（唯一出口；`ClanScreenVassalTabPatch` 的属性接管也用它）</summary>
        public const string PropIsVassalsSelected = "IsVassalsSelected";

        /// <summary>附庸页子 VM 的属性名（同上）</summary>
        public const string PropClanVassals = "ClanVassals";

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
        // ══════════════════════ ⭐ 2026-10-19 新批次：服役记录四页（士兵 / 侍从 / 骑士 / 封臣）══════════════════════
        //
        // 设计稿 ⇒ `D:\QQ\侍从家族界面.prototype.html`（8 页签原型）。四页**共用一份子 VM**（`ClanServiceRecordsVM`），
        // 靠 `Group` 换人群 —— 原型本身也是"同一套服役记录视图，只是人群不同"。
        // ⚠️ 标签下标：原生 0~3 + 附庸 4 + 我们 5/6/7/8（见 `ClanScreenVassalTabPatch`）。
        // ⚠️ 4 个布尔属性是给**标签按钮高亮**用的（每个按钮绑一个），页容器只用 `IsRecordsSelected`。

        /// <summary>每个 `ClanManagementVM` 对应一份服役记录子 VM（随 VM 回收，不跨界面泄漏）</summary>
        private static readonly ConditionalWeakTable<ClanManagementVM, ClanServiceRecordsVM> RecordsVms
            = new ConditionalWeakTable<ClanManagementVM, ClanServiceRecordsVM>();

        /// <summary>用户名（唯一出口，属性接管也用）</summary>
        public const string PropClanRecords = "ClanRecords";
        public const string PropIsRecordsSelected = "IsRecordsSelected";
        public const string PropIsSoldierRecordsSelected = "IsSoldierRecordsSelected";
        public const string PropIsSquireRecordsSelected = "IsSquireRecordsSelected";
        public const string PropIsKnightRecordsSelected = "IsKnightRecordsSelected";
        public const string PropIsVassalRecordsSelected = "IsVassalRecordsSelected";

        /// <summary>
        /// ⭐ 2026-10-19：**MCM 总开关**（`基础功能/界面显示/家族界面：服役记录四页`，默认**关闭**）。
        /// 四个标签按钮的 `IsVisible` 绑它 ⇒ 关闭时标签不显示、五秒内没人能点到 5~8。
        /// ⚠️ 真源是 `MeritModSettings.ClanRecordsTabsOn`（唯一读取口），**这里不另存一份状态**。
        /// ⚠️ 取不到设置对象时返回 **false**（保守）：新 UI 不许自己冒出来。
        /// </summary>
        public const string PropIsServiceRecordsEnabled = "IsServiceRecordsEnabled";

        [DataSourceProperty]
        public bool IsServiceRecordsEnabled
        {
            get { return MeritModSettings.ClanRecordsTabsOn; }
        }

        /// <summary>服役记录子 VM（惰性创建）</summary>
        [DataSourceProperty]
        public ClanServiceRecordsVM ClanRecords
        {
            get { return GetRecordsVM(ViewModel); }
        }

        /// <summary>页可见性（四个标签共用这一个页容器）—— 真源是子 VM 的 `IsSelected`</summary>
        [DataSourceProperty]
        public bool IsRecordsSelected
        {
            get { return GetRecordsVM(ViewModel).IsSelected; }
        }

        [DataSourceProperty]
        public bool IsSoldierRecordsSelected { get { return IsGroupOn(ServiceGroup.Soldier); } }

        [DataSourceProperty]
        public bool IsSquireRecordsSelected { get { return IsGroupOn(ServiceGroup.Squire); } }

        [DataSourceProperty]
        public bool IsKnightRecordsSelected { get { return IsGroupOn(ServiceGroup.Knight); } }

        [DataSourceProperty]
        public bool IsVassalRecordsSelected { get { return IsGroupOn(ServiceGroup.Vassal); } }

        private bool IsGroupOn(ServiceGroup g)
        {
            try
            {
                ClanServiceRecordsVM vm = GetRecordsVM(ViewModel);
                return vm.IsSelected && vm.Group == g;
            }
            catch { return false; }
        }

        /// <summary>取（必要时建）某家族界面 VM 的服役记录子 VM —— 切页补丁用这个</summary>
        public static ClanServiceRecordsVM GetRecordsVM(ClanManagementVM vm)
        {
            return RecordsVms.GetOrCreateValue(vm);
        }

        /// <summary>**只读**取服役记录子 VM：没有就返回 null（不要在热路径里创建）</summary>
        public static ClanServiceRecordsVM PeekRecordsVM(ClanManagementVM vm)
        {
            try
            {
                ClanServiceRecordsVM found;
                return RecordsVms.TryGetValue(vm, out found) ? found : null;
            }
            catch { return null; }
        }

        /// <summary>
        /// ⭐ **切到某一页服役记录的唯一出口**（`ClanScreenVassalTabPatch` 的 index 5~8 都调它）：
        /// 1) 设人群并重载列表；2) 把 `IsSelected` 打开；3) 在宿主 VM 上发 5 条通知（页 + 4 个按钮高亮）。
        /// ⚠️ 只改值不通知 ⇒ 界面不重绘（与附庸页同款纪律）。
        /// </summary>
        public static void SetRecordsSelected(ClanManagementVM vm, ServiceGroup group)
        {
            if (vm == null) return;
            try
            {
                ClanServiceRecordsVM sub = GetRecordsVM(vm);
                sub.SetGroup(group);          // 切人群 + 重载（保留排序与选中项）
                sub.IsSelected = true;

                vm.OnPropertyChanged(PropIsRecordsSelected);
                vm.OnPropertyChanged(PropIsSoldierRecordsSelected);
                vm.OnPropertyChanged(PropIsSquireRecordsSelected);
                vm.OnPropertyChanged(PropIsKnightRecordsSelected);
                vm.OnPropertyChanged(PropIsVassalRecordsSelected);
                try
                {
                    vm.OnPropertyChangedWithValue(true, PropIsRecordsSelected);
                    vm.OnPropertyChangedWithValue(group == ServiceGroup.Soldier, PropIsSoldierRecordsSelected);
                    vm.OnPropertyChangedWithValue(group == ServiceGroup.Squire, PropIsSquireRecordsSelected);
                    vm.OnPropertyChangedWithValue(group == ServiceGroup.Knight, PropIsKnightRecordsSelected);
                    vm.OnPropertyChangedWithValue(group == ServiceGroup.Vassal, PropIsVassalRecordsSelected);
                }
                catch { }
            }
            catch { }
        }

        /// <summary>**关掉**服役记录页（切到原生页 / 附庸页时调；不发多余通知，只关本页）</summary>
        public static void ClearRecordsSelected(ClanManagementVM vm)
        {
            if (vm == null) return;
            try
            {
                ClanServiceRecordsVM sub = PeekRecordsVM(vm);
                if (sub == null || !sub.IsSelected) return;   // 没建过 / 已经是关的 ⇒ 不做（避免热路径开销）
                sub.IsSelected = false;
                vm.OnPropertyChanged(PropIsRecordsSelected);
                vm.OnPropertyChanged(PropIsSoldierRecordsSelected);
                vm.OnPropertyChanged(PropIsSquireRecordsSelected);
                vm.OnPropertyChanged(PropIsKnightRecordsSelected);
                vm.OnPropertyChanged(PropIsVassalRecordsSelected);
                try { vm.OnPropertyChangedWithValue(false, PropIsRecordsSelected); } catch { }
            }
            catch { }
        }
    }
}
