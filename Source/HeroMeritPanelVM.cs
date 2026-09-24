using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.ViewModelCollection;
using TaleWorlds.Core;
using TaleWorlds.Core.ViewModelCollection.Selector;
using TaleWorlds.Library;

namespace MeritMod.UI
{
    /// <summary>
    /// 【英雄功勋】面板（2026-09-24 维护者要求）：玩家 / 家族成员 / 同伴 的功勋档案。
    ///
    /// - 母本 = `HeroMeritPanel.v1.3/.v1.4.xml`（从侍从档案母本复制，只改了标题与两个绑定名），
    ///   所以整块的**样式与侍从档案 1:1**：顶部两个下拉（存活/阵亡、排序）、左列列表、右列三块详情，
    ///   履历复用 `MeritHistoryVM`。
    /// - 数据来源 = `HeroMeritArchiveService` 建的英雄档案（复用 `VeteranRecord`，靠 `BoundHeroStringId` 绑定英雄）：
    ///   战功/击杀/巨大战功/参战/带队/履历与士兵完全是同一套口径。
    /// - ⚠️ 不含侍从（侍从有独立的「侍从档案」面板）；也不做任何写入，只读展示。
    /// </summary>
    public class HeroMeritPanelVM : ViewModel
    {
        public static HeroMeritPanelVM Current { get; private set; }

        private CampaignOptionSelectorVM _filterSelector;
        private CampaignOptionSelectorVM _sortSelector;
        private MBBindingList<VeteranItemVM> _heroes;
        private VeteranItemVM _selectedHero;
        private string _countText;
        private string _identityText;
        private string _combatText;
        private string _lifeText;
        private int _filter;    // 0=存活, 1=阵亡
        private int _sortMode;  // 0战功 1击杀 2巨大战功 3服役

