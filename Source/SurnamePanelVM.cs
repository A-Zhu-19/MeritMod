using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ViewModelCollection;
using TaleWorlds.Core.ViewModelCollection.Selector;
using TaleWorlds.Library;
using MeritMod.Core;

namespace MeritMod
{
    /// <summary>
    /// 后缀命名面板VM（晋升流程第2步）
    /// 功能：显示当前名字、后缀输入框、文化下拉框、随机按钮
    /// 文化列表从NameLibrary加载（所有导出的JSON文化 + custom.txt中的文化）
    /// </summary>
    public class SurnamePanelVM : ViewModel
    {
        private string _prefix;
        private string _surname;
        private string _currentNameText;
        private bool _isVisible;
        private bool _isFemale;
        private CampaignOptionSelectorVM _cultureSelector;

        // 文化ID列表（与下拉框索引对应）
        private readonly List<string> _cultureIds = new List<string>();

        public Action<string> OnConfirmCallback { get; set; }
        public Action OnCancelCallback { get; set; }

        [DataSourceProperty]
        public bool IsVisible
        {
            get => _isVisible;
            set { if (_isVisible != value) { _isVisible = value; OnPropertyChanged(nameof(IsVisible)); } }
        }

        [DataSourceProperty]
        public string CurrentNameText
        {
            get => _currentNameText;
            set { if (_currentNameText != value) { _currentNameText = value; OnPropertyChanged(nameof(CurrentNameText)); } }
        }

        [DataSourceProperty]
        public string SurnameText
        {
            get => _surname;
            set
            {
                if (_surname != value)
                {
                    _surname = value;
                    OnPropertyChanged(nameof(SurnameText));
                    UpdateCurrentName();
                }
            }
        }

        [DataSourceProperty]
        public CampaignOptionSelectorVM CultureSelector
        {
            get => _cultureSelector;
            set { _cultureSelector = value; OnPropertyChanged(nameof(CultureSelector)); }
        }

        public SurnamePanelVM()
        {
            _isVisible = false;
            _prefix = "";
            _surname = "";
            _isFemale = false;
        }

        /// <summary>
        /// 打开后缀命名面板
        /// </summary>
        /// <param name="prefix">前缀（称号）</param>
        /// <param name="defaultCultureId">默认文化ID（兵种文化）</param>
        /// <param name="isFemale">性别</param>
        /// <param name="defaultSurname">默认后缀（= 士兵档案里的角色名 GivenName）；为空时才随机取一个</param>
        public void Open(string prefix, string defaultCultureId, bool isFemale, string defaultSurname = null)
        {
            _prefix = prefix ?? "";
            _isFemale = isFemale;

            // 构建文化下拉框列表
            BuildCultureList(defaultCultureId);

            // 默认后缀：优先用士兵档案里的角色名，没有才随机（老档/异常时才走随机）
            if (!string.IsNullOrEmpty(defaultSurname))
            {
                _surname = defaultSurname;
            }
            else
            {
                // 统一走 NameLibrary：文化取不到会自动随机挑一个文化；名字库为空时才返回 null
                _surname = NameLibrary.GetRandomName(defaultCultureId, _isFemale) ?? "";
            }

            UpdateCurrentName();
            IsVisible = true;

            MeritDebug.Log("后缀面板", string.Format(
                "打开: 前缀={0}, 默认文化={1}, 性别={2}, 默认后缀={3}{4}",
                _prefix, defaultCultureId, isFemale ? "女" : "男", _surname,
                string.IsNullOrEmpty(defaultSurname) ? "(随机)" : "(取自士兵档案)"));
        }

        public void Close()
        {
            IsVisible = false;
        }

