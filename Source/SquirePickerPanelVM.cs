using System;
using System.Collections.Generic;
using System.Linq;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ViewModelCollection;
using TaleWorlds.Core;
using TaleWorlds.Core.ViewModelCollection.Selector;
using TaleWorlds.Core.ViewModelCollection.ImageIdentifiers;
using TaleWorlds.Library;

namespace MeritMod.UI
{
    public sealed class SquirePickerOption
    {
        public string Id;
        public Hero PortraitHero;
        public string Title;
        public string KillText;
        public string SubText;
        public string RightTopText;
        public string RightBottomText;
        public bool InitialSelected;
        /// <summary>“调度情况”筛选口径：当前是否已被本次打开的战团调度（已在该战团成员名单中）。</summary>
        public bool IsDispatched;
    }

    public class SquirePickerItemVM : ViewModel
    {
        private readonly Action<SquirePickerItemVM> _onToggle;
        private bool _isSelected;

        public string OptionId { get; }
        [DataSourceProperty] public CharacterImageIdentifierVM Portrait { get; private set; }
        [DataSourceProperty] public bool HasPortrait { get; private set; }
        [DataSourceProperty] public string TitleText { get; private set; }
        [DataSourceProperty] public string KillText { get; private set; }
        [DataSourceProperty] public string SubText { get; private set; }
        [DataSourceProperty] public string RightTopText { get; private set; }
        [DataSourceProperty] public string RightBottomText { get; private set; }
        [DataSourceProperty] public bool IsSelected { get => _isSelected; set { _isSelected = value; OnPropertyChanged(); OnPropertyChanged(nameof(SelectMark)); } }
        [DataSourceProperty] public string SelectMark => _isSelected ? "✓" : "";
        /// <summary>“调度情况”筛选口径：已调度 = 当前在本战团；由调用方构建选项时冻结，筛选时不再查战团。</summary>
        [DataSourceProperty] public bool IsDispatched { get; private set; }

        public SquirePickerItemVM(SquirePickerOption opt, Action<SquirePickerItemVM> onToggle)
        {
            OptionId = opt.Id ?? "";
            _onToggle = onToggle;
            _isSelected = opt.InitialSelected;
            TitleText = opt.Title ?? "";
            KillText = opt.KillText ?? "";
            SubText = opt.SubText ?? "";
            RightTopText = opt.RightTopText ?? "";
            RightBottomText = opt.RightBottomText ?? "";
            IsDispatched = opt.IsDispatched;

            if (opt.PortraitHero != null && opt.PortraitHero.CharacterObject != null)
            {
                Portrait = new CharacterImageIdentifierVM(CharacterCode.CreateFrom(opt.PortraitHero.CharacterObject));
                HasPortrait = true;
            }
            else
            {
                HasPortrait = false;
            }
        }

        public void ExecuteToggle()
        {
            _onToggle?.Invoke(this);
        }
    }

    /// <summary>
    /// 可复用的侍从/人员选择小面板 ViewModel（支持单选与多选，使用现代英雄行控件）。
    /// </summary>
    public class SquirePickerPanelVM : ViewModel
    {
        private readonly int _minSelect;
        private readonly int _maxSelect;
        private readonly Action<List<string>> _onConfirm;
        private readonly Action _onCancel;
        private string _feedbackText = "";
        private MBBindingList<SquirePickerItemVM> _items = new MBBindingList<SquirePickerItemVM>();
        private readonly List<SquirePickerItemVM> _allItems = new List<SquirePickerItemVM>();
        private CampaignOptionSelectorVM _squireFilterSelector;
        private int _squireFilterIndex;
        private readonly bool _enableSquireFilter;

