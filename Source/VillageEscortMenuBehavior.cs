using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Localization;

namespace MeritMod.Core
{
    /// <summary>
    /// 【普通村护民队的菜单入口】（维护者定案「村庄完全自洽」时新增）
    ///
    /// 【维护者原话】「给普通村庄也加入一半驻军数量的押送队……押送队和驻军的获取方法一样，放入以及自然生长」
    ///   「这样村庄就可以完全自洽了，荣军院就是全方位升级了的村庄」
    ///   ⇒ 普通村 = 驻军 + **护民队** + 护民外派；荣军院在其上再加产业 / 头人 / 侍女 / 场景巡逻队 / 更大编制。
    ///
    /// 【与驻军入口同格式】文字「管理护民队（k/上限）」，与「管理村庄驻军（k/上限）」并排；
    ///   打开的是**同一套**原生部队管理界面（`MeritHallEscortService.OpenManageScreen`）。
    ///
    /// ⚠️ 只对**普通村**显示（判据转调 `VillageGarrisonService.ShouldHavePlainGarrison`）：
    ///   荣军院 / 骑士领的护民队各有自己的入口，绝不重复出现两个"管理护民队"。
    /// ⚠️ 上限 = `MeritHallEscortService.GetVillageEscortCap()`（该村驻军上限的一半 ⇒ 10~50）。
    /// ⚠️ 门控沿用 `MeritModSettings.VassalSystemOn`（与驻军入口同一个开关，不新增 MCM 键）。
    /// ⚠️ 本文件只做菜单，⛔ 不写任何判定逻辑（唯一出口纪律 ⇒ 全部转调 Service）。
    /// </summary>
    internal class VillageEscortMenuBehavior : CampaignBehaviorBase
    {
        /// <summary>原生村庄主菜单（`PlayerTownVisitCampaignBehavior.cs:153`）</summary>
        private const string MenuId = "village";

        public override void RegisterEvents()
        {
            CampaignEvents.OnSessionLaunchedEvent.AddNonSerializedListener(this, OnSessionLaunched);
        }

        public override void SyncData(IDataStore dataStore) { }

        private void OnSessionLaunched(CampaignGameStarter starter)
        {
            try
            {
                if (!MeritModSettings.VassalSystemOn)
                {
                    MeritDebug.Log(VillageGarrisonService.LogTag,
                        "[护民队] 「附庸家族」总开关已关闭 ⇒ 不注册普通村护民队菜单入口");
                    return;
                }

                starter.AddGameMenuOption(MenuId, "merit_village_escort", "管理护民队",
                    EscortCondition, EscortConsequence);

                MeritDebug.Log(VillageGarrisonService.LogTag,
                    "[护民队] 村庄菜单项已注册：管理护民队（与驻军同一套管理界面）");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("普通村护民队：注册村庄菜单入口异常", ex);
            }
        }

        /// <summary>
        /// 显示条件 + **动态文字**（与「管理村庄驻军（k/上限）」完全同格式）。
        /// ⚠️ 这里**不断言**护民队存在：没有就先建（与驻军入口一样，"点得开"比"先建好"更符合直觉）。
        /// </summary>
        private bool EscortCondition(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (s == null || s.Village == null) return false;
                // 只有"我的村、且不是荣军院、也不是骑士领"才显示（那两个有自己的入口）
                if (!VillageGarrisonService.ShouldHavePlainGarrison(s)) return false;

                args.optionLeaveType = GameMenuOption.LeaveType.ManageGarrison;
                // ⚠️ 必须用「外派 + 留守」：护民队常年把兵拨给村民队伍护航，只看留守会显示 0/上限
                int have = MeritHallEscortService.CountEscortTotal(s);
                int cap = MeritHallEscortService.GetVillageEscortCap();
                args.Text = new TextObject(string.Format("管理护民队（{0}/{1}）", have, cap));
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("普通村护民队：菜单条件判定异常", ex);
                return false;
            }
        }

        private void EscortConsequence(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (s == null) return;

                // 先确保部队存在（原生管理界面需要一个真实部队），再开界面
                MobileParty escort = MeritHallEscortService.GetEscort(s);
                if (escort == null) escort = MeritHallEscortService.EnsureEscort(s);
                if (escort == null) return;

                MeritHallEscortService.OpenManageScreen(s);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("普通村护民队：打开管理界面异常", ex);
            }
        }
    }
}
