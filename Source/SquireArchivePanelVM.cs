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
    /// 侍从档案面板VM：数据源为所有“已晋升”的VeteranRecord（每个侍从一份档案）。
    /// 顶部下拉区分 存活侍从 / 阵亡侍从；左侧列表，右侧分三块详情，履历复用MeritHistoryVM。
    /// 只读取/展示档案，不做晋升，不参与士兵roster对账。
    /// </summary>
    public class SquireArchivePanelVM : ViewModel
    {
        public static SquireArchivePanelVM Current { get; private set; }

        private CampaignOptionSelectorVM _filterSelector;
        private CampaignOptionSelectorVM _sortSelector;
        private MBBindingList<VeteranItemVM> _squires;
        private VeteranItemVM _selectedSquire;
        private string _countText;
        private string _identityText;
        private string _combatText;
        private string _lifeText;
        private int _filter; // 0=存活, 1=阵亡
        private int _sortMode; // 0战功 1击杀 2重大战功 3服役
        // ⭐ 2026-10-05 维护者要求：**在侍从档案面板里直接授衔 / 撤衔**（头衔 = `MeritTitleKind`，受 2×家族等级 名额限制）
        private CampaignOptionSelectorVM _titleSelector;
        private bool _syncingTitleSelector;   // 同步下拉选中态时抑制回调（防"同步 ⇒ 触发授予"的重入）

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

        /// <summary>头衔下拉（母本绑 `{TitleSelector}`）：第 0 档 =「（不授予头衔）」（= 撤衔），其后是 `MeritTitleData.All` 的 9 种</summary>
        [DataSourceProperty]
        public CampaignOptionSelectorVM TitleSelector
        {
            get => _titleSelector;
            set { _titleSelector = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public MBBindingList<VeteranItemVM> Squires
        {
            get => _squires;
            set { _squires = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public VeteranItemVM SelectedSquire
        {
            get => _selectedSquire;
            set
            {
                _selectedSquire = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasSelected));
                BuildDetail();
            }
        }

        [DataSourceProperty]
        public bool HasSelected => _selectedSquire != null;

        [DataSourceProperty]
        public string CountText
        {
            get => _countText;
            set { _countText = value; OnPropertyChanged(); }
        }

        /// <summary>身份信息块</summary>
        [DataSourceProperty]
        public string IdentityText
        {
            get => _identityText;
            set { _identityText = value; OnPropertyChanged(); }
        }

        /// <summary>战斗数据块</summary>
        [DataSourceProperty]
        public string CombatText
        {
            get => _combatText;
            set { _combatText = value; OnPropertyChanged(); }
        }

        /// <summary>履历时间块</summary>
        [DataSourceProperty]
        public string LifeText
        {
            get => _lifeText;
            set { _lifeText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public bool NoSquires => _squires == null || _squires.Count == 0;

        [DataSourceProperty]
        public MeritHistoryVM History { get; }

        public SquireArchivePanelVM()
        {
            Current = this;
            Squires = new MBBindingList<VeteranItemVM>();
            History = new MeritHistoryVM();
            _filter = 0;

            // 打开前先按Hero实时状态同步一次位置/生死，保证展示最新
            try { MeritDataManager.SyncPromotedSquires(MeritDataManager.GetCurrentDay()); }
            catch (System.Exception ex) { MeritModSubModule.LogError("侍从档案面板同步异常", ex); }

            FilterSelector = new CampaignOptionSelectorVM(
                new List<string> { "存活侍从", "阵亡侍从" }, 0, OnFilterSelected);
            SortSelector = new CampaignOptionSelectorVM(
                new List<string> { "按战功", "按击杀", "按重大战功", "按服役" }, 0, OnSortSelected);

            // ⭐ 头衔下拉（2026-10-05 维护者要求）：第 0 档 =「（不授予头衔）」= 撤衔；其后 = `MeritTitleData.All` 的 9 种
            var titleOptions = new List<string> { "（不授予头衔）" };
            for (int i = 0; i < MeritTitleData.All.Count; i++) titleOptions.Add(MeritTitleData.All[i].Name);
            TitleSelector = new CampaignOptionSelectorVM(titleOptions, 0, OnTitleSelected);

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

        /// <summary>
        /// 选头衔 ⇒ 立刻授衔 / 撤衔（2026-10-05 维护者要求：侍从档案面板里直接给头衔）。
        /// ⚠️ 判据与执行**全在 `MeritTitleService`**（唯一出口）：本方法只负责"转调 + 报结果"。
        /// ⚠️ `_syncingTitleSelector`：`BuildDetail` 会把下拉同步成"当前头衔"，那次同步**不能**当成玩家操作。
        /// ⚠️ 失败绝不静默：`Grant` 的驳回原因走 `MeritTitleService.LastGrantReject`，原样打出来。
        /// </summary>
        private void OnTitleSelected(SelectorVM<SelectorItemVM> selector)
        {
            if (_syncingTitleSelector) return;
            try
            {
                VeteranRecord r = _selectedSquire?.Record;
                if (r == null)
                {
                    MeritModSubModule.LogInfo("[头衔] 未选中档案 ⇒ 下拉操作被忽略");
                    return;
                }
                string who = MeritTitleService.DescribeVeteran(r);
                int idx = selector.SelectedIndex;
                if (idx <= 0)
                {
                    bool ok = MeritTitleService.Revoke(r);
                    MeritModSubModule.LogInfo(string.Format("[头衔] {0}：撤销头衔{1}｜当前名额 {2}/{3}",
                        who, ok ? "成功" : "无需撤销（本来就没有）",
                        MeritTitleService.CountTitledActive(), MeritTitleService.GetTitleCap()));
                    InformationManager.DisplayMessage(new InformationMessage(
                        ok ? string.Format("{0}：头衔已撤销", who) : string.Format("{0}：本来就没有头衔", who)));
                }
                else
                {
                    MeritTitleKind kind = MeritTitleData.All[idx - 1];
                    bool ok = MeritTitleService.Grant(r, kind);
                    string why = ok ? "" : ("｜原因：" + (MeritTitleService.LastGrantReject ?? "未知"));
                    MeritModSubModule.LogInfo(string.Format("[头衔] {0}：授予「{1}」{2}｜名额 {3}/{4}{5}",
                        who, kind.Name, ok ? "成功" : "失败",
                        MeritTitleService.CountTitledActive(), MeritTitleService.GetTitleCap(), why));
                    InformationManager.DisplayMessage(new InformationMessage(
                        ok ? string.Format("{0}：已授予头衔「{1}」", who, kind.Name)
                           : string.Format("{0}：授衔失败（{1}）", who, MeritTitleService.LastGrantReject ?? "名额可能已满")));
                }
                Refresh();
            }
            catch (System.Exception ex) { MeritModSubModule.LogError("侍从档案：授衔/撤衔异常", ex); }
        }

        private System.Func<VeteranRecord, int> SortKey()
        {
            switch (_sortMode)
            {
                case 1: return v => v.TotalKills;
                case 2: return v => v.TotalLordKills;
                case 3: return v => v.ServiceDays;
                default: return v => v.MeritScore;
            }
        }

        /// <summary>
        /// 按筛选刷新侍从列表。权威主表是 SquireManager.Squires（侍从注册表，IsSquire 唯一判断），
        /// 再用 SourceVeteranId/BoundHeroStringId 关联老兵履历档案；关联断裂（读档补建的空壳）时
        /// 合成仅用于展示的临时档案，保证侍从绝不因老兵侧标记丢失而从面板消失。
        /// 存活/阵亡以绑定 Hero 真实状态为准，找不到 Hero 按存活处理。
        /// </summary>
        private void Refresh()
        {
            Squires.Clear();
            _selectedSquire = null;
            OnPropertyChanged(nameof(HasSelected));
            IdentityText = CombatText = LifeText = "";

            bool wantAlive = _filter == 0;
            var resolved = new List<VeteranRecord>();

            foreach (var info in SquireManager.Squires)
            {
                if (info == null || string.IsNullOrEmpty(info.HeroStringId)) continue;
                var hero = MeritDataManager.FindBoundHero(info.HeroStringId)
                           ?? SafeFindHero(info.HeroStringId);
                var rec = ResolveDisplayRecord(info, hero);

                // 以英雄真实生死为准；英雄尚未加载时按存活，不丢显示
                bool alive = hero == null ? rec.IsAlive : hero.IsAlive;
                if (alive != wantAlive) continue;

                CharacterObject character = hero?.CharacterObject ?? GetCharacterObject(rec.TroopId);
                if (character == null) continue;
                resolved.Add(rec);
            }

            var key = SortKey();
            foreach (var vet in resolved
                         .OrderByDescending(key)
                         .ThenByDescending(v => v.MeritScore)
                         .ThenByDescending(v => v.TotalKills))
            {
                var hero = MeritDataManager.FindBoundHero(vet.BoundHeroStringId) ?? SafeFindHero(vet.BoundHeroStringId);
                CharacterObject character = hero?.CharacterObject ?? GetCharacterObject(vet.TroopId);
                if (character == null) continue;
                Squires.Add(new SquireItemVM(vet, character));
            }

            if (Squires.Count > 0)
                SelectSquire(Squires[0]);

            CountText = wantAlive
                ? string.Format("存活侍从（{0}人）", Squires.Count)
                : string.Format("阵亡侍从（{0}人）", Squires.Count);

            OnPropertyChanged(nameof(NoSquires));
        }

        private static Hero SafeFindHero(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            try { return Hero.Find(id); } catch { return null; }
        }

        /// <summary>解析侍从对应的展示用老兵档案：精确源档案→绑定档案→合成临时档案（不入数据层）</summary>
        private static VeteranRecord ResolveDisplayRecord(SquireInfo info, Hero hero)
        {
            VeteranRecord rec = null;
            if (!string.IsNullOrEmpty(info.SourceVeteranId))
                rec = MeritDataManager.Veterans.FirstOrDefault(v => v.InstanceId == info.SourceVeteranId);
            if (rec == null && !string.IsNullOrEmpty(info.HeroStringId))
                rec = MeritDataManager.Veterans.FirstOrDefault(v => v.BoundHeroStringId == info.HeroStringId);
            if (rec != null) return rec;

            // 关联断裂（如读档自愈补建、源老兵档案缺失）：合成临时展示档案
            int nowDay = MeritDataManager.GetCurrentDay();
            var display = new VeteranRecord
            {
                InstanceId = "display_" + info.HeroStringId,
                TroopId = string.IsNullOrEmpty(info.SourceTroopId)
                    ? (hero?.CharacterObject?.StringId ?? "")
                    : info.SourceTroopId,
                EnlistDay = 0,
                BoundHeroStringId = info.HeroStringId,
                // 置一个晋升日让 IsPromoted=true，列表/详情才会按侍从显示名字
                PromotedDay = info.PromotionDay > 0 ? info.PromotionDay : nowDay,
                CustomName = info.CustomPrefix,
                OriginText = "档案关联缺失（读档自愈展示）",
                LocationId = "",
                TotalKills = info.KillsAtPromotion,
                History = new List<VeteranHistoryEntry>()
            };
            display.ServiceDays = info.ServiceDaysAtPromotion;
            return display;
        }

        public void SelectSquire(VeteranItemVM item)
        {
            if (_selectedSquire != null) _selectedSquire.IsSelected = false;
            SelectedSquire = item;
            if (_selectedSquire != null) _selectedSquire.IsSelected = true;
        }

        /// <summary>根据选中档案拼装右侧三块详情（行间留空行，由XML控制左对齐与行距）</summary>
        private void BuildDetail()
        {
            if (_selectedSquire?.Record == null)
            {
                IdentityText = CombatText = LifeText = "";
                return;
            }
            var r = _selectedSquire.Record;

            // ⭐ 2026-10-05：把"头衔"下拉同步成**当前实际头衔**（⚠️ 用标志位抑制回调，避免同步被当成玩家操作 ⇒ 误授衔）
            try
            {
                int cur = 0;
                MeritTitleKind k = MeritTitleService.GetKind(r);
                if (k != null)
                {
                    for (int i = 0; i < MeritTitleData.All.Count; i++)
                    {
                        if (MeritTitleData.All[i].Id == k.Id) { cur = i + 1; break; }
                    }
                }
                if (_titleSelector != null && _titleSelector.SelectedIndex != cur)
                {
                    _syncingTitleSelector = true;
                    _titleSelector.SelectedIndex = cur;
                    _syncingTitleSelector = false;
                }
            }
            catch { _syncingTitleSelector = false; }
            var hero = MeritDataManager.FindBoundHero(r.BoundHeroStringId);

            string beforeTroop = GetTroopName(r.TroopId);
            string loc = FormatLocation(r.LocationId);
            string state;
            if (hero == null) state = "状态未知（英雄未加载）";
            else if (!hero.IsAlive) state = "已阵亡";
            else state = string.Format("等级 {0}", hero.CharacterObject != null ? hero.CharacterObject.Level : 0);

            // ⭐ 侍女（荣军院职位）：她没有"入伍/服役"这回事（维护者 2026-09-27：「只有介绍」）
            //   ⇒ 兵种那几行换成"侍女职位"，服役天数整行不显示。
            bool isHallMaid = false;
            try { isHallMaid = hero != null && MeritHallMaidService.IsHallMaid(hero); } catch { }

            var id = new StringBuilder();
            id.AppendLine(string.Format("姓名：{0}", _selectedSquire.TroopName));
            id.AppendLine();
            id.AppendLine(string.Format("侍从等级：{0}（战功 {1}）", SquireRank.GetRankTitleByMerit(r.MeritScore), r.MeritScore));
            id.AppendLine();
            id.AppendLine(isHallMaid
                ? "职位：荣军院侍女（本院固定岗位，酒馆日收入 +10%）"
                : string.Format("晋升前兵种：{0}", beforeTroop));
            id.AppendLine();
            id.AppendLine(string.Format("当前位置：{0}", loc));
            id.AppendLine();
            id.AppendLine(string.Format("状态：{0}", state));
            IdentityText = id.ToString();

            var cb = new StringBuilder();
            if (!isHallMaid)
            {
                cb.AppendLine(string.Format("服役天数：{0} 天", r.ServiceDays));
                cb.AppendLine();
            }
            cb.AppendLine("—— 个人 ——");
            cb.AppendLine(string.Format("总击杀：{0}", r.TotalKills));
            cb.AppendLine();
            cb.AppendLine(string.Format("斩将：{0}", r.TotalLordKills));
            cb.AppendLine();
            cb.AppendLine(string.Format("参战次数：{0}", r.BattleCount));
            cb.AppendLine();
            cb.AppendLine("—— 带队 ——");
            cb.AppendLine(string.Format("领军击杀：{0}", r.LeadKills));
            cb.AppendLine();
            cb.AppendLine(string.Format("领军战斗次数：{0}", r.LeadBattleCount));
            cb.AppendLine();
            cb.AppendLine(string.Format("领军伤亡：{0}", r.LeadDeaths));
            cb.AppendLine();
            cb.AppendLine(string.Format("带队击杀：{0}", r.CaptainKills));
            cb.AppendLine();
            cb.AppendLine(string.Format("队长带队次数：{0}", r.CaptainBattleCount));
            CombatText = cb.ToString();

            var lf = new StringBuilder();
            // ⭐ 侍女只写"来历"，不写"入伍来源"（她没入伍）；其余侍从保持原文案，一字不改
            lf.AppendLine(isHallMaid
                ? string.Format("来历：{0}", r.OriginText ?? "荣军院招募的侍女")
                : string.Format("入伍来源：{0}", r.OriginText ?? "未知"));
            if (r.PromotedDay.HasValue)
            {
                lf.AppendLine();
                lf.AppendLine(string.Format("晋升时间：{0}", MeritDataManager.FormatDay(r.PromotedDay.Value)));
            }
            if (!r.IsAlive && r.DeathDay.HasValue)
            {
                lf.AppendLine();
                lf.AppendLine(string.Format("阵亡时间：{0}", MeritDataManager.FormatDay(r.DeathDay.Value)));
            }
            LifeText = lf.ToString();
        }

        /// <summary>打开选中侍从的履历</summary>
        public void ExecuteShowHistory()
        {
            if (_selectedSquire != null) History?.Show(_selectedSquire);
        }

        public void ExecuteClose()
        {
            SquireArchivePanelManager.Close();
        }

        public override void OnFinalize()
        {
            if (Current == this) Current = null;
            base.OnFinalize();
        }

        private static CharacterObject GetCharacterObject(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            try { return Game.Current?.ObjectManager?.GetObject<CharacterObject>(id); }
            catch { return null; }
        }

        private static string GetTroopName(string id)
        {
            var c = GetCharacterObject(id);
            return c != null ? (c.Name?.ToString() ?? id) : id;
        }

        /// <summary>把档案位置id格式化为中文显示名</summary>
        private static string FormatLocation(string loc)
        {
            if (string.IsNullOrEmpty(loc)) return "未知";
            if (loc == MeritDataManager.PlayerPartyLocation) return "玩家部队";

            // 【荣军院巡逻队】位置ID是 `meritescort:村庄id`，不是定居点id也不是家族部队前缀，
            // 落到下面会原样显示成 `meritescort:village_V3_4` ⇒ 这里单独翻译。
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

            // 【藏兵洞】不分位置，固定显示名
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
                if (s != null) return string.Format("{0}（驻军）", s.Name?.ToString() ?? loc);
            }
            catch { }
            return loc;
        }
    }
}
