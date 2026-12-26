using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encyclopedia.Pages;
using TaleWorlds.CampaignSystem.ViewModelCollection;
using TaleWorlds.Core;
using TaleWorlds.Core.ViewModelCollection.Selector;
using TaleWorlds.Library;
using MeritMod.Core.Formations;

namespace MeritMod.Core
{
    /// <summary>
    /// 「自动募兵 · 兵种与比例」面板的 ViewModel（募兵扩展 · 阶段 1 的 UI 半边）。
    /// 对应母本 `PrefabTemplates\Panels\SquireRecruitPrefPanel.v1.3.xml / .v1.4.xml`。
    ///
    /// **本面板本轮只做「设置」，不接招募逻辑**（招募端一行未动 ⇒ 设了暂时没有效果）。
    /// **也不接档**：设置走 `SquireRecruitPrefStore`（本轮内存字典，见该类的注释）。
    ///
    /// 绑定对照（改 Prefab 时务必同步）：
    ///   SummaryText     → 顶部第二行「已设置 N 种 · 权重合计 W」
    ///   SquireNameText  → 顶部第三行「侍从：<名> · 候选兵种：其文化的正规军（<文化>）」
    ///   HintText        → 面板底部提示
    ///   ConfiguredRows  → 左栏列表（已设置的兵种，可点选）
    ///   AvailableRows   → 右栏列表（可加入的兵种，**点一下即加入**）
    ///   ExecuteSelect（在行 VM 上）→ 左栏=选中、右栏=加入
    ///   ExecuteLowerWeight / ExecuteRaiseWeight / ExecuteRemove → 左栏底部按钮组
    ///   ExecuteClose    → 关闭
    ///
    /// ⚠️⚠️ 铁律：`Command.Click="ExecuteSelect"` 是在**行 VM** 上找方法的（写在根 VM 上会静默失败：
    ///   有音效、无动作）。见 `MeritIndustryPanelVM.cs` 里同一个坑的说明。
    /// </summary>
    public class SquireRecruitPrefPanelVM : ViewModel
    {
        private SquireInfo _info;
        private string _heroId;
        private string _heroName;
        private readonly FormationPartyContext _ctx;
        private readonly FormationPartyPlan _plan;
        private bool _draftAuto;
        private bool _draftDirty;
        private readonly Dictionary<string, int> _draftMinimum = new Dictionary<string, int>(StringComparer.Ordinal);
        private int _templateCursor;
        private readonly HashSet<string> _locks = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _expandedPrereqKeys = new HashSet<string>(StringComparer.Ordinal);
        private int _lastPercentLogTick;
        private string _searchText = "";
        private int _tierFilter;
        private string _cultureFilterId = "";
        private int _nobleFilter;
        private string _queueText = "";
        private int _filteredCandidateCount;
        private int _maxTier = 6;
        private CampaignOptionSelectorVM _teamSelector;
        private CampaignOptionSelectorVM _templateSelector;
        private CampaignOptionSelectorVM _tierSelector;
        private CampaignOptionSelectorVM _cultureSelector;
        private CampaignOptionSelectorVM _nobleSelector;
        private CampaignOptionSelectorVM _scopeSelector;
        private readonly List<string> _teamOptionKeys = new List<string>();
        private readonly List<string> _templateOptionIds = new List<string>();
        private readonly List<string> _cultureOptionIds = new List<string>();
        private string _templatePickId = "";
        private string _templateNameInput = "";
        private string _armedTemplateAction = "";
        private string _armedTemplateId = "";
        private string _armedTemplateMessage = "";
        private int _todoCount;
        private bool _rebuildingSelectors;

        /// <summary>面板存活期间的权威数据（每次改动都同步回 Store）</summary>
        private List<KeyValuePair<string, int>> _prefs = new List<KeyValuePair<string, int>>();

        /// <summary>
        /// 右栏顶部「显示全部」开关行的伪 key。**不可能与真兵种 id 撞车**（兵种 id 是小写字母 + 下划线），
        /// 也不会被当成文化 id 用（文化 id 走 `SquireRecruitPrefRowKind.GroupHeader` 那条分支）。
        /// </summary>
        private const string ShowAllRowKey = "@ShowAllToggle";

        /// <summary>
        /// 右栏**已展开**的文化组（存文化 StringId）。文化列表本身是动态取的（见 SquireRecruitSourcePool），
        /// 这里只记状态：**不在集合里 = 折叠** ⇒ 首次打开时只把「该侍从所属文化」那一组放进去，
        /// 其余全默认折叠，免得一进面板就被几百行淹没。**不接档**（面板每次打开重建 VM，状态随之重置）。
        /// </summary>
        private readonly HashSet<string> _expandedGroups = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>默认展开状态是否已定过一次（只在首次 Refresh 决定「默认展开哪一组」）</summary>
        private bool _defaultExpandApplied;

        /// <summary>
        /// 右栏口径开关：`false`（默认）= **真实可招募来源**（本世界权贵志愿兵池 ∪ 池的后代）；
        /// `true` = **显示全部**（额外并入种子可达闭包 + 旧百科口径的正规军，让玩家能看到招不到的兵）。
        /// 由右栏顶部那个**复用组头行的开关行**切换（零 XML 改动）。**不接档**（与 `_expandedGroups` 同范式，
        /// 面板每次打开重建 VM 时重置为默认口径）。
        /// </summary>
        private bool _includeAll;

        /// <summary>本次 Refresh 用到的候选池结果（`BuildSquireLine` 与左栏提示要用它）</summary>
        private SquireRecruitSourcePool.Pool _pool;

        private MBBindingList<SquireRecruitPrefItemVM> _configuredRows = new MBBindingList<SquireRecruitPrefItemVM>();
        private MBBindingList<SquireRecruitPrefItemVM> _availableRows = new MBBindingList<SquireRecruitPrefItemVM>();
        private string _summaryText = "";
        private string _selectedMinimumInputText = "";
        private string _squireNameText = "";
        private string _hintText = "";
        private SquireRecruitPrefItemVM _selectedConfigured;

        public SquireRecruitPrefPanelVM(SquireInfo info) : this(ResolveContext(info))
        {
            if (_info == null) _info = info;
            if (string.IsNullOrEmpty(_heroId) && info != null) _heroId = info.HeroStringId ?? "";
            if (string.IsNullOrEmpty(_heroName)) _heroName = ResolveHeroName(info);
            if (_ctx == null && _prefs.Count == 0 && info != null)
            {
                _prefs = SquireRecruitPrefStore.Get(_heroId);
                Refresh();
            }
        }

        private static FormationPartyContext ResolveContext(SquireInfo info)
        {
            try
            {
                if (info == null) return null;
                Hero h = info.GetHero();
                if (h == null || h.PartyBelongedTo == null) return null;
                return FormationParties.Resolve(h.PartyBelongedTo);
            }
            catch { return null; }
        }

        /// <summary>部队编制面板：玩家主队、侍从独立部队、玩家家族分队统一入口。</summary>
        internal SquireRecruitPrefPanelVM(FormationPartyContext ctx)
        {
            _ctx = ctx;
            _info = ctx != null ? ctx.Squire : null;
            if (_info == null && ctx != null && ctx.Leader != null)
            {
                try { _info = SquireManager.GetSquireByHero(ctx.Leader); } catch { }
            }
            _heroId = ctx != null && ctx.Leader != null ? ctx.Leader.StringId : (_info != null ? (_info.HeroStringId ?? "") : "");
            _heroName = ctx != null ? ctx.DisplayName : ResolveHeroName(_info);
            if (ctx != null)
            {
                _plan = FormationService.FindPlanFor(ctx);
                if (_plan == null) _plan = FormationStore.GetOrCreateParty(ctx.Key, _heroId, _heroName);
            }
            if (_plan == null) _plan = new FormationPartyPlan { LeaderHeroId = _heroId, DisplayName = _heroName };
            if (ctx != null && _plan != null)
            {
                // 开面板先清理阵亡/遣散/升级/调离等在训任务，避免读到过期队列与预计支出；不依赖自动开关或暂停状态。
                try { FormationService.ReconcileTrainingQueue(_plan); }
                catch (Exception ex) { try { MeritModSubModule.LogError("SquireRecruitPrefPanelVM.ReconcileTrainingQueue异常", ex); } catch { } }
            }
            _draftAuto = _plan.AutoEnabled;
            try
            {
                _templatePickId = _plan.TemplateId ?? "";
                var seedTemplate = string.IsNullOrEmpty(_templatePickId) ? null : FormationStore.FindTemplate(_templatePickId);
                if (seedTemplate == null) _templatePickId = "";
                _templateNameInput = seedTemplate != null ? (seedTemplate.Name ?? "") : "";
            }
            catch { }
            LoadDraftFromPlan();
            SquireRecruitSourcePool.InvalidateSnapshot();
            Refresh();
        }

        private void LoadDraftFromPlan()
        {
            _prefs = new List<KeyValuePair<string, int>>();
            _draftMinimum.Clear();
            if (_plan == null) return;
            if (FormationService.ShouldUseLegacyRecruitRules(_plan) && _info != null)
            {
                _prefs = SquireRecruitPrefStore.Get(_heroId);
                return;
            }
            if (_plan.Slots != null)
            {
                foreach (var s in _plan.Slots)
                {
                    if (s == null || string.IsNullOrEmpty(s.TroopId)) continue;
                    _prefs.Add(new KeyValuePair<string, int>(s.TroopId, s.Weight));
                    _draftMinimum[s.TroopId] = s.Minimum;
                }
            }
        }

        [DataSourceProperty] public MBBindingList<SquireRecruitPrefItemVM> ConfiguredRows { get { return _configuredRows; } }
        [DataSourceProperty] public MBBindingList<SquireRecruitPrefItemVM> AvailableRows { get { return _availableRows; } }

        [DataSourceProperty]
        public string SummaryText
        {
            get { return _summaryText; }
            set { if (value != _summaryText) { _summaryText = value; OnPropertyChanged("SummaryText"); } }
        }

        [DataSourceProperty]
        public string SquireNameText
        {
            get { return _squireNameText; }
            set { if (value != _squireNameText) { _squireNameText = value; OnPropertyChanged("SquireNameText"); } }
        }

        [DataSourceProperty]
        public string HintText
        {
            get { return _hintText; }
            set { if (value != _hintText) { _hintText = value; OnPropertyChanged("HintText"); } }
        }

        [DataSourceProperty]
        public string QueueText
        {
            get { return _queueText; }
            set { if (value != _queueText) { _queueText = value; OnPropertyChanged("QueueText"); } }
        }

        [DataSourceProperty]
        public CampaignOptionSelectorVM TeamSelector
        {
            get { return _teamSelector; }
            set { _teamSelector = value; OnPropertyChanged("TeamSelector"); }
        }

        [DataSourceProperty]
        public CampaignOptionSelectorVM TemplateSelector
        {
            get { return _templateSelector; }
            set { _templateSelector = value; OnPropertyChanged("TemplateSelector"); }
        }

        [DataSourceProperty]
        public CampaignOptionSelectorVM TierSelector
        {
            get { return _tierSelector; }
            set { _tierSelector = value; OnPropertyChanged("TierSelector"); }
        }

        [DataSourceProperty]
        public CampaignOptionSelectorVM CultureSelector
        {
            get { return _cultureSelector; }
            set { _cultureSelector = value; OnPropertyChanged("CultureSelector"); }
        }

        [DataSourceProperty]
        public CampaignOptionSelectorVM NobleSelector
        {
            get { return _nobleSelector; }
            set { _nobleSelector = value; OnPropertyChanged("NobleSelector"); }
        }

        [DataSourceProperty]
        public CampaignOptionSelectorVM ScopeSelector
        {
            get { return _scopeSelector; }
            set { _scopeSelector = value; OnPropertyChanged("ScopeSelector"); }
        }

        [DataSourceProperty]
        public string NameFilterText
        {
            get { return _searchText; }
            set
            {
                string v = value ?? "";
                if (v == _searchText) return;
                _searchText = v;
                RefreshKeepSelection();
            }
        }

        [DataSourceProperty]
        public string TemplateNameInput
        {
            get { return _templateNameInput; }
            set
            {
                string v = value ?? "";
                if (v == _templateNameInput) return;
                _templateNameInput = v;
                OnPropertyChanged("TemplateNameInput");
            }
        }

        [DataSourceProperty] public string TodoButtonText { get { return string.Format("待办 ({0})", _todoCount); } }
        [DataSourceProperty] public string DeleteTemplateButtonText { get { return _armedTemplateAction == "delete" ? "确认删除" : "删除模板"; } }
        [DataSourceProperty] public string TemplateModeText
        {
            get { return CurrentTemplateForManage() == null ? "未选模板 · 保存为新建" : "已选模板 · 保存并更新"; }
        }

        private void ClearTemplateArmed()
        {
            if (string.IsNullOrEmpty(_armedTemplateAction) && string.IsNullOrEmpty(_armedTemplateMessage)) return;
            _armedTemplateAction = "";
            _armedTemplateId = "";
            _armedTemplateMessage = "";
            OnPropertyChanged("DeleteTemplateButtonText");
        }

