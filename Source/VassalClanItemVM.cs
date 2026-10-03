using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 家族界面「附庸家族」折叠头的**一行**（2026-10-03，骑士领 MVP 第二步）。
    ///
    /// ⚠️ 本轮只呈现**已经真实存在的数据**（家族名 / 骑士领 / 驻军上限 / 家族金库 / 昨日入账）；
    ///   **家族等级（1~5）与家族战功**属下一轮的"家族战功与等级"范围，本轮不编造、不显示 0 档假称号。
    ///
    /// ⚠️ 家族金库现算（`Clan.Gold => Leader?.Gold`，`Clan.cs:280`）—— 面板打开期间可能变化，
    ///   所以每次 `RefreshValues` 都重算（面板是低频刷新，不是每帧）。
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

        /// <summary>对应的附庸家族记录（选中/详情扩展时用）</summary>
        public VassalClanRecord Record
        {
            get { return _rec; }
        }

        /// <summary>第一行：家族名（实时取 `Clan.Name`，家族对象没了就用快照）</summary>
        [DataSourceProperty]
        public string FamilyLineText { get; private set; }

        /// <summary>第二行：骑士领所在村庄 / 驻军上限 / 受封日</summary>
        [DataSourceProperty]
        public string EstateLineText { get; private set; }

        /// <summary>第三行：家族金库（实时）与昨日入账</summary>
        [DataSourceProperty]
        public string WealthLineText { get; private set; }

        public override void RefreshValues()
        {
            try
            {
                Rebuild();
                OnPropertyChanged("FamilyLineText");
                OnPropertyChanged("EstateLineText");
                OnPropertyChanged("WealthLineText");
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
                return;
            }

            // ── 家族名 ──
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

            FamilyLineText = clanAlive
                ? clanName
                : clanName + "（家族不存在）";

            // ── 骑士领 ──
            if (_estate == null)
            {
                EstateLineText = "骑士领：尚未建立";
            }
            else
            {
                string villageName = "";
                try
                {
                    Settlement village = VassalClanManager.ResolveVillage(_estate.VillageId);
                    if (village != null && village.Name != null) villageName = village.Name.ToString();
                }
                catch { }
                if (string.IsNullOrEmpty(villageName)) villageName = "（村庄不明）";

                string estateName = string.IsNullOrEmpty(_estate.DisplayName) ? "骑士领" : _estate.DisplayName;
                EstateLineText = string.Format("骑士领：{0}（{1} 村）｜驻军上限 {2}｜受封第 {3} 天",
                    estateName, villageName, _estate.GarrisonLimit, _estate.BuiltDay);
            }

            // ── 钱 ──
            int lastIncome = _estate != null ? _estate.DailyIncomeSnapshot : 0;
            WealthLineText = string.Format("家族金库 {0}｜昨日入账 +{1}", gold.ToString("N0"), lastIncome.ToString("N0"));
        }
    }
}
