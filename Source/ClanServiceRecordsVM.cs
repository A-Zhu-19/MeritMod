using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>服役记录页的四类人群（顺序 = 标签按钮下标 5/6/7/8 → 0/1/2/3）</summary>
    public enum ServiceGroup
    {
        Soldier = 0,   // 士兵：未晋升的老兵档案
        Squire = 1,    // 侍从：军衔 1~2
        Knight = 2,    // 骑士：军衔 ≥3 且尚未受封
        Vassal = 3,    // 封臣：已受封成附庸家族的人
    }

    /// <summary>
    /// 家族界面「**服役记录**」页子 VM（⭐ 2026-10-18 新批次 T-M1）。
    ///
    /// 设计稿 ⇒ `D:\QQ\侍从家族界面.prototype.html`（8 页签原型）里的 **士兵 / 侍从 / 骑士 / 封臣** 四页。
    /// 原型里这四页走**同一套服役记录视图**（`isServiceTab()` ⇒ `state.tab>=2&&state.tab<=5`），
    /// 只是人群不同 ⇒ 我们**也只用一套列表 + 一套详情**，用 `Group` 区分人群（**零重复实现**）。
    ///
    /// 【人群口径（本类唯一出口）】
    /// · **士兵** = `MeritDataManager.Veterans` 里**未晋升**、活着的档案（`!IsPromoted &amp;&amp; !IsHeroMeritArchive`）；
    /// · **侍从** = `SquireManager.Squires` 里**军衔 1~2**（见习侍从 / 熟练侍从）；
    /// · **骑士** = 军衔 **≥3** 且**尚未受封**（还是你的侍从，没有附庸家族记录）；
    /// · **封臣** = `VassalClanManager.PlayerVassals` 的**始祖 + 家族成员**。
    ///
    /// ⚠️ 与原型字段一一对应：名称/位置/战功/击杀/服役天数/参战/晋升次数/履历。
    /// ⚠️ 不写任何状态（纯读）；排序只影响本页显示。
    /// </summary>
    public class ClanServiceRecordsVM : ViewModel
    {
        private readonly MBBindingList<ServiceRecordItemVM> _rows = new MBBindingList<ServiceRecordItemVM>();
        private ServiceRecordItemVM _currentSelected;
        private bool _isSelected;
        private ServiceGroup _group = ServiceGroup.Soldier;
        private string _sortKey = "name";
        private int _sortDir = 1;   // 1 升序 / -1 降序

        public ClanServiceRecordsVM()
        {
        }

        // ══════════════════════ 绑定属性 ══════════════════════

        /// <summary>本页列表</summary>
        [DataSourceProperty]
        public MBBindingList<ServiceRecordItemVM> Rows
        {
            get { return _rows; }
            set
            {
                if (_rows == value) return;
                OnPropertyChanged(nameof(Rows));
            }
        }

        /// <summary>当前选中行（详情跟随它）</summary>
        [DataSourceProperty]
        public ServiceRecordItemVM CurrentSelected
        {
            get { return _currentSelected; }
            set
            {
                if (_currentSelected == value) return;
                _currentSelected = value;
                OnPropertyChanged(nameof(CurrentSelected));
                OnPropertyChanged(nameof(HasSelection));
                OnPropertyChanged(nameof(DetailText));
            }
        }

        /// <summary>有没有选中</summary>
        [DataSourceProperty]
        public bool HasSelection
        {
            get { return _currentSelected != null; }
        }

        /// <summary>列表为空（显示空状态文案）</summary>
        [DataSourceProperty]
        public bool IsEmpty
        {
            get { return _rows.Count == 0; }
        }

        /// <summary>页可见性 —— 由 `ClanScreenVassalTabPatch` 在切页时改</summary>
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

        /// <summary>标题：`士兵（N）` / `侍从（N）` / …</summary>
        [DataSourceProperty]
        public string TitleText
        {
            get { return string.Format("{0}（{1}）", GroupName(_group), _rows.Count); }
        }

        /// <summary>空状态文案</summary>
        [DataSourceProperty]
        public string EmptyText
        {
            get { return string.Format("尚无{0}记录", GroupName(_group)); }
        }

        /// <summary>详情多行文本（未选中时为空）</summary>
        [DataSourceProperty]
        public string DetailText
        {
            get { return _currentSelected != null ? _currentSelected.BuildDetailText() : ""; }
        }

        // ══════════════════════ 人群 ══════════════════════

        /// <summary>当前人群（0 士兵 / 1 侍从 / 2 骑士 / 3 封臣）</summary>
        public ServiceGroup Group { get { return _group; } }

        /// <summary>人群名（唯一出口，UI 与日志都用它）</summary>
        public static string GroupName(ServiceGroup g)
        {
            switch (g)
            {
                case ServiceGroup.Soldier: return "士兵";
                case ServiceGroup.Squire: return "侍从";
                case ServiceGroup.Knight: return "骑士";
                case ServiceGroup.Vassal: return "封臣";
                default: return "士兵";
            }
        }

        /// <summary>
        /// 切换人群并重载列表。⚠️ **切页的唯一入口**（`ClanScreenVassalTabPatch` 的 index 5~8 都调它）。
        /// 人群没变也照常刷新（界面刚打开时数据要是新的）。
        /// </summary>
        public void SetGroup(ServiceGroup g)
        {
            _group = g;
            Reload();
        }

        /// <summary>按当前人群重载列表（保留排序设置）</summary>
        public void Reload()
        {
            try
            {
                var items = new List<ServiceRecordItemVM>();
                switch (_group)
                {
                    case ServiceGroup.Soldier: CollectSoldiers(items); break;
                    case ServiceGroup.Squire:
                    case ServiceGroup.Knight: CollectSquires(items, _group == ServiceGroup.Knight); break;
                    case ServiceGroup.Vassal: CollectVassals(items); break;
                }

                SortItems(items);

                _rows.Clear();
                for (int i = 0; i < items.Count; i++) _rows.Add(items[i]);

                // 选中态：保留原选中项（按名称找回），否则选第一行
                ServiceRecordItemVM keep = null;
                if (_currentSelected != null)
                {
                    string want = _currentSelected.SortName;
                    for (int i = 0; i < _rows.Count; i++)
                        if (_rows[i].SortName == want) { keep = _rows[i]; break; }
                }
                SetSelectedSilently(keep != null ? keep : (_rows.Count > 0 ? _rows[0] : null));

                OnPropertyChanged(nameof(TitleText));
                OnPropertyChanged(nameof(EmptyText));
                OnPropertyChanged(nameof(IsEmpty));
                OnPropertyChanged(nameof(HasSelection));
            }
            catch (Exception ex)
            {
                MeritDebug.Log("服役记录", "Reload 异常: " + ex.Message);
            }
        }

        /// <summary>点某行（由行 VM 回调进来）</summary>
        public void SelectRecord(ServiceRecordItemVM item)
        {
            SetSelectedSilently(item);
        }

        private void SetSelectedSilently(ServiceRecordItemVM item)
        {
            for (int i = 0; i < _rows.Count; i++)
                _rows[i].IsSelected = (_rows[i] == item);
            CurrentSelected = item;
        }

        /// <summary>点列头排序（`name` / `where`；再点一次反向）</summary>
        public void SortBy(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            if (_sortKey == key) _sortDir = -_sortDir;
            else { _sortKey = key; _sortDir = 1; }
            Reload();
        }

        private void SortItems(List<ServiceRecordItemVM> items)
        {
            try
            {
                items.Sort((a, b) =>
                {
                    string x = _sortKey == "where" ? a.SortWhere : a.SortName;
                    string y = _sortKey == "where" ? b.SortWhere : b.SortName;
                    return string.Compare(x, y, StringComparison.CurrentCulture) * _sortDir;
                });
            }
            catch { }
        }

        // ══════════════════════ 数据装配（唯一出口） ══════════════════════

        /// <summary>士兵 = 未晋升、活着的档案</summary>
        private void CollectSoldiers(List<ServiceRecordItemVM> items)
        {
            try
            {
                List<VeteranRecord> all = MeritDataManager.Veterans;
                if (all == null) return;
                for (int i = 0; i < all.Count; i++)
                {
                    VeteranRecord v = all[i];
                    if (v == null) continue;
                    if (v.IsPromoted) continue;                 // 已晋升的请在侍从/骑士页看
                    if (v.IsHeroMeritArchive) continue;         // 英雄档案不是"士兵"
                    if (!v.IsAlive) continue;                   // 阵亡/遣散不列

                    items.Add(MakeItem(
                        TroopName(v), "在你的部队中", "", v.MeritScore, v.TotalKills,
                        v.ServiceDays, v.BattleCount, v.AchievedRank, HistoryText(v.History)));
                }
            }
            catch (Exception ex) { MeritDebug.Log("服役记录", "士兵装配异常: " + ex.Message); }
        }

        /// <summary>侍从（军衔 1~2）与骑士（军衔 ≥3 且未受封）</summary>
        private void CollectSquires(List<ServiceRecordItemVM> items, bool wantKnight)
        {
            try
            {
                List<SquireInfo> all = SquireManager.Squires;
                if (all == null) return;
                for (int i = 0; i < all.Count; i++)
                {
                    SquireInfo info = all[i];
                    if (info == null || string.IsNullOrEmpty(info.HeroStringId)) continue;
                    Hero h = null;
                    try { h = MeritDataManager.FindBoundHero(info.HeroStringId); } catch { }
                    if (h == null || !h.IsAlive) continue;

                    int rank = SquireRank.GetRank(h);
                    bool isKnight = rank >= 3;
                    if (isKnight != wantKnight) continue;

                    // 已受封成附庸家族的人归「封臣」页，不在「骑士」页重复出现
                    bool hasClan = false;
                    try { hasClan = VassalClanManager.FindByHero(h) != null; } catch { }
                    if (hasClan) continue;

                    VeteranRecord v = FindRecord(info.HeroStringId);
                    items.Add(MakeItem(
                        SafeName(h), HeroWhere(h), SquireRank.GetRankName(rank),
                        v != null ? v.MeritScore : SquireRank.GetSquireMerit(h),
                        v != null ? v.TotalKills : 0,
                        v != null ? v.ServiceDays : info.ServiceDaysAtPromotion,
                        v != null ? v.BattleCount : 0,
                        rank, v != null ? HistoryText(v.History) : ""));
                }
            }
            catch (Exception ex) { MeritDebug.Log("服役记录", "侍从装配异常: " + ex.Message); }
        }

        /// <summary>封臣 = 玩家附庸家族的始祖 + 成员</summary>
        private void CollectVassals(List<ServiceRecordItemVM> items)
        {
            try
            {
                List<VassalClanRecord> list = VassalClanManager.PlayerVassals;
                if (list == null) return;
                var seen = new HashSet<string>();
                for (int i = 0; i < list.Count; i++)
                {
                    VassalClanRecord rec = list[i];
                    if (rec == null || !rec.IsActive) continue;

                    Clan clan = null;
                    try { clan = VassalClanManager.ResolveClan(rec.ClanId); } catch { }
                    string familyName = clan != null && clan.Name != null ? clan.Name.ToString() : rec.ClanNameSnapshot;

                    if (clan == null) continue;
                    foreach (Hero h in clan.Heroes)
                    {
                        if (h == null || !h.IsAlive) continue;
                        if (!seen.Add(h.StringId)) continue;

                        VeteranRecord v = FindRecord(h.StringId);
                        string role = h.IsClanLeader ? "家族领袖" : "家族成员";
                        items.Add(MakeItem(
                            SafeName(h), HeroWhere(h), string.Format("{0} · {1}", familyName, role),
                            v != null ? v.MeritScore : SquireRank.GetSquireMerit(h),
                            v != null ? v.TotalKills : 0,
                            v != null ? v.ServiceDays : 0,
                            v != null ? v.BattleCount : 0,
                            v != null ? v.AchievedRank : 0,
                            v != null ? HistoryText(v.History) : ""));
                    }
                }
            }
            catch (Exception ex) { MeritDebug.Log("服役记录", "封臣装配异常: " + ex.Message); }
        }

        // ══════════════════════ 小工具 ══════════════════════

        private ServiceRecordItemVM MakeItem(string name, string where, string role,
            int merit, int kills, int days, int battles, int promotions, string history)
        {
            ServiceRecordItemVM item = null;
            item = new ServiceRecordItemVM(name, where, role, merit, kills, days, battles, promotions,
                history, it => SelectRecord(it));
            return item;
        }

        /// <summary>按绑定英雄找他的老兵档案（战功/击杀/服役天数的唯一来源）</summary>
        private static VeteranRecord FindRecord(string heroStringId)
        {
            if (string.IsNullOrEmpty(heroStringId)) return null;
            try
            {
                List<VeteranRecord> all = MeritDataManager.Veterans;
                if (all == null) return null;
                for (int i = 0; i < all.Count; i++)
                {
                    VeteranRecord v = all[i];
                    if (v != null && v.BoundHeroStringId == heroStringId) return v;
                }
            }
            catch { }
            return null;
        }

        private static string TroopName(VeteranRecord v)
        {
            try
            {
                if (!string.IsNullOrEmpty(v.CustomName)) return v.CustomName;
                if (!string.IsNullOrEmpty(v.GivenName)) return v.GivenName;
                return string.IsNullOrEmpty(v.TroopId) ? "（未知兵种）" : v.TroopId;
            }
            catch { return "（未知）"; }
        }

        private static string SafeName(Hero h)
        {
            try { if (h != null && h.Name != null) return h.Name.ToString(); } catch { }
            return "（无名）";
        }

        /// <summary>位置：被俘 &gt; 在定居点 &gt; 在部队 &gt; 未知</summary>
        private static string HeroWhere(Hero h)
        {
            try
            {
                if (h == null) return "（未知）";
                if (h.IsPrisoner) return "被俘中";
                if (h.CurrentSettlement != null && h.CurrentSettlement.Name != null)
                    return h.CurrentSettlement.Name.ToString();
                if (h.PartyBelongedTo != null && h.PartyBelongedTo.Name != null)
                    return h.PartyBelongedTo.Name.ToString();
                if (h.PartyBelongedToAsPrisoner != null) return "被俘中";
                return "（未知）";
            }
            catch { return "（未知）"; }
        }

        /// <summary>履历：取最近 3 条（原型详情里显示历史行）</summary>
        private static string HistoryText(List<VeteranHistoryEntry> history)
        {
            if (history == null || history.Count == 0) return "";
            try
            {
                var sb = new System.Text.StringBuilder();
                int from = Math.Max(0, history.Count - 3);
                for (int i = from; i < history.Count; i++)
                {
                    var e = history[i];
                    if (e == null) continue;
                    sb.AppendLine("· " + (e.ToHistoryText() ?? ""));   // 复用项目唯一履历文案出口
                }
                return sb.ToString();
            }
            catch { return ""; }
        }
    }
}
