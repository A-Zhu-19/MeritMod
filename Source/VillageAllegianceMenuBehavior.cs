using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace MeritMod.Core
{
    /// <summary>
    /// 【村庄归附 · 菜单层】（2026-10-24）
    ///
    /// 挂在**原生村庄菜单** `"village"` 上（与荣军院、分封给骑士同一个菜单面；
    /// 注册顺序 = 显示顺序，本项目 `AddGameMenuOption` 是往同一个 `GameMenu` 列表追加）。
    ///
    /// 三个入口：
    ///   · 「要求归附（并入我的领地）」 —— 和平路线，判据全在 `CanRequireAllegiance`（**免费**）
    ///   · 「武力接管这座村庄」       —— **不限任何前置**，判据全在 `CanForceTake`；
    ///                                    点了会走一次原版敌对行动宣战（`DeclareWarOnVillageFaction`）
    ///   · 「解除对这座村的归附」     —— **可逆出口**（没有它，误点一次就退不回来；⚠️ 不撤销已宣的战）
    ///
    /// ⚠️ 门控挂在 `MeritModSettings.VassalSystemOn`（附庸家族/领地总开关）——
    ///   归附村与骑士领同属"领地"体系，**不新增 MCM 键**（避免动玩家的配置面）。
    /// ⚠️ 判据**一律转调 Manager**，本文件一行判定逻辑都不写（唯一出口纪律）。
    /// ⚠️ 菜单**文案本身没动**（玩家可见文字要单独授权）：两个入口现在差的是**代价**
    ///   （免费/和平 vs 免费/宣战），而不是"能不能点"。
    /// </summary>
    internal class VillageAllegianceMenuBehavior : CampaignBehaviorBase
    {
        /// <summary>原生村庄菜单 id（`PlayerTownVisitCampaignBehavior.cs:153`）</summary>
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
                // 总开关：关掉时不注册任何入口（与荣军院同一套做法）
                if (!MeritModSettings.VassalSystemOn)
                {
                    MeritDebug.Log(VillageAllegianceManager.LogTag,
                        "[归附村] 「附庸家族」总开关已关闭 ⇒ 不注册归附菜单入口");
                    return;
                }

                starter.AddGameMenuOption(MenuId, "merit_village_ally", "要求归附（并入我的领地）",
                    AllyCondition, AllyConsequence);
                starter.AddGameMenuOption(MenuId, "merit_village_force", "武力接管这座村庄",
                    ForceCondition, ForceConsequence);
                starter.AddGameMenuOption(MenuId, "merit_village_release", "解除对这座村的归附",
                    ReleaseCondition, ReleaseConsequence);

                MeritDebug.Log(VillageAllegianceManager.LogTag, string.Format(
                    "[归附村] 菜单入口已注册（village）：要求归附（免费 / 好感 ≥{0} / 不敌对 / 上限 {1} 座）｜武力接管（不限前置，点了即与该村所属派系宣战）｜解除归附（不撤销已宣的战）",
                    VillageAllegianceManager.MinRelationToAlly,
                    VillageAllegianceManager.MaxAllegiances()));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("归附村：注册村庄菜单入口异常", ex);
            }
        }

        // ══════════════════════ ① 要求归附（和平 · 免费）══════════════════════

        private bool AllyCondition(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (VillageAllegianceManager.IsAllegiance(s)) return false;   // 已归附 ⇒ 这一项没意义，隐藏

                string reason;
                bool ok = VillageAllegianceManager.CanRequireAllegiance(s, out reason);
                args.IsEnabled = ok;
                if (!ok && !string.IsNullOrEmpty(reason))
                {
                    try { args.Tooltip = new TextObject(reason); } catch { }
                }
                return true;   // 未归附时常显（置灰 + 悬浮说明为不满足的原因）
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("归附村：要求归附条件异常", ex);
                return false;
            }
        }

        private void AllyConsequence(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                string detail;
                if (VillageAllegianceManager.TryRequireAllegiance(s, out detail))
                {
                    InformationManager.DisplayMessage(new InformationMessage(detail));
                }
                else
                {
                    InformationManager.DisplayMessage(new InformationMessage(
                        "无法归附：" + (string.IsNullOrEmpty(detail) ? "原因未知" : detail)));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("归附村：要求归附执行异常", ex); }
        }

        // ══════════════════════ ② 武力接管（不限前置 · 点了即宣战）══════════════════════

        private bool ForceCondition(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (VillageAllegianceManager.IsAllegiance(s)) return false;

                string reason;
                bool ok = VillageAllegianceManager.CanForceTake(s, out reason);
                args.IsEnabled = ok;
                if (!ok && !string.IsNullOrEmpty(reason))
                {
                    try { args.Tooltip = new TextObject(reason); } catch { }
                }
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("归附村：武力接管条件异常", ex);
                return false;
            }
        }

        private void ForceConsequence(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                string detail;
                if (VillageAllegianceManager.TryForceTake(s, out detail))
                {
                    // detail 里已经带了宣战结果（`已与「X」进入敌对关系` / `本来就在与「X」作战` /
                    // `★宣战调用没生效★ …`）⇒ 接管与宣战都在这**一条**提示里讲清楚。
                    InformationManager.DisplayMessage(new InformationMessage(detail));
                }
                else
                {
                    InformationManager.DisplayMessage(new InformationMessage(
                        "无法接管：" + (string.IsNullOrEmpty(detail) ? "原因未知" : detail)));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("归附村：武力接管执行异常", ex); }
        }

        // ══════════════════════ ③ 解除归附（可逆出口）══════════════════════

        private bool ReleaseCondition(MenuCallbackArgs args)
        {
            try
            {
                if (!VillageAllegianceManager.IsAllegiance(Settlement.CurrentSettlement)) return false;
                args.IsEnabled = true;
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("归附村：解除条件异常", ex);
                return false;
            }
        }

        private void ReleaseConsequence(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                string detail;
                if (VillageAllegianceManager.TryRelease(s, out detail))
                {
                    InformationManager.DisplayMessage(new InformationMessage(detail));
                }
                else
                {
                    InformationManager.DisplayMessage(new InformationMessage(
                        "无法解除：" + (string.IsNullOrEmpty(detail) ? "原因未知" : detail)));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("归附村：解除归附执行异常", ex); }
        }
    }
}
