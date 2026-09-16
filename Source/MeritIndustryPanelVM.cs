using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 荣军院产业面板的 ViewModel（模块 B 深化 · 模拟经营面板）。
    /// 对应母本 `PrefabTemplates\Panels\MeritIndustryPanel.v1.3.xml / .v1.4.xml`。
    ///
    /// 绑定对照（改 Prefab 时务必同步）：
    ///   SummaryText      → 顶部「等级 N · 槽位 已用/总数」
    ///   BuiltRows        → 左栏列表「已建造」
    ///   BuildableRows    → 右栏列表「可建造」（未解锁的也在这里，名称置灰）
    ///   HintText         → 底部提示
    ///   ExecuteSelectBuilt / ExecuteRemove      → 左栏选中 / 底部「拆除」
    ///   ExecuteSelectBuildable / ExecuteBuild   → 右栏选中 / 底部「建造」
    ///   ExecuteClose                            → 关闭
    /// </summary>
    public class MeritIndustryPanelVM : ViewModel
    {
        private readonly Settlement _settlement;

        private MBBindingList<MeritIndustryItemVM> _builtRows = new MBBindingList<MeritIndustryItemVM>();
        private MBBindingList<MeritIndustryItemVM> _buildableRows = new MBBindingList<MeritIndustryItemVM>();
        private string _summaryText = "";
        private string _hintText = "";
        private MeritIndustryItemVM _selectedBuilt;
        private MeritIndustryItemVM _selectedBuildable;

        public MeritIndustryPanelVM(Settlement s)
        {
            _settlement = s;
            Refresh();
        }

        [DataSourceProperty] public MBBindingList<MeritIndustryItemVM> BuiltRows { get { return _builtRows; } }
        [DataSourceProperty] public MBBindingList<MeritIndustryItemVM> BuildableRows { get { return _buildableRows; } }

        [DataSourceProperty]
        public string SummaryText
        {
            get { return _summaryText; }
            set { if (value != _summaryText) { _summaryText = value; OnPropertyChanged("SummaryText"); } }
        }

        [DataSourceProperty]
        public string HintText
        {
            get { return _hintText; }
            set { if (value != _hintText) { _hintText = value; OnPropertyChanged("HintText"); } }
        }

        /// <summary>重建两个列表（建造/拆除后调一次）</summary>
        public void Refresh()
        {
            try
            {
                MeritHallRecord rec = MeritHallManager.FindHall(_settlement);
                int level = rec != null ? rec.Level : 1;
                int slots = MeritIndustryData.GetSlotCount(level);
                int used = MeritIndustryService.GetUsedSlots(_settlement);

                SummaryText = string.Format("等级 {0} · 产业槽位 {1}/{2}（槽位 = 荣军院等级）", level, used, slots);
                HintText = "选中一项后点下方按钮执行。产业每晚产出，产物进荣军院贮藏处；平民头人每人 +10% 产量。";

                _builtRows.Clear();
                _buildableRows.Clear();
                _selectedBuilt = null;
                _selectedBuildable = null;

                List<string> built = MeritIndustryService.GetBuilt(_settlement);
                for (int i = 0; i < built.Count; i++)
                {
                    MeritIndustryData.Industry ind = MeritIndustryData.Find(built[i]);
                    if (ind == null) continue;
                    _builtRows.Add(new MeritIndustryItemVM(ind.Key, ind.DisplayName,
                        string.Format("产出 {0} ×{1}/天", ind.ItemId, ind.BaseYield),
                        false));
                }

                // 右栏：可建造 + 未解锁（未解锁排在后面、名称置灰）
                MeritHallRecord r2 = MeritHallManager.FindHall(_settlement);
                for (int i = 0; i < MeritIndustryData.All.Count; i++)
                {
                    MeritIndustryData.Industry ind = MeritIndustryData.All[i];
                    if (built.Contains(ind.Key)) continue;

                    bool locked = r2 != null && ind.RequiredLevel > r2.Level;
                    string detail = locked
                        ? string.Format("🔒 需要 {0} 级荣军院", ind.RequiredLevel)
                        : string.Format("产出 {0} ×{1}/天　造价 {2}", ind.ItemId, ind.BaseYield, ind.Cost);

                    _buildableRows.Add(new MeritIndustryItemVM(ind.Key, ind.DisplayName, detail, locked));
                }

                OnPropertyChanged("BuiltRows");
                OnPropertyChanged("BuildableRows");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritIndustryPanelVM.Refresh异常", ex);
            }
        }

        public void ExecuteSelectBuilt(MeritIndustryItemVM item)
        {
            // 【诊断】确认 Gauntlet 到底有没有把"该行的 VM"传进来 —— 传 null 就会表现为"有点击音效但选不中"。
            MeritDebug.Log("荣军院", string.Format("[产业面板] 左栏点击：参数={0}",
                item == null ? "null" : item.Key + "/" + item.NameText));

            _selectedBuilt = item;
            for (int i = 0; i < _builtRows.Count; i++)
                _builtRows[i].IsSelected = ReferenceEquals(_builtRows[i], item);

            OnPropertyChanged("HasSelectedBuilt");
        }

        public void ExecuteSelectBuildable(MeritIndustryItemVM item)
        {
            MeritDebug.Log("荣军院", string.Format("[产业面板] 右栏点击：参数={0}",
                item == null ? "null" : item.Key + "/" + item.NameText));

            _selectedBuildable = item;
            for (int i = 0; i < _buildableRows.Count; i++)
                _buildableRows[i].IsSelected = ReferenceEquals(_buildableRows[i], item);

            OnPropertyChanged("HasSelectedBuildable");
        }

        [DataSourceProperty] public bool HasSelectedBuilt { get { return _selectedBuilt != null; } }
        [DataSourceProperty] public bool HasSelectedBuildable { get { return _selectedBuildable != null; } }

        public void ExecuteRemove()
        {
            try
            {
                if (_selectedBuilt == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("先选一个已建造的产业。"));
                    return;
                }
                string reason;
                if (!MeritIndustryService.Remove(_settlement, _selectedBuilt.Key, out reason) && !string.IsNullOrEmpty(reason))
                    InformationManager.DisplayMessage(new InformationMessage("拆不了：" + reason));
                Refresh();
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritIndustryPanelVM.ExecuteRemove异常", ex); }
        }

        public void ExecuteBuild()
        {
            try
            {
                if (_selectedBuildable == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("先选一个要建造的产业。"));
                    return;
                }
                string reason;
                if (!MeritIndustryService.Build(_settlement, _selectedBuildable.Key, out reason) && !string.IsNullOrEmpty(reason))
                    InformationManager.DisplayMessage(new InformationMessage("建不了：" + reason));
                Refresh();
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritIndustryPanelVM.ExecuteBuild异常", ex); }
        }

        public void ExecuteClose()
        {
            // ⚠️ Manager 在 `MeritMod.UI` 命名空间（照抄 TavernPanelManager），这里用全限定名。
            try { MeritMod.UI.MeritIndustryPanelManager.Close(); }
            catch (Exception ex) { MeritModSubModule.LogError("MeritIndustryPanelVM.ExecuteClose异常", ex); }
        }
    }

    /// <summary>面板里的一行（左栏/右栏共用）</summary>
    public class MeritIndustryItemVM : ViewModel
    {
        private bool _isSelected;
        private readonly bool _locked;

        // ⚠️ 参数不用 `MeritIndustryData.Industry`（它是 internal 嵌套类型，出现在 public 构造函数签名里会报
        //    CS0051「可访问性不一致」）⇒ 拆成基本类型传入。
        public MeritIndustryItemVM(string key, string name, string detail, bool locked)
        {
            Key = key ?? "";
            NameText = string.IsNullOrEmpty(name) ? "?" : name;
            DetailText = detail;
            _locked = locked;
        }

        public string Key { get; private set; }

        [DataSourceProperty]
        public string NameText { get; private set; }

        [DataSourceProperty]
        public string DetailText { get; private set; }

        /// <summary>未解锁的产业名称置灰（Prefab 里用 Brush.FontColor="@NameColor"）</summary>
        [DataSourceProperty]
        public string NameColor { get { return _locked ? "#FF777777" : "#FFFFFFFF"; } }

        [DataSourceProperty]
        public bool IsSelected
        {
            get { return _isSelected; }
            // ⚠️ 用**无参** OnPropertyChanged()（与功勋面板 VeteranItemVM 一致）——
            //    Gauntlet 对行内控件的 `@IsSelected` 绑定，走无参通知最稳。
            set { if (value != _isSelected) { _isSelected = value; OnPropertyChanged(); } }
        }
    }
}