        [DataSourceProperty] public string TitleText { get; private set; }
        [DataSourceProperty] public string DescText { get; private set; }
        [DataSourceProperty] public string ConfirmText { get; private set; }
        [DataSourceProperty] public string SelectionCountText { get; private set; }
        [DataSourceProperty] public string FeedbackText { get => _feedbackText; set { _feedbackText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public MBBindingList<SquirePickerItemVM> Items { get => _items; set { _items = value; OnPropertyChanged(); } }
        [DataSourceProperty] public CampaignOptionSelectorVM SquireFilterSelector { get => _squireFilterSelector; set { _squireFilterSelector = value; OnPropertyChanged(); } }
        [DataSourceProperty] public bool IsFilterVisible => _enableSquireFilter;

        public SquirePickerPanelVM(string title, string desc, List<SquirePickerOption> options,
            int minSelect, int maxSelect, string confirmText, Action<List<string>> onConfirm, Action onCancel,
            bool enableSquireFilter = false)
        {
            TitleText = string.IsNullOrEmpty(title) ? "人员选择" : title;
            DescText = desc ?? "";
            _minSelect = Math.Max(0, minSelect);
            _maxSelect = Math.Max(1, maxSelect);
            ConfirmText = string.IsNullOrEmpty(confirmText) ? "确认" : confirmText;
            _onConfirm = onConfirm;
            _onCancel = onCancel;
            _enableSquireFilter = enableSquireFilter;

            if (options != null)
            {
                foreach (var opt in options)
                {
                    if (opt != null) _allItems.Add(new SquirePickerItemVM(opt, OnItemToggle));
                }
            }
            // 即使本 picker 不显示筛选，也给控件一个非空 selector，避免隐藏控件的数据源为空。
            // 仅「战团侍从调度」多选界面显示：按当前战团的调度情况筛选，默认「全部」。
            SquireFilterSelector = new CampaignOptionSelectorVM(
                new List<string> { "全部", "未调度", "已调度" }, 0, OnSquireFilterSelected);
            ApplySquireFilter();
            UpdateSelectionCount();
        }

        private void OnSquireFilterSelected(SelectorVM<SelectorItemVM> selector)
        {
            _squireFilterIndex = selector != null ? selector.SelectedIndex : 0;
            ApplySquireFilter();
        }

        /// <summary>
        /// 筛选只影响可见行；已选中的隐藏行仍保留，确认时一并提交，避免调走已选成员。
        /// 0=全部；1=未调度（不在本战团）；2=已调度（当前在本战团，可取消勾选后确认移出）。
        /// </summary>
        private void ApplySquireFilter()
        {
            var visible = new MBBindingList<SquirePickerItemVM>();
            foreach (var it in _allItems)
            {
                if (it == null) continue;
                if (_enableSquireFilter)
                {
                    if (_squireFilterIndex == 1 && it.IsDispatched) continue;
                    if (_squireFilterIndex == 2 && !it.IsDispatched) continue;
                }
                visible.Add(it);
            }
            Items = visible;
        }

        private void OnItemToggle(SquirePickerItemVM item)
        {
            if (item == null) return;
            FeedbackText = "";
            if (_maxSelect == 1)
            {
                foreach (var it in _allItems) it.IsSelected = ReferenceEquals(it, item);
            }
            else
            {
                if (item.IsSelected)
                {
                    item.IsSelected = false;
                }
                else
                {
                    int cur = _allItems.Count(x => x.IsSelected);
                    if (cur >= _maxSelect)
                    {
                        FeedbackText = string.Format("最多只能选择 {0} 项。", _maxSelect);
                        return;
                    }
                    item.IsSelected = true;
                }
            }
            UpdateSelectionCount();
        }

        private void UpdateSelectionCount()
        {
            int cur = _allItems.Count(x => x.IsSelected);
            SelectionCountText = _maxSelect == 1
                ? (cur > 0 ? "已选 1 项" : "请选择 1 项")
                : string.Format("已选 {0}/{1} 项", cur, _maxSelect);
            OnPropertyChanged(nameof(SelectionCountText));
        }

        public void ExecuteConfirm()
        {
            var picked = _allItems.Where(x => x.IsSelected).Select(x => x.OptionId).ToList();
            if (picked.Count < _minSelect)
            {
                FeedbackText = string.Format("请至少选择 {0} 项。", _minSelect);
                return;
            }
            SquirePickerPanelManager.Close(false);
            _onConfirm?.Invoke(picked);
        }

        public void ExecuteCancel()
        {
            SquirePickerPanelManager.Close(true);
            _onCancel?.Invoke();
        }
    }
}