        private int CountAllPending()
        {
            try
            {
                int n = 0;
                var parties = FormationStore.Data.Parties;
                if (parties != null)
                    foreach (var p in parties)
                        if (p != null && FormationService.LatestPending(p) != null) n++;
                return n;
            }
            catch { return 0; }
        }

        /// <summary>主面板待办摘要：压成一行，避免把完整长摘要撑出面板；详细内容仍在待办界面。</summary>
        private static string BuildPendingBrief(FormationApprovalRecord pending, bool showCaptainSelfPay)
        {
            if (pending == null) return "";
            if (pending.IsTopUp)
                return "待审批：补差申请 · 新上限 " + pending.PlayerCap + " 第纳尔 · 点「待办」处理";
            if (pending.ProposedTasks == null || pending.ProposedTasks.Count == 0)
                return "待审批：" + pending.Summary + " · 点「待办」处理";
            int player = 0, captain = 0, hours = 0;
            foreach (var t in pending.ProposedTasks)
            {
                if (t == null) continue;
                player += Math.Max(0, t.ExpectedPlayer);
                captain += Math.Max(0, t.ExpectedCaptain);
                if (t.TotalHours > hours) hours = t.TotalHours;
            }
            return string.Format("待审批：{0} 人同阶转训 · 总价 {1} 第纳尔 · 玩家承担 {2} 第纳尔{3} · 预计耗时 {4} · 点「待办」处理",
                Math.Max(pending.TaskCount, pending.ProposedTasks.Count), pending.TotalPrice, player,
                showCaptainSelfPay ? (" · 侍从部队自费 " + captain + " 第纳尔") : "",
                FormationService.DurationText(hours));
        }

        private static string Truncate(string value, int max)
        {
            if (string.IsNullOrEmpty(value)) return "";
            return value.Length <= max ? value : value.Substring(0, max) + ".";
        }

        [DataSourceProperty]
        public string SearchButtonText
        {
            get { return string.IsNullOrEmpty(_searchText) ? "名称:全部" : "名称:" + Truncate(_searchText, 6); }
        }

        [DataSourceProperty]
        public string TierFilterText
        {
            get { return _tierFilter > 0 ? "等阶:T" + _tierFilter : "等阶:全部"; }
        }

        [DataSourceProperty]
        public string CultureFilterText
        {
            get
            {
                if (string.IsNullOrEmpty(_cultureFilterId)) return "文化:全部";
                string name = _cultureFilterId;
                if (_pool != null && _pool.Groups != null)
                    foreach (var g in _pool.Groups)
                        if (g != null && g.CultureId == _cultureFilterId) { name = g.CultureName ?? name; break; }
                return "文化:" + Truncate(name, 5);
            }
        }

        [DataSourceProperty]
        public string NobleFilterText
        {
            get { return _nobleFilter == 1 ? "兵种:仅贵族" : (_nobleFilter == 2 ? "兵种:仅普通" : "兵种:全部"); }
        }

        [DataSourceProperty]
        public string ShowAllButtonText { get { return _includeAll ? "范围:全部兵种" : "范围:真实来源"; } }

        [DataSourceProperty]
        public string AvailableTitleText
        {
            get
            {
                int total = _pool != null ? _pool.Total : 0;
                return IsFilterActive
                    ? string.Format("可加入兵种（正规军 · 筛选后 {0} / 共 {1} 种）", _filteredCandidateCount, total)
                    : string.Format("可加入兵种（正规军 {0} 种 · 点选即加入）", total);
            }
        }

        private bool IsFilterActive
        {
            get
            {
                return !string.IsNullOrEmpty(_searchText) || _tierFilter > 0
                    || !string.IsNullOrEmpty(_cultureFilterId) || _nobleFilter != 0;
            }
        }

        private bool MatchesFilter(SquireRecruitSourcePool.Candidate c)
        {
            if (c == null) return false;
            string nameQuery = (_searchText ?? "").Trim();
            if (!string.IsNullOrEmpty(nameQuery))
            {
                string name = c.Name ?? "", id = c.Id ?? "";
                if (name.IndexOf(nameQuery, StringComparison.OrdinalIgnoreCase) < 0
                    && id.IndexOf(nameQuery, StringComparison.OrdinalIgnoreCase) < 0) return false;
            }
            if (_tierFilter > 0 && c.Tier != _tierFilter) return false;
            if (!string.IsNullOrEmpty(_cultureFilterId) && c.CultureId != _cultureFilterId) return false;
            bool noble = FormationCatalog.IsNobleTroop(c.Id);
            if (_nobleFilter == 1 && !noble) return false;
            if (_nobleFilter == 2 && noble) return false;
            return true;
        }

        /// <summary>重建所有下拉框。切换队伍、模板、等阶、文化、贵族、招募范围均使用游戏原生 CampaignOptionSelectorVM。</summary>
        private void RebuildSelectors()
        {
            if (_rebuildingSelectors) return;
            _rebuildingSelectors = true;
            try
            {
                // 队伍
                _teamOptionKeys.Clear();
                var teamNames = new List<string>();
                var teams = FormationParties.All();
                if (teams != null)
                {
                    for (int i = 0; i < teams.Count; i++)
                    {
                        var tc = teams[i];
                        if (tc == null) continue;
                        _teamOptionKeys.Add(tc.Key ?? "");
                        teamNames.Add(string.IsNullOrEmpty(tc.DisplayName) ? (tc.Key ?? "?") : tc.DisplayName);
                    }
                }
                int teamIdx = 0;
                if (_ctx != null)
                    for (int i = 0; i < _teamOptionKeys.Count; i++)
                        if (_teamOptionKeys[i] == _ctx.Key) { teamIdx = i; break; }
                if (teamNames.Count == 0) { teamNames.Add("无可用队伍"); teamIdx = 0; }
                if (TeamSelector == null) TeamSelector = new CampaignOptionSelectorVM(teamNames, teamIdx, OnTeamSelected);
                else { TeamSelector.SetOnChangeAction(OnTeamSelected); TeamSelector.Refresh(teamNames, teamIdx, OnTeamSelected); }

                // 模板
                _templateOptionIds.Clear();
                _templateOptionIds.Add("");
                var templateNames = new List<string> { "模板:未选择" };
                var templates = FormationStore.Data.Templates;
                if (templates != null)
                    foreach (var t in templates)
                    {
                        if (t == null) continue;
                        _templateOptionIds.Add(t.Id ?? "");
                        templateNames.Add(string.IsNullOrWhiteSpace(t.Name) ? "?" : t.Name.Trim());
                    }
                int tIdx = _templateOptionIds.IndexOf(_templatePickId ?? "");
                if (tIdx < 0) { tIdx = 0; _templatePickId = ""; _templateNameInput = ""; }
                if (TemplateSelector == null) TemplateSelector = new CampaignOptionSelectorVM(templateNames, tIdx, OnTemplateSelected);
                else { TemplateSelector.SetOnChangeAction(OnTemplateSelected); TemplateSelector.Refresh(templateNames, tIdx, OnTemplateSelected); }

                // 等阶
                if (_tierFilter > _maxTier) _tierFilter = 0;
                var tierNames = new List<string> { "等阶:全部" };
                for (int i = 1; i <= Math.Max(1, _maxTier); i++) tierNames.Add("等阶:T" + i);
                int tierIdx = Math.Min(Math.Max(_tierFilter, 0), tierNames.Count - 1);
                if (TierSelector == null) TierSelector = new CampaignOptionSelectorVM(tierNames, tierIdx, OnTierSelected);
                else { TierSelector.SetOnChangeAction(OnTierSelected); TierSelector.Refresh(tierNames, tierIdx, OnTierSelected); }

                // 文化：每个候选兵种自带的 CultureId，不硬编码。
                _cultureOptionIds.Clear();
                _cultureOptionIds.Add("");
                var cultureNames = new List<string> { "文化:全部" };
                if (_pool != null && _pool.Groups != null)
                    foreach (var g in _pool.Groups)
                    {
                        if (g == null || string.IsNullOrEmpty(g.CultureId) || _cultureOptionIds.Contains(g.CultureId)) continue;
                        _cultureOptionIds.Add(g.CultureId);
                        cultureNames.Add("文化:" + (string.IsNullOrEmpty(g.CultureName) ? g.CultureId : g.CultureName));
                    }
                int cIdx = _cultureOptionIds.IndexOf(_cultureFilterId ?? "");
                if (cIdx < 0) { cIdx = 0; _cultureFilterId = ""; }
                if (CultureSelector == null) CultureSelector = new CampaignOptionSelectorVM(cultureNames, cIdx, OnCultureSelected);
                else { CultureSelector.SetOnChangeAction(OnCultureSelected); CultureSelector.Refresh(cultureNames, cIdx, OnCultureSelected); }

                var nobleNames = new List<string> { "兵种:全部", "兵种:仅贵族", "兵种:仅普通" };
                int nobleIdx = Math.Min(Math.Max(_nobleFilter, 0), 2);
                if (NobleSelector == null) NobleSelector = new CampaignOptionSelectorVM(nobleNames, nobleIdx, OnNobleSelected);
                else { NobleSelector.SetOnChangeAction(OnNobleSelected); NobleSelector.Refresh(nobleNames, nobleIdx, OnNobleSelected); }
                var scopeNames = new List<string> { "范围:真实来源", "范围:全部正规兵" };
                int scopeIdx = _includeAll ? 1 : 0;
                if (ScopeSelector == null) ScopeSelector = new CampaignOptionSelectorVM(scopeNames, scopeIdx, OnScopeSelected);
                else { ScopeSelector.SetOnChangeAction(OnScopeSelected); ScopeSelector.Refresh(scopeNames, scopeIdx, OnScopeSelected); }
            }
            catch (Exception ex) { MeritModSubModule.LogError("SquireRecruitPrefPanelVM.RebuildSelectors异常", ex); }
            finally { _rebuildingSelectors = false; }
        }

        private void OnTeamSelected(SelectorVM<SelectorItemVM> selector)
        {
            if (_rebuildingSelectors) return;
            try
            {
                int idx = selector != null ? selector.SelectedIndex : -1;
                if (idx < 0 || idx >= _teamOptionKeys.Count) { RefreshKeepSelection(); return; }
                string key = _teamOptionKeys[idx];
                if (_ctx != null && key == _ctx.Key) return;
                if (_draftDirty)
                {
                    InformationManager.DisplayMessage(new InformationMessage("当前草稿尚未保存：请先点「保存并评估」，或关闭面板放弃草稿后再切换队伍。"));
                    RefreshKeepSelection();
                    return;
                }
                MeritMod.UI.SquireRecruitPrefPanelManager.OpenTeam(key);
            }
            catch (Exception ex) { MeritModSubModule.LogError("SquireRecruitPrefPanelVM.OnTeamSelected异常", ex); }
        }

        private void OnTemplateSelected(SelectorVM<SelectorItemVM> selector)
        {
            if (_rebuildingSelectors) return;
            try
            {
                int idx = selector != null ? selector.SelectedIndex : -1;
                string id = idx >= 0 && idx < _templateOptionIds.Count ? (_templateOptionIds[idx] ?? "") : "";
                if (string.IsNullOrEmpty(id))
                {
                    bool wasLinked = _plan != null && !string.IsNullOrEmpty(_plan.TemplateId);
                    _templatePickId = "";
                    _templateNameInput = "";
                    if (wasLinked) _draftDirty = true;
                    ClearTemplateArmed();
                    OnPropertyChanged("TemplateNameInput");
                    RefreshKeepSelection();
                    InformationManager.DisplayMessage(new InformationMessage("【部队编制】模板已设为「未选择」；已设兵种保持不变，保存后本队为独立配置。"));
                    return;
                }
                var t = FormationStore.FindTemplate(id);
                if (t == null)
                {
                    _templatePickId = "";
                    _templateNameInput = "";
                    RefreshKeepSelection();
                    return;
                }
                LoadTemplateIntoDraft(t);
                ClearTemplateArmed();
                OnPropertyChanged("TemplateNameInput");
                RefreshKeepSelection();
                InformationManager.DisplayMessage(new InformationMessage("【部队编制】已载入模板「" + t.Name + "」（跟随）。点「保存并评估」生效；修改后点「保存模板」会更新该模板，不再新建模板。"));
            }
            catch (Exception ex) { MeritModSubModule.LogError("SquireRecruitPrefPanelVM.OnTemplateSelected异常", ex); }
        }

        /// <summary>
        /// 选中模板 = 跟随：直接把模板槽位载入草稿。已取消“套用复制 / 套用跟随”两个按钮。
        /// 想保留当前兵种又不跟随模板：把模板改成“未选择”后保存，或直接删除模板（删除不重置已设兵种）。
        /// </summary>
        private void LoadTemplateIntoDraft(FormationTemplate t)
        {
            if (t == null) return;
            _prefs = new List<KeyValuePair<string, int>>();
            _draftMinimum.Clear();
            _locks.Clear();
            var clean = FormationCatalog.FilterNonRegularSlots(t.Slots, null);
            foreach (var sl in clean)
            {
                if (sl == null || string.IsNullOrEmpty(sl.TroopId)) continue;
                if (_prefs.Exists(p => p.Key == sl.TroopId)) continue;
                _prefs.Add(new KeyValuePair<string, int>(sl.TroopId, sl.Weight));
                _draftMinimum[sl.TroopId] = sl.Minimum;
            }
            _templatePickId = t.Id;
            _templateNameInput = t.Name ?? "";
            _draftDirty = true;
            _selectedConfigured = null;
        }

