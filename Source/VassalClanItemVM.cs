using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.ViewModelCollection;
using TaleWorlds.Core.ViewModelCollection;
using TaleWorlds.Core.ViewModelCollection.ImageIdentifiers;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 家族界面「附庸家族」**顶层标签页**的一行（2026-10-03 由折叠头行改版；见 `内部资料`）。
    ///
    /// 一个 VM 同时承载两处显示（与原生 `ClanPartyItemVM` 同款：列表行 + 右侧详情都读同一个 VM）：
    /// · **左侧列表行** = 首领头像 + `家族名（等级）` + `驻军 k/上限`；
    /// · **右侧详情**（选中时）= 首领人物模型 + 6 行文字（家族 / 领袖 / 骑士领 / 金库 / 战功 / 关系）。
    ///
    /// ⚠️ 呈现的都是**已真实存在的数据**，没有任何占位数字；家族金库 / 驻军数 / 战功都是**现算**
    ///   （金库 = `Clan.Gold` ⇒ 始祖 `Hero.Gold`；驻军 = 村里那支部队；战功 = `VassalClanRecord.FamilyMerit`）。
    ///   面板刷新是低频的（切页 / 界面 RefreshValues），不是每帧。
    /// ⚠️ 玩家可见文本**禁 Markdown 记号**（骑砍 UI 不解析，会原样显示）。
    /// ⚠️ 「受封第 N 天」= `KnightEstateRecord.BuiltDay`（**与折叠头时代完全同一个口径**，不新造天数换算）。
    /// </summary>
    public class VassalClanItemVM : ViewModel
    {
        private readonly VassalClanRecord _rec;
        private readonly KnightEstateRecord _estate;
        private readonly Action<VassalClanItemVM> _onSelect;

        private bool _isSelected;

        public VassalClanItemVM(VassalClanRecord rec, KnightEstateRecord estate, Action<VassalClanItemVM> onSelect)
        {
            _rec = rec;
            _estate = estate;
            _onSelect = onSelect;
            Rebuild();
        }

        /// <summary>对应的附庸家族记录（详情扩展 / 后续功能用）</summary>
        public VassalClanRecord Record
        {
            get { return _rec; }
        }

        // ══════════════════════ 左侧列表行 ══════════════════════

        /// <summary>首领头像（`CharacterImageIdentifierVM`，与原生 `ClanPartyItemVM.LeaderVisual` 同款）</summary>
        [DataSourceProperty]
        public CharacterImageIdentifierVM Visual { get; private set; }

        /// <summary>行第一行：家族名 + 家族等级</summary>
        [DataSourceProperty]
        public string NameText { get; private set; }

        /// <summary>行第二行：驻军 现有人数/上限</summary>
        [DataSourceProperty]
        public string GarrisonText { get; private set; }

        /// <summary>行是否被选中（驱动 `Clan.Item.Tuple` 的 Selected 样式）</summary>
        [DataSourceProperty]
        public bool IsSelected
        {
            get { return _isSelected; }
            set
            {
                if (_isSelected == value) return;
                _isSelected = value;
                OnPropertyChanged("IsSelected");
            }
        }

        /// <summary>
        /// 点击整行 ⇒ 回调父 VM 换选中项（照原生 `ClanPartiesVM.SelectParty` 的做法）。
        /// ⚠️ 命令方法**不加** `[DataSourceMethod]` —— 那是 UIExtenderEx **Mixin 专用**的特性
        ///   （反编译实证：原生 `ClanPartyItemVM.Execute*` 都只是普通 public 方法；`[DataSourceMethod]`
        ///   在原生代码里只出现在 Mixin 上）。Gauntlet 按 `Execute` + 名字匹配 `Command.Click`。
        /// </summary>
        public void ExecuteSelect()
        {
            try
            {
                if (_onSelect != null) _onSelect(this);
            }
            catch (Exception ex)
            {
                MeritDebug.Log(VassalClanManager.LogTag, "附庸家族行选中异常: " + ex.Message);
            }
        }

        // ══════════════════════ 右侧详情（6 行，顺序为设计稿定稿） ══════════════════════

        /// <summary>首领人物模型（只对**选中项**真正渲染；`CharacterTableauWidget` 的 DataSource）</summary>
        [DataSourceProperty]
        public CharacterViewModel CharacterModel { get; private set; }

        /// <summary>详情 1：家族名（家族等级）</summary>
        [DataSourceProperty]
        public string DetailNameText { get; private set; }

        /// <summary>详情 2：领袖：&lt;始祖名&gt;</summary>
        [DataSourceProperty]
        public string DetailLeaderText { get; private set; }

        /// <summary>详情 3：骑士领：&lt;村名&gt;｜驻军 k/&lt;上限&gt;</summary>
        [DataSourceProperty]
        public string DetailEstateText { get; private set; }

        /// <summary>详情 4：家族金库 &lt;N&gt;｜纳贡 &lt;pct&gt;%（累计 &lt;N&gt;）</summary>
        [DataSourceProperty]
        public string DetailWealthText { get; private set; }

        /// <summary>详情 5：家族战功 &lt;M&gt;（距下一级还差 &lt;X&gt;）</summary>
        [DataSourceProperty]
        public string DetailMeritText { get; private set; }

        /// <summary>详情 6：关系 &lt;R&gt;｜受封第 &lt;N&gt; 天</summary>
        [DataSourceProperty]
        public string DetailRelationText { get; private set; }

        public override void RefreshValues()
        {
            try
            {
                Rebuild();
                OnPropertyChanged("Visual");
                OnPropertyChanged("NameText");
                OnPropertyChanged("GarrisonText");
                OnPropertyChanged("CharacterModel");
                OnPropertyChanged("DetailNameText");
                OnPropertyChanged("DetailLeaderText");
                OnPropertyChanged("DetailEstateText");
                OnPropertyChanged("DetailWealthText");
                OnPropertyChanged("DetailMeritText");
                OnPropertyChanged("DetailRelationText");
            }
            catch (Exception ex)
            {
                MeritDebug.Log(VassalClanManager.LogTag, "附庸家族行刷新异常: " + ex.Message);
            }
        }

        private void Rebuild()
        {
            if (_rec == null)
            {
                NameText = "（无效记录）";
                GarrisonText = "";
                DetailNameText = "（无效记录）";
                DetailLeaderText = "";
                DetailEstateText = "";
                DetailWealthText = "";
                DetailMeritText = "";
                DetailRelationText = "";
                return;
            }

            _rec.EnsureDefaults();
            if (_estate != null) _estate.EnsureDefaults();

            // ── 解析家族 / 始祖 / 村庄（任一取不到都不抛，用快照兜底） ──
            Clan clan = null;
            Hero founder = null;
            Settlement village = null;
            try { clan = VassalClanManager.ResolveClan(_rec.ClanId); } catch { }
            try { founder = VassalClanManager.ResolveHero(_rec.FounderHeroId); } catch { }
            try { if (_estate != null) village = VassalClanManager.ResolveVillage(_estate.VillageId); } catch { }

            string clanName = _rec.ClanNameSnapshot;
            if (clan != null && clan.Name != null) clanName = clan.Name.ToString();
            if (string.IsNullOrEmpty(clanName)) clanName = "（未命名家族）";

            string rankName = VassalFamilyRankService.GetRankName(_rec.FamilyRank);
            string founderName = !string.IsNullOrEmpty(_rec.FounderNameSnapshot) ? _rec.FounderNameSnapshot : "（未记录）";
            if (founder != null && founder.Name != null) founderName = founder.Name.ToString();

            // ── 左侧行：家族名（等级） / 驻军 k/上限 ──
            NameText = string.Format("{0}（{1}）", clanName, rankName);
            int garrison = (_estate != null && village != null) ? VassalEstateGarrisonService.CountGarrison(village) : 0;
            int garrisonLimit = _estate != null ? _estate.GarrisonLimit : 0;
            GarrisonText = string.Format("驻军 {0}/{1}", garrison, garrisonLimit);

            // ── 详情 1/2 ──
            DetailNameText = string.Format("{0}（{1}）", clanName, rankName);
            DetailLeaderText = string.Format("领袖：{0}", founderName);

            // ── 详情 3：骑士领 ──
            if (_estate == null)
            {
                DetailEstateText = "骑士领：尚未建立";
            }
            else
            {
                string villageName = "（村庄不明）";
                if (village != null && village.Name != null) villageName = village.Name.ToString();
                DetailEstateText = string.Format("骑士领：{0}｜驻军 {1}/{2}",
                    villageName, garrison, garrisonLimit);
            }

            // ── 详情 4：金库与纳贡（金库 = `Clan.Gold` = 始祖 `Hero.Gold`） ──
            int gold = 0;
            try { if (clan != null) gold = clan.Gold; } catch { }
            int tributePct = (int)Math.Round(_rec.TributeRatio * 100f);
            DetailWealthText = string.Format("家族金库 {0}｜纳贡 {1}%（累计 {2}）",
                gold.ToString("N0"), tributePct, _rec.TotalTribute.ToString("N0"));

            // ── 详情 5：家族战功与等级进度（战功**只增不减**，实时汇总） ──
            int next = VassalFamilyRankService.GetNextThreshold(_rec.FamilyRank);
            DetailMeritText = next > 0
                ? string.Format("家族战功 {0}（距 {1} 还差 {2}）",
                    _rec.FamilyMerit.ToString("N0"),
                    VassalFamilyRankService.GetRankName(_rec.FamilyRank + 1),
                    Math.Max(0, next - _rec.FamilyMerit).ToString("N0"))
                : string.Format("家族战功 {0}（已满级）", _rec.FamilyMerit.ToString("N0"));

            // ── 详情 6：与首领的关系 + 受封时间（⭐ 2026-10-03 维护者要求：**年月日**，用原生格式） ──
            int relation = 0;
            try
            {
                Hero leader = clan != null ? clan.Leader : null;
                if (leader != null && Hero.MainHero != null && leader != Hero.MainHero)
                    relation = leader.GetRelation(Hero.MainHero);
            }
            catch { }

            // ⚠️ `KnightEstateRecord.BuiltDay` 存的是**战役绝对天数**（`(int)CampaignTime.Now.ToDays`）
            //   ⇒ `CampaignTime.Days(n)` 正好还原成同一时刻；它的 `ToString()` 就是**原生本地化格式**
            //   （反编译 `CampaignTime.cs:357-366`：用 `YEAR` / `DAY` 文本变量拼），不需要我们自己拼年月日。
            string enfeoffDate = "未知";
            try
            {
                int builtDay = _estate != null ? _estate.BuiltDay : 0;
                if (builtDay > 0) enfeoffDate = CampaignTime.Days(builtDay).ToString();
            }
            catch { }

            DetailRelationText = string.Format("关系 {0}｜受封于 {1}", relation, enfeoffDate);

            // ── 头像与人物模型（照原生 `ClanPartyItemVM` 的构造法） ──
            Hero portrait = founder != null ? founder : (clan != null ? clan.Leader : null);
            try
            {
                if (portrait != null && portrait.CharacterObject != null)
                {
                    Visual = new CharacterImageIdentifierVM(CampaignUIHelper.GetCharacterCode(portrait.CharacterObject));
                    CharacterModel = new CharacterViewModel(CharacterViewModel.StanceTypes.None);
                    string bannerCode = (clan != null && clan.Banner != null) ? clan.Banner.BannerCode : null;
                    CharacterModel.FillFrom(portrait.CharacterObject, -1, bannerCode);
                    if (clan != null && clan.MapFaction != null)
                    {
                        CharacterModel.ArmorColor1 = clan.MapFaction.Color;
                        CharacterModel.ArmorColor2 = clan.MapFaction.Color2;
                    }
                }
                else
                {
                    Visual = new CharacterImageIdentifierVM(null);
                    CharacterModel = new CharacterViewModel();
                }
            }
            catch (Exception ex)
            {
                MeritDebug.Log(VassalClanManager.LogTag, "附庸家族头像/模型构建异常: " + ex.Message);
                try
                {
                    Visual = new CharacterImageIdentifierVM(null);
                    CharacterModel = new CharacterViewModel();
                }
                catch { }
            }
        }
    }
}
