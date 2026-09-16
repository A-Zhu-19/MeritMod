using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encyclopedia.Pages;
using TaleWorlds.Core;
using TaleWorlds.Library;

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
        private readonly SquireInfo _info;
        private readonly string _heroId;
        private readonly string _heroName;

        /// <summary>面板存活期间的权威数据（每次改动都同步回 Store）</summary>
        private List<KeyValuePair<string, int>> _prefs = new List<KeyValuePair<string, int>>();

        /// <summary>
        /// 右栏**已展开**的文化组（存文化 StringId）。文化列表本身是动态取的（见 SquireRecruitTroopPool），
        /// 这里只记状态：**不在集合里 = 折叠** ⇒ 首次打开时只把「该侍从所属文化」那一组放进去，
        /// 其余全默认折叠，免得一进面板就被几百行淹没。**不接档**（面板每次打开重建 VM，状态随之重置）。
        /// </summary>
        private readonly HashSet<string> _expandedGroups = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>默认展开状态是否已定过一次（只在首次 Refresh 决定「默认展开哪一组」）</summary>
        private bool _defaultExpandApplied;

        private MBBindingList<SquireRecruitPrefItemVM> _configuredRows = new MBBindingList<SquireRecruitPrefItemVM>();
        private MBBindingList<SquireRecruitPrefItemVM> _availableRows = new MBBindingList<SquireRecruitPrefItemVM>();
        private string _summaryText = "";
        private string _squireNameText = "";
        private string _hintText = "";
        private SquireRecruitPrefItemVM _selectedConfigured;

        public SquireRecruitPrefPanelVM(SquireInfo info)
        {
            _info = info;
            _heroId = info != null ? (info.HeroStringId ?? "") : "";
            _heroName = ResolveHeroName(info);
            _prefs = SquireRecruitPrefStore.Get(_heroId);
            Refresh();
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

        [DataSourceProperty] public bool HasSelectedConfigured { get { return _selectedConfigured != null; } }

        /// <summary>重建左右两栏（任何增删改权重之后调一次）</summary>
        public void Refresh()
        {
            try
            {
                int totalWeight = 0;
                for (int i = 0; i < _prefs.Count; i++) totalWeight += _prefs[i].Value;

                SummaryText = string.Format("已设置 {0} 种 · 权重合计 {1}", _prefs.Count, totalWeight);
                SquireNameText = BuildSquireLine();
                HintText = "点右栏的文化组头可展开或折叠；点兵种即加入左栏；选中左栏一行后可调整权重或移除。权重是相对值，不必凑成 100。";

                _configuredRows.Clear();
                _availableRows.Clear();
                _selectedConfigured = null;

                // ── 左栏：已设置（顺序 = 玩家加入的顺序） ──
                var chosen = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < _prefs.Count; i++)
                {
                    string id = _prefs[i].Key;
                    chosen.Add(id);
                    _configuredRows.Add(new SquireRecruitPrefItemVM(this, id, ResolveTroopName(id),
                        string.Format("权重 {0}", _prefs[i].Value), null, false));
                }

                // ── 右栏：可加入（= **全大陆**正规军，**按文化分组 + 组头可折叠**；见 SquireRecruitTroopPool 说明） ──
                SquireRecruitTroopPool.Pool candidatePool = SquireRecruitTroopPool.BuildPool(_info);

                // 默认展开状态只在首次定一次：优先「该侍从所属文化」；它一个正规军都没有时退而展开第一组
                if (!_defaultExpandApplied && candidatePool.Groups.Count > 0)
                {
                    _defaultExpandApplied = true;
                    string target = candidatePool.OwnCultureId;
                    bool found = false;
                    for (int i = 0; i < candidatePool.Groups.Count; i++)
                        if (candidatePool.Groups[i].CultureId == target) { found = true; break; }
                    if (!found) target = candidatePool.Groups[0].CultureId;
                    if (!string.IsNullOrEmpty(target)) _expandedGroups.Add(target);
                }

                for (int gi = 0; gi < candidatePool.Groups.Count; gi++)
                {
                    SquireRecruitTroopPool.TroopGroup g = candidatePool.Groups[gi];
                    if (g == null || string.IsNullOrEmpty(g.CultureId)) continue;
                    bool expanded = _expandedGroups.Contains(g.CultureId);

                    // 组头只数「还没被加进左栏」的兵种 —— 与展开后真正看到的行数一致，不会对不上
                    int visible = 0;
                    for (int i = 0; i < g.Troops.Count; i++)
                    {
                        SquireRecruitTroopPool.Candidate c = g.Troops[i];
                        if (c != null && !chosen.Contains(c.Id)) visible++;
                    }
                    if (visible <= 0) continue;         // 该组兵种已全在左栏：整组（含组头）不再占位

                    // 组头行：**复用兵种行同一个 ItemTemplate**（ButtonWidget + Popup.SelectionElement.Tuple），
                    // 所以 Prefab 一行都不用改；`[-]/[+]` 用纯 ASCII，不赌字体有没有几何箭头字形。
                    _availableRows.Add(new SquireRecruitPrefItemVM(this, g.CultureId,
                        string.Format("{0} {1}（{2}）", expanded ? "[-]" : "[+]", g.CultureName, visible),
                        null, expanded ? "点此折叠该组" : "点此展开该组", true, true));

                    if (!expanded) continue;            // ← 折叠 = 该组兵种行**根本不进列表**（不是隐藏）

                    for (int i = 0; i < g.Troops.Count; i++)
                    {
                        SquireRecruitTroopPool.Candidate c = g.Troops[i];
                        if (c == null || chosen.Contains(c.Id)) continue;
                        _availableRows.Add(new SquireRecruitPrefItemVM(this, c.Id, c.Name, null, c.Detail, true));
                    }
                }

                OnPropertyChanged("ConfiguredRows");
                OnPropertyChanged("AvailableRows");
                OnPropertyChanged("HasSelectedConfigured");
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
                if (item == null) return;
                if (!_configuredRows.Contains(item)) return;

                _selectedConfigured = item;
                for (int i = 0; i < _configuredRows.Count; i++)
                    _configuredRows[i].IsSelected = ReferenceEquals(_configuredRows[i], item);
                OnPropertyChanged("HasSelectedConfigured");

                MeritDebug.Log("募兵", string.Format("[募兵] 左栏选中：{0} 的 {1}", _heroName, item.NameText));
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

                MeritDebug.Log("募兵", string.Format("[募兵] 比例调整：{0} 加入 {1}，权重 {2}（现共 {3} 种）",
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
                Commit();

                MeritDebug.Log("募兵", string.Format("[募兵] 比例调整：{0} 移除 {1}（现共 {2} 种）",
                    _heroName, name, _prefs.Count));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPrefPanelVM.ExecuteRemove异常", ex);
            }
        }

        /// <summary>左栏底部按钮：把选中项权重 +1</summary>
        public void ExecuteRaiseWeight() { ChangeWeight(1); }

        /// <summary>左栏底部按钮：把选中项权重 -1</summary>
        public void ExecuteLowerWeight() { ChangeWeight(-1); }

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
                int oldW = -1, newW = -1;
                for (int i = 0; i < _prefs.Count; i++)
                {
                    if (_prefs[i].Key != key) continue;
                    oldW = _prefs[i].Value;
                    newW = SquireRecruitPrefStore.ClampWeight(oldW + delta);
                    if (newW != oldW) _prefs[i] = new KeyValuePair<string, int>(key, newW);
                    break;
                }
                if (oldW < 0) return;

                Commit();
                if (newW != oldW)
                {
                    MeritDebug.Log("募兵", string.Format("[募兵] 比例调整：{0} 的 {1} 权重 {2} 改为 {3}",
                        _heroName, name, oldW, newW));
                }
                else
                {
                    // 已经顶到上下限：给玩家一句答复，否则会以为按钮坏了
                    InformationManager.DisplayMessage(new InformationMessage(string.Format(
                        "{0} 的权重已是{1}。", name, delta > 0 ? "上限" : "下限")));
                }

                SelectByKey(key);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPrefPanelVM.ChangeWeight异常", ex);
            }
        }

        /// <summary>写回 Store + 重建列表</summary>
        private void Commit()
        {
            SquireRecruitPrefStore.Set(_heroId, _prefs);
            Refresh();
        }

        private void SelectByKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            for (int i = 0; i < _configuredRows.Count; i++)
            {
                if (_configuredRows[i].Key != key) continue;
                SelectItem(_configuredRows[i]);
                return;
            }
        }

        public void ExecuteClose()
        {
            // ⚠️ Manager 在 `MeritMod.UI` 命名空间（照抄 MeritIndustryPanelVM 的写法）
            try { MeritMod.UI.SquireRecruitPrefPanelManager.Close(); }
            catch (Exception ex) { MeritModSubModule.LogError("SquireRecruitPrefPanelVM.ExecuteClose异常", ex); }
        }

        /// <summary>顶部第三行：侍从名 + 候选兵种来源（来源要写给玩家看，免得他以为右栏只有本文化）</summary>
        private string BuildSquireLine()
        {
            string culture = SquireRecruitTroopPool.GetCultureName(_info);
            if (string.IsNullOrEmpty(culture)) return string.Format("侍从：{0}", _heroName);
            return string.Format("侍从：{0} · 候选兵种：全大陆正规军，按文化分组（默认展开 {1}）", _heroName, culture);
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
    /// 面板里的一行。**左栏 / 右栏共用**（`IsAvailableRow` 区分）：
    ///   · 左栏行：`NameText` + `WeightText`（权重）
    ///   · 右栏行：`NameText` + `DetailText`（档位 · 文化）
    /// </summary>
    public class SquireRecruitPrefItemVM : ViewModel
    {
        private bool _isSelected;
        private readonly bool _isAvailableRow;
        private readonly bool _isGroupHeader;
        private readonly SquireRecruitPrefPanelVM _owner;

        public SquireRecruitPrefItemVM(SquireRecruitPrefPanelVM owner, string key, string name,
            string weightText, string detailText, bool isAvailableRow, bool isGroupHeader = false)
        {
            _owner = owner;
            _isAvailableRow = isAvailableRow;
            _isGroupHeader = isGroupHeader;
            Key = key ?? "";
            NameText = string.IsNullOrEmpty(name) ? "?" : name;
            WeightText = weightText;
            DetailText = detailText;
        }

        /// <summary>
        /// ⚠️⚠️ **这个方法必须留在行 VM 上** —— Prefab 里 `Command.Click="ExecuteSelect"` 是在
        ///   该行的 DataContext（行 VM）上找方法的。写在根 VM 上时点击会静默失败（有音效、无动作）。
        /// </summary>
        public void ExecuteSelect()
        {
            if (_owner == null) return;
            if (_isGroupHeader) _owner.ToggleGroup(this);          // 组头行 → 折叠 / 展开该文化组
            else if (_isAvailableRow) _owner.AddTroop(this);
            else _owner.SelectItem(this);
        }

        public string Key { get; private set; }

        [DataSourceProperty]
        public string NameText { get; private set; }

        /// <summary>左栏第二行：权重（金色）</summary>
        [DataSourceProperty]
        public string WeightText { get; private set; }

        /// <summary>右栏第二行：档位 · 文化（灰）</summary>
        [DataSourceProperty]
        public string DetailText { get; private set; }

        /// <summary>
        /// 兵种行统一白色；**文化组头行给金色**（与顶部 SummaryText 同色），一眼能分出组头与兵种 ——
        /// 且**不需要改 Prefab**（`@NameColor` 这个绑定本来就在 ItemTemplate 里）。
        /// </summary>
        [DataSourceProperty]
        public string NameColor { get { return _isGroupHeader ? "#FFF0C060" : "#FFFFFFFF"; } }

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
    /// 右栏「可加入的兵种」的来源。
    ///
    /// **最终口径（2026-09-15 定稿）= 与游戏内「百科 · 部队」页一致的正规军**：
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
    /// **第四版（2026-09-16）= 全大陆 + 按文化分组 + 组头可折叠**：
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
                MeritDebug.Log("募兵", string.Format(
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