        private FormationTemplate CurrentTemplateForManage()
        {
            try
            {
                if (!string.IsNullOrEmpty(_templatePickId)) return FormationStore.FindTemplate(_templatePickId);
            }
            catch { }
            return null;
        }

        private void OnTierSelected(SelectorVM<SelectorItemVM> selector)
        {
            if (_rebuildingSelectors) return;
            _tierFilter = selector != null && selector.SelectedIndex > 0 ? selector.SelectedIndex : 0;
            RefreshKeepSelection();
        }

        private void OnCultureSelected(SelectorVM<SelectorItemVM> selector)
        {
            if (_rebuildingSelectors) return;
            int idx = selector != null ? selector.SelectedIndex : 0;
            _cultureFilterId = idx > 0 && idx < _cultureOptionIds.Count ? _cultureOptionIds[idx] : "";
            RefreshKeepSelection();
        }

        private void OnNobleSelected(SelectorVM<SelectorItemVM> selector)
        {
            if (_rebuildingSelectors) return;
            _nobleFilter = selector != null ? Math.Min(Math.Max(selector.SelectedIndex, 0), 2) : 0;
            RefreshKeepSelection();
        }

        private void OnScopeSelected(SelectorVM<SelectorItemVM> selector)
        {
            if (_rebuildingSelectors) return;
            _includeAll = selector != null && selector.SelectedIndex == 1;
            RefreshKeepSelection();
        }

        [DataSourceProperty] public bool HasSelectedConfigured { get { return _selectedConfigured != null; } }

        /// <summary>
        /// 左栏底部“选中行最低人数”输入框。与行内百分比输入一致：完整整数即时生效（0–999），
        /// 正在清空或输入“-”等未成整数时不提交；换选/刷新时由 SyncSelectedMinimumInput 回填当前行的值。
        /// </summary>
        [DataSourceProperty]
        public string SelectedMinimumInput
        {
            get { return _selectedMinimumInputText; }
            set
            {
                string v = value ?? "";
                if (v == _selectedMinimumInputText) return;
                _selectedMinimumInputText = v;
                OnPropertyChanged("SelectedMinimumInput");
                if (_selectedConfigured == null) return;
                int parsed;
                if (!int.TryParse(v.Trim(), out parsed)) return;
                SetSelectedMinimum(parsed);
                int clamped = Math.Max(0, Math.Min(999, parsed));
                string normalized = clamped.ToString();
                if (_selectedMinimumInputText != normalized)
                {
                    _selectedMinimumInputText = normalized;
                    OnPropertyChanged("SelectedMinimumInput");
                }
            }
        }

        private void SyncSelectedMinimumInput()
        {
            string text = "";
            if (_selectedConfigured != null)
            {
                int m;
                _draftMinimum.TryGetValue(_selectedConfigured.Key ?? "", out m);
                text = m.ToString();
            }
            if (text == _selectedMinimumInputText) return;
            _selectedMinimumInputText = text;
            OnPropertyChanged("SelectedMinimumInput");
        }

        private void SetSelectedMinimum(int target)
        {
            try
            {
                if (_selectedConfigured == null) return;
                string key = _selectedConfigured.Key;
                int oldMin;
                _draftMinimum.TryGetValue(key, out oldMin);
                target = Math.Max(0, Math.Min(999, target));
                if (target == oldMin) return;
                _draftMinimum[key] = target;
                _draftDirty = true;
                ClearTemplateArmed();
                _selectedConfigured.ApplyMinimumFromOwner(target);
                SummaryText = string.Format("已设 {0} 种 · 合计比例 100% · 未保存", _prefs.Count);
                OnPropertyChanged("SaveButtonText");
            }
            catch (Exception ex) { MeritModSubModule.LogError("SquireRecruitPrefPanelVM.SetSelectedMinimum异常", ex); }
        }

        [DataSourceProperty] public string AutoButtonText { get { return _draftAuto ? "自动整编：开" : "自动整编：关"; } }
        [DataSourceProperty] public string SaveButtonText { get { return _draftDirty ? "保存并评估 *" : "保存并评估"; } }
        [DataSourceProperty] public string TeamButtonText { get { return "切换队伍 ▶"; } }
        [DataSourceProperty] public string TemplateNameText
        {
            get
            {
                var t = CurrentTemplateForManage();
                return t == null ? "模板：未选择（先套用或存为模板）" : ("模板：" + t.Name);
            }
        }

        /// <summary>玩家主队与家族分队不伪造侍从档案：直接从已加载的常规兵种按文化分组。</summary>
        private SquireRecruitSourcePool.Pool BuildFormationPool()
        {
            var pool = new SquireRecruitSourcePool.Pool();
            var groups = new Dictionary<string, SquireRecruitSourcePool.TroopGroup>(StringComparer.Ordinal);
            try
            {
                var all = CharacterObject.All;
                if (all != null)
                {
                    for (int i = 0; i < all.Count; i++)
                    {
                        var c = all[i];
                        if (c == null || !FormationCatalog.IsValid(c)) continue;
                        string id = c.StringId;
                        if (string.IsNullOrEmpty(id) || pool.CandidateIds.Contains(id)) continue;
                        string cid = c.Culture != null ? (c.Culture.StringId ?? "unknown") : "unknown";
                        string cname = "其他";
                        try { if (c.Culture != null && c.Culture.Name != null) cname = c.Culture.Name.ToString(); } catch { }
                        SquireRecruitSourcePool.TroopGroup g;
                        if (!groups.TryGetValue(cid, out g))
                        {
                            g = new SquireRecruitSourcePool.TroopGroup { CultureId = cid, CultureName = cname };
                            groups[cid] = g;
                        }
                        string name = id;
                        try { if (c.Name != null) name = c.Name.ToString(); } catch { }
                        int tier = 0;
                        try { tier = c.Tier; } catch { }
                        g.Troops.Add(new SquireRecruitSourcePool.Candidate
                        {
                            Id = id, Name = name, Tier = tier, CultureId = cid, CultureName = cname,
                            Detail = string.Format("T{0} · {1} · {2}", tier, cname, FormationCatalog.IsNobleTroop(id) ? "贵族兵" : "普通兵"),
                            IsDirectlyRecruitable = true, IsReachableFromPool = true, InReachableGraph = true,
                            SourceSlots = 1, SourceSettlements = 1,
                        });
                        pool.RealSourceIds.Add(id);
                        pool.CandidateIds.Add(id);
                        pool.Total++;
                    }
                }
                foreach (var kv in groups) { kv.Value.Troops.Sort((a, b) => { int t = a.Tier.CompareTo(b.Tier); return t != 0 ? t : string.CompareOrdinal(a.Id, b.Id); }); pool.Groups.Add(kv.Value); }
                pool.Groups.Sort((a, b) => string.CompareOrdinal(a.CultureName, b.CultureName));
                try
                {
                    Hero h = _ctx != null ? _ctx.Leader : Hero.MainHero;
                    if (h != null && h.Culture != null)
                    {
                        pool.OwnCultureId = h.Culture.StringId ?? "";
                        pool.OwnCultureName = h.Culture.Name != null ? h.Culture.Name.ToString() : pool.OwnCultureId;
                    }
                }
                catch { }
                pool.Stats.CandidateTotal = pool.Total;
                pool.Stats.GroupCount = pool.Groups.Count;
                pool.Stats.DirectCount = pool.Total;
            }
            catch (Exception ex) { MeritModSubModule.LogError("SquireRecruitPrefPanelVM.BuildFormationPool异常", ex); }
            return pool;
        }

