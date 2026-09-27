using System;
using System.Linq;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ViewModelCollection;
using TaleWorlds.Core;
using TaleWorlds.Core.ViewModelCollection.ImageIdentifiers;
using TaleWorlds.Library;

namespace MeritMod.UI
{
    /// <summary>荣军院面板的一行（一个驻留侍从）。控件完全复刻侍从功勋面板的行项：
    /// 头像框 + 选中竖条 + 三段信息；整行可点选。</summary>
    public class TavernRowVM : ViewModel
    {
        /// <summary>绑定的侍从 Hero.StringId（非绑定属性，仅供逻辑用）</summary>
        public string HeroStringId;

        private CharacterImageIdentifierVM _portrait;
        private string _nameText = "";
        private string _hallText = "";
        private string _roleText = "";
        private string _statusText = "";
        private bool _isSelected;

        public TavernRowVM() { }

        /// <summary>用侍从 Hero 建行（头像由 CharacterCode 生成，与功勋面板同一套）</summary>
        public TavernRowVM(Hero hero)
        {
            try
            {
                if (hero != null && hero.CharacterObject != null)
                    Portrait = new CharacterImageIdentifierVM(CharacterCode.CreateFrom(hero.CharacterObject));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("TavernRowVM 头像生成异常", ex);
            }
        }

        /// <summary>复刻功勋面板：{Portrait} 子 VM，配合 ImageIdentifierWidget</summary>
        [DataSourceProperty]
        public CharacterImageIdentifierVM Portrait
        {
            get { return _portrait; }
            set { if (_portrait != value) { _portrait = value; OnPropertyChangedWithValue(value, "Portrait"); } }
        }

        [DataSourceProperty]
        public string NameText
        {
            get { return _nameText; }
            set { if (_nameText != value) { _nameText = value; OnPropertyChangedWithValue(value, "NameText"); } }
        }

        [DataSourceProperty]
        public string HallText
        {
            get { return _hallText; }
            set { if (_hallText != value) { _hallText = value; OnPropertyChangedWithValue(value, "HallText"); } }
        }

        [DataSourceProperty]
        public string RoleText
        {
            get { return _roleText; }
            set { if (_roleText != value) { _roleText = value; OnPropertyChangedWithValue(value, "RoleText"); } }
        }

        [DataSourceProperty]
        public string StatusText
        {
            get { return _statusText; }
            set { if (_statusText != value) { _statusText = value; OnPropertyChangedWithValue(value, "StatusText"); } }
        }

        /// <summary>是否被选中（控制左侧金色竖条）</summary>
        [DataSourceProperty]
        public bool IsSelected
        {
            get { return _isSelected; }
            set { if (_isSelected != value) { _isSelected = value; OnPropertyChangedWithValue(value, "IsSelected"); } }
        }

        /// <summary>XML 里整行 ButtonWidget 的 Command.Click 指向它</summary>
        public void ExecuteSelect()
        {
            try
            {
                if (TavernPanelVM.Current != null) TavernPanelVM.Current.SelectRow(this);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("TavernRowVM.ExecuteSelect异常", ex);
            }
        }
    }

    /// <summary>
    /// 荣军院面板 VM（模块2 第三步）：左侧点选驻留侍从，右侧指派酒馆岗位。
    /// 行项控件复刻侍从功勋面板（SquireArchivePanel）。根 DataSource。
    /// </summary>
    public class TavernPanelVM : ViewModel
    {
        public static TavernPanelVM Current { get; private set; }

        private string _titleText = "荣军院人手";
        private string _summaryText = "";
        private string _footerText = "";
        private string _selectedNameText = "（未选中）";
        private bool _hasSelected;
        private MBBindingList<TavernRowVM> _rows = new MBBindingList<TavernRowVM>();
        private TavernRowVM _selectedRow;

        [DataSourceProperty]
        public string TitleText
        {
            get { return _titleText; }
            set { if (_titleText != value) { _titleText = value; OnPropertyChangedWithValue(value, "TitleText"); } }
        }

