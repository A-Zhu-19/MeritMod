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
            try
            {
                var clan = Clan.PlayerClan;
                if (clan?.Settlements != null)
                {
                    foreach (var settlement in clan.Settlements)
                    {
                        if (settlement == null) continue;
                        if (!settlement.IsTown && !settlement.IsCastle) continue;

                        // 注意：Settlement.Party不是驻军，必须用Town.GarrisonParty
                        var garrisonParty = settlement.Town?.GarrisonParty;
                        int garrisonCount = garrisonParty?.MemberRoster?.TotalManCount ?? 0;
                        string name = string.Format("{0}（驻军{1}）",
                            settlement.Name?.ToString() ?? settlement.StringId, garrisonCount);

                        _forceLocationIds.Add(settlement.StringId);
                        forceNames.Add(name);
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritPanelVM.LoadForces异常", ex);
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

                // 右边：老兵（战功>=1000）
                foreach (var vet in allRecords.Where(v => v.IsVeteran))
                {
                    var character = GetCharacterObject(vet.TroopId);
                    if (character != null)
                        Veterans.Add(new VeteranItemVM(vet, character));
                }
                // 左边：炮灰（战功<1000）
                foreach (var vet in allRecords.Where(v => !v.IsVeteran))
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
                var inquiryData = new TextInquiryData(
                    titleText: "晋升为侍从",
                    text: string.Format("输入侍从称号（击杀:{0} 服役:{1}天 自由熟练度:{2}）",
                        record.TotalKills, record.ServiceDays, record.TotalKills + record.ServiceDays),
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
            var settings = MeritModSettings.Instance;
            int freeProficiency = record.ServiceDays * settings.ProficiencyPerServiceDay
                                + record.TotalKills * settings.ProficiencyPerKill;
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

        /// <summary>本次晋升是否已问过头人身份（防止弹窗回调重入时重复弹）</summary>
        private bool _headmanIdentityAsked;

        /// <summary>玩家本次指定的头人身份：true = 贵族</summary>
        private bool _pendingNoble;

        /// <summary>
        /// 模块C：晋升侍从前，先让玩家指定「平民 / 贵族」。
        /// 平民 → 每人 +10% 荣军院生产；贵族 → 军事增益（只有三级荣军院才有贵族栏位）。
        /// 选完再回到 `DoPromoteWithIdentity` 走原流程；取消则复位、下次晋升重新问。
        /// </summary>
        private void AskHeadmanIdentity(SquireManager.PromoteIdentity identity)
        {
            try
            {
                var elements = new List<InquiryElement>
                {
                    new InquiryElement("commoner", "平民（每人 +10% 荣军院生产）", null),
                    new InquiryElement("noble", "贵族（军事增益；三级荣军院才有贵族栏位）", null),
                };
                var data = new MultiSelectionInquiryData(
                    titleText: "指定头人身份",
                    descriptionText: "他将来驻留荣军院时以什么身份当值？\n平民负责生产，贵族负责军事。\n（之后可在荣军院菜单「调整头人身份」里随时改）",
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "确定",
                    negativeText: "取消",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen =>
                    {
                        _pendingNoble = chosen != null && chosen.Count > 0
                            && (chosen[0].Identifier as string) == "noble";
                        _headmanIdentityAsked = false;
                        DoPromoteWithIdentity(identity);   // 回到原流程
                    }),
                    negativeAction: new Action<List<InquiryElement>>(chosen =>
                    {
                        _headmanIdentityAsked = false;     // 取消：复位，下次晋升重新问
                    }),
                    soundEventPath: "",
                    isSeachAvailable: false);
                MBInformationManager.ShowMultiSelectionInquiry(data, false);
            }
            catch (Exception ex)
            {
                // 弹窗失败不能让晋升卡死：按默认（平民）继续
                MeritModSubModule.LogError("AskHeadmanIdentity异常", ex);
                _headmanIdentityAsked = false;
                _pendingNoble = false;
                DoPromoteWithIdentity(identity);
            }
        }

        /// <summary>身份选定后真正执行建立</summary>
        private void DoPromoteWithIdentity(SquireManager.PromoteIdentity identity)
        {
            if (_selectedVeteran == null) return;
            var record = _selectedVeteran.Record;
            if (record == null) return;

            // 模块C：侍从的**头人身份**（平民 / 贵族）在晋升这一步由玩家指定。
            // 只对侍从身份问；领主/同伴不进荣军院体系，无需指定。
            if (identity == SquireManager.PromoteIdentity.Squire && !_headmanIdentityAsked)
            {
                _headmanIdentityAsked = true;   // 防重入：弹窗回调会再次调回本方法
                AskHeadmanIdentity(identity);
                return;
            }
            _headmanIdentityAsked = false;

            try
            {
                var hero = SquirePromotionService.PromoteVeteran(
                    record, _pendingPrefix, _pendingSuffix, _pendingAllocations, _pendingEquipmentCode, identity, _pendingRandomBase);
                string identityName = SquireManager.GetIdentityName(identity);

                if (hero != null)
                {
                    // 模块C：落定玩家刚指定的头人身份（暂存在 _pendingNoble）
                    if (identity == SquireManager.PromoteIdentity.Squire && _pendingNoble)
                    {
                        try
                        {
                            SquireInfo newInfo = SquireManager.GetSquireByHero(hero);
                            if (newInfo != null)
                            {
                                newInfo.IsNobleHeadman = true;
                                MeritDebug.Log("晋升", "已标记为贵族头人: " + hero.StringId);
                            }
                        }
                        catch { }
                    }
                    _pendingNoble = false;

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
        /// 重命名选中老兵（底部"重命名"按钮）
        /// </summary>
        public void ExecuteRename()
        {
            if (_selectedVeteran == null) return;
            var record = _selectedVeteran.Record;
            if (record == null || record.IsPromoted || !record.IsAlive)
            {
                InformationManager.DisplayMessage(new InformationMessage("已晋升或阵亡的老兵无法赐予称号"));
                return;
            }
            try
            {
                string currentName = _selectedVeteran.Record.CustomName ?? "";
                var inquiryData = new TaleWorlds.Library.TextInquiryData(
                    titleText: "赐予称号",
                    text: "输入称号（留空清除）",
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
                MeritModSubModule.LogError("ExecuteRename异常", ex);
            }
        }

        private void OnRenameDone(string newName)
        {
            try
            {
                if (_selectedVeteran == null) return;
                // 空字符串或纯空格视为清除命名
                string trimmed = newName?.Trim();
                string oldName = _selectedVeteran.Record.CustomName;

                // 防止刷屏：新旧名字相同（含都为null/空）时不做任何处理
                bool oldEmpty = string.IsNullOrEmpty(oldName);
                bool newEmpty = string.IsNullOrEmpty(trimmed);
                if (oldEmpty == newEmpty && (oldEmpty || oldName == trimmed))
                {
                    MeritDebug.Log("重命名", string.Format(
                        "老兵{0}名字未变化（{1}），跳过",
                        _selectedVeteran.Record.TroopId, oldName ?? "(无)"));
                    return;
                }

                _selectedVeteran.Record.CustomName = newEmpty ? null : trimmed;
                _selectedVeteran.Record.IsNamed = !newEmpty;
                // ⚠️ 必须同步到侍从记录：`SquireInfo.CustomPrefix` 才是「称号」的权威源，
                //    不同步的话两处各说各话（英灵快照会取到过期的称号）
                SyncSquirePrefix(_selectedVeteran.Record, newEmpty ? null : trimmed);
                _selectedVeteran.RefreshFromRecord();

                // 仅在设置了新名字时记录赐名履历（清除命名不记录）
                if (!newEmpty)
                {
                    string playerName = TaleWorlds.CampaignSystem.Hero.MainHero?.Name?.ToString() ?? "玩家";
                    int day = MeritDataManager.GetCurrentDay();
                    var entry = VeteranHistoryEntry.CreateNaming(day, playerName, trimmed);
                    _selectedVeteran.Record.AddHistory(entry);
                    MeritDebug.Log("重命名", string.Format(
                        "老兵{0}被{1}赐名「{2}」，履历已追加",
                        _selectedVeteran.Record.TroopId, playerName, trimmed));
                }
                else
                {
                    MeritDebug.Log("重命名", string.Format(
                        "老兵{0}清除命名（原名: {1}）",
                        _selectedVeteran.Record.TroopId, oldName ?? "(无)"));
                }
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
        private static void SyncSquirePrefix(VeteranRecord record, string newPrefix)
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
