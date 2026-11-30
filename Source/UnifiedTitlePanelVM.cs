using System;
using System.Collections.Generic;
using System.Linq;
using MeritMod.Core;
using TaleWorlds.Library;

namespace MeritMod.UI
{
    /// <summary>
    /// 【统一称呼】自建面板 VM（维护者实测要求：用面板筛选 + 显示每个人当前称呼）。
    /// 列表列出侍从与当前称呼，可勾选；筛选按钮在"全部 / 仍是默认"之间切换；
    /// 「统一改为」走原生输入框（12 字上限、非空校验与对话入口同口径）。
    /// </summary>
    public class UnifiedTitlePanelVM : ViewModel
    {
        public static UnifiedTitlePanelVM Current { get; private set; }

        private MBBindingList<UnifiedTitleItemVM> _squires;
        private bool _onlyDefault;

        public UnifiedTitlePanelVM()
        {
            Current = this;
            _squires = new MBBindingList<UnifiedTitleItemVM>();
            Refresh();
            OnPropertyChanged(nameof(NoSquires));
            OnPropertyChanged(nameof(CountText));
            OnPropertyChanged(nameof(FilterText));
        }

        [DataSourceProperty]
        public MBBindingList<UnifiedTitleItemVM> Squires
        {
            get { return _squires; }
            set { if (_squires == value) return; _squires = value; OnPropertyChanged(nameof(Squires)); }
        }

        [DataSourceProperty] public bool NoSquires { get { return _squires == null || _squires.Count == 0; } }

        [DataSourceProperty]
        public string CountText
        {
            get
            {
                int total = _squires != null ? _squires.Count : 0;
                int picked = 0;
                if (_squires != null) foreach (var s in _squires) if (s != null && s.IsChecked) picked++;
                return string.Format("已选 {0} / 共 {1}", picked, total);
            }
        }

        [DataSourceProperty]
        public string FilterText { get { return _onlyDefault ? "筛选中：仍是默认称呼" : "筛选中：全部侍从"; } }

        private void Refresh()
        {
            _squires.Clear();
            try
            {
                string def = SquireInfo.DefaultPlayerTitle;
                foreach (var info in SquireManager.Squires)
                {
                    if (info == null) continue;
                    if (_onlyDefault)
                    {
                        string t = info.PlayerTitle;
                        bool isDefault = string.IsNullOrEmpty(t) || t == def;
                        if (!isDefault) continue;
                    }
                    _squires.Add(new UnifiedTitleItemVM(info));
                }
                MeritModSubModule.LogInfo(string.Format("[统一称呼] 面板载入 {0} 位侍从（{1}）",
                    _squires.Count, _onlyDefault ? "仅默认称呼" : "全部"));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[统一称呼] 载入列表异常", ex);
            }
        }

        public void ExecuteFilterAll()
        {
            if (!_onlyDefault) return;
            _onlyDefault = false;
            Refresh();
            OnPropertyChanged(nameof(NoSquires));
            OnPropertyChanged(nameof(CountText));
            OnPropertyChanged(nameof(FilterText));
        }

        public void ExecuteFilterDefault()
        {
            if (_onlyDefault) return;
            _onlyDefault = true;
            Refresh();
            OnPropertyChanged(nameof(NoSquires));
            OnPropertyChanged(nameof(CountText));
            OnPropertyChanged(nameof(FilterText));
        }

        public void ToggleItem(UnifiedTitleItemVM item)
        {
            if (item == null) return;
            item.IsChecked = !item.IsChecked;
            OnPropertyChanged(nameof(CountText));
        }

        public void ExecuteSelectAll()
        {
            if (_squires == null) return;
            foreach (var s in _squires) if (s != null) s.IsChecked = true;
            OnPropertyChanged(nameof(CountText));
        }

        public void ExecuteSelectNone()
        {
            if (_squires == null) return;
            foreach (var s in _squires) if (s != null) s.IsChecked = false;
            OnPropertyChanged(nameof(CountText));
        }

        /// <summary>「统一改为」：原生输入框（12 字，与对话入口同口径）→ 写给勾选的侍从。</summary>
        public void ExecuteApply()
        {
            try
            {
                var picked = _squires != null
                    ? _squires.Where(s => s != null && s.IsChecked && s.Info != null).Select(s => s.Info).ToList()
                    : new List<SquireInfo>();
                if (picked.Count == 0)
                {
                    InformationManager.DisplayMessage(new InformationMessage("先勾选要改称呼的侍从"));
                    return;
                }

                var inquiryData = new TextInquiryData(
                    titleText: "统一称呼",
                    text: string.Format("给已选的 {0} 位侍从改成同一个称呼（最多 12 字，仅用于他们怎么称呼你）", picked.Count),
                    isAffirmativeOptionShown: true,
                    isNegativeOptionShown: true,
                    affirmativeText: "确定",
                    negativeText: "取消",
                    affirmativeAction: new Action<string>(title =>
                    {
                        MeritBatchService.ApplyPlayerTitle(picked, title);
                        Refresh();
                        OnPropertyChanged(nameof(NoSquires));
                        OnPropertyChanged(nameof(CountText));
                    }),
                    negativeAction: null,
                    shouldInputBeObfuscated: false,
                    textCondition: new Func<string, Tuple<bool, string>>(s =>
                        !string.IsNullOrWhiteSpace(s) && s.Trim().Length <= 12
                            ? new Tuple<bool, string>(true, "")
                            : new Tuple<bool, string>(false, "称呼不能为空，最多 12 字")),
                    soundEventPath: "",
                    defaultInputText: "");
                InformationManager.ShowTextInquiry(inquiryData, false, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[统一称呼] 应用异常", ex);
            }
        }

        public void ExecuteClose()
        {
            UnifiedTitlePanelManager.Close();
        }

        public override void OnFinalize()
        {
            if (Current == this) Current = null;
        }
    }
}
