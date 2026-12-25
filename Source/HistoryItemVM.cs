using MeritMod.Core;
using TaleWorlds.Library;

namespace MeritMod.UI
{
    /// <summary>
    /// 单条履历VM
    /// </summary>
    public class HistoryItemVM : ViewModel
    {
        private string _historyText;
        private string _textColor;

        [DataSourceProperty]
        public string HistoryText
        {
            get => _historyText;
            set { _historyText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string TextColor
        {
            get => _textColor;
            set { _textColor = value; OnPropertyChanged(); }
        }

        public HistoryItemVM(VeteranHistoryEntry entry)
        {
            HistoryText = entry.ToHistoryText();
            TextColor = GetColorForEntry(entry);
        }

        /// <summary>
        /// 根据履历类型返回颜色（ARGB hex格式）
        /// 战斗=红, 普通晋升=绿, 赐名=金, 成为侍从=白, 英灵殿召唤=淡青蓝
        /// </summary>
        private static string GetColorForEntry(VeteranHistoryEntry entry)
        {
            if (entry.EntryType == 0)
                return "#FF5555FF"; // 战斗：红色

            if (entry.EntryType == 2)
                return "#FFD700FF"; // 赐名：金色

            if (entry.EntryType == 1)
            {
                // 晋升为侍从 → 白色；普通兵种晋升 → 绿色
                if (entry.PromotionToTroop == "侍从")
                    return "#FFFFFFFF";
                return "#55FF55FF"; // 晋升：绿色
            }

            if (entry.EntryType == 5)
                return "#9AD8FFFF"; // 英灵殿召唤：淡青蓝

            if (entry.EntryType == 6)
                return "#FFCC66FF"; // 部队整编·转编：橙金色

            return "#FFFFFFFF"; // 兜底：白色
        }
    }
}