        /// <summary>重建左右两栏（任何增删改权重之后调一次）</summary>
        public void Refresh()
        {
            try
            {
                SummaryText = _prefs.Count == 0
                    ? "尚未设置兵种"
                    : string.Format("已设 {0} 种 · 合计比例 100%{1}", _prefs.Count, _draftDirty ? " · 未保存" : "");

                // ── 右栏候选池：**真实可招募来源**口径（见 SquireRecruitSourcePool 类文档）──
                //    开面板才跑一次（首帧含建图约 1-3ms；同一面板内的折叠 / 展开命中池快照缓存）
                SquireRecruitSourcePool.Stats stats;
                _pool = BuildFormationPool();
                _maxTier = 1;
                if (_pool != null && _pool.Groups != null)
                    foreach (var gg0 in _pool.Groups)
                        if (gg0 != null && gg0.Troops != null)
                            foreach (var cc0 in gg0.Troops)
                                if (cc0 != null && cc0.Tier > _maxTier) _maxTier = cc0.Tier;

                SquireNameText = string.Format("当前队伍：{0} · 换队不自动带草稿", _heroName);
                var pending = FormationService.LatestPending(_plan);
                string queueText = "无在训";
                try
                {
                    int training = 0, totalH = 0, trainedH = 0, remainingH = 0;
                    long expectedPlayer = 0;
                    long expectedCaptain = 0;
                    if (_plan.Training != null) foreach (var t in _plan.Training)
                    {
                        if (t == null) continue;
                        if (t.Status == (int)FormationTrainingStatus.Training || t.Status == (int)FormationTrainingStatus.ReadyWaitingFunds) training++;
                        totalH += Math.Max(0, t.TotalHours); trainedH += Math.Max(0, t.TrainedHours);
                        remainingH += Math.Max(0, t.TotalHours - t.TrainedHours);
                        expectedPlayer += Math.Max(0, t.ExpectedPlayer - t.PlayerPaid);
                        expectedCaptain += Math.Max(0, t.ExpectedCaptain - t.CaptainPaid);
                    }
                    if (training > 0)
                    {
                        int pct = totalH > 0 ? (int)Math.Min(100, Math.Round(100.0 * trainedH / totalH)) : 0;
                        queueText = (_ctx != null && _ctx.IsSquireParty)
                            ? string.Format("在训 {0} 人 · 进度 {1}% · 剩余时长约 {2} · 预计玩家支出 {3} 第纳尔 · 侍从部队自费 {4} 第纳尔",
                                training, pct, FormatDuration(remainingH), expectedPlayer, expectedCaptain)
                            : string.Format("在训 {0} 人 · 进度 {1}% · 剩余时长约 {2} · 预计玩家支出 {3} 第纳尔",
                                training, pct, FormatDuration(remainingH), expectedPlayer);
                    }
                }
                catch { }
                _todoCount = CountAllPending();
                QueueText = pending != null
                    ? BuildPendingBrief(pending, _ctx != null && _ctx.IsSquireParty)
                    : "队列：" + queueText;
                HintText = !string.IsNullOrEmpty(_armedTemplateAction)
                    ? _armedTemplateMessage
                    : "拖动比例条；点兵种名选中；选模板即载入草稿并跟随；保存模板：已选模板=更新模板、未选=新建；删除模板保留已设兵种；关闭放弃未保存草稿。";

                _configuredRows.Clear();
                _availableRows.Clear();
                _selectedConfigured = null;
                if (_selectedMinimumInputText.Length != 0)
                {
                    _selectedMinimumInputText = "";
                    OnPropertyChanged("SelectedMinimumInput");
                }

                // ── 左栏：已设置（顺序 = 玩家加入的顺序） ──
                var chosen = new HashSet<string>(StringComparer.Ordinal);
                int[] percents = NormalizePercentsTo100();
                Dictionary<string, int> rosterCounts = null;
                for (int i = 0; i < _prefs.Count; i++)
                {
                    string id = _prefs[i].Key;
                    chosen.Add(id);

                    // ⚠️ 玩家设过的兵种可能已不在真实来源里：保留该行 + “无来源”提示，不静默删除。
                    bool hasSource = _pool.RealSourceIds != null && _pool.RealSourceIds.Contains(id);
                    int rowMin;
                    _draftMinimum.TryGetValue(id, out rowMin);
                    string weightText = hasSource
                        ? string.Format("最低 {0}", rowMin)
                        : string.Format("最低 {0} · 无来源", rowMin);

                    // ── 已选兵种可展开显示「前置兵种」：与评估日志的“前置”同口径（全部正规祖先，不限阶级），排除已单列成目标的行 ──
                    var prereqIds = new List<string>();
                    try
                    {
                        foreach (var pid in FormationCatalog.PrerequisiteTroops(id))
                        {
                            if (string.IsNullOrEmpty(pid)) continue;
                            if (_prefs.Exists(p => p.Key == pid)) continue;
                            prereqIds.Add(pid);
                        }
                    }
                    catch { }
                    bool expanded = prereqIds.Count > 0 && _expandedPrereqKeys.Contains(id);

                    _configuredRows.Add(new SquireRecruitPrefItemVM(this, id, ResolveTroopName(id),
                        weightText, null, false, false, SquireRecruitPrefRowKind.Configured,
                        percent: percents[i], isLocked: _locks.Contains(id),
                        hasPrerequisites: prereqIds.Count > 0, isExpanded: expanded,
                        hasSource: hasSource));

                    if (!expanded) continue;
                    if (rosterCounts == null)
                    {
                        rosterCounts = new Dictionary<string, int>(StringComparer.Ordinal);
                        try
                        {
                            var roster = _ctx != null && _ctx.Party != null ? _ctx.Party.MemberRoster : null;
                            if (roster != null)
                                for (int ri = 0; ri < roster.Count; ri++)
                                {
                                    var re = roster.GetElementCopyAtIndex(ri);
                                    if (re.Character == null || re.Number <= 0) continue;
                                    string rid = re.Character.StringId ?? "";
                                    if (rid.Length == 0) continue;
                                    rosterCounts[rid] = (rosterCounts.TryGetValue(rid, out int oldN) ? oldN : 0) + re.Number;
                                }
                        }
                        catch { }
                    }
                    var ordered = prereqIds
                        .OrderByDescending(pid => rosterCounts.TryGetValue(pid, out int n0) ? n0 : 0)
                        .ThenBy(pid => ResolveTroopName(pid), StringComparer.Ordinal).ToList();
                    foreach (var pid in ordered)
                    {
                        int have = rosterCounts.TryGetValue(pid, out int n1) ? n1 : 0;
                        int ptier = 0;
                        try { FormationCatalog.Tiers.TryGetValue(pid, out ptier); } catch { }
                        string prereqDetail = ptier > 0 ? ("前置 T" + ptier) : "前置兵种";
                        _configuredRows.Add(new SquireRecruitPrefItemVM(this, pid, "↳ " + ResolveTroopName(pid),
                            string.Format("现有 {0} 人", have), prereqDetail, false, false,
                            SquireRecruitPrefRowKind.Prerequisite, parentKey: id));
                    }
                }

                // 默认展开状态只在首次定一次：优先「该侍从所属文化」；它一个候选都没有时退而展开第一组
                if (!_defaultExpandApplied && _pool.Groups.Count > 0)
                {
                    _defaultExpandApplied = true;
                    string target = _pool.OwnCultureId;
                    bool found = false;
                    for (int i = 0; i < _pool.Groups.Count; i++)
                        if (_pool.Groups[i].CultureId == target) { found = true; break; }
                    if (!found) target = _pool.Groups[0].CultureId;
                    if (!string.IsNullOrEmpty(target)) _expandedGroups.Add(target);
                }

                for (int gi = 0; gi < _pool.Groups.Count; gi++)
                {
                    SquireRecruitSourcePool.TroopGroup g = _pool.Groups[gi];
                    if (g == null || string.IsNullOrEmpty(g.CultureId)) continue;
                    bool expanded = _expandedGroups.Contains(g.CultureId) || IsFilterActive;

                    // 组头只数「还没被加进左栏」的兵种 —— 与展开后真正看到的行数一致，不会对不上
                    int visible = 0;
                    for (int i = 0; i < g.Troops.Count; i++)
                    {
                        SquireRecruitSourcePool.Candidate c = g.Troops[i];
                        if (c != null && !chosen.Contains(c.Id) && MatchesFilter(c)) visible++;
                    }
                    if (visible <= 0) continue;         // 该组兵种已全在左栏：整组（含组头）不再占位

                    // 组头行：**复用兵种行同一个 ItemTemplate**（ButtonWidget + Popup.SelectionElement.Tuple），
                    // 所以 Prefab 一行都不用改；`[-]/[+]` 用纯 ASCII，不赌字体有没有几何箭头字形。
                    _availableRows.Add(new SquireRecruitPrefItemVM(this, g.CultureId,
                        string.Format("{0} {1}（{2}）", expanded ? "[-]" : "[+]", g.CultureName, visible),
                        null, expanded ? "点此折叠该组" : "点此展开该组", true, true,
                        SquireRecruitPrefRowKind.GroupHeader));

                    if (!expanded) continue;            // ← 折叠 = 该组兵种行**根本不进列表**（不是隐藏）

                    for (int i = 0; i < g.Troops.Count; i++)
                    {
                        SquireRecruitSourcePool.Candidate c = g.Troops[i];
                        if (c == null || chosen.Contains(c.Id) || !MatchesFilter(c)) continue;
                        // 行颜色三态（+ 显示全部模式下多一态「无来源」灰）由行 VM 按 `upgradeOnly` 等标志决定，
                        // `@NameColor` 这个绑定本来就在 ItemTemplate 里 ⇒ 依然零 XML 改动。
                        bool upgradeOnly = !c.IsDirectlyRecruitable;
                        bool noSource = !c.IsDirectlyRecruitable && !c.IsReachableFromPool;
                        _availableRows.Add(new SquireRecruitPrefItemVM(this, c.Id, c.Name, null, c.Detail,
                            true, false, SquireRecruitPrefRowKind.Troop, upgradeOnly, noSource));
                    }
                }

                _filteredCandidateCount = 0;
                foreach (var gg in _pool.Groups)
                {
                    if (gg == null) continue;
                    foreach (var cc in gg.Troops)
                        if (cc != null && !chosen.Contains(cc.Id) && MatchesFilter(cc)) _filteredCandidateCount++;
                }

                RebuildSelectors();

                OnPropertyChanged("ConfiguredRows");
                OnPropertyChanged("AvailableRows");
                OnPropertyChanged("HasSelectedConfigured");
                OnPropertyChanged("AutoButtonText");
                OnPropertyChanged("SaveButtonText");
                OnPropertyChanged("TeamButtonText");
                OnPropertyChanged("TemplateNameText");
                OnPropertyChanged("QueueText");
                OnPropertyChanged("SearchButtonText");
                OnPropertyChanged("TierFilterText");
                OnPropertyChanged("CultureFilterText");
                OnPropertyChanged("NobleFilterText");
                OnPropertyChanged("AvailableTitleText");
                OnPropertyChanged("ShowAllButtonText");
                OnPropertyChanged("TodoButtonText");
                OnPropertyChanged("TemplateNameInput");
                OnPropertyChanged("DeleteTemplateButtonText");
                OnPropertyChanged("TemplateModeText");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPrefPanelVM.Refresh异常", ex);
            }
        }

        /// <summary>
        /// 统一的「某一行被点了」入口。
        /// ⚠️ 左栏行 → 选中；右栏行 → **立刻加入**（维护者的要求是「点选即加入左栏」）。
        ///    真正被 Gauntlet 调用的是行 VM 上的 `ExecuteSelect()`，它再回调到这里。
        /// </summary>
        public void SelectItem(SquireRecruitPrefItemVM item)
        {
            try
            {
                if (item == null || item.IsPrerequisiteRow) return;
                if (!_configuredRows.Contains(item)) return;

                _selectedConfigured = item;
                for (int i = 0; i < _configuredRows.Count; i++)
                    _configuredRows[i].IsSelected = ReferenceEquals(_configuredRows[i], item);
                OnPropertyChanged("HasSelectedConfigured");
                SyncSelectedMinimumInput();

                FormationService.Log(string.Format("[募兵] 左栏选中：{0} 的 {1}", _heroName, item.NameText));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPrefPanelVM.SelectItem异常", ex);
            }
        }

        /// <summary>右栏某一行被点了：加入左栏（默认权重 = 1），然后重建并选中它</summary>
        public void AddTroop(SquireRecruitPrefItemVM item)
        {
            try
            {
                if (item == null || string.IsNullOrEmpty(item.Key)) return;

                for (int i = 0; i < _prefs.Count; i++)
                    if (_prefs[i].Key == item.Key) return;      // 已在左栏，重复点不做任何事

                string addedName = item.NameText;
                int w = SquireRecruitPrefStore.MinWeight;
                _prefs.Add(new KeyValuePair<string, int>(item.Key, w));
                Commit();

                FormationService.Log(string.Format("[募兵] 比例调整：{0} 加入 {1}，权重 {2}（现共 {3} 种）",
                    _heroName, addedName, w, _prefs.Count));

                SelectByKey(item.Key);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPrefPanelVM.AddTroop异常", ex);
            }
        }

        /// <summary>
        /// 右栏组头行被点了：折叠 / 展开该文化组，然后重建右栏。
        /// **刻意不打日志**（这是高频交互，打了会刷屏）；候选池的汇总日志只在 BuildPool 里打一次。
        /// 重建前记下左栏选中项并恢复，免得玩家折一下组就把选中弄丢了。
        /// </summary>
        public void ToggleGroup(SquireRecruitPrefItemVM header)
        {
            try
            {
                if (header == null || string.IsNullOrEmpty(header.Key)) return;

                string keepSelected = _selectedConfigured != null ? _selectedConfigured.Key : null;
                if (!_expandedGroups.Remove(header.Key)) _expandedGroups.Add(header.Key);   // 有则折叠、无则展开
                Refresh();
                if (!string.IsNullOrEmpty(keepSelected)) SelectByKey(keepSelected);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPrefPanelVM.ToggleGroup异常", ex);
            }
        }

        /// <summary>
        /// 右栏顶部「显示全部」开关行被点了：在「真实来源」与「显示全部」两个口径之间切换，然后重建右栏。
        /// **刻意不打日志**（与折叠同属高频交互，打了会刷屏）；候选池的汇总日志在
        /// `SquireRecruitSourcePool.Build` 里每次真正重建快照时打一行。
        /// 重建前记下左栏选中项并恢复，免得玩家切一下口径就把选中弄丢了。
        /// </summary>
        public void ToggleShowAll()
        {
            try
            {
                string keepSelected = _selectedConfigured != null ? _selectedConfigured.Key : null;
                _includeAll = !_includeAll;
                Refresh();
                if (!string.IsNullOrEmpty(keepSelected)) SelectByKey(keepSelected);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPrefPanelVM.ToggleShowAll异常", ex);
            }
        }

        /// <summary>左栏底部按钮：移除当前选中项</summary>
        public void ExecuteRemove()
        {
            try
            {
                if (_selectedConfigured == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("先在左栏选一个兵种。"));
                    return;
                }

                string key = _selectedConfigured.Key;
                string name = _selectedConfigured.NameText;
                for (int i = 0; i < _prefs.Count; i++)
                {
                    if (_prefs[i].Key != key) continue;
                    _prefs.RemoveAt(i);
                    break;
                }
                _locks.Remove(key);
                Commit();

                FormationService.Log(string.Format("[募兵] 比例调整：{0} 移除 {1}（现共 {2} 种）",
                    _heroName, name, _prefs.Count));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPrefPanelVM.ExecuteRemove异常", ex);
            }
        }

        /// <summary>左栏底部按钮：把选中项权重 +1</summary>
        public void ExecuteRaiseWeight() { ChangeWeight(5); }

        /// <summary>左栏底部按钮：把选中项权重 -1</summary>
        public void ExecuteLowerWeight() { ChangeWeight(-5); }

        private static string FormatDuration(int hours)
        {
            if (hours <= 0) return "0时";
            int d = hours / 24, h = hours % 24;
            if (d > 0) return h > 0 ? string.Format("{0}天{1}时", d, h) : string.Format("{0}天", d);
            return string.Format("{0}时", h);
        }

        /// <summary>按现有权重求最大余数百分比（合计 100）；空表返回空数组。</summary>
        private int[] NormalizePercentsTo100()
        {
            int n = _prefs.Count;
            int[] p = new int[n];
            if (n == 0) return p;
            long sum = 0;
            for (int i = 0; i < n; i++) sum += Math.Max(0, _prefs[i].Value);
            if (sum <= 0) { p[0] = 100; return p; }
            double[] rem = new double[n];
            int used = 0;
            for (int i = 0; i < n; i++)
            {
                double q = 100.0 * Math.Max(0, _prefs[i].Value) / sum;
                p[i] = (int)Math.Floor(q);
                rem[i] = q - p[i];
                used += p[i];
            }
            int left = 100 - used;
            while (left > 0)
            {
                int best = 0;
                for (int i = 1; i < n; i++) if (rem[i] > rem[best]) best = i;
                p[best]++; rem[best] -= 1d; left--;
            }
            return p;
        }

        private void SetWeightsAsPercents(int[] p)
        {
            for (int i = 0; i < _prefs.Count && i < p.Length; i++)
                _prefs[i] = new KeyValuePair<string, int>(_prefs[i].Key, p[i]);
        }

        private void RefreshKeepSelection()
        {
            string key = _selectedConfigured != null ? _selectedConfigured.Key : null;
            Refresh();
            if (!string.IsNullOrEmpty(key)) SelectByKey(key);
        }