        [DataSourceProperty]
        public CampaignOptionSelectorVM FilterSelector
        {
            get => _filterSelector;
            set { _filterSelector = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public CampaignOptionSelectorVM SortSelector
        {
            get => _sortSelector;
            set { _sortSelector = value; OnPropertyChanged(); }
        }

        /// <summary>列表数据源（母本绑定 `{Heroes}`）</summary>
        [DataSourceProperty]
        public MBBindingList<VeteranItemVM> Heroes
        {
            get => _heroes;
            set { _heroes = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public VeteranItemVM SelectedHero
        {
            get => _selectedHero;
            set
            {
                _selectedHero = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasSelected));
                BuildDetail();
            }
        }

        [DataSourceProperty]
        public bool HasSelected => _selectedHero != null;

        [DataSourceProperty]
        public string CountText
        {
            get => _countText;
            set { _countText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string IdentityText
        {
            get => _identityText;
            set { _identityText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string CombatText
        {
            get => _combatText;
            set { _combatText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string LifeText
        {
            get => _lifeText;
            set { _lifeText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public bool NoHeroes => _heroes == null || _heroes.Count == 0;

        [DataSourceProperty]
        public MeritHistoryVM History { get; }

        public HeroMeritPanelVM()
        {
            Current = this;
            Heroes = new MBBindingList<VeteranItemVM>();
            History = new MeritHistoryVM();
            _filter = 0;

            // 打开前先补齐档案（新招的同伴 / 新加入家族的成员），保证列表不缺人
            try { HeroMeritArchiveService.EnsureAll(); }
            catch (Exception ex) { MeritModSubModule.LogError("英雄功勋面板同步异常", ex); }

            // 再按 Hero 实时状态同步一次生死/位置（与侍从档案同一套；英雄阵亡会写进履历）
            try { MeritDataManager.SyncPromotedSquires(MeritDataManager.GetCurrentDay()); }
            catch (Exception ex) { MeritModSubModule.LogError("英雄功勋面板状态同步异常", ex); }

            FilterSelector = new CampaignOptionSelectorVM(
                new List<string> { "存活英雄", "阵亡英雄" }, 0, OnFilterSelected);
            SortSelector = new CampaignOptionSelectorVM(
                new List<string> { "按战功", "按击杀", "按巨大战功", "按服役" }, 0, OnSortSelected);

            Refresh();
        }

        private void OnFilterSelected(SelectorVM<SelectorItemVM> selector)
        {
            _filter = selector.SelectedIndex;
            Refresh();
        }

        private void OnSortSelected(SelectorVM<SelectorItemVM> selector)
        {
            _sortMode = selector.SelectedIndex;
            Refresh();
        }

        private Func<VeteranRecord, int> SortKey()
        {
            switch (_sortMode)
            {
                case 1: return v => v.TotalKills;
                case 2: return v => v.GreatMeritCount;
                case 3: return v => v.ServiceDays;
                default: return v => v.MeritScore;
            }
        }

        private void Refresh()
        {
            Heroes.Clear();
            _selectedHero = null;
            OnPropertyChanged(nameof(HasSelected));
            IdentityText = CombatText = LifeText = "";

            bool wantAlive = _filter == 0;

            try
            {
                var resolved = new List<KeyValuePair<VeteranRecord, Hero>>();
                foreach (Hero h in HeroMeritArchiveService.CollectHeroes())
                {
                    if (h == null || string.IsNullOrEmpty(h.StringId)) continue;
                    if (!HeroMeritArchiveService.IsTrackedHero(h)) continue;   // 侍从不在本面板

                    VeteranRecord rec = HeroMeritArchiveService.FindRecord(h);
                    if (rec == null) continue;                                  // 还没建档（异常情况）⇒ 不显示假数据
                    if (h.IsAlive != wantAlive) continue;
                    if (h.CharacterObject == null) continue;                    // 拿不到形象就不进列表（同侍从档案）

                    resolved.Add(new KeyValuePair<VeteranRecord, Hero>(rec, h));
                }

                var key = SortKey();
                foreach (var kv in resolved
                             .OrderByDescending(p => key(p.Key))
                             .ThenByDescending(p => p.Key.MeritScore)
                             .ThenByDescending(p => p.Key.TotalKills))
                {
                    Heroes.Add(new HeroMeritItemVM(kv.Key, kv.Value.CharacterObject));
                }

                if (Heroes.Count > 0) SelectHero(Heroes[0]);

                CountText = wantAlive
                    ? string.Format("存活英雄（{0}人）", Heroes.Count)
                    : string.Format("阵亡英雄（{0}人）", Heroes.Count);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("HeroMeritPanelVM.Refresh异常", ex);
            }

            OnPropertyChanged(nameof(NoHeroes));
        }

        public void SelectHero(VeteranItemVM item)
        {
            if (_selectedHero != null) _selectedHero.IsSelected = false;
            SelectedHero = item;
            if (_selectedHero != null) _selectedHero.IsSelected = true;
        }

        /// <summary>右侧三块详情（行间留空行由 XML 控制行距）</summary>
        private void BuildDetail()
        {
            if (_selectedHero?.Record == null)
            {
                IdentityText = CombatText = LifeText = "";
                return;
            }

            var r = _selectedHero.Record;
            Hero hero = MeritDataManager.FindBoundHero(r.BoundHeroStringId);

            string role = HeroMeritArchiveService.GetRoleLabel(hero);
            int level = 0;
            try { if (hero != null && hero.CharacterObject != null) level = hero.CharacterObject.Level; } catch { }

            string state;
            if (hero == null) state = "状态未知（英雄未加载）";
            else if (!hero.IsAlive) state = "已阵亡";
            else if (hero.IsPrisoner) state = "被俘中";
            else state = "在世";

            var id = new StringBuilder();
            id.AppendLine(string.Format("姓名：{0}", _selectedHero.TroopName));
            id.AppendLine();
            id.AppendLine(string.Format("身份：{0}", role));
            id.AppendLine();
            id.AppendLine(string.Format("等级：{0}", level));
            id.AppendLine();
            id.AppendLine(string.Format("当前位置：{0}", FormatLocation(r.LocationId)));
            id.AppendLine();
            id.AppendLine(string.Format("状态：{0}", state));
            IdentityText = id.ToString();

            var cb = new StringBuilder();
            cb.AppendLine(string.Format("战功：{0}", r.MeritScore));
            cb.AppendLine();
            cb.AppendLine(string.Format("巨大战功：{0}", r.GreatMeritCount));
            cb.AppendLine();
            cb.AppendLine("—— 个人 ——");
            cb.AppendLine(string.Format("服役天数：{0} 天", r.ServiceDays));
            cb.AppendLine();
            cb.AppendLine(string.Format("总击杀：{0}", r.TotalKills));
            cb.AppendLine();
            cb.AppendLine(string.Format("斩将：{0}", r.TotalLordKills));
            cb.AppendLine();
            cb.AppendLine(string.Format("参战次数：{0}", r.BattleCount));
            cb.AppendLine();
            cb.AppendLine(string.Format("先登 / 陷阵 / 夺旗：{0} / {1} / {2}",
                r.FirstOverWallCount, r.BreakFormationCount, r.CaptureBannerCount));
            cb.AppendLine();
            cb.AppendLine("—— 带队 ——");
            cb.AppendLine(string.Format("领军击杀：{0}", r.LeadKills));
            cb.AppendLine();
            cb.AppendLine(string.Format("领军战斗次数：{0}", r.LeadBattleCount));
            cb.AppendLine();
            cb.AppendLine(string.Format("领军伤亡：{0}", r.LeadDeaths));
            CombatText = cb.ToString();

            var lf = new StringBuilder();
            lf.AppendLine(string.Format("档案来源：{0}", r.OriginText ?? "未知"));
            if (r.EnlistDay > 0)
            {
                lf.AppendLine();
                lf.AppendLine(string.Format("建档时间：{0}", MeritDataManager.FormatDay(r.EnlistDay)));
            }
            if (!r.IsAlive && r.DeathDay.HasValue)
            {
                lf.AppendLine();
                lf.AppendLine(string.Format("阵亡时间：{0}", MeritDataManager.FormatDay(r.DeathDay.Value)));
            }
            LifeText = lf.ToString();
        }

        /// <summary>打开选中英雄的履历</summary>
        public void ExecuteShowHistory()
        {
            if (_selectedHero != null) History?.Show(_selectedHero);
        }

        public void ExecuteClose()
        {
            HeroMeritPanelManager.Close();
        }

        public override void OnFinalize()
        {
            if (Current == this) Current = null;
            base.OnFinalize();
        }

        /// <summary>把档案位置 id 格式化为中文（与侍从档案同一套口径）</summary>
        private static string FormatLocation(string loc)
        {
            if (string.IsNullOrEmpty(loc)) return "未知";
            if (loc == MeritDataManager.PlayerPartyLocation) return "玩家部队";

            if (MeritDataManager.IsEscortLocation(loc))
            {
                string escortVid = MeritDataManager.EscortLocationToSettlementId(loc);
                try
                {
                    var ev = Settlement.FindAll(x => x != null && x.StringId == escortVid).FirstOrDefault();
                    if (ev != null) return string.Format("{0}（荣军院护民队）", ev.Name?.ToString() ?? escortVid);
                }
                catch { }
                return "荣军院护民队";
            }

            if (MeritHideoutManager.IsHideoutLocation(loc)) return "藏兵洞";

            if (loc.StartsWith(MeritDataManager.ClanPartyLocPrefix))
            {
                string heroId = loc.Substring(MeritDataManager.ClanPartyLocPrefix.Length);
                var hero = MeritDataManager.FindBoundHero(heroId) ?? Hero.Find(heroId);
                return hero != null ? string.Format("{0}的部队", hero.Name?.ToString() ?? heroId) : "家族部队";
            }
            try
            {
                var s = Settlement.FindAll(x => x != null && x.StringId == loc).FirstOrDefault();
                if (s != null) return string.Format("{0}（驻守）", s.Name?.ToString() ?? loc);
            }
            catch { }
            return loc;
        }
    }
}