        [DataSourceProperty]
        public string SummaryText
        {
            get { return _summaryText; }
            set { if (_summaryText != value) { _summaryText = value; OnPropertyChangedWithValue(value, "SummaryText"); } }
        }

        [DataSourceProperty]
        public string FooterText
        {
            get { return _footerText; }
            set { if (_footerText != value) { _footerText = value; OnPropertyChangedWithValue(value, "FooterText"); } }
        }

        [DataSourceProperty]
        public string SelectedNameText
        {
            get { return _selectedNameText; }
            set { if (_selectedNameText != value) { _selectedNameText = value; OnPropertyChangedWithValue(value, "SelectedNameText"); } }
        }

        /// <summary>
        /// 右栏**第二行**：选中者的岗位（2026-09-16 维护者要求「名字和状态分两行写」）。
        /// ⚠️ 原先名字和岗位挤在 `SelectedNameText` 一行里（`{名字}　当前：{岗位}`），
        ///   而且中间用的是**全角空格** `　` —— 游戏字体里未必有该字形，可能显示成空白/方框。
        ///   现在名字归 `SelectedNameText`、岗位归本属性，各占一行。
        /// ⚠️ 本属性是从 `_selectedRow` 现算的**只读**属性，改动后由 `SelectRow` 手动发通知。
        /// </summary>
        [DataSourceProperty]
        public string SelectedStatusText
        {
            get
            {
                // 未选中时这一行兼作提示 —— 面板里原本就在同一位置印着一行固定提示文案，
                // 合并到同一行显示，可以省掉一次连锁的布局调整（该栏是绝对定位）。
                return _selectedRow != null
                    ? string.Format("当前岗位：{0}", _selectedRow.RoleText)
                    : "未选中侍从时，岗位按钮不可用";
            }
        }

        [DataSourceProperty]
        public bool HasSelected
        {
            get { return _hasSelected; }
            set { if (_hasSelected != value) { _hasSelected = value; OnPropertyChangedWithValue(value, "HasSelected"); } }
        }

        [DataSourceProperty]
        public MBBindingList<TavernRowVM> Rows
        {
            get { return _rows; }
            set { if (_rows != value) { _rows = value; OnPropertyChangedWithValue(value, "Rows"); } }
        }

        public TavernPanelVM()
        {
            Current = this;
            Refresh();
        }

        /// <summary>点选某行（互斥选中）</summary>
        public void SelectRow(TavernRowVM row)
        {
            try
            {
                if (_selectedRow != null) _selectedRow.IsSelected = false;
                _selectedRow = row;
                if (_selectedRow != null) _selectedRow.IsSelected = true;

                HasSelected = _selectedRow != null;
                // 名字与岗位**分行**（2026-09-16）：这里只放名字，岗位走只读属性 SelectedStatusText
                SelectedNameText = _selectedRow != null ? _selectedRow.NameText : "（未选中）";
                OnPropertyChangedWithValue(SelectedStatusText, "SelectedStatusText");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("TavernPanelVM.SelectRow异常", ex);
            }
        }