        private void ChangeWeight(int delta)
        {
            try
            {
                if (_selectedConfigured == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("先在左栏选一个兵种。"));
                    return;
                }
                string key = _selectedConfigured.Key;
                string name = _selectedConfigured.NameText;
                if (_locks.Contains(key))
                {
                    InformationManager.DisplayMessage(new InformationMessage("该兵种比例已锁定，请先点“解锁”再调整。"));
                    return;
                }
                int unlocked = 0;
                for (int i = 0; i < _prefs.Count; i++)
                {
                    if (!_locks.Contains(_prefs[i].Key)) unlocked++;
                }
                if (unlocked < 2)
                {
                    InformationManager.DisplayMessage(new InformationMessage("至少需要两行未锁定，才能互调比例。"));
                    return;
                }
                int[] p = NormalizePercentsTo100();
                int lockedSum = 0;
                for (int i = 0; i < p.Length; i++) if (_locks.Contains(_prefs[i].Key)) lockedSum += p[i];
                int idx = -1;
                for (int i = 0; i < _prefs.Count; i++) if (_prefs[i].Key == key) { idx = i; break; }
                if (idx < 0) return;
                int maxVal = 100 - lockedSum - (unlocked - 1);
                int target = Math.Min(maxVal, Math.Max(1, p[idx] + delta));
                if (target == p[idx])
                {
                    InformationManager.DisplayMessage(new InformationMessage(string.Format(
                        "{0} 的比例已是{1}（{2}%）。", name, delta > 0 ? "可达上限" : "最低值", p[idx])));
                    return;
                }
                // 到这一步才真正把权重规整成 0~100 的百分比，避免把原始权重（如 1/1/1）误当作百分比计算锁定量。
                int oldP = p[idx];
                p[idx] = target;
                int rest = 100 - lockedSum - target;
                var otherIdx = new List<int>();
                for (int i = 0; i < p.Length; i++) if (i != idx && !_locks.Contains(_prefs[i].Key)) otherIdx.Add(i);
                if (otherIdx.Count > 0)
                {
                    int[] alloc = DistributeUnlocked(p, otherIdx, rest);
                    for (int k = 0; k < otherIdx.Count; k++) p[otherIdx[k]] = alloc[k];
                }
                SetWeightsAsPercents(p);
                Commit();
                FormationService.Log(string.Format("[编制比例] {0} · {1}：{2}% → {3}%（锁定 {4} 种，合计 100%）",
                    _heroName, name, oldP, target, _locks.Count));
                SelectByKey(key);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPrefPanelVM.ChangeWeight异常", ex);
            }
        }

        /// <summary>拖动比例条松手后的绝对百分比设置。未锁定的其它行按原比例重新分配，合计固定 100%。</summary>
        /// <summary>
        /// 设置某行百分比（整数 1..100）。滑条拖动 / 手动输入都走这里。
        /// ⚠️ 拖动是连续的：这里**绝不能 Refresh()**（会重建行与滑条导致拖动中断），只原地刷新所有行的比例显示。
        /// 锁定的行不动；其余未锁定行按原比例分配剩余整数百分比，总和恒为 100。
        /// </summary>
        public void SetPercentByKey(string key, int targetPercent, bool fromInput = false)
        {
            try
            {
                if (string.IsNullOrEmpty(key) || _locks.Contains(key)) return;
                int unlocked = 0;
                for (int i = 0; i < _prefs.Count; i++) if (!_locks.Contains(_prefs[i].Key)) unlocked++;
                if (unlocked < 2) return;
                int idx = -1;
                for (int i = 0; i < _prefs.Count; i++) if (_prefs[i].Key == key) { idx = i; break; }
                if (idx < 0) return;
                int[] p = NormalizePercentsTo100();
                int lockedSum = 0;
                for (int i = 0; i < p.Length; i++) if (_locks.Contains(_prefs[i].Key)) lockedSum += p[i];
                int maxVal = 100 - lockedSum - (unlocked - 1);
                int target = Math.Min(maxVal, Math.Max(1, targetPercent));
                if (target == p[idx])
                {
                    ApplyPercentDisplays(p);
                    return;
                }
                int oldP = p[idx];
                p[idx] = target;
                int rest = 100 - lockedSum - target;
                var otherIdx = new List<int>();
                for (int i = 0; i < p.Length; i++) if (i != idx && !_locks.Contains(_prefs[i].Key)) otherIdx.Add(i);
                if (otherIdx.Count > 0)
                {
                    int[] alloc = DistributeUnlocked(p, otherIdx, rest);
                    for (int k = 0; k < otherIdx.Count; k++) p[otherIdx[k]] = alloc[k];
                }
                SetWeightsAsPercents(p);
                ClearTemplateArmed();
                _draftDirty = true;
                ApplyPercentDisplays(p);
                SummaryText = string.Format("已设 {0} 种 · 合计比例 100% · 未保存", _prefs.Count);
                OnPropertyChanged("SaveButtonText");
                if (_selectedConfigured == null || _selectedConfigured.Key != key) SelectByKey(key);
                int now = Environment.TickCount;
                if (now - _lastPercentLogTick > 450 || now < _lastPercentLogTick)
                {
                    _lastPercentLogTick = now;
                    FormationService.Log(string.Format("[编制比例] {0} · {1}：{2}% → {3}%（{4}，锁定 {5} 种，合计 100%）",
                        _heroName, ResolveTroopName(key), oldP, target, fromInput ? "手动输入" : "拖动", _locks.Count));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("SquireRecruitPrefPanelVM.SetPercentByKey异常", ex); }
        }

        /// <summary>原地更新左栏已设行的所有比例显示（滑条 / 百分比文本 / 输入框）；不重建控件树。</summary>
        private void ApplyPercentDisplays(int[] p)
        {
            if (p == null) return;
            for (int r = 0; r < _configuredRows.Count; r++)
            {
                var row = _configuredRows[r];
                if (row == null || row.IsPrerequisiteRow) continue;
                for (int i = 0; i < _prefs.Count && i < p.Length; i++)
                {
                    if (_prefs[i].Key != row.Key) continue;
                    row.ApplyPercentFromOwner(p[i]);
                    break;
                }
            }
        }

        /// <summary>该行在锁定约束下可拖到的最大百分比。</summary>
        public int MaxPercentForKey(string key)
        {
            try
            {
                int[] p = NormalizePercentsTo100();
                int idx = -1;
                for (int i = 0; i < _prefs.Count; i++) if (_prefs[i].Key == key) { idx = i; break; }
                if (idx < 0) return 100;
                if (_locks.Contains(key)) return Math.Max(1, p[idx]);
                int unlocked = 0, lockedSum = 0;
                for (int i = 0; i < p.Length; i++)
                    if (_locks.Contains(_prefs[i].Key)) lockedSum += p[i]; else unlocked++;
                if (unlocked < 2) return Math.Max(1, p[idx]);
                return Math.Max(1, 100 - lockedSum - (unlocked - 1));
            }
            catch { return 100; }
        }

        public bool CanChangePercentForKey(string key)
        {
            try
            {
                if (string.IsNullOrEmpty(key) || _locks.Contains(key)) return false;
                int unlocked = 0;
                for (int i = 0; i < _prefs.Count; i++) if (!_locks.Contains(_prefs[i].Key)) unlocked++;
                return unlocked >= 2;
            }
            catch { return false; }
        }

        public void RemoveByKey(string key)
        {
            try
            {
                if (string.IsNullOrEmpty(key)) return;
                for (int i = 0; i < _configuredRows.Count; i++)
                {
                    if (_configuredRows[i] == null || _configuredRows[i].Key != key) continue;
                    SelectItem(_configuredRows[i]);
                    ExecuteRemove();
                    return;
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("SquireRecruitPrefPanelVM.RemoveByKey异常", ex); }
        }

        /// <summary>行内 +/- 按钮：先选中该行，再走与底部按钮完全相同的比例调整逻辑。</summary>
        public void ChangeWeightByKey(string key, int delta)
        {
            try
            {
                if (string.IsNullOrEmpty(key)) return;
                for (int i = 0; i < _configuredRows.Count; i++)
                {
                    if (_configuredRows[i] != null && _configuredRows[i].Key == key)
                    {
                        SelectItem(_configuredRows[i]);
                        break;
                    }
                }
                ChangeWeight(delta);
            }
            catch (Exception ex) { MeritModSubModule.LogError("SquireRecruitPrefPanelVM.ChangeWeightByKey异常", ex); }
        }

        /// <summary>把 rest 按旧百分比权重分给若干未锁定行，每行至少 1，且合计精确等于 rest。</summary>
        private static int[] DistributeUnlocked(int[] p, List<int> indices, int rest)
        {
            int n = indices.Count;
            int[] res = new int[n];
            if (n == 0) return res;
            if (rest < n) rest = n;
            long sumW = 0;
            for (int k = 0; k < n; k++) sumW += Math.Max(1, p[indices[k]]);
            int free = rest - n;
            double[] rem = new double[n];
            int used = 0;
            for (int k = 0; k < n; k++)
            {
                double q = free * (double)Math.Max(1, p[indices[k]]) / sumW;
                res[k] = 1 + (int)Math.Floor(q);
                rem[k] = q - Math.Floor(q);
                used += res[k];
            }
            int left = rest - used;
            while (left > 0)
            {
                int best = 0;
                for (int k = 1; k < n; k++) if (rem[k] > rem[best]) best = k;
                res[best]++; rem[best] -= 1d; left--;
            }
            return res;
        }

        public void ToggleLock(SquireRecruitPrefItemVM item)
        {
            try
            {
                if (item == null || string.IsNullOrEmpty(item.Key)) return;
                if (_locks.Contains(item.Key)) _locks.Remove(item.Key); else _locks.Add(item.Key);
                RefreshKeepSelection();
            }
            catch (Exception ex) { MeritModSubModule.LogError("SquireRecruitPrefPanelVM.ToggleLock异常", ex); }
        }

        public void ExecuteCycleTierFilter()
        {
            _tierFilter = _tierFilter >= _maxTier ? 0 : _tierFilter + 1;
            RefreshKeepSelection();
        }

        public void ExecuteCycleCultureFilter()
        {
            var opts = new List<string> { "" };
            if (_pool != null && _pool.Groups != null)
                foreach (var g in _pool.Groups) if (g != null && !string.IsNullOrEmpty(g.CultureId) && !opts.Contains(g.CultureId)) opts.Add(g.CultureId);
            int idx = opts.IndexOf(_cultureFilterId);
            _cultureFilterId = opts[(idx + 1) % opts.Count];
            RefreshKeepSelection();
        }

        public void ExecuteCycleNobleFilter()
        {
            _nobleFilter = (_nobleFilter + 1) % 3;
            RefreshKeepSelection();
        }

        public void ExecuteClearFilters()
        {
            _searchText = ""; _tierFilter = 0; _cultureFilterId = ""; _nobleFilter = 0;
            OnPropertyChanged("NameFilterText");
            RefreshKeepSelection();
        }

        /// <summary>写回 Store + 重建列表</summary>
        private void Commit()
        {
            ClearTemplateArmed();
            _draftDirty = true;
            Refresh();
        }

        private void SelectByKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            for (int i = 0; i < _configuredRows.Count; i++)
            {
                if (_configuredRows[i] == null || _configuredRows[i].IsPrerequisiteRow) continue;
                if (_configuredRows[i].Key != key) continue;
                SelectItem(_configuredRows[i]);
                return;
            }
        }

        /// <summary>左栏已选兵种行的 [+] / [-]：展开/收起该目标的所有前置兵种（不限阶级）。</summary>
        public void TogglePrerequisites(SquireRecruitPrefItemVM row)
        {
            try
            {
                if (row == null || row.IsPrerequisiteRow || !row.CanExpand) return;
                string keep = _selectedConfigured != null ? _selectedConfigured.Key : null;
                if (!_expandedPrereqKeys.Remove(row.Key)) _expandedPrereqKeys.Add(row.Key);
                Refresh();
                if (!string.IsNullOrEmpty(keep)) SelectByKey(keep);
            }
            catch (Exception ex) { MeritModSubModule.LogError("SquireRecruitPrefPanelVM.TogglePrerequisites异常", ex); }
        }

        public void ExecuteClose()
        {
            // ⚠️ Manager 在 `MeritMod.UI` 命名空间（照抄 MeritIndustryPanelVM 的写法）
            try { MeritMod.UI.SquireRecruitPrefPanelManager.Close(); }
            catch (Exception ex) { MeritModSubModule.LogError("SquireRecruitPrefPanelVM.ExecuteClose异常", ex); }
        }

        public void ExecuteToggleAuto()
        {
            ClearTemplateArmed();
            _draftAuto = !_draftAuto;
            _draftDirty = true;
            Refresh();
        }

        public void ExecuteSave()
        {
            try
            {
                if (_ctx == null || _plan == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("当前队伍未就绪，无法保存编制。"));
                    return;
                }
                bool ok;
                var draftSlots = BuildDraftSlots();
                var selectedTemplate = CurrentTemplateForManage();
                if (selectedTemplate != null)
                {
                    // 统一跟随逻辑：选中模板后保存本队时不再静默“转为复制”。
                    // 草稿与模板不一致时，明确引导去发布模板修订，或先选“未选择”来保存独立配置。
                    if (!SlotsMatch(draftSlots, selectedTemplate.Slots))
                    {
                        InformationManager.DisplayMessage(new InformationMessage("当前草稿与模板「" + selectedTemplate.Name + "」不一致：请点「保存模板」更新该模板；若要保存为本队独立配置，请把模板设为「未选择」后再保存。"));
                        return;
                    }
                    ok = FormationTemplates.ApplyTemplate(_ctx, _plan, selectedTemplate.Id, true, _draftAuto);
                }
                else
                {
                    if (!string.IsNullOrEmpty(_plan.TemplateId)) FormationTemplates.Detach(_plan);
                    ok = FormationService.ApplyConfig(_ctx, _plan, draftSlots, _draftAuto);
                }
                if (!ok)
                {
                    InformationManager.DisplayMessage(new InformationMessage("保存失败：编制数据损坏或当前不可写入，请查看日志。"));
                    return;
                }
                _draftDirty = false;
                Refresh();
                InformationManager.DisplayMessage(new InformationMessage("【部队编制】已保存"
                    + (selectedTemplate != null ? "并跟随模板「" + selectedTemplate.Name + "」" : "为独立配置（未选择模板）")
                    + (_draftAuto ? "，将在下一次安全时机评估整编。" : "，自动整编已关闭。")));
            }
            catch (Exception ex) { MeritModSubModule.LogError("SquireRecruitPrefPanelVM.ExecuteSave异常", ex); }
        }

        private List<FormationSlot> BuildDraftSlots()
        {
            var slots = new List<FormationSlot>();
            for (int i = 0; i < _prefs.Count; i++)
            {
                int min;
                _draftMinimum.TryGetValue(_prefs[i].Key, out min);
                slots.Add(new FormationSlot { TroopId = _prefs[i].Key, Weight = _prefs[i].Value, Minimum = min });
            }
            return slots;
        }

        private static bool SlotsMatch(List<FormationSlot> draft, List<FormationSlot> templateSlots)
        {
            var a = FormationEngine.NormalizeSlots(draft);
            var b = FormationEngine.NormalizeSlots(templateSlots);
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (a[i].TroopId != b[i].TroopId || a[i].Weight != b[i].Weight || a[i].Minimum != b[i].Minimum) return false;
            return true;
        }

        /// <summary>
        /// 「保存模板」：已选中模板 → 发布该模板的修订（如仅改名则只改名）；未选择模板 → 以当前草稿新建模板。
        /// 保存成功后本队处于跟随状态；重复点击不会重复创建模板。
        /// </summary>
        public void ExecuteSaveTemplate()
        {
            try
            {
                if (_ctx == null || _plan == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("当前队伍未就绪，无法保存模板。"));
                    return;
                }
                if (_prefs.Count == 0)
                {
                    InformationManager.DisplayMessage(new InformationMessage("当前草稿为空：先配置兵种再保存模板。"));
                    return;
                }
                var t = CurrentTemplateForManage();
                string name;
                if (!FormationTemplates.TryNormalizeName(_templateNameInput, out name))
                {
                    InformationManager.DisplayMessage(new InformationMessage("模板名不能为空，且须为 1~30 个字符；未保存模板。"));
                    return;
                }
                if (FormationTemplates.NameExists(name, t != null ? t.Id : null))
                {
                    InformationManager.DisplayMessage(new InformationMessage("已有同名模板「" + name + "」，请换一个名称；未保存模板。"));
                    return;
                }
                var draftSlots = BuildDraftSlots();
                if (t != null)
                {
                    bool nameChanged = name != (t.Name ?? "");
                    bool slotsChanged = !SlotsMatch(draftSlots, t.Slots);
                    bool followedBefore = _plan.TemplateId == t.Id;
                    if (!nameChanged && !slotsChanged)
                    {
                        // 内容没变：不制造空修订；仅确保本队按当前选择跟随。
                        if (!followedBefore && !FormationTemplates.ApplyTemplate(_ctx, _plan, t.Id, true, _draftAuto))
                        {
                            InformationManager.DisplayMessage(new InformationMessage("模板未变化，但本队跟随保存失败，请查看日志。"));
                            return;
                        }
                        if (followedBefore && _plan.AutoEnabled != _draftAuto)
                            FormationService.ApplyConfig(_ctx, _plan, draftSlots, _draftAuto);
                        _templatePickId = t.Id;
                        _templateNameInput = t.Name ?? "";
                        _draftDirty = false;
                        ClearTemplateArmed();
                        Refresh();
                        InformationManager.DisplayMessage(new InformationMessage("【部队编制】模板「" + t.Name + "」内容未变化；本队已跟随该模板。"));
                        return;
                    }
                    if (nameChanged && !FormationTemplates.Rename(t, name))
                    {
                        InformationManager.DisplayMessage(new InformationMessage("模板名称未保存：为空、超过 30 个字符或与现有模板重名。"));
                        return;
                    }
                    int applied = 0;
                    if (slotsChanged) applied = FormationTemplates.PublishRevision(t.Id, draftSlots);
                    bool ok = true;
                    if (!followedBefore) ok = FormationTemplates.ApplyTemplate(_ctx, _plan, t.Id, true, _draftAuto);
                    else if (_plan.AutoEnabled != _draftAuto) FormationService.ApplyConfig(_ctx, _plan, draftSlots, _draftAuto);
                    if (!ok)
                    {
                        InformationManager.DisplayMessage(new InformationMessage("模板已保存，但本队跟随保存失败，请查看日志。"));
                        Refresh();
                        return;
                    }
                    _templatePickId = t.Id;
                    _templateNameInput = t.Name ?? name;
                    _draftDirty = false;
                    ClearTemplateArmed();
                    Refresh();
                    string msg = slotsChanged
                        ? "模板「" + t.Name + "」已保存，刷新 " + applied + " 支跟随队伍；本队跟随该模板。"
                        : "模板「" + t.Name + "」已保存新名称（内容未变化）；本队跟随该模板。";
                    InformationManager.DisplayMessage(new InformationMessage("【部队编制】" + msg));
                }
                else
                {
                    var nt = FormationTemplates.SaveAsTemplate(draftSlots, name);
                    if (nt == null)
                    {
                        InformationManager.DisplayMessage(new InformationMessage("模板未创建：名称不能为空、超过 30 个字符或与现有模板重名。"));
                        return;
                    }
                    _templatePickId = nt.Id;
                    _templateNameInput = nt.Name ?? name;
                    bool ok = FormationTemplates.ApplyTemplate(_ctx, _plan, nt.Id, true, _draftAuto);
                    if (!ok)
                    {
                        InformationManager.DisplayMessage(new InformationMessage("模板「" + nt.Name + "」已新建，但本队跟随保存失败，请查看日志。"));
                        Refresh();
                        return;
                    }
                    _draftDirty = false;
                    ClearTemplateArmed();
                    Refresh();
                    InformationManager.DisplayMessage(new InformationMessage("【部队编制】已新建模板「" + nt.Name + "」，本队已设为跟随；再次点「保存模板」将更新这张模板，不再重复新建。"));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("SquireRecruitPrefPanelVM.ExecuteSaveTemplate异常", ex); }
        }

        /// <summary>删除模板只删库并解除关联；当前已设兵种、最低人数、未保存草稿与在训任务全部保留（因此可当“转为独立配置”用）。</summary>
        public void ExecuteDeleteTemplate()
        {
            try
            {
                var t = CurrentTemplateForManage();
                if (t == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("请先在模板下拉框选择一个模板。"));
                    return;
                }
                if (_armedTemplateAction != "delete" || _armedTemplateId != t.Id)
                {
                    int linked = 0;
                    if (FormationStore.Data.Parties != null)
                        foreach (var p in FormationStore.Data.Parties)
                            if (p != null && p.TemplateId == t.Id) linked++;
                    _armedTemplateAction = "delete";
                    _armedTemplateId = t.Id;
                    _armedTemplateMessage = linked > 0
                        ? string.Format("再次点击「确认删除」：解除 {0} 支跟随队伍的模板关联；各队已设兵种、最低人数与在训任务全部保留，不重置。", linked)
                        : "再次点击「确认删除」：当前没有跟随该模板的队伍；删除后模板不可恢复，但本队已设兵种保留。";
                    HintText = _armedTemplateMessage;
                    OnPropertyChanged("DeleteTemplateButtonText");
                    return;
                }
                FormationTemplates.DeleteTemplate(t.Id);
                _templatePickId = "";
                _templateNameInput = "";
                ClearTemplateArmed();
                Refresh();
                InformationManager.DisplayMessage(new InformationMessage("【部队编制】模板「" + t.Name + "」已删除；本队与关联队伍的已设兵种、最低人数和在训任务均保持不变。"));
            }
            catch (Exception ex) { MeritModSubModule.LogError("SquireRecruitPrefPanelVM.ExecuteDeleteTemplate异常", ex); }
        }

        public void ExecuteNextTeam()
        {
            try
            {
                if (_draftDirty)
                {
                    InformationManager.DisplayMessage(new InformationMessage("当前草稿尚未保存：请先点「保存并评估」，或关闭面板放弃草稿后再切换队伍。"));
                    return;
                }
                var teams = FormationParties.All();
                if (teams.Count <= 1) { InformationManager.DisplayMessage(new InformationMessage("当前只有一支可编制队伍。")); return; }
                int idx = -1;
                for (int i = 0; i < teams.Count; i++) if (_ctx != null && teams[i].Key == _ctx.Key) { idx = i; break; }
                var next = teams[(idx + 1) % teams.Count];
                MeritMod.UI.SquireRecruitPrefPanelManager.OpenTeam(next.Key);
            }
            catch (Exception ex) { MeritModSubModule.LogError("SquireRecruitPrefPanelVM.ExecuteNextTeam异常", ex); }
        }

        public void ExecuteApprove()
        {
            if (_ctx != null && _plan != null) FormationService.ApprovePending(_ctx, _plan);
            Refresh();
        }

        public void ExecutePostpone()
        {
            if (_ctx != null && _plan != null) FormationService.PostponePending(_ctx, _plan);
            Refresh();
        }

        public void ExecuteReject()
        {
            if (_ctx != null && _plan != null) FormationService.RejectPending(_ctx, _plan);
            Refresh();
        }

        public void ExecuteOpenTodo()
        {
            try { MeritMod.UI.FormationTodoPanelManager.Open(); }
            catch (Exception ex) { MeritModSubModule.LogError("SquireRecruitPrefPanelVM.ExecuteOpenTodo异常", ex); }
        }

        /// <summary>
        /// 顶部第三行：侍从名 + **候选兵种的口径**。
        /// ⚠️ 口径必须写给玩家看：这一版把「全大陆正规军」换成了「本世界权贵志愿兵池」，
        ///    玩家一眼就要知道为什么列表短了、以及那串数字是从哪来的。
        /// </summary>
        private string BuildSquireLine(SquireRecruitSourcePool.Pool pool)
        {
            try
            {
                if (pool == null) return string.Format("侍从：{0}", _heroName);
                string caliber = _includeAll ? "（显示全部口径）" : "";
                // ⚠️ 宽度受限（fontsize 14、整行居中、高 22），文案必须短
                return string.Format("侍从：{0} · 候选兵种：本世界权贵志愿兵池（{1} 个来源 · 池 {2} 种 → 共 {3} 种可及）{4}",
                    _heroName, pool.Stats.SettlementsSource, pool.Stats.PoolTroops, pool.Total, caliber);
            }
            catch
            {
                return string.Format("侍从：{0}", _heroName);
            }
        }

        private static string ResolveHeroName(SquireInfo info)
        {
            try
            {
                Hero h = info != null ? info.GetHero() : null;
                if (h != null && h.Name != null) return h.Name.ToString();
                if (!string.IsNullOrEmpty(info?.HeroStringId)) return info.HeroStringId;
            }
            catch { }
            return "侍从";
        }

        /// <summary>
        /// 兵种 id → 中文显示名。
        /// ⚠️ 左栏可能存着**当代兵种池里已经不存在**的 id（换版本 / 卸载 mod 兵种），
        ///    那时退回显示 id 本身，**绝不隐藏该行** —— 否则玩家没法把它移除掉。
        /// </summary>
        internal static string ResolveTroopName(string troopId)
        {
            if (string.IsNullOrEmpty(troopId)) return "?";
            try
            {
                CharacterObject t = Game.Current?.ObjectManager?.GetObject<CharacterObject>(troopId);
                if (t != null && t.Name != null)
                {
                    string nm = t.Name.ToString();
                    if (!string.IsNullOrEmpty(nm)) return nm;
                }
            }
            catch { }
            return troopId;
        }
    }

    /// <summary>
    /// 面板里一行到底是哪种。**用来取代「两个 bool 猜」**：原来靠 `isAvailableRow` / `isGroupHeader`
    /// 推导点击行为，加了「显示全部」开关行之后会出现第三种右栏行（既不是兵种、key 也不是文化 id），
    /// 再猜就会把开关行当成文化组去折叠。颜色也按它分派。
    /// </summary>
    public enum SquireRecruitPrefRowKind
    {
        /// <summary>未显式指定 ⇒ 按两个旧 bool 反推（保持既有调用点语义不变）</summary>
        Auto = 0,
        /// <summary>左栏：已设置的兵种（点 = 选中；行内有比例滑条 / 整数输入 / 展开前置 / 锁定 / 移除）</summary>
        Configured = 1,
        /// <summary>右栏：兵种（点 = 加入左栏）</summary>
        Troop = 2,
        /// <summary>右栏：文化组头（点 = 折叠 / 展开）</summary>
        GroupHeader = 3,
        /// <summary>右栏顶部：「显示全部」开关（点 = 切换口径）</summary>
        ShowAllToggle = 4,
        /// <summary>左栏：已选兵种展开后的前置兵种（只读信息行，显示阶级）</summary>
        Prerequisite = 5
    }

    /// <summary>
    /// 面板里的一行。**左栏 / 右栏共用**（`IsAvailableRow` 区分）：
    ///   · 左栏已设行：`NameText` + `WeightText` + 比例滑条/整数输入 + 展开/锁定/移除
    ///   · 左栏前置子行：`NameText` + `DetailText` + `WeightText`（现有 N 人），无交互控件
    ///   · 右栏行：`NameText` + `DetailText`（可招 / 升级 · 档位 · 几处）
    ///   · 右栏顶部开关行与组头行：**复用同一个 ItemTemplate**（靠 `RowKind` 区分行为）
    /// </summary>
    public class SquireRecruitPrefItemVM : ViewModel
    {
        private bool _isSelected;
        private readonly bool _isUpgradeOnly;
        private readonly bool _isNoSource;
        private readonly SquireRecruitPrefRowKind _rowKind;
        private readonly SquireRecruitPrefPanelVM _owner;
        private int _percent;
        private string _percentInputText = "0";
        private readonly bool _hasPrerequisites;
        private readonly bool _isExpanded;
        private readonly string _parentKey;
        private readonly bool _hasSource;

        public SquireRecruitPrefItemVM(SquireRecruitPrefPanelVM owner, string key, string name,
            string weightText, string detailText, bool isAvailableRow,
            bool isGroupHeader = false,
            SquireRecruitPrefRowKind rowKind = SquireRecruitPrefRowKind.Auto,
            bool upgradeOnly = false,
            bool noSource = false,
            int percent = 0,
            bool isLocked = false,
            string parentKey = null,
            bool hasPrerequisites = false,
            bool isExpanded = false,
            bool hasSource = true)
        {
            _owner = owner;
            _rowKind = rowKind == SquireRecruitPrefRowKind.Auto
                ? (isGroupHeader ? SquireRecruitPrefRowKind.GroupHeader
                                 : (isAvailableRow ? SquireRecruitPrefRowKind.Troop : SquireRecruitPrefRowKind.Configured))
                : rowKind;

            _isUpgradeOnly = upgradeOnly;
            _isNoSource = noSource;
            _parentKey = parentKey ?? "";
            _hasSource = hasSource;
            _hasPrerequisites = hasPrerequisites;
            _isExpanded = isExpanded;

            Key = key ?? "";
            NameText = string.IsNullOrEmpty(name) ? "?" : name;
            WeightText = weightText ?? "";
            DetailText = detailText ?? "";
            _percent = Math.Max(0, Math.Min(100, percent));
            _percentInputText = _percent.ToString();
            IsLocked = isLocked;
        }

        /// <summary>
        /// ⚠️⚠️ **这个方法必须留在行 VM 上** —— Prefab 里 `Command.Click="ExecuteSelect"` 是在
        ///   该行的 DataContext（行 VM）上找方法的。写在根 VM 上时点击会静默失败（有音效、无动作）。
        /// </summary>
        public void ExecuteSelect()
        {
            if (_owner == null) return;
            switch (_rowKind)
            {
                case SquireRecruitPrefRowKind.GroupHeader: _owner.ToggleGroup(this); break;      // 组头行 → 折叠 / 展开
                case SquireRecruitPrefRowKind.ShowAllToggle: _owner.ToggleShowAll(); break;      // 开关行 → 切换口径
                case SquireRecruitPrefRowKind.Troop: _owner.AddTroop(this); break;               // 兵种行 → 加入左栏
                case SquireRecruitPrefRowKind.Prerequisite: break;                               // 前置信息行 → 不可操作
                default: _owner.SelectItem(this); break;                                         // 左栏行 → 选中
            }
        }

        public void ExecuteTogglePrerequisites() { if (_owner != null) _owner.TogglePrerequisites(this); }

        public string Key { get; private set; }

        [DataSourceProperty]
        public string NameText { get; private set; }

        /// <summary>左栏第二行：最低人数 / 无来源；前置行：现有 N 人</summary>
        [DataSourceProperty]
        public string WeightText { get; private set; }

        /// <summary>右栏第二行：档位 · 文化（灰）；前置行：前置 Tn / 前置兵种</summary>
        [DataSourceProperty]
        public string DetailText { get; private set; }

        // ── 比例：整数 1..100；拖动滑条过程中由 owner 原地刷新，不重建整张列表 ──
        [DataSourceProperty] public int Percent { get { return _percent; } }
        [DataSourceProperty] public string PercentText { get { return _percent + "%"; } }
        [DataSourceProperty] public float BarWidth { get { return Math.Max(2f, _percent * 3.0f); } }

        [DataSourceProperty]
        public float SliderValue
        {
            get { return _percent; }
            set
            {
                if (_owner == null || IsLocked || _rowKind != SquireRecruitPrefRowKind.Configured) return;
                if (Math.Abs(value - _percent) < 0.5f) return;
                _owner.SetPercentByKey(Key, (int)Math.Round(value), false);
            }
        }

        /// <summary>手动整数输入：只有 1..100 的整数才会生效；小数/空值/非数字不提交。</summary>
        [DataSourceProperty]
        public string PercentInputText
        {
            get { return _percentInputText; }
            set
            {
                string v = value ?? "";
                if (v == _percentInputText) return;
                _percentInputText = v;
                OnPropertyChanged("PercentInputText");
                if (_owner == null || _rowKind != SquireRecruitPrefRowKind.Configured || IsLocked) return;
                int parsed;
                if (!int.TryParse(v.Trim(), out parsed)) return; // 正在输入“0”/清空：不打断，等完整整数
                _owner.SetPercentByKey(Key, parsed, true);
            }
        }

        /// <summary>owner 就地刷新：同时刷新滑条值、百分比文本与输入框文本；不触碰拖动中的控件树。</summary>
        public void ApplyPercentFromOwner(int percent)
        {
            percent = Math.Max(0, Math.Min(100, percent));
            bool changed = percent != _percent;
            _percent = percent;
            if (changed)
            {
                OnPropertyChanged("Percent");
                OnPropertyChanged("PercentText");
                OnPropertyChanged("BarWidth");
                OnPropertyChanged("SliderValue");
            }
            string text = percent.ToString();
            if (_percentInputText != text)
            {
                _percentInputText = text;
                OnPropertyChanged("PercentInputText");
            }
        }

        /// <summary>最低人数输入框在 owner 原地提交后，只刷新本行“最低 N [· 无来源]”文本，不重建列表。</summary>
        public void ApplyMinimumFromOwner(int minimum)
        {
            int m = Math.Max(0, Math.Min(999, minimum));
            string text = _hasSource ? string.Format("最低 {0}", m) : string.Format("最低 {0} · 无来源", m);
            if (WeightText == text) return;
            WeightText = text;
            OnPropertyChanged("WeightText");
        }

        [DataSourceProperty] public float SliderMax { get { return 100f; } }
        [DataSourceProperty] public bool CanSlide { get { return _owner != null && _owner.CanChangePercentForKey(Key) && !IsLocked; } }
        [DataSourceProperty] public bool IsLocked { get; private set; }
        [DataSourceProperty] public string LockText { get { return IsLocked ? "已锁" : "锁定"; } }
        [DataSourceProperty] public string LockColor { get { return IsLocked ? "#F0C060FF" : "#AAAAAAFF"; } }

        [DataSourceProperty] public bool IsConfiguredRow { get { return _rowKind == SquireRecruitPrefRowKind.Configured; } }
        [DataSourceProperty] public bool IsPrerequisiteRow { get { return _rowKind == SquireRecruitPrefRowKind.Prerequisite; } }
        [DataSourceProperty] public int RowHeight { get { return _rowKind == SquireRecruitPrefRowKind.Prerequisite ? 30 : 82; } }
        [DataSourceProperty] public bool CanExpand { get { return _rowKind == SquireRecruitPrefRowKind.Configured && _hasPrerequisites; } }
        [DataSourceProperty] public bool IsExpanded { get { return _isExpanded; } }
        [DataSourceProperty] public string PrerequisiteToggleText { get { return !CanExpand ? "" : (_isExpanded ? "[-]" : "[+]"); } }
        [DataSourceProperty] public string PrerequisiteHintText { get { return CanExpand ? (_isExpanded ? "收起前置兵种" : "展开前置兵种") : ""; } }

        public void ExecuteToggleLock() { if (_owner != null) _owner.ToggleLock(this); }
        public void ExecuteRemoveRow() { if (_owner != null) _owner.RemoveByKey(Key); }
        public void ExecuteRaisePercent() { if (_owner != null) _owner.ChangeWeightByKey(Key, 5); }
        public void ExecuteLowerPercent() { if (_owner != null) _owner.ChangeWeightByKey(Key, -5); }

        [DataSourceProperty]
        public string NameColor
        {
            get
            {
                switch (_rowKind)
                {
                    case SquireRecruitPrefRowKind.GroupHeader:
                    case SquireRecruitPrefRowKind.ShowAllToggle:
                        return "#F0C060FF";
                    case SquireRecruitPrefRowKind.Prerequisite:
                        return "#A8BED4FF";
                    case SquireRecruitPrefRowKind.Troop:
                        if (_isNoSource) return "#AAAAAAFF";
                        return _isUpgradeOnly ? "#90EE90FF" : "#FFFFFFFF";
                    default:
                        return "#FFFFFFFF";
                }
            }
        }

        [DataSourceProperty]
        public bool IsSelected
        {
            get { return _isSelected; }
            // ⚠️ 用**无参** OnPropertyChanged()（与 MeritIndustryPanelVM.ItemVM 一致）——
            //    Gauntlet 对行内控件的 `@IsSelected` 绑定，走无参通知最稳。
            set { if (value != _isSelected) { _isSelected = value; OnPropertyChanged(); } }
        }
    }

    /// <summary>
    /// 右栏「可加入的兵种」的**旧口径**（第一版）。
    ///
    /// 🔻 **【已旁置·不删】2026-09-15**：右栏候选池已换成
    ///   `SquireRecruitSourcePool`（真实可招募来源口径 = 本世界权贵志愿兵池 ∪ 池的后代）。
    ///   **本类整体保留、仍在编译，但面板已不再调用它** —— 留着是为了 A/B 对照
    ///   （维护者确认新口径稳定后，按项目「静默功能归档而不删除」的约定归入 `内部归档`）。
    ///   ⇒ 新代码**不要**再往这里加东西；改动请改 `SquireRecruitSourcePool.cs`。
    ///   ⚠️ 本类口径的实测代价：列出 **284** 个正规军，其中**没有一个**是民兵 / 守卫 / 剧情阴谋 /
    ///      竞技大赛对手 / DLC 海军 / 雇佣兵家族树这类永远招不到的兵；而且它会放进
    ///      `conspiracy_*` 这种树键等于自己的兵 ⇒ 玩家一旦选中，阶段 2 的同树折算对它永远 false
    ///      ⇒ 侍从在村里一粒兵都不招（新口径从根上不放它进来）。
    ///
    /// **旧口径的原始设计说明（存档用）**：与游戏内「百科 · 部队」页一致的正规军：
    ///   ① **直接复用**原生百科判定 `DefaultEncyclopediaUnitPage.IsValidEncyclopediaItem`
    ///      —— 口径来源：`TaleWorlds.CampaignSystem.Encyclopedia.Pages.DefaultEncyclopediaUnitPage.cs`
    ///      v1.4 反编译 **186-201 行**（v1.3 同名文件 **184-199 行**，两版逐字一致）。它排除：
    ///      `IsTemplate == true`（模板兵）、`HiddenInEncyclopedia == true`（百科隐藏的剧情/特殊兵）、
    ///      `HeroObject != null`（英雄）、以及职业不在 { Soldier, Mercenary, Bandit, Gangster, CaravanGuard }
    ///      且（不是 Villager，或 Villager 没有升级目标）者。
    ///      ⇒ 维护者反馈里那批「百科里都查不到的不可招募兵」正是在这里被挡掉的。
    ///   ② 再叠加**正规军**限定 `Occupation == Soldier` ⇒ **雇佣兵（Mercenary）被明确排除**（维护者要求），
    ///      同时排掉 Bandit / Gangster / CaravanGuard / 村民。
    ///   ③ 仍走项目统一入口 `MeritDataManager.IsTrackableTroop()`（排除英雄 / 不可转移单位 / 剧情临时兵）。
    ///
    /// **第四版= 全大陆 + 按文化分组 + 组头可折叠**：
    ///   维护者的追加要求是「加个排序折叠头，按文化分类，不要硬编码」⇒ 候选池**放开到全大陆**（不再限本文化），
    ///   由 UI 层按文化分组呈现：只默认展开「该侍从所属文化」那一组，其余折叠成一行组头
    ///   ⇒ 列表既完整（想招别国兵种也找得到）又不会一进面板就被近三百行淹没。
    ///   ⚠️ 文化列表**零硬编码**：文化集合是**从兵种数据本身归并**出来的（取每个 `CharacterObject.Culture`），
    ///      代码里不出现任何文化 id / 名字字面量；组间排序也只用运行时的 `CultureObject.Name`（本地化名，
    ///      取不到才回退 StringId），并加 CultureId 作 tie-breaker 保证顺序稳定。
    ///      之所以不直接拿 `ObjectManager.GetObjectTypeList&lt;CultureObject&gt;()`（`Campaign.cs:1216` 有先例）
    ///      当文化列表：那会把匪帮 / neutral 之类**一个正规军都没有的文化**也列成空组头；
    ///      「兵种驱动」天然只会出现有货的组。
    ///      ⚠️ 注：**原生没有 `CultureObject.All`**（反编译核实过），别照 `CharacterObject.All` 类推。
    ///   代价（如实记录）：非本文化的正规军实际招不到（权贵志愿兵池本源是
    ///      `VolunteerModel.GetBasicVolunteer` → `Culture.BasicTroop`/`EliteBasicTroop`，
    ///      反编译 `DefaultVolunteerModel.cs:111-118`），列出来是**给玩家当参考/规划用**的；
    ///      若日后要收回去，改 `BuildPool` 的遍历条件加一句文化判断即可。
    ///
    /// **不依赖侍从此刻有没有独立部队、在地图哪里** —— 用「当前部队里已有的兵种」的话，
    ///   新晋升、部队被打散、或正在城里时右栏会是空的，设置面板就废了。兵种列表取自
    ///   `ObjectManager.GetObjectTypeList&lt;CharacterObject&gt;()`
    ///   （`MeritIndustryData.DumpTradeGoods` / `SquirePromotionService.EnsureUpgradeParentMap` 的先例）。
    ///
    /// **刻意不做**（阶段 2 的事）：按兵种树归并、只列「此刻真能招募到」的树、顶级兵折算同树低级兵
    ///   —— 原生权贵志愿兵池只到 Tier4，顶级兵永远不会出现在村里，所以候选列表**必须**允许列 Tier 高的正规军。
    /// </summary>
    internal static class SquireRecruitTroopPool
    {
        /// <summary>右栏的一行兵种</summary>
        public sealed class Candidate
        {
            public string Id;
            public string Name;
            public int Tier;
            public string Detail;    // 「档位 3」（文化已移到组头，行里不再重复）
        }

        /// <summary>
        /// 右栏的一个文化组。**文化来自兵种自身**（每个 `CharacterObject.Culture`），不是硬编码表 ——
        /// 手上真有正规军兵种的文化才会出现在结果里。
        /// </summary>
        public sealed class TroopGroup
        {
            public string CultureId;                            // CultureObject.StringId：只作标识 / 排序 tie-breaker
            public string CultureName;                          // CultureObject.Name（本地化名），取不到回退 StringId
            public List<Candidate> Troops = new List<Candidate>();
        }

        /// <summary>一次候选池构建的全部结果（分组 + 本文化 id + 各类排除计数，供那一行汇总日志用）</summary>
        public sealed class Pool
        {
            public List<TroopGroup> Groups = new List<TroopGroup>();
            public string OwnCultureId = "";
            public int Total;
            public int SkippedMercenary;
            public int SkippedNonRegular;
            public int SkippedNotTrackable;
        }

        /// <summary>该侍从所属文化的中文名（取不到返回空串，调用方负责兜底）</summary>
        public static string GetCultureName(SquireInfo info)
        {
            try
            {
                CultureObject c = GetSquireCulture(info);
                if (c != null && c.Name != null) return c.Name.ToString();
            }
            catch { }
            return "";
        }

        /// <summary>
        /// 构建右栏候选池：**全大陆正规军，按文化分组**
        /// （口径 = 与百科「部队」页一致的判定 ∩ `Occupation.Soldier`，见类文档）。
        /// **组内排序**：档位升序 → 名字。
        /// **组间顺序**：该侍从所属文化排第一，其余按文化本地化名（CompareOrdinal），同名再用 CultureId 兜底
        ///   ⇒ 顺序稳定可复现，不依赖字典 / 集合的偶然遍历顺序。
        /// </summary>
        public static Pool BuildPool(SquireInfo info)
        {
            var pool = new Pool();
            try
            {
                CultureObject own = GetSquireCulture(info);
                pool.OwnCultureId = (own != null && own.StringId != null) ? own.StringId : "";

                var all = Campaign.Current?.ObjectManager?.GetObjectTypeList<CharacterObject>();
                if (all == null) return pool;

                // 百科「部队」页实例：**只用来复用它的 IsValidEncyclopediaItem**。
                // 每次取池构造一次（构造函数只建过滤器组、不遍历兵种），**不跨存档缓存**（避免残留旧 Culture 引用）。
                DefaultEncyclopediaUnitPage encyclopediaPage = CreateEncyclopediaUnitPage();

                var seen = new HashSet<string>(StringComparer.Ordinal);
                var groupsById = new Dictionary<string, TroopGroup>(StringComparer.Ordinal);

                foreach (CharacterObject t in all)
                {
                    if (t == null || t.IsHero) continue;
                    if (string.IsNullOrEmpty(t.StringId)) continue;
                    if (!seen.Add(t.StringId)) continue;                    // GetObjectTypeList 可能返回同 id 多条

                    CultureObject tc = null;
                    try { tc = t.Culture; } catch { }
                    if (tc == null || string.IsNullOrEmpty(tc.StringId)) continue;   // ← 已放开为全大陆

                    // ① 与游戏内百科「部队」页同一个判定（挡掉模板兵 / 百科隐藏兵 / 英雄 / 非部队职业）
                    if (!PassesEncyclopediaRule(encyclopediaPage, t)) continue;

                    // ② 只要正规军：Occupation.Soldier。**雇佣兵在这里被明确排除**（维护者的要求）
                    if (!IsRegularArmyTroop(t, out bool isMercenary))
                    {
                        if (isMercenary) pool.SkippedMercenary++;
                        else pool.SkippedNonRegular++;
                        continue;
                    }

                    // ③ 排除原生任务临时兵 / 剧情兵 / 部队面板不可转移的（复用项目统一入口，零新 API）
                    if (!MeritDataManager.IsTrackableTroop(t)) { pool.SkippedNotTrackable++; continue; }

                    int tier = 1;
                    try { tier = t.Tier; } catch { }

                    // 文化组「用到才建」⇒ 文化列表 100% 由兵种数据驱动，代码里零文化 id / 名字字面量
                    TroopGroup group;
                    if (!groupsById.TryGetValue(tc.StringId, out group))
                    {
                        group = new TroopGroup { CultureId = tc.StringId, CultureName = SafeCultureName(tc) };
                        groupsById.Add(tc.StringId, group);
                    }

                    group.Troops.Add(new Candidate
                    {
                        Id = t.StringId,
                        Name = string.IsNullOrEmpty(SafeName(t)) ? t.StringId : SafeName(t),
                        Tier = tier,
                        Detail = string.Format("档位 {0}", tier)            // 文化已移到组头，行里不再重复
                    });
                }

                pool.Groups.AddRange(groupsById.Values);

                // 组内：档位升序 → 名字 → Id（末位兜底，保证顺序稳定可复现）
                for (int i = 0; i < pool.Groups.Count; i++)
                {
                    List<Candidate> troops = pool.Groups[i].Troops;
                    troops.Sort(delegate (Candidate a, Candidate b)
                    {
                        if (a.Tier != b.Tier) return a.Tier.CompareTo(b.Tier);
                        int byName = string.CompareOrdinal(a.Name, b.Name);
                        if (byName != 0) return byName;
                        return string.CompareOrdinal(a.Id, b.Id);
                    });
                    pool.Total += troops.Count;
                }

                // 组间：本文化第一 → 其余按文化本地化名 → CultureId 兜底（不依赖字典的偶然遍历顺序）
                pool.Groups.Sort(delegate (TroopGroup a, TroopGroup b)
                {
                    bool aOwn = a.CultureId == pool.OwnCultureId;
                    bool bOwn = b.CultureId == pool.OwnCultureId;
                    if (aOwn != bOwn) return aOwn ? -1 : 1;
                    int byName = string.CompareOrdinal(a.CultureName, b.CultureName);
                    if (byName != 0) return byName;
                    return string.CompareOrdinal(a.CultureId, b.CultureId);
                });

                // 开面板才跑一次，打一行汇总即可（**不逐兵种打日志**；折叠 / 展开也刻意不打，那是高频交互）
                var summary = new System.Text.StringBuilder();
                for (int i = 0; i < pool.Groups.Count; i++)
                {
                    if (i > 0) summary.Append('/');
                    summary.Append(pool.Groups[i].CultureName).Append(pool.Groups[i].Troops.Count);
                }
                FormationService.Log(string.Format(
                    "[募兵] 候选兵种池：{0} 个文化共 {1} 种（{2}）；已排除雇佣兵 {3} 种、非正规军 {4} 种、非可追踪 {5} 种",
                    pool.Groups.Count, pool.Total, summary.ToString(),
                    pool.SkippedMercenary, pool.SkippedNonRegular, pool.SkippedNotTrackable));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitTroopPool.BuildPool异常", ex);
            }
            return pool;
        }

        /// <summary>
        /// 造一个百科「部队」页实例，**只用于复用它的 `IsValidEncyclopediaItem`**（口径来源见类文档）。
        /// 刻意**不缓存实例**（跨存档会残留旧 Culture 引用）；构造失败返回 null，调用方自动回退等价条件。
        /// </summary>
        private static DefaultEncyclopediaUnitPage CreateEncyclopediaUnitPage()
        {
            try { return new DefaultEncyclopediaUnitPage(); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitTroopPool 构造百科部队页异常（将回退等价条件）", ex);
                return null;
            }
        }

        /// <summary>百科口径判定：优先复用原生页面；页面拿不到时回退到等价手写条件</summary>
        private static bool PassesEncyclopediaRule(DefaultEncyclopediaUnitPage page, CharacterObject t)
        {
            if (page != null)
            {
                try { return page.IsValidEncyclopediaItem(t); }
                catch { }
            }
            return MatchesEncyclopediaRule(t);
        }

        /// <summary>
        /// 与百科 `DefaultEncyclopediaUnitPage.IsValidEncyclopediaItem` **逐条等价**的兜底实现
        /// （口径来源：v1.4 反编译 186-201 行 / v1.3 同名文件 184-199 行，两版逐字一致）。
        /// 正常路径走原生页面，这里只在原生页面构造失败时才生效。
        /// </summary>
        private static bool MatchesEncyclopediaRule(CharacterObject t)
        {
            try
            {
                if (t == null) return false;
                if (t.IsTemplate) return false;                 // 百科条件①：模板兵
                if (t.HiddenInEncyclopedia) return false;       // 百科条件②：百科隐藏的剧情 / 特殊兵
                if (t.HeroObject != null) return false;         // 百科条件③：英雄

                Occupation o = t.Occupation;                    // 百科条件④：职业白名单
                if (o == Occupation.Soldier || o == Occupation.Mercenary || o == Occupation.Bandit
                    || o == Occupation.Gangster || o == Occupation.CaravanGuard) return true;
                if (o == Occupation.Villager) return t.UpgradeTargets != null && t.UpgradeTargets.Length != 0;
                return false;
            }
            catch { return false; }
        }

        /// <summary>
        /// 「正规军」判定：**只认 `Occupation.Soldier`**。
        /// 百科白名单里的 Mercenary / Bandit / Gangster / CaravanGuard / Villager 全部排除
        /// —— 雇佣兵是维护者明确要求排除的（`isMercenary` 供汇总日志单独计数）。
        /// 刻意**不做**「可招募性」判定（那是阶段 2 的事）。
        /// </summary>
        private static bool IsRegularArmyTroop(CharacterObject t, out bool isMercenary)
        {
            isMercenary = false;
            try
            {
                Occupation o = t.Occupation;
                if (o == Occupation.Mercenary) { isMercenary = true; return false; }
                return o == Occupation.Soldier;
            }
            catch { return false; }
        }

        /// <summary>
        /// 文化的显示名：**优先 `CultureObject.Name`（游戏已本地化的那个）**，取不到才回退 `StringId`。
        /// 绝不硬编码任何文化 id / 名字 —— 文化集合本身就是从兵种数据归并出来的（见类文档）。
        /// </summary>
        private static string SafeCultureName(CultureObject c)
        {
            try
            {
                if (c != null && c.Name != null)
                {
                    string n = c.Name.ToString();
                    if (!string.IsNullOrEmpty(n)) return n;
                }
            }
            catch { }
            try { return c != null ? (c.StringId ?? "") : ""; }
            catch { return ""; }
        }

        private static CultureObject GetSquireCulture(SquireInfo info)
        {
            try
            {
                Hero h = info != null ? info.GetHero() : null;
                if (h == null) return null;
                return h.Culture;
            }
            catch { return null; }
        }

        private static string SafeName(CharacterObject t)
        {
            try { return t.Name != null ? t.Name.ToString() : null; }
            catch { return null; }
        }
    }
}
