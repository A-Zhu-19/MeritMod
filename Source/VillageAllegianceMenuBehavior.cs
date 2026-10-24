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
    /// 【村庄扩展 V1 · 村庄菜单】（2026-10-24）
    ///
    /// 挂在**原生村庄菜单** `"village"` 上（与荣军院、分封给骑士同一个菜单面）。
    ///
    /// ⭐ 2026-10-24 晚·六 维护者定案后**只剩两项**：
    ///   · 「武力接管这座村庄」 —— **走原版敌对行动那条路**（宣战 + 打架 + 劫掠），打完之后才是你的
    ///   · 「解除对这座村的归附」 —— **可逆出口**（⚠️ 不撤销已宣的战）
    /// ⛔ 「要求归附（并入我的领地）」**已整个取消**（和平谈判这条路不存在了）——
    ///   撤除记录 ⇒ `内部归档`。
    ///
    /// ⚠️ 门控挂在 `MeritModSettings.VassalSystemOn`（附庸家族/领地总开关）——
    ///   归附村与骑士领同属"领地"体系，**不新增 MCM 键**（避免动玩家的配置面）。
    /// ⚠️ 判据**一律转调 Manager**，本文件一行判定逻辑都不写（唯一出口纪律）。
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

                starter.AddGameMenuOption(MenuId, "merit_village_force", "武力接管这座村庄",
                    ForceCondition, ForceConsequence);
                starter.AddGameMenuOption(MenuId, "merit_village_release", "解除对这座村的归附",
                    ReleaseCondition, ReleaseConsequence);

                MeritDebug.Log(VillageAllegianceManager.LogTag,
                    "[归附村] 菜单入口已注册（village）：武力接管（走原版敌对行动：宣战 + 打架 + 劫掠，打完才算你的）｜解除归附（不撤销已宣的战）");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("归附村：注册村庄菜单入口异常", ex);
            }
        }

        // ══════════════════════ ① 武力接管（原生敌对行动 · 打完才算）══════════════════════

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
                    // detail 会说明"已动手 + 已与谁进入敌对 + 打完之后归你"；
                    // 随后原生 encounter/raid 菜单接管（打架与劫掠都在原生那边跑）。
                    InformationManager.DisplayMessage(new InformationMessage(detail));
                }
                else
                {
                    InformationManager.DisplayMessage(new InformationMessage(
                        "无法动手：" + (string.IsNullOrEmpty(detail) ? "原因未知" : detail)));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("归附村：武力接管执行异常", ex); }
        }

        // ══════════════════════ ② 解除归附（可逆出口）══════════════════════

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
