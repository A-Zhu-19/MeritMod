using System;
using System.Collections.Generic;
using System.Linq;
using MeritMod;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using Helpers;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.ViewModelCollection;
using TaleWorlds.Core;
using TaleWorlds.Core.ViewModelCollection.Selector;
using TaleWorlds.Library;

namespace MeritMod.UI
{
    /// <summary>
    /// 士兵功勋面板主VM
    /// 顶部：部队选择下拉框（玩家部队/驻军）
    /// 左侧：老兵档案列表
    /// 右侧：炮灰批次列表
    /// </summary>
    public class MeritPanelVM : ViewModel
    {
        public static MeritPanelVM Current { get; private set; }

        private CampaignOptionSelectorVM _forceSelector;
        private CampaignOptionSelectorVM _filterSelector;
        private CampaignOptionSelectorVM _sortSelector;
        private MBBindingList<VeteranItemVM> _veterans;
        private MBBindingList<VeteranItemVM> _batches;
        private MeritHistoryVM _history;
        private EquipmentSelectPanelVM _equipmentPanel;
        private ProficiencyAllocPanelVM _proficiencyPanel;
        private SurnamePanelVM _surnamePanel;
        private string _veteranCountText;
        private string _batchCountText;
        private string _globalStatsText;
        private VeteranItemVM _selectedVeteran;
        private string _currentLocationId;
        private int _veteranFilter; // 士兵状态: 0=存活, 1=阵亡, 2=遣散
        private int _sortMode; // 排序主键: 0战功 1击杀 2重大战功 3服役 4参战 5领军击杀 6领军战斗 7带队击杀 8带队次数

        // 晋升流程中间数据
        private string _pendingPrefix;
        private string _pendingSuffix;
        private string _pendingEquipmentCode;
        private Dictionary<string, int> _pendingAllocations;   // 熟练度确认后、身份选择前暂存
        private Dictionary<string, int> _pendingRandomBase;    // 非三维技能随机底子，随晋升下传

        // 授勋流程中间数据（2026-09-25）：第一步选完头衔种类后、第二步命名确认前暂存
        // ⚠️ null 有语义：「还没选」（旧值已消费）与「玩家选了撤销头衔」共用 null，
        //    因此两步之间的"已经选过"由 `_titleKindChosen` 标记，不能只看 null。
        private MeritTitleKind _pendingTitleKind;
        private bool _titleKindChosen;

        /// <summary>下拉框索引 → LocationId 映射</summary>
        private readonly List<string> _forceLocationIds = new List<string>();

        [DataSourceProperty]
        public CampaignOptionSelectorVM ForceSelector
        {
            get => _forceSelector;
            set { _forceSelector = value; OnPropertyChanged(); }
        }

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