        /// <summary>构建文化下拉框列表（从NameLibrary获取所有可用文化）</summary>
        private void BuildCultureList(string defaultCultureId)
        {
            _cultureIds.Clear();
            var cultureNames = new List<string>();
            int defaultIndex = 0;

            // 遍历所有文化对象，获取显示名
            try
            {
                var allCultures = Campaign.Current?.ObjectManager?.GetObjectTypeList<CultureObject>();
                if (allCultures != null)
                {
                    foreach (var culture in allCultures)
                    {
                        if (culture == null || string.IsNullOrEmpty(culture.StringId)) continue;

                        string cid = culture.StringId.ToLowerInvariant();
                        string displayName = culture.Name?.ToString() ?? culture.StringId;

                        _cultureIds.Add(cid);
                        cultureNames.Add(displayName);

                        if (cid == defaultCultureId?.ToLowerInvariant())
                            defaultIndex = _cultureIds.Count - 1;
                    }
                }
            }
            catch (Exception ex)
            {
                MeritDebug.Log("后缀面板", string.Format("构建文化列表异常: {0}", ex.Message));
            }

            // 添加"自定义"选项（custom.txt中的名字）
            _cultureIds.Add("custom");
            cultureNames.Add("自定义");
            if (defaultCultureId?.ToLowerInvariant() == "custom")
                defaultIndex = _cultureIds.Count - 1;

            // 创建下拉框
            CultureSelector = new CampaignOptionSelectorVM(cultureNames, defaultIndex, OnCultureSelected);

            MeritDebug.Log("后缀面板", string.Format(
                "文化列表: {0}个文化, 默认选中索引={1}({2})",
                _cultureIds.Count, defaultIndex,
                defaultIndex < _cultureIds.Count ? _cultureIds[defaultIndex] : "?"));
        }

        /// <summary>文化下拉框选择变化回调</summary>
        private void OnCultureSelected(SelectorVM<SelectorItemVM> selector)
        {
            int index = selector.SelectedIndex;
            if (index >= 0 && index < _cultureIds.Count)
            {
                string cultureId = _cultureIds[index];
                MeritDebug.Log("后缀面板", string.Format("文化切换: {0}", cultureId));

                // 切换文化时自动随机一个该文化的后缀（文化没名字池时 NameLibrary 会自动兜底）
                string newSurname = NameLibrary.GetRandomName(cultureId, _isFemale);
                if (!string.IsNullOrEmpty(newSurname))
                {
                    SurnameText = newSurname;
                }
            }
        }

        /// <summary>随机按钮：在当前文化名字库中随机一个后缀</summary>
        public void ExecuteRandom()
        {
            int index = CultureSelector?.SelectedIndex ?? -1;
            if (index >= 0 && index < _cultureIds.Count)
            {
                string cultureId = _cultureIds[index];
                string newSurname = NameLibrary.GetRandomName(cultureId, _isFemale);
                if (!string.IsNullOrEmpty(newSurname))
                {
                    SurnameText = newSurname;
                    MeritDebug.Log("后缀面板", string.Format("随机后缀: {0} (文化={1})", newSurname, cultureId));
                }
            }
        }

        /// <summary>确认按钮</summary>
        public void ExecuteConfirm()
        {
            // 留空则不传后缀，由晋升流程用「士兵档案角色名 → 按兵种随机」兜底（不再塞"战士"占位）
            string surname = string.IsNullOrWhiteSpace(_surname) ? null : _surname.Trim();
            MeritDebug.Log("后缀面板", string.Format("确认: {0} {1}", _prefix, surname ?? "(留空由晋升流程兜底)"));
            IsVisible = false;
            OnConfirmCallback?.Invoke(surname);
        }

        /// <summary>取消按钮</summary>
        public void ExecuteCancel()
        {
            MeritDebug.Log("后缀面板", "取消");
            IsVisible = false;
            OnCancelCallback?.Invoke();
        }

        /// <summary>更新当前名字显示</summary>
        private void UpdateCurrentName()
        {
            CurrentNameText = string.IsNullOrWhiteSpace(_surname)
                ? (_prefix ?? "")
                : string.Format("{0} {1}", _prefix, _surname.Trim());
        }
    }
}