        /// <summary>重新汇总所有荣军院的驻留侍从</summary>
        public void Refresh()
        {
            try
            {
                var rows = new MBBindingList<TavernRowVM>();
                int stationed = 0;
                int halls = 0;
                string keepSelected = _selectedRow != null ? _selectedRow.HeroStringId : null;

                if (MeritHallManager.Halls != null)
                {
                    for (int i = 0; i < MeritHallManager.Halls.Count; i++)
                    {
                        MeritHallRecord hall = MeritHallManager.Halls[i];
                        if (hall == null) continue;
                        halls++;

                        if (SquireManager.Squires == null) continue;
                        for (int j = 0; j < SquireManager.Squires.Count; j++)
                        {
                            SquireInfo info = SquireManager.Squires[j];
                            if (info == null || info.StationedHallId != hall.SettlementId) continue;
                            stationed++;

                            Hero hero = FindHero(info.HeroStringId);
                            var row = new TavernRowVM(hero);
                            row.HeroStringId = info.HeroStringId;
                            row.NameText = hero != null && hero.Name != null
                                ? hero.Name.ToString()
                                : (info.CustomPrefix ?? info.HeroStringId);
                            row.HallText = hall.DisplayName ?? hall.SettlementId;
                            row.RoleText = RoleName(info.TavernRoleRaw);
                            row.StatusText = info.PartyModeRaw == (int)SquirePartyMode.Stationed ? "驻留中" : "—";
                            rows.Add(row);
                        }
                    }
                }

                Rows = rows;
                SummaryText = string.Format("荣军院 {0} 座 ｜ 驻留侍从 {1} 人", halls, stationed);
                FooterText = "点选左侧侍从 → 右侧指派岗位（老板/侍女/乐师/佣兵）；赌客与顾客由系统随机安排";

                _selectedRow = null;
                if (!string.IsNullOrEmpty(keepSelected))
                {
                    for (int i = 0; i < rows.Count; i++)
                    {
                        if (rows[i].HeroStringId == keepSelected) { SelectRow(rows[i]); break; }
                    }
                }
                if (_selectedRow == null) { HasSelected = false; SelectedNameText = "（未选中）"; }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("TavernPanelVM.Refresh异常", ex);
            }
        }

        private static Hero FindHero(string heroStringId)
        {
            try
            {
                return Campaign.Current.AliveHeroes
                    .FirstOrDefault(h => h != null && h.IsAlive && h.StringId == heroStringId);
            }
            catch { return null; }
        }

        // ── 指派动作（XML 里右侧按钮的 Command.Click）──

        public void ExecuteSetKeeper() { SetRole(MeritHallTavernRole.Tavernkeeper); }
        public void ExecuteSetWench() { SetRole(MeritHallTavernRole.Wench); }
        public void ExecuteSetMusician() { SetRole(MeritHallTavernRole.Musician); }
        public void ExecuteSetMercenary() { SetRole(MeritHallTavernRole.Mercenary); }
        public void ExecuteClearRole() { SetRole(MeritHallTavernRole.None); }

        private void SetRole(MeritHallTavernRole role)
        {
            try
            {
                if (_selectedRow == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("请先选中一位驻留侍从。"));
                    return;
                }

                SquireInfo info = SquireManager.GetSquireByStringId(_selectedRow.HeroStringId);
                if (info == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("找不到该侍从的档案。"));
                    return;
                }

                // ⚠️ 侍女职位的岗位锁死在「侍女」（维护者 2026-09-27 拍板：面板里不可改）——
                //    她的 +10% 酒馆收入与这个职位绑定，改派别的岗位会让"侍女职位"变成空话。
                Hero sel = MeritDataManager.FindBoundHero(info.HeroStringId);
                if (sel != null && MeritHallMaidService.IsHallMaid(sel))
                {
                    InformationManager.DisplayMessage(new InformationMessage(
                        string.Format("{0} 是本院的侍女，职位固定，不能改派其它岗位。", _selectedRow.NameText)));
                    MeritDebug.Log("荣军院", "拒绝改派侍女岗位：" + _selectedRow.NameText);
                    return;
                }

                info.TavernRoleRaw = (int)role;
                MeritDebug.Log("荣军院", string.Format("指派岗位：{0} → {1}",
                    _selectedRow.NameText, RoleName(info.TavernRoleRaw)));

                Refresh();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("TavernPanelVM.SetRole异常", ex);
            }
        }

        private static string RoleName(int raw)
        {
            switch ((MeritHallTavernRole)raw)
            {
                case MeritHallTavernRole.Tavernkeeper: return "老板";
                case MeritHallTavernRole.Wench: return "侍女";
                case MeritHallTavernRole.Musician: return "乐师";
                case MeritHallTavernRole.Mercenary: return "佣兵";
                case MeritHallTavernRole.Gambler: return "赌客";
                case MeritHallTavernRole.Customer: return "顾客";
                default: return "未指派（随机）";
            }
        }

        public void ExecuteClose()
        {
            TavernPanelManager.Close();
        }
    }
}