        [DataSourceProperty]
        public MBBindingList<VeteranItemVM> Veterans
        {
            get => _veterans;
            set { _veterans = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public MBBindingList<VeteranItemVM> Batches
        {
            get => _batches;
            set { _batches = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public MeritHistoryVM History
        {
            get => _history;
            set { _history = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public EquipmentSelectPanelVM EquipmentPanel
        {
            get => _equipmentPanel;
            set { _equipmentPanel = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public ProficiencyAllocPanelVM ProficiencyPanel
        {
            get => _proficiencyPanel;
            set { _proficiencyPanel = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public SurnamePanelVM SurnamePanel
        {
            get => _surnamePanel;
            set { _surnamePanel = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string VeteranCountText
        {
            get => _veteranCountText;
            set { _veteranCountText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string BatchCountText
        {
            get => _batchCountText;
            set { _batchCountText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string GlobalStatsText
        {
            get => _globalStatsText;
            set { _globalStatsText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public VeteranItemVM SelectedVeteran
        {
            get => _selectedVeteran;
            set { _selectedVeteran = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasSelectedVeteran)); }
        }

        [DataSourceProperty]
        public bool HasSelectedVeteran => _selectedVeteran != null;

        [DataSourceProperty]
        public bool HasVeterans => _veterans != null && _veterans.Count > 0;

        [DataSourceProperty]
        public bool HasBatches => _batches != null && _batches.Count > 0;

        [DataSourceProperty]
        public bool NoVeterans => !HasVeterans;

        [DataSourceProperty]
        public bool NoBatches => !HasBatches;

        public MeritPanelVM()
        {
            Current = this;
            Veterans = new MBBindingList<VeteranItemVM>();
            Batches = new MBBindingList<VeteranItemVM>();
            History = new MeritHistoryVM();
            EquipmentPanel = new EquipmentSelectPanelVM();
            ProficiencyPanel = new ProficiencyAllocPanelVM();
            SurnamePanel = new SurnamePanelVM();
            _veteranFilter = 0; // 默认存活
            _selectedVeteran = null;

            // 打开面板时不执行对账，对账统一由部队面板关闭/读档时处理
            // 避免在CurrentSettlement为null时创建来源错误的批次

            LoadForces();
        }

        /// <summary>
        /// 加载部队选择列表：玩家部队 + 玩家拥有的城堡/城市驻军
        /// </summary>
        private void LoadForces()
        {
            _forceLocationIds.Clear();
            var forceNames = new List<string>();

            // 玩家部队
            _forceLocationIds.Add(MeritDataManager.PlayerPartyLocation);
            forceNames.Add("玩家部队");

            // 玩家封地驻军（v1.4.6中城镇和城堡都用Town类，GarrisonParty在Fief基类上）
            // ⚠️ 模块H：荣军院驻军建在**村庄**上，而村庄没有 Town（`Settlement.Town` 恒为 null）
            //    ⇒ 必须走 MeritHallGarrisonService.GetGarrison（扫 `Settlement.Parties` 里的
            //      `GarrisonPartyComponent`），否则荣军院驻军永远不出现在下拉框里
            //      （这就是「面板检测不到驻军」的根因）。
            try
            {
                var clan = Clan.PlayerClan;
                if (clan?.Settlements != null)
                {
                    foreach (var settlement in clan.Settlements)
                    {
                        if (settlement == null) continue;

                        MobileParty garrisonParty;
                        if (settlement.IsTown || settlement.IsCastle)
                        {
                            // 注意：Settlement.Party不是驻军，必须用Town.GarrisonParty
                            garrisonParty = settlement.Town?.GarrisonParty;
                        }
                        else
                        {
                            garrisonParty = MeritHallGarrisonService.GetGarrison(settlement);
                        }

                        // ⚠️ 村庄：没有驻军就不占下拉位（城镇保持原样，0 人也列出）。
                        //    这里**不能再 `continue`** —— 否则"没驻军但有巡逻队"的荣军院村庄，
                        //    巡逻队条目会被一起跳过（2026-09-16 修）。
                        if (garrisonParty != null || settlement.IsTown || settlement.IsCastle)
                        {
                            int garrisonCount = garrisonParty?.MemberRoster?.TotalManCount ?? 0;
                            string name = string.Format("{0}（驻军{1}）",
                                settlement.Name?.ToString() ?? settlement.StringId, garrisonCount);

                            _forceLocationIds.Add(settlement.StringId);
                            forceNames.Add(name);
                        }

                        // 【荣军院巡逻队】与驻军同村庄，但位置ID**独立**（`meritescort:` 前缀），
                        // 所以单占一个下拉条目 —— 不这样处理的话玩家在面板里看不出还有一支巡逻队。
                        try
                        {
                            MobileParty escortParty = MeritHallEscortService.GetEscort(settlement);
                            if (escortParty != null)
                            {
                                int escortCount = escortParty.MemberRoster?.TotalManCount ?? 0;
                                _forceLocationIds.Add(MeritDataManager.GetEscortLocationId(settlement.StringId));
                                forceNames.Add(string.Format("{0}（荣军院护民队{1}）",
                                    settlement.Name?.ToString() ?? settlement.StringId, escortCount));
                            }
                        }
                        catch (Exception exEscort)
                        {
                            MeritModSubModule.LogError("MeritPanelVM.LoadForces巡逻队条目异常", exEscort);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritPanelVM.LoadForces异常", ex);
            }

            // 【藏兵洞】纯数据仓库，不依附任何定居点 ⇒ 单独列一个条目。
            // 受 MCM「基础功能/开发者选项/作弊 → 启用藏兵洞」开关控制：关着就不占下拉位。
            try
            {
                if (MeritModSettings.Instance != null && MeritModSettings.Instance.EnableHideout)
                {
                    int hideoutCount = 0;
                    try { hideoutCount = MeritHideoutManager.GetRoster().TotalManCount; } catch { }
                    _forceLocationIds.Add(MeritHideoutManager.HideoutLocation);
                    forceNames.Add(string.Format("藏兵洞（{0}人）", hideoutCount));
                }
            }
            catch (Exception exHideout)
            {
                MeritModSubModule.LogError("MeritPanelVM.LoadForces藏兵洞条目异常", exHideout);
            }

            // 玩家家族中由同伴/侍从带领的独立部队 + 已覆灭但留有档案的部队
            var listedClanLocs = new HashSet<string>();
            try
            {
                // 全局遍历并用 IsPlayerClanLedParty 过滤，兼容1.2-1.5（旧版本Clan无Parties）
                foreach (var mp in MobileParty.All)
                {
                    if (mp == null || !MeritDataManager.IsPlayerClanLedParty(mp)) continue;
                    Hero leader = MeritDataManager.ResolveClanPartyLeader(mp);
                    if (leader == null) continue;
                    // 面板只列侍从带队部队；同伴/封臣带队仅后台私下统计，不在功勋面板显示
                    if (!SquireManager.IsSquire(leader)) continue;
                    string loc = MeritDataManager.GetClanPartyLocationId(leader);
                    if (loc == null || listedClanLocs.Contains(loc)) continue;
                    listedClanLocs.Add(loc);
                    int manCount = mp.MemberRoster?.TotalManCount ?? 0;
                    forceNames.Add(string.Format("{0}的部队（{1}人）",
                        leader.Name?.ToString() ?? leader.StringId, manCount));
                    _forceLocationIds.Add(loc);
                }

                // 已覆灭（部队不存在）但档案中仍有记录 → 保留供查看阵亡纪念
                foreach (string loc in MeritDataManager.GetAllClanPartyLocationIds())
                {
                    if (listedClanLocs.Contains(loc)) continue;
                    listedClanLocs.Add(loc);
                    if (MeritDataManager.FindClanPartyByLocation(loc) != null) continue;
                    string leaderId = loc.Substring(MeritDataManager.ClanPartyLocPrefix.Length);
                    // 已覆灭纪念同样只保留侍从带队部队
                    if (!SquireManager.IsSquireId(leaderId)) continue;
                    var deadLeader = Hero.FindFirst(h => h != null && h.StringId == leaderId);
                    string dn = deadLeader != null ? (deadLeader.Name?.ToString() ?? leaderId) : leaderId;
                    forceNames.Add(string.Format("{0}的部队（已覆灭）", dn));
                    _forceLocationIds.Add(loc);
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritPanelVM.LoadForces家族部队异常", ex);
            }

            // 创建原生下拉选择器
            ForceSelector = new CampaignOptionSelectorVM(forceNames, 0, OnForceSelected);

            // 士兵状态筛选下拉框（存活/阵亡/遣散）；左右两栏再按老兵/炮灰天然分列
            FilterSelector = new CampaignOptionSelectorVM(
                new List<string> { "存活士兵", "阵亡士兵", "遣散士兵" }, 0, OnFilterSelected);

            // 排序下拉：覆盖全部统计属性，默认按战功
            SortSelector = new CampaignOptionSelectorVM(new List<string> {
                "按战功", "按击杀", "按重大战功", "按服役", "按参战",
                "按领军击杀", "按领军战斗", "按带队击杀", "按带队次数"
            }, 0, OnSortSelected);

            // 默认选中玩家部队
            _currentLocationId = _forceLocationIds[0];
            RefreshLists(_currentLocationId);
        }

        /// <summary>
        /// 下拉框选择变化回调
        /// </summary>
        private void OnForceSelected(SelectorVM<SelectorItemVM> selector)
        {
            int index = selector.SelectedIndex;
            if (index >= 0 && index < _forceLocationIds.Count)
            {
                _currentLocationId = _forceLocationIds[index];
                _selectedVeteran = null;
                OnPropertyChanged(nameof(HasSelectedVeteran));
                RefreshLists(_currentLocationId);
            }
        }

        /// <summary>
        /// 老兵筛选下拉框变化回调
        /// </summary>
        private void OnFilterSelected(SelectorVM<SelectorItemVM> selector)
        {
            _veteranFilter = selector.SelectedIndex;
            _selectedVeteran = null;
            OnPropertyChanged(nameof(HasSelectedVeteran));
            RefreshLists(_currentLocationId);
        }

        /// <summary>排序下拉变化回调</summary>
        private void OnSortSelected(SelectorVM<SelectorItemVM> selector)
        {
            _sortMode = selector.SelectedIndex;
            RefreshLists(_currentLocationId);
        }

        /// <summary>按当前排序模式排序（主键降序，战功、击杀依次兜底，保证稳定）</summary>
        private System.Collections.Generic.IEnumerable<VeteranRecord> ApplySort(System.Collections.Generic.IEnumerable<VeteranRecord> src)
        {
            System.Func<VeteranRecord, int> key;
            switch (_sortMode)
            {
                case 1: key = v => v.TotalKills; break;
                case 2: key = v => v.TotalLordKills; break;
                case 3: key = v => v.ServiceDays; break;
                case 4: key = v => v.BattleCount; break;
                case 5: key = v => v.LeadKills; break;
                case 6: key = v => v.LeadBattleCount; break;
                case 7: key = v => v.CaptainKills; break;
                case 8: key = v => v.CaptainBattleCount; break;
                default: key = v => v.MeritScore; break;
            }
            return src.OrderByDescending(key)
                      .ThenByDescending(v => v.MeritScore)
                      .ThenByDescending(v => v.TotalKills);
        }

        /// <summary>
        /// 「老兵」栏判据（2026-09-27 维护者要求）：**战功 ≥ 1000（`IsVeteran`）或 持有头衔**。
        ///
        /// ⚠️ 为什么头衔要算进来：授衔入口（`ExecuteRename`）只拦「已晋升 / 阵亡」，**没有老兵门槛**
        ///    ⇒ 战功不够的普通兵也能被授衔；按旧判据（只看 `IsVeteran`）他的档案会一直留在「在役士兵」栏，
        ///    表现就是「授了头衔却没进老兵」。现在左栏 = 战功 < 1000 **且没有头衔**。
        /// ⚠️ 口径与 `MeritVeteranBinder`（战场标记 / 光环层）保持一字不差：「老兵 或 持衔者」。
        /// </summary>
        private static bool IsVeteranColumn(VeteranRecord v)
        {
            return v != null && (v.IsVeteran || !string.IsNullOrEmpty(v.TitleKindId));
        }

        /// <summary>
        /// 按位置和筛选条件刷新老兵和批次列表
        /// </summary>
        private void RefreshLists(string locationId)
        {
            Veterans.Clear();
            Batches.Clear();
            _selectedVeteran = null;

            try
            {
                // 士兵状态: 0=存活, 1=阵亡(DeathDay), 2=遣散(DismissDay)
                System.Func<VeteranRecord, bool> stateMatch = _veteranFilter == 1
                    ? (v => v.IsDead)
                    : (_veteranFilter == 2 ? (v => v.IsDismissed) : (System.Func<VeteranRecord,bool>)(v => v.IsAlive));
                var allRecords = ApplySort(MeritDataManager.Veterans
                    .Where(v => v.LocationId == locationId)
                    .Where(stateMatch)
                    .Where(v => !v.IsPromoted))
                    .ToList();

                // 右边：老兵 —— 判据 = 战功 ≥ 1000（`IsVeteran`）**或 持衔者**（2026-09-27 维护者要求：
                //   「授予头衔后档案要放进老兵里，普通头衔也得放入」）⇒ 与标记层/光环层口径统一，
                //   具体见下面的 `IsVeteranColumn`。
                foreach (var vet in allRecords.Where(v => IsVeteranColumn(v)))
                {
                    var character = GetCharacterObject(vet.TroopId);
                    if (character != null)
                        Veterans.Add(new VeteranItemVM(vet, character));
                }
                // 左边：炮灰（战功 < 1000 且没有头衔）
                foreach (var vet in allRecords.Where(v => !IsVeteranColumn(v)))
                {
                    var character = GetCharacterObject(vet.TroopId);
                    if (character != null)
                        Batches.Add(new VeteranItemVM(vet, character));
                }

                // 默认选中第一个老兵
                if (Veterans.Count > 0)
                {
                    SelectVeteran(Veterans[0]);
                }

                string filterLabel = _veteranFilter == 1 ? "阵亡" : (_veteranFilter == 2 ? "遣散" : "存活");
                VeteranCountText = string.Format("百战精锐（{0}{1}人）", filterLabel, Veterans.Count);
                BatchCountText = string.Format("在役士兵（{0}{1}人）", filterLabel, Batches.Count);
                GlobalStatsText = string.Format("历经战事 {0}  |  招募 {1}  |  阵亡 {2}  |  遣散 {3}",
                    MeritDataManager.TotalBattles, MeritDataManager.TotalRecruited,
                    MeritDataManager.TotalKilled, MeritDataManager.TotalDismissed);
                OnPropertyChanged(nameof(HasVeterans));
                OnPropertyChanged(nameof(HasBatches));
                OnPropertyChanged(nameof(NoVeterans));
                OnPropertyChanged(nameof(NoBatches));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritPanelVM.RefreshLists异常", ex);
            }
        }

        /// <summary>
        /// 重刷两栏，并把选中项**保持在同一条档案上**（授勋 / 撤销头衔后调用）。
        ///
        /// ⚠️ 不能直接调 `RefreshLists`：它会清空选中并默认选中第一个老兵 ⇒ 玩家授完衔就"跳"到别人身上。
        /// ⚠️ 找不到就直接放开选中（可能是"位置 / 生死"筛选把他挡在外面了），并留一行可检索日志 ——
        ///    失败路径绝不静默。
        /// </summary>
        private void RefreshListsKeepingSelection(VeteranRecord record)
        {
            try
            {
                RefreshLists(_currentLocationId);
                if (record == null) return;

                var again = Veterans.FirstOrDefault(x => x != null && ReferenceEquals(x.Record, record));
                bool inVeteranColumn = again != null;
                if (again == null)
                    again = Batches.FirstOrDefault(x => x != null && ReferenceEquals(x.Record, record));

                if (again != null)
                {
                    SelectVeteran(again);
                    MeritDebug.Log("头衔", string.Format("[头衔] 授勋后已重刷分栏：{0}｜现在位于「{1}」栏",
                        MeritTitleService.DescribeVeteran(record),
                        inVeteranColumn ? "百战精锐" : "在役士兵"));
                }
                else
                {
                    MeritDebug.Log("头衔", string.Format("[头衔] 授勋后重刷分栏：{0}｜不在当前筛选内（位置或生死筛选把他挡在外面）",
                        MeritTitleService.DescribeVeteran(record)));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("RefreshListsKeepingSelection异常", ex);
            }
        }

        /// <summary>
        /// 选中一个老兵（点击条目时调用）
        /// </summary>
        public void SelectVeteran(VeteranItemVM veteran)
        {
            if (_selectedVeteran != null)
                _selectedVeteran.IsSelected = false;

            SelectedVeteran = veteran;

            if (_selectedVeteran != null)
                _selectedVeteran.IsSelected = true;
        }

        /// <summary>
        /// 显示选中老兵的履历（底部"履历"按钮）
        /// </summary>
        public void ExecuteShowHistory()
        {
            if (_selectedVeteran != null)
                History?.Show(_selectedVeteran);
        }

        /// <summary>
        /// 晋升选中老兵为侍从（底部"晋升"按钮）
        /// Phase 1a：输入前缀名 → 自动分配技能 → 创建Hero
        /// </summary>
        public void ExecutePromote()
        {
            if (_selectedVeteran == null) return;
            var record = _selectedVeteran.Record;
            if (record == null || record.IsPromoted || !record.IsAlive)
            {
                InformationManager.DisplayMessage(new InformationMessage("该士兵无法晋升"));
                return;
            }
            // 已开放：炮灰(战功<1000)也可晋升，晋升后为0级侍从(不能带队)，攒到1000战功升1级方可带队
            if (record.LocationId != MeritDataManager.PlayerPartyLocation)
            {
                InformationManager.DisplayMessage(new InformationMessage("只有玩家部队中的老兵才能晋升，请先取出到部队"));
                return;
            }

            try
            {
                string currentName = record.CustomName ?? "";
                // ⭐⭐ 2026-10-03 修（维护者报：「晋升侍从过程中写称号的面板里面的自由熟练度没有对齐我们之前的修改」）：
                //   这里原来显示的是 `record.TotalKills + record.ServiceDays`（**最旧的旧口径**：击杀 + 服役天数），
                //   而实际发放走 `MeritPromotionReward.FreeProficiency(战功)`（= **战功 × MCM 系数**，默认 1:1）
                //   ⇒ **面板显示与真实到手对不上**（零报错，只有玩家能看出来）。
                //   ⇒ 现在统一走**唯一真源**，与 `OnEquipmentConfirmed` / `SquirePromotionService` 完全同一处算法。
                int freeProficiencyPreview = MeritPromotionReward.FreeProficiency(record.MeritScore);
                var inquiryData = new TextInquiryData(
                    titleText: "晋升为侍从",
                    text: string.Format("输入侍从称号（击杀:{0} 服役:{1}天 自由熟练度:{2}）",
                        record.TotalKills, record.ServiceDays, freeProficiencyPreview),
                    isAffirmativeOptionShown: true,
                    isNegativeOptionShown: true,
                    affirmativeText: "晋升",
                    negativeText: "取消",
                    affirmativeAction: new Action<string>(OnPromoteNameConfirmed),
                    negativeAction: null,
                    shouldInputBeObfuscated: false,
                    textCondition: new Func<string, Tuple<bool, string>>(s =>
                        s != null && s.Length <= 20
                            ? new Tuple<bool, string>(true, "")
                            : new Tuple<bool, string>(false, "称号不能超过20个字符")),
                    soundEventPath: "",
                    defaultInputText: currentName
                );
                InformationManager.ShowTextInquiry(inquiryData, false, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("ExecutePromote异常", ex);
            }
        }

        /// <summary>
        /// 晋升命名确认回调 → 打开装备选择面板
        /// </summary>
        private void OnPromoteNameConfirmed(string prefix)
        {
            if (_selectedVeteran == null) return;
            var record = _selectedVeteran.Record;
            if (record == null) return;

            try
            {
                MeritDebug.Log("晋升", string.Format("用户确认晋升: 前缀={0}, 老兵={1}", prefix, record.TroopId));
                _pendingPrefix = prefix;
                _pendingSuffix = null;
                _pendingEquipmentCode = null;

                // 查找兵种模板，获取文化和性别
                var troopChar = SquirePromotionService.FindTroopTemplate(record.TroopId);
                // 文化取不到就留空 —— NameLibrary 会走 Outlaw 兜底，不要硬塞 empire
                string cultureId = troopChar?.Culture?.StringId ?? "";
                bool isFemale = NameLibrary.DetermineGender(troopChar);

                // 打开后缀命名面板（晋升流程第2步）
                SurnamePanel.OnConfirmCallback = OnSurnameConfirmed;
                SurnamePanel.OnCancelCallback = OnPromotionCancelled;
                SurnamePanel.Open(prefix, cultureId, isFemale, record.GivenName);
                MeritDebug.Log("晋升", string.Format("后缀面板已打开: 文化={0}, 性别={1}", cultureId, isFemale ? "女" : "男"));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("OnPromoteNameConfirmed异常", ex);
                InformationManager.DisplayMessage(new InformationMessage("晋升异常：" + ex.Message));
            }
        }

        /// <summary>
        /// 后缀命名确认 → 打开装备选择面板
        /// </summary>
        private void OnSurnameConfirmed(string surname)
        {
            if (_selectedVeteran == null) return;
            var record = _selectedVeteran.Record;
            if (record == null) return;

            try
            {
                _pendingSuffix = surname;
                MeritDebug.Log("晋升", string.Format("后缀确认: {0}", surname));

                // 查找兵种模板，打开装备选择面板
                var troopChar = SquirePromotionService.FindTroopTemplate(record.TroopId);
                if (troopChar != null)
                {
                    EquipmentPanel.OnConfirmCallback = OnEquipmentConfirmed;
                    EquipmentPanel.OnCancelCallback = OnPromotionCancelled;
                    EquipmentPanel.Open(troopChar);
                    MeritDebug.Log("晋升", "装备面板已打开");
                }
                else
                {
                    MeritDebug.Log("晋升", "找不到兵种模板，跳过装备选择直接进入熟练度分配");
                    OnEquipmentConfirmed(null);
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("OnSurnameConfirmed异常", ex);
            }
        }

        /// <summary>
        /// 装备选择确认 → 打开熟练度分配面板
        /// </summary>
        private void OnEquipmentConfirmed(string equipmentCode)
        {
            if (_selectedVeteran == null) return;
            var record = _selectedVeteran.Record;
            if (record == null) return;

            _pendingEquipmentCode = equipmentCode;
            // ⭐ 自由熟练度走**唯一真源** `MeritPromotionReward`（= **战功 × MCM 系数**，默认 1:1；别在这里另写一遍公式）
            //   ⚠️ 2026-10-03 订正注释：旧注释写的是"战功 / 阈值"，那是**除法年代**的说法，早已改成乘法。
            int freeProficiency = MeritPromotionReward.FreeProficiency(record.MeritScore);
            string troopName = record.DisplayName ?? _selectedVeteran.Character?.Name?.ToString() ?? record.TroopId;

            MeritDebug.Log("晋升", string.Format("装备确认: code={0}, 自由熟练度={1}", 
                equipmentCode != null ? equipmentCode.Substring(0, System.Math.Min(20, equipmentCode.Length)) + "..." : "null", freeProficiency));

            // 构建兵种基础熟练度字典
            var baseProficiencies = new Dictionary<string, int>();
            var vetChar = _selectedVeteran.Character;
            if (vetChar != null)
            {
                try
                {
                    var allSkills = new System.Collections.Generic.List<TaleWorlds.Core.SkillObject>();
                    try {
                        var om = TaleWorlds.Core.Game.Current?.ObjectManager;
                        if (om != null) {
                            var method = om.GetType().GetMethod("GetObjectTypeList");
                            if (method != null) {
                                var generic = method.MakeGenericMethod(typeof(TaleWorlds.Core.SkillObject));
                                var list = generic.Invoke(om, null) as System.Collections.Generic.IEnumerable<TaleWorlds.Core.SkillObject>;
                                if (list != null) allSkills.AddRange(list);
                            }
                        }
                    } catch { }
                    if (allSkills != null)
                    {
                        foreach (var s in allSkills)
                        {
                            try { baseProficiencies[s.StringId] = vetChar.GetSkillValue(s); } catch { }
                        }
                    }
                    // 调试：输出前5个技能的基础熟练度
                    int dbgCount = 0;
                    foreach (var kv in baseProficiencies)
                    {
                        if (dbgCount >= 5) break;
                        MeritDebug.Log("熟练度面板", string.Format("  基础熟练度 {0}: {1}", kv.Key, kv.Value));
                        dbgCount++;
                    }
                    MeritDebug.Log("熟练度面板", string.Format("  共{0}个技能有基础熟练度数据", baseProficiencies.Count));
                }
                catch (Exception ex) { MeritDebug.Log("熟练度面板", "读取基础熟练度异常: " + ex.Message); }

                // 非三维技能随机士兵底子（只生成一次：面板显示 + 随晋升下传，保证所见即所得）
                _pendingRandomBase = SquirePromotionService.BuildRandomBaseProficiency(vetChar, record);
                if (_pendingRandomBase != null)
                {
                    foreach (var rb in _pendingRandomBase)
                    {
                        int exist;
                        bool has = baseProficiencies.TryGetValue(rb.Key, out exist);
                        if (rb.Value > 0 && (!has || exist <= 0))
                            baseProficiencies[rb.Key] = rb.Value;
                    }
                }
            }

            ProficiencyPanel.OnConfirmCallback = OnProficiencyConfirmed;
            ProficiencyPanel.OnCancelCallback = OnPromotionCancelled;
            ProficiencyPanel.Open(freeProficiency, troopName, baseProficiencies);
        }

        /// <summary>
        /// 熟练度分配确认 → 创建侍从
        /// </summary>
        private void OnProficiencyConfirmed(Dictionary<string, int> allocations)
        {
            if (_selectedVeteran == null) return;
            var record = _selectedVeteran.Record;
            if (record == null) return;
            _pendingAllocations = allocations;

            // 三选一身份弹窗（系统单选列表，跨版本稳定）
            var elements = new List<InquiryElement>
            {
                new InquiryElement("squire", "侍从 —— 私兵亲卫，由你一手培养，积累战功后可独立带队", null),
                new InquiryElement("lord", "领主 —— 家族封臣，交还原生逻辑自行发展", null),
                new InquiryElement("companion", "同伴 —— 原生同伴，占用同伴上限", null),
            };
            string baseName = record.DisplayName ?? (GetCharacterObject(record.TroopId)?.Name?.ToString() ?? record.TroopId);
            var data = new MultiSelectionInquiryData(
                titleText: "选择追随身份",
                descriptionText: string.Format("{0} 将以何种身份追随你？侍从走本Mod亲卫体系；领主/同伴交还原生，本Mod不再接管。", baseName),
                inquiryElements: elements,
                isExitShown: true,
                minSelectableOptionCount: 1,
                maxSelectableOptionCount: 1,
                affirmativeText: "确定",
                negativeText: "取消",
                affirmativeAction: new Action<List<InquiryElement>>(chosen =>
                {
                    if (chosen != null && chosen.Count > 0 && chosen[0].Identifier is string id)
                    {
                        var ident = id == "lord" ? SquireManager.PromoteIdentity.Lord
                                  : id == "companion" ? SquireManager.PromoteIdentity.Companion
                                  : SquireManager.PromoteIdentity.Squire;
                        DoPromoteWithIdentity(ident);
                    }
                }),
                negativeAction: null,
                soundEventPath: "",
                isSeachAvailable: false);
            MBInformationManager.ShowMultiSelectionInquiry(data, false);
        }

        /// <summary>身份选定后真正执行建立</summary>
        private void DoPromoteWithIdentity(SquireManager.PromoteIdentity identity)
        {
            if (_selectedVeteran == null) return;
            var record = _selectedVeteran.Record;
            if (record == null) return;

            try
            {
                var hero = SquirePromotionService.PromoteVeteran(
                    record, _pendingPrefix, _pendingSuffix, _pendingAllocations, _pendingEquipmentCode, identity, _pendingRandomBase);
                string identityName = SquireManager.GetIdentityName(identity);

                if (hero != null)
                {
                    InformationManager.DisplayMessage(new InformationMessage(
                        string.Format("{0} 已晋升为{1}！", hero.Name, identityName)));
                    _selectedVeteran = null;
                    MeritPanelManager.Close();
                    PartyScreenClosePatch.ForceClosePartyPresentation(false, false);

                    if (identity == SquireManager.PromoteIdentity.Squire)
                    {
                        // 侍从：走感谢对话链（关面板->开侍从感谢对话，失败由OnTick紧急通道重试）
                        MeritDebug.Log("晋升", "侍从身份，启动感谢对话流程");
                        SquirePromotionService.SetPendingThanksHero(hero);
                        SquireFollowBehavior.TriggerPromotionThanksUrgent();
                        if (!SquireReportOpener.TryOpenConversationWithHeroInParty(hero))
                            MeritDebug.Log("晋升", "立即开对话失败，交由OnTick重试");
                        else { SquirePromotionService.ConsumePendingThanksHero(); MeritDebug.Log("晋升", "立即开对话成功"); }
                    }
                    else
                    {
                        // 领主/同伴：不进侍从体系，仅一句通用问候
                        MeritDebug.Log("晋升", identityName + "身份，通用问候，不接管");
                        InformationManager.DisplayMessage(new InformationMessage(
                            string.Format("{0}：老大，承蒙提拔为{1}，我必不负您！", hero.Name, identityName)));
                    }
                }
                else
                {
                    InformationManager.DisplayMessage(new InformationMessage("晋升失败，请查看日志"));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("DoPromoteWithIdentity异常", ex);
                InformationManager.DisplayMessage(new InformationMessage("晋升异常：" + ex.Message));
            }
            finally
            {
                _pendingPrefix = null;
                _pendingSuffix = null;
                _pendingEquipmentCode = null;
                _pendingAllocations = null;
                _pendingRandomBase = null;
            }
        }

        /// <summary>
        /// 晋升流程取消
        /// </summary>
        private void OnPromotionCancelled()
        {
            _pendingPrefix = null;
            _pendingEquipmentCode = null;
            MeritDebug.Log("晋升", "用户取消晋升流程");
        }

        /// <summary>
        /// 【修改头衔】按钮（2026-10-05 维护者要求：要一个和「查看履历」一样的按钮，用来改士兵的头衔）。
        /// ⚠️ 与下面的「授予头衔」**分工不同**：那个是"授勋 + 命名"一条龙的旧流程（本轮**一字未动**）；
        ///    这个只管**改头衔** —— 9 种任选 / 撤销 / 顺带改「普通头衔」的名字，选中即生效、**不强制命名**。
        /// ⚠️ 判据与写入全在 `MeritTitlePickerUI`（两个面板共用）→ `MeritTitleService`（唯一写入口）。
        /// ⚠️ 已晋升为侍从的档案归「侍从档案」面板管 ⇒ 这里传 `allowPromoted: false` 挡住。
        /// </summary>
        public void ExecuteChangeTitle()
        {
            try
            {
                if (_selectedVeteran == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("先选一位老兵"));
                    return;
                }
                var record = _selectedVeteran.Record;
                if (record == null)
                {
                    MeritModSubModule.LogInfo("[头衔] 修改头衔：选中项没有档案 ⇒ 忽略");
                    return;
                }
                MeritTitlePickerUI.Show(record, false, () =>
                {
                    _selectedVeteran.RefreshFromRecord();
                    RefreshListsKeepingSelection(record);
                });
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("士兵功勋：修改头衔入口异常", ex);
            }
        }

        /// <summary>
        /// 授勋（底部「授予头衔」按钮）—— **2026-09-27 维护者改成"两条路"**：
        /// ⓪ 先问给哪一类：**战功头衔**（= 9 个有战场效果的种类，占「2 × 家族等级」名额，名字前常显【头衔】直到撤销/阵亡）
        ///    还是 **普通头衔**（= 玩家自己起的名字，没有战场效果、**不占名额**）；
        /// ① 战功头衔 → 选种类（含「撤销头衔」）→ 再命名（可留空 = 只清称号）；
        /// ② 普通头衔 → 直接进命名，**完全不碰 `TitleKindId`、也不检查名额**。
        ///
        /// ⚠️ 为什么用原生弹窗而不是自建面板：`MBInformationManager.ShowMultiSelectionInquiry` **零面板改动**、v1.3.15/v1.4 都有，
        ///   而且原生自己就这么用（`AlleyHelper` / `PrisonBreakCampaignBehavior`）。
        /// ⚠️ 名字留空 = **只清掉称号、头衔种类保留**（与原「留空清除」的语义一致）。
        /// </summary>
        public void ExecuteRename()
        {
            if (_selectedVeteran == null) return;
            var record = _selectedVeteran.Record;
            if (record == null || record.IsPromoted || !record.IsAlive)
            {
                InformationManager.DisplayMessage(new InformationMessage("已晋升或阵亡的老兵无法授予头衔"));
                return;
            }

            try
            {
                string who = MeritTitleService.DescribeVeteran(record);
                var elements = new List<InquiryElement>();
                elements.Add(new InquiryElement("kind", "战功头衔",
                    null, true, string.Format(
                        "有战场效果的种类（共 {0} 类，随战功分档加强），占「2 × 家族等级」的名额；授予后会一直显示在他名字前面，直到撤销或阵亡",
                        MeritTitleData.All.Count)));
                elements.Add(new InquiryElement("plain", "普通头衔",
                    null, true, "只是给他起个名字（原来的「称号」）：没有任何战场效果，也不占名额"));

                var data = new MultiSelectionInquiryData(
                    titleText: "授予头衔",
                    descriptionText: string.Format("给 {0} 授予哪一类头衔？", who),
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "下一步",
                    negativeText: "取消",
                    affirmativeAction: new Action<List<InquiryElement>>(OnTitleTypeChosen),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);

                MBInformationManager.ShowMultiSelectionInquiry(data, pauseGameActiveState: true, prioritize: false);
                MeritDebug.Log("头衔", string.Format("[头衔] 授勋第 0 步：为 {0} 打开「战功头衔 / 普通头衔」二选一", who));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("ExecuteRename异常", ex);
            }
        }

        /// <summary>授勋第 0 步回调：identifier = `"kind"` ⇒ 战功头衔；其余（`"plain"`）⇒ 普通头衔</summary>
        private void OnTitleTypeChosen(List<InquiryElement> chosen)
        {
            try
            {
                if (chosen == null || chosen.Count == 0 || _selectedVeteran == null) return;
                string pick = chosen[0].Identifier as string;
                if (pick == "kind")
                {
                    OpenTitleKindPicker();
                    return;
                }
                // 普通头衔：只改名 —— 不碰种类、不查名额（维护者 2026-09-27 定：普通头衔不占名额）
                MeritDebug.Log("头衔", string.Format("[头衔] 授勋：{0} 走「普通头衔」（只起名：无战场效果、不占名额）",
                    MeritTitleService.DescribeVeteran(_selectedVeteran.Record)));
                OpenNamePrompt(null, false, true);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("OnTitleTypeChosen异常", ex);
            }
        }

        /// <summary>战功头衔这条路：先查名额，再选种类（含「撤销头衔」）</summary>
        private void OpenTitleKindPicker()
        {
            var record = _selectedVeteran != null ? _selectedVeteran.Record : null;
            if (record == null) return;

            // ⭐ 名额（维护者 2026-09-26 拍板）：**上限 = 2 × 家族等级**（在役老兵 + 继承头衔的侍从都占）。
            //    只对"还没头衔的"卡（换/重授不额外占名额）；满额**只挡新增**，已授的一个都不撤。
            //    ⚠️ 2026-09-27：**只在「战功头衔」这条路上查** —— 「普通头衔」没有效果，不占名额。
            if (string.IsNullOrEmpty(record.TitleKindId))
            {
                int cap = MeritTitleService.GetTitleCap();
                int used = MeritTitleService.CountTitledActive();
                if (used >= cap)
                {
                    InformationManager.DisplayMessage(new InformationMessage(string.Format(
                        "战功头衔名额已满：家族等级 {0} ⇒ 上限 {1} 个，现在已有 {2} 个（含继承头衔的侍从；阵亡的不占名额）。想只给他起个名字的话，请选「普通头衔」（不占名额）。",
                        MeritTitleService.GetClanTier(), cap, used)));
                    MeritDebug.Log("头衔", string.Format("[头衔] 授勋被挡（名额已满）：上限 {0}、已授 {1}", cap, used));
                    return;
                }
            }

            try
            {
                // 选种类：`MeritTitleData.All` 全部种类（当前 9 个）+ 一个「撤销头衔」（不给任何效果，名字保留）
                var elements = new List<InquiryElement>();
                for (int i = 0; i < MeritTitleData.All.Count; i++)
                {
                    MeritTitleKind kind = MeritTitleData.All[i];
                    string hint = kind.Description;
                    if (record.TitleKindId == kind.Id) hint = "【当前头衔】" + hint;
                    elements.Add(new InquiryElement(kind, kind.Name, null, true, hint));
                }
                elements.Add(new InquiryElement(null, "撤销头衔",
                    null, true, "清掉这个兵的战功头衔（战场上不再给同一编队的友军加成、名字前的【头衔】也会去掉），已经起的名字保留"));

                string who = MeritTitleService.DescribeVeteran(record);
                var data = new MultiSelectionInquiryData(
                    titleText: "授予战功头衔",
                    descriptionText: string.Format("给 {0} 选择头衔种类（下一步再命名）。\n头衔决定效果：多数给同一编队的友军加成，标着「本人独享」的那几种只加他自己。", who),
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "下一步：命名",
                    negativeText: "取消",
                    affirmativeAction: new Action<List<InquiryElement>>(OnTitleKindChosen),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);

                MBInformationManager.ShowMultiSelectionInquiry(data, pauseGameActiveState: true, prioritize: false);
                MeritDebug.Log("头衔", string.Format("[头衔] 授勋第 1 步：为 {0} 打开头衔种类选择（{1} 类 + 撤销）",
                    who, MeritTitleData.All.Count));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("OpenTitleKindPicker异常", ex);
            }
        }

        /// <summary>授勋第 1 步回调：选定种类 → 进命名（identifier 为 null = 选的是「撤销头衔」）</summary>
        private void OnTitleKindChosen(List<InquiryElement> chosen)
        {
            if (chosen == null || chosen.Count == 0 || _selectedVeteran == null) return;
            OpenNamePrompt(chosen[0].Identifier as MeritTitleKind, true, false);
        }

        /// <summary>
        /// 命名弹窗 —— **两条路共用**（战功头衔 / 普通头衔）。
        /// `kindChosen=true` ⇒ 战功头衔这条路（`OnRenameDone` 里落实种类）；`plain=true` ⇒ 普通头衔（只改名）。
        /// ⚠️ `kindChosen` 必须与"有没有选过"分开传：玩家在种类列表里选的可能正是「撤销头衔」（identifier 为 null）。
        /// </summary>
        private void OpenNamePrompt(MeritTitleKind kind, bool kindChosen, bool plain)
        {
            try
            {
                if (_selectedVeteran == null) return;
                _pendingTitleKind = kind;
                _titleKindChosen = kindChosen;

                string currentName = _selectedVeteran.Record != null ? (_selectedVeteran.Record.CustomName ?? "") : "";
                string titleHint = plain
                    ? "普通头衔（只是名字：无战场效果、不占名额）"
                    : (kind != null ? kind.Name : "撤销头衔");
                var inquiryData = new TaleWorlds.Library.TextInquiryData(
                    titleText: plain ? "给他起个名字" : "给这位老兵命名",
                    text: string.Format("{0}\n输入他的名字（留空 = 只清除称号{1}）",
                        titleHint, plain ? "" : "，头衔保留"),
                    isAffirmativeOptionShown: true,
                    isNegativeOptionShown: true,
                    affirmativeText: "确定",
                    negativeText: "取消",
                    affirmativeAction: new Action<string>(OnRenameDone),
                    negativeAction: null,
                    shouldInputBeObfuscated: false,
                    textCondition: new Func<string, Tuple<bool, string>>(s =>
                        s != null && s.Length <= 20
                            ? new Tuple<bool, string>(true, "")
                            : new Tuple<bool, string>(false, "名字不能超过20个字符")),
                    soundEventPath: "",
                    defaultInputText: currentName
                );
                TaleWorlds.Library.InformationManager.ShowTextInquiry(inquiryData, false, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("OpenNamePrompt异常", ex);
            }
        }

        private void OnRenameDone(string newName)
        {
            try
            {
                if (_selectedVeteran == null) return;
                var record = _selectedVeteran.Record;
                if (record == null) return;

                // 空字符串或纯空格视为清除称号
                string trimmed = newName?.Trim();
                bool newEmpty = string.IsNullOrEmpty(trimmed);
                string oldName = record.CustomName;
                MeritTitleKind kind = _pendingTitleKind;
                bool kindChosen = _titleKindChosen;
                _pendingTitleKind = null;
                _titleKindChosen = false;

                // ① 先落实头衔种类（kindChosen 且 kind == null ⇒ 玩家选的是「撤销头衔」）
                bool titleChanged = false;
                if (kindChosen)
                {
                    if (kind == null)
                    {
                        titleChanged = MeritTitleService.Revoke(record);
                    }
                    else
                    {
                        titleChanged = record.TitleKindId != kind.Id;
                        MeritTitleService.Grant(record, kind);
                    }
                }

                // ② 再落实名字（空 = 清除称号，与旧语义一致）
                bool oldEmpty = string.IsNullOrEmpty(oldName);
                bool nameChanged = !(oldEmpty == newEmpty && (oldEmpty || oldName == trimmed));
                if (nameChanged)
                {
                    record.CustomName = newEmpty ? null : trimmed;
                    record.IsNamed = !newEmpty;
                    // ⚠️ 必须同步到侍从记录：`SquireInfo.CustomPrefix` 才是「称号」的权威源，
                    //    不同步的话两处各说各话（英灵快照会取到过期的称号）
                    SyncSquirePrefix(record, newEmpty ? null : trimmed);
                }

                if (!titleChanged && !nameChanged)
                {
                    MeritDebug.Log("头衔", string.Format("[头衔] 授勋：{0} 没有任何变化，跳过", MeritTitleService.DescribeVeteran(record)));
                    return;
                }

                _selectedVeteran.RefreshFromRecord();

                // ⭐ 分栏可能变了（授衔 ⇒ 从「在役士兵」搬进「百战精锐」；撤销 ⇒ 搬回去）
                //    ⇒ 立刻重刷两栏并把选中项保持在这条档案上（否则要关掉面板重开才看得到搬家）
                RefreshListsKeepingSelection(record);

                // ③ 履历（只在"真的给了名字"时追加，与旧行为一致）
                if (!newEmpty)
                {
                    string playerName = TaleWorlds.CampaignSystem.Hero.MainHero?.Name?.ToString() ?? "玩家";
                    int day = MeritDataManager.GetCurrentDay();
                    var entry = VeteranHistoryEntry.CreateNaming(day, playerName, trimmed,
                        kind != null ? kind.Name : null);
                    record.AddHistory(entry);
                }

                // ④ 给玩家一句说清结果的提示（与日志同一句话，避免两处口径不一）
                string resultText;
                if (!kindChosen)
                {
                    resultText = string.Format("{0}（只改了名字，头衔未变）", MeritTitleService.DescribeVeteran(record));
                }
                else if (kind != null)
                {
                    resultText = MeritTitleService.DescribeGrant(record, kind, trimmed);
                }
                else
                {
                    resultText = string.Format("{0}（头衔已撤销、名字保留）", MeritTitleService.DescribeVeteran(record));
                }
                InformationManager.DisplayMessage(new InformationMessage("已授勋：" + resultText));

                MeritDebug.Log("头衔", string.Format("[头衔] 授勋完成：{0}｜头衔{1}、名字{2}",
                    resultText,
                    !kindChosen ? "未变" : (kind != null ? "设为「" + kind.Name + "」" : "已撤销"),
                    newEmpty ? "清空" : "设为「" + trimmed + "」"));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("OnRenameDone异常", ex);
            }
        }

        /// <summary>
        /// 显示老兵履历（兼容旧调用）
        /// </summary>
        public void ShowVeteranHistory(VeteranItemVM veteran)
        {
            History?.Show(veteran);
        }

        public void ExecuteClose()
        {
            MeritPanelManager.Close();
        }

        /// <summary>
        /// 通过StringId获取CharacterObject
        /// </summary>
        /// <summary>
        /// 把称号同步进侍从记录（`SquireInfo.CustomPrefix` 是称号的**唯一权威源**，
        /// 英灵快照、侍从面板都从它取）。未晋升的士兵没有侍从记录，直接跳过。
        /// </summary>
        internal static void SyncSquirePrefix(VeteranRecord record, string newPrefix)
        {
            try
            {
                if (record == null || string.IsNullOrEmpty(record.BoundHeroStringId)) return;

                var info = SquireManager.Squires.Find(s => s != null && s.HeroStringId == record.BoundHeroStringId);
                if (info == null) return;

                info.CustomPrefix = newPrefix ?? "";
                MeritDebug.Log("重命名", string.Format("称号已同步到侍从记录：「{0}」", info.CustomPrefix));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SyncSquirePrefix异常", ex);
            }
        }

        private static CharacterObject GetCharacterObject(string troopId)
        {
            if (string.IsNullOrEmpty(troopId)) return null;
            try
            {
                return Game.Current?.ObjectManager?.GetObject<CharacterObject>(troopId);
            }
            catch
            {
                return null;
            }
        }

        public override void OnFinalize()
        {
            if (Current == this) Current = null;
        }
    }
}
