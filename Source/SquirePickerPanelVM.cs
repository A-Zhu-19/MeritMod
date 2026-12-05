using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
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

        [DataSourceProperty] public string TitleText { get; private set; }
        [DataSourceProperty] public string DescText { get; private set; }
        [DataSourceProperty] public string ConfirmText { get; private set; }
        [DataSourceProperty] public string SelectionCountText { get; private set; }
        [DataSourceProperty] public string FeedbackText { get => _feedbackText; set { _feedbackText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public MBBindingList<SquirePickerItemVM> Items { get => _items; set { _items = value; OnPropertyChanged(); } }

        public SquirePickerPanelVM(string title, string desc, List<SquirePickerOption> options,
            int minSelect, int maxSelect, string confirmText, Action<List<string>> onConfirm, Action onCancel)
        {
            TitleText = string.IsNullOrEmpty(title) ? "人员选择" : title;
            DescText = desc ?? "";
            _minSelect = Math.Max(0, minSelect);
            _maxSelect = Math.Max(1, maxSelect);
            ConfirmText = string.IsNullOrEmpty(confirmText) ? "确认" : confirmText;
            _onConfirm = onConfirm;
            _onCancel = onCancel;

            if (options != null)
            {
                foreach (var opt in options)
                {
                    if (opt != null) Items.Add(new SquirePickerItemVM(opt, OnItemToggle));
                }
            }
            UpdateSelectionCount();
        }

        private void OnItemToggle(SquirePickerItemVM item)
        {
            if (item == null) return;
            FeedbackText = "";
            if (_maxSelect == 1)
            {
                foreach (var it in Items) it.IsSelected = ReferenceEquals(it, item);
            }
            else
            {
                if (item.IsSelected)
                {
                    item.IsSelected = false;
                }
                else
                {
                    int cur = Items.Count(x => x.IsSelected);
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
            int cur = Items.Count(x => x.IsSelected);
            SelectionCountText = _maxSelect == 1
                ? (cur > 0 ? "已选 1 项" : "请选择 1 项")
                : string.Format("已选 {0}/{1} 项", cur, _maxSelect);
            OnPropertyChanged(nameof(SelectionCountText));
        }

        public void ExecuteConfirm()
        {
            var picked = Items.Where(x => x.IsSelected).Select(x => x.OptionId).ToList();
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
