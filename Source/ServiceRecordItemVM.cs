using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 家族界面「服役记录」页的**单行**（⭐ 2026-10-18 新批次：四页服役记录 T-M1）。
    ///
    /// 设计稿来源：`D:\QQ\侍从家族界面.prototype.html` 的 `成员/士兵/侍从/骑士/封臣` 页 ——
    ///   列表列 = 名称 / 位置（部队页另有规模、舰船），详情 = 战功 / 击杀 / 服役 / 参战 / 晋升次数 / 履历。
    ///
    /// ⚠️ 只做**展示数据**，不改任何状态；点击由 `ClanServiceRecordsVM.SelectRecord` 驱动。
    /// </summary>
    public class ServiceRecordItemVM : ViewModel
    {
        private readonly string _name;
        private readonly string _where;
        private readonly string _role;
        private readonly string _merit;
        private readonly string _kills;
        private readonly string _days;
        private readonly string _battles;
        private readonly string _promotions;
        private readonly string _historyText;
        private readonly string _sortName;
        private readonly string _sortWhere;

        private bool _isSelected;

        public ServiceRecordItemVM(string name, string where, string role,
            int merit, int kills, int days, int battles, int promotions,
            string historyText, Action<ServiceRecordItemVM> onClick)
        {
            _name = string.IsNullOrEmpty(name) ? "（无名）" : name;
            _where = string.IsNullOrEmpty(where) ? "（未知）" : where;
            _role = string.IsNullOrEmpty(role) ? "" : role;
            _merit = merit.ToString("N0");
            _kills = kills.ToString("N0");
            _days = days.ToString("N0");
            _battles = battles.ToString("N0");
            _promotions = promotions.ToString("N0");
            _historyText = historyText ?? "";
            _sortName = _name;
            _sortWhere = _where;
            OnClick = onClick;
        }

        /// <summary>点击回调（由父 VM 注入，避免子 VM 直接改父状态）</summary>
        public Action<ServiceRecordItemVM> OnClick { get; private set; }

        /// <summary>
        /// ⭐ Gauntlet 绑定入口（母本里写 `Command.Click="ExecuteSelect"`，与附庸页的行按钮同款）。
        /// ⚠️ 必须是**公开无参**方法，否则绑定找不到 —— 而且**零报错**（点了没反应）。
        /// </summary>
        public void ExecuteSelect()
        {
            try { if (OnClick != null) OnClick(this); } catch { }
        }

        /// <summary>列表主文本：名称 + 身份后缀（如「侍卫骑兵（熟练骑士）」）</summary>
        [DataSourceProperty]
        public string NameText
        {
            get { return string.IsNullOrEmpty(_role) ? _name : string.Format("{0}（{1}）", _name, _role); }
        }

        /// <summary>排序用：名称</summary>
        public string SortName { get { return _sortName; } }

        /// <summary>排序用：位置</summary>
        public string SortWhere { get { return _sortWhere; } }

        /// <summary>列表副文本：位置</summary>
        [DataSourceProperty]
        public string WhereText { get { return _where; } }

        /// <summary>列表右侧：战功</summary>
        [DataSourceProperty]
        public string MeritText { get { return _merit; } }

        [DataSourceProperty]
        public bool IsSelected
        {
            get { return _isSelected; }
            set
            {
                if (_isSelected == value) return;
                _isSelected = value;
                OnPropertyChanged(nameof(IsSelected));
            }
        }

        /// <summary>详情文本（多行；面板用 `TextWidget` 直接显示，零母本改动）</summary>
        public string BuildDetailText()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine(_name);
            if (!string.IsNullOrEmpty(_role)) sb.AppendLine(_role);
            sb.AppendLine();
            sb.AppendLine("位置：" + _where);
            sb.AppendLine("战功：" + _merit);
            sb.AppendLine("击杀：" + _kills);
            sb.AppendLine("服役：" + _days + " 天");
            sb.AppendLine("参战：" + _battles + " 场");
            sb.AppendLine("晋升：" + _promotions + " 次");
            if (!string.IsNullOrEmpty(_historyText))
            {
                sb.AppendLine();
                sb.AppendLine("履历：");
                sb.Append(_historyText);
            }
            return sb.ToString();
        }
    }
}
