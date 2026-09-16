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
                HintText = "点右栏的兵种即可加入；选中左栏一行后可调整权重或移除。权重是相对值，不必凑成 100。";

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

                // ── 右栏：可加入（= 该侍从所属文化的**正规军**，见 SquireRecruitTroopPool 的说明） ──
                List<SquireRecruitTroopPool.Candidate> pool = SquireRecruitTroopPool.GetCultureTroops(_info);
                for (int i = 0; i < pool.Count; i++)
                {
                    SquireRecruitTroopPool.Candidate c = pool[i];
                    if (c == null || chosen.Contains(c.Id)) continue;
                    _availableRows.Add(new SquireRecruitPrefItemVM(this, c.Id, c.Name, null, c.Detail, true));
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

        /// <summary>顶部第三行：侍从名 + 候选兵种来源（来源要写给玩家看，免得他以为右栏是全大陆）</summary>
        private string BuildSquireLine()
        {
            string culture = SquireRecruitTroopPool.GetCultureName(_info);
            if (string.IsNullOrEmpty(culture)) return string.Format("侍从：{0}", _heroName);
            return string.Format("侍从：{0} · 候选兵种：其文化的正规军（{1}）", _heroName, culture);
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
        private readonly SquireRecruitPrefPanelVM _owner;

        public SquireRecruitPrefItemVM(SquireRecruitPrefPanelVM owner, string key, string name,
            string weightText, string detailText, bool isAvailableRow)
        {
            _owner = owner;
            _isAvailableRow = isAvailableRow;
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
            if (_isAvailableRow) _owner.AddTroop(this);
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

        /// <summary>两种行都是统一白色；留这个绑定是为了 Prefab 与荣军院面板保持同一套写法</summary>
        [DataSourceProperty]
        public string NameColor { get { return "#FFFFFFFF"; } }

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
    /// **为什么仍是「该侍从所属文化」而不是全大陆**：招募的物理渠道就是文化绑定的 ——
    ///   定居点权贵志愿兵池的本源是 `VolunteerModel.GetBasicVolunteer` 返回的
    ///   `Culture.BasicTroop` / `Culture.EliteBasicTroop`（反编译 `DefaultVolunteerModel.cs:111-118`），
    ///   非本文化的正规军实际上招不到；且全大陆正规军有 150+ 种，右栏会长到没法用。
    ///   ⚠️ 若日后要改成全大陆口径：删掉本方法里的 `tc != culture` 一行即可，其余不用动。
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
        /// <summary>右栏一行</summary>
        public sealed class Candidate
        {
            public string Id;
            public string Name;
            public int Tier;
            public string Detail;    // 「档位 3 · 帝国」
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
        /// 取「该侍从所属文化的**正规军**兵种」
        /// （= 百科 · 部队页口径 ∩ `Occupation.Soldier`，口径来源见类文档）。
        /// **排序**：先按档位升序、再按名字 —— 玩家一般先看最低阶的志愿兵，符合招募直觉。
        /// </summary>
        public static List<Candidate> GetCultureTroops(SquireInfo info)
        {
            var result = new List<Candidate>();
            int skippedMercenary = 0, skippedNonRegular = 0, skippedNotTrackable = 0;
            try
            {
                CultureObject culture = GetSquireCulture(info);
                if (culture == null) return result;

                var all = Campaign.Current?.ObjectManager?.GetObjectTypeList<CharacterObject>();
                if (all == null) return result;

                // 百科「部队」页实例：**只用来复用它的 IsValidEncyclopediaItem**。
                // 每次取池构造一次（构造函数只建过滤器组、不遍历兵种），**不跨存档缓存**（避免残留旧 Culture 引用）。
                DefaultEncyclopediaUnitPage encyclopediaPage = CreateEncyclopediaUnitPage();

                string cultureName = culture.Name != null ? culture.Name.ToString() : "";
                var seen = new HashSet<string>(StringComparer.Ordinal);

                foreach (CharacterObject t in all)
                {
                    if (t == null || t.IsHero) continue;
                    if (string.IsNullOrEmpty(t.StringId)) continue;
                    if (!seen.Add(t.StringId)) continue;                    // GetObjectTypeList 可能返回同 id 多条

                    CultureObject tc = null;
                    try { tc = t.Culture; } catch { }
                    if (tc == null || tc != culture) continue;              // ← 要改全大陆口径就删这一行

                    // ① 与游戏内百科「部队」页同一个判定（挡掉模板兵 / 百科隐藏兵 / 英雄 / 非部队职业）
                    if (!PassesEncyclopediaRule(encyclopediaPage, t)) continue;

                    // ② 只要正规军：Occupation.Soldier。**雇佣兵在这里被明确排除**（维护者的要求）
                    if (!IsRegularArmyTroop(t, out bool isMercenary))
                    {
                        if (isMercenary) skippedMercenary++;
                        else skippedNonRegular++;
                        continue;
                    }

                    // ③ 排除原生任务临时兵 / 剧情兵 / 部队面板不可转移的（复用项目统一入口，零新 API）
                    if (!MeritDataManager.IsTrackableTroop(t)) { skippedNotTrackable++; continue; }

                    int tier = 1;
                    try { tier = t.Tier; } catch { }

                    result.Add(new Candidate
                    {
                        Id = t.StringId,
                        Name = string.IsNullOrEmpty(SafeName(t)) ? t.StringId : SafeName(t),
                        Tier = tier,
                        Detail = string.Format("档位 {0} · {1}", tier, cultureName)
                    });
                }

                result.Sort(delegate (Candidate a, Candidate b)
                {
                    if (a.Tier != b.Tier) return a.Tier.CompareTo(b.Tier);
                    return string.CompareOrdinal(a.Name, b.Name);
                });

                // 开面板才跑一次，打一行汇总即可（**不逐兵种打日志**）
                MeritDebug.Log("募兵", string.Format(
                    "[募兵] 候选兵种池：按百科正规军口径取得 {0} 种（已排除雇佣兵 {1} 种、非正规军 {2} 种、非可追踪 {3} 种 · 文化 {4}）",
                    result.Count, skippedMercenary, skippedNonRegular, skippedNotTrackable, cultureName));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitTroopPool.GetCultureTroops异常", ex);
            }
            return result;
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
