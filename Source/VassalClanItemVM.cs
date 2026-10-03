using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 家族界面「附庸家族」折叠头的**一行**（2026-10-03；同日扩展为四行：家族 / 骑士领 / 钱 / 战功）。
    ///
    /// ⚠️ 呈现的都是**已经真实存在的数据**（家族名与等级、骑士领与驻军、家族金库与纳贡、家族战功），
    ///   没有任何"占位数字"。
    /// ⚠️ 家族金库 / 驻军数 / 战功都是**现算**（金库 = `Clan.Gold`，驻军 = 村里那支部队，战功 = 成员档案之和）
    ///   —— 面板刷新是低频的，不是每帧。
    /// ⚠️ 玩家可见文本**禁 Markdown 记号**（骑砍 UI 不解析，会原样显示）。
    /// </summary>
    public class VassalClanItemVM : ViewModel
    {
        private readonly VassalClanRecord _rec;
        private readonly KnightEstateRecord _estate;

        public VassalClanItemVM(VassalClanRecord rec, KnightEstateRecord estate)
        {
            _rec = rec;
            _estate = estate;
            Rebuild();
        }

        /// <summary>对应的附庸家族记录（选中 / 详情扩展时用）</summary>
        public VassalClanRecord Record
        {
            get { return _rec; }
        }

        /// <summary>第一行：家族名 + 家族等级（实时取 `Clan.Name`，家族对象没了就用快照）</summary>
        [DataSourceProperty]
        public string FamilyLineText { get; private set; }

        /// <summary>第二行：骑士领（村庄 / 驻军 现有人数-上限 / 受封日）</summary>
        [DataSourceProperty]
        public string EstateLineText { get; private set; }

        /// <summary>第三行：家族金库（实时）/ 昨日入账 / 纳贡比例与累计</summary>
        [DataSourceProperty]
        public string WealthLineText { get; private set; }

        /// <summary>第四行：家族战功与等级进度（2026-10-03 加）</summary>
        [DataSourceProperty]
        public string MeritLineText { get; private set; }

        public override void RefreshValues()
        {
            try
            {
                Rebuild();
                OnPropertyChanged("FamilyLineText");
                OnPropertyChanged("EstateLineText");
                OnPropertyChanged("WealthLineText");
                OnPropertyChanged("MeritLineText");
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
                FamilyLineText = "（无效记录）";
                EstateLineText = "";
                WealthLineText = "";
                MeritLineText = "";
                return;
            }

            _rec.EnsureDefaults();

            // ── 家族名 + 等级 ──
            string clanName = _rec.ClanNameSnapshot;
            int gold = 0;
            bool clanAlive = false;
            try
            {
                Clan clan = VassalClanManager.ResolveClan(_rec.ClanId);
                if (clan != null)
                {
                    clanAlive = true;
                    if (clan.Name != null) clanName = clan.Name.ToString();
                    gold = clan.Gold;
                }
            }
            catch { }
            if (string.IsNullOrEmpty(clanName)) clanName = "（未命名家族）";

            FamilyLineText = string.Format("{0}（{1}）{2}",
                clanName, VassalFamilyRankService.GetRankName(_rec.FamilyRank),
                clanAlive ? "" : "　家族不存在");

            // ── 骑士领 + 驻军 ──
            if (_estate == null)
            {
                EstateLineText = "骑士领：尚未建立";
            }
            else
            {
                string villageName = "";
                Settlement village = null;
                try
                {
                    village = VassalClanManager.ResolveVillage(_estate.VillageId);
                    if (village != null && village.Name != null) villageName = village.Name.ToString();
                }
                catch { }
                if (string.IsNullOrEmpty(villageName)) villageName = "（村庄不明）";

                int garrisonCount = village != null ? VassalEstateGarrisonService.CountGarrison(village) : 0;
                string estateName = string.IsNullOrEmpty(_estate.DisplayName) ? "骑士领" : _estate.DisplayName;
                EstateLineText = string.Format("骑士领：{0}（{1} 村）｜驻军 {2}/{3}｜受封第 {4} 天",
                    estateName, villageName, garrisonCount, _estate.GarrisonLimit, _estate.BuiltDay);
            }

            // ── 钱与纳贡 ──
            int lastIncome = _estate != null ? _estate.DailyIncomeSnapshot : 0;
            int tributePct = (int)Math.Round(_rec.TributeRatio * 100f);
            WealthLineText = string.Format("家族金库 {0}｜昨日入账 +{1}｜纳贡 {2}%（累计 {3}）",
                gold.ToString("N0"), lastIncome.ToString("N0"), tributePct, _rec.TotalTribute.ToString("N0"));

            // ── 战功与等级进度 ──
            int next = VassalFamilyRankService.GetNextThreshold(_rec.FamilyRank);
            MeritLineText = next > 0
                ? string.Format("家族战功 {0}｜{1}（距 {2} 还差 {3}）",
                    _rec.FamilyMerit.ToString("N0"), VassalFamilyRankService.GetRankName(_rec.FamilyRank),
                    VassalFamilyRankService.GetRankName(_rec.FamilyRank + 1),
                    Math.Max(0, next - _rec.FamilyMerit).ToString("N0"))
                : string.Format("家族战功 {0}｜{1}（已满级）",
                    _rec.FamilyMerit.ToString("N0"), VassalFamilyRankService.GetRankName(_rec.FamilyRank));
        }
    }
}
