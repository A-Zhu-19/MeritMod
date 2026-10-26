using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace MeritMod.Core
{
    /// <summary>
    /// 【村庄扩展 · 重建被焚毁的村庄】—— 村庄菜单入口
    ///
    /// 【维护者需求】「被烧毁的村庄菜单加一个重建，可以耗费 1W 金币直接重新修建好村庄」。
    ///
    /// 【原生事实（反编译核实，改之前必读）】
    ///  · 「被烧毁」= `Village.VillageState == Looted`（`Village.IsDeserted` 就是它的别名）；
    ///  · **官方恢复入口 = `ChangeVillageStateAction.ApplyBySettingToNormal(settlement)`** ——
    ///    只有走它才会派发 `OnVillageStateChanged` / `OnVillageBecomeNormal` 并 `SetLevelMaskIsDirty`；
    ///    ⛔ 绝不直接写 `village.VillageState = Normal`（会漏事件 ⇒ 地图号牌 / 产出 / AI 读到的不是同一个真源）；
    ///  · 烧村真的会扣户数（`RaidEventComponent` 每次 `Hearth -= 伤害 × 0.5 × Hearth`），
    ///    而**原生没有任何「到时间自动恢复」的机制** ⇒ 废墟村会一直荒着，户数只能靠每日自然增长慢慢爬；
    ///  · 废墟村**照样能进村**（`IsDeserted` 原生只用来停产出/停生产，不挡菜单）⇒ 入口放得进村庄主菜单。
    ///
    /// 【口径（维护者定）】
    ///  · 花费 = **固定 10000 金币**（常量，不新增 MCM 键 ⇒ 不动维护者配置）；
    ///  · **只恢复状态，不动户数**（户数照旧、靠每日自然增长）—— 维护者明确选的这条；
    ///  · 只在「你的村（含归附村 / 荣军院 / 骑士领 / 普通村）+ 已被烧毁」时显示；
    ///  · 门控沿用 `MeritModSettings.VassalSystemOn`（村庄扩展总开关），⛔ 不新增键；
    ///  · 不返还、不退费、不做二次确认（维护者要的是"直接修建好"）。
    ///
    /// ⚠️ 本文件只做菜单 + 一次原子操作，判据全部转调既有唯一出口（`VillageAllegianceManager.IsPlayerControlledVillage`）。
    /// </summary>
    internal class VillageRebuildMenuBehavior : CampaignBehaviorBase
    {
        /// <summary>⭐ 真正要看的是**这个**菜单：进被烧毁的村时，原生 `game_menu_village_on_init` 会因为
        /// `SettlementAccessModel` 返回 `NoAccess / VillageIsLooted` 而**立刻 `SwitchToMenu("village_looted")`**
        /// （`PlayerTownVisitCampaignBehavior.game_menu_village_on_init`），该菜单里原生**只有「离开…」一项**。
        /// ⇒ 只挂 `village` 的话玩家永远看不到本入口（这条是自己踩过、由原生反编译纠正的）。</summary>
        private const string LootedMenuId = "village_looted";

        /// <summary>村庄主菜单（`PlayerTownVisitCampaignBehavior.cs:153`）。挂它作**保险**：
        /// 条件里已判 `Looted`，所以两处同时挂也不会误显示（切换前一帧/别的 mod 改路由时仍能进得来）。</summary>
        private const string MenuId = "village";

        /// <summary>菜单项 id —— 前缀 `merit_` 与其它村庄扩展入口一致</summary>
        private const string OptionId = "merit_village_rebuild";

        /// <summary>重建花费（金币）。维护者定：固定 1W，不做滑块、不进 MCM。</summary>
        internal const int RebuildCost = 10000;

        internal const string LogTag = "重建村庄";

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
                    MeritDebug.Log(LogTag, "[重建村庄] 「附庸家族」总开关已关闭 ⇒ 不注册村庄重建入口");
                    return;
                }

                // ⚠️ 必须两个菜单都挂：**被烧毁的村进的是 `village_looted`**（原生把 `village` 的 init 直接切走）。
                //    各自独立 try/catch：`AddGameMenuOption` 对不存在的菜单会抛，不能因为一个失败把另一个也带没。
                RegisterOn(starter, LootedMenuId);
                RegisterOn(starter, MenuId);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("重建村庄：注册村庄菜单入口异常", ex);
            }
        }

        /// <summary>把菜单项挂到指定菜单；失败只影响这一个菜单，且必须留痕（不静默）。</summary>
        private void RegisterOn(CampaignGameStarter starter, string menuId)
        {
            try
            {
                starter.AddGameMenuOption(menuId, OptionId, "重建被焚毁的村庄",
                    RebuildCondition, RebuildConsequence);
                MeritDebug.Log(LogTag, string.Format(
                    "[重建村庄] 菜单项已注册：{0}（重建被焚毁的村庄，10000 金币）", menuId));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("重建村庄：注册菜单 " + menuId + " 失败（该菜单里将看不到重建入口）", ex);
            }
        }

        /// <summary>
        /// 显示条件 + 动态文字。
        /// ⚠️ 只有在"我的村 + 该村确已被烧毁"时出现：没有废墟就不该看到这个入口，
        ///   否则玩家会以为"重建"是通用按钮。
        /// </summary>
        private bool RebuildCondition(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (s == null || s.Village == null) return false;

                // 唯一归属出口（原生归玩家家族 **或** 已归附）—— ⛔ 别在这里手写 OwnerClan 比较
                if (!VillageAllegianceManager.IsPlayerControlledVillage(s)) return false;

                // 只有废墟才给重建
                if (s.Village.VillageState != Village.VillageStates.Looted) return false;

                args.optionLeaveType = GameMenuOption.LeaveType.Manage;
                args.Text = new TextObject(string.Format("重建被焚毁的村庄（{0} 金币）", RebuildCost));
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("重建村庄：菜单条件判定异常", ex);
                return false;
            }
        }

        /// <summary>
        /// 执行重建：**先检查金币 → 扣钱 → 走官方状态恢复**。
        /// ⚠️ 顺序必须是这样：钱不够时**一个字节都不该改**（不能先恢复状态再扣钱失败）。
        /// </summary>
        private void RebuildConsequence(MenuCallbackArgs args)
        {
            Settlement s = null;
            bool ok = false;
            try
            {
                s = Settlement.CurrentSettlement;
                if (s == null || s.Village == null) return;

                // 二次校验（菜单可能停留在旧状态上）
                if (!VillageAllegianceManager.IsPlayerControlledVillage(s)) return;
                if (s.Village.VillageState != Village.VillageStates.Looted) return;

                int gold = (Hero.MainHero != null) ? Hero.MainHero.Gold : 0;
                if (gold < RebuildCost)
                {
                    InformationManager.DisplayMessage(new InformationMessage(
                        string.Format("金币不足：重建需要 {0} 金币，你只有 {1}。", RebuildCost, gold)));
                    return;
                }

                int hearth = 0;
                try { hearth = (int)s.Village.Hearth; } catch { }

                GiveGoldAction.ApplyBetweenCharacters(Hero.MainHero, null, RebuildCost, true);
                ChangeVillageStateAction.ApplyBySettingToNormal(s);

                ok = true;
                MeritDebug.LogPermanent(LogTag, string.Format(
                    "{0} 重建完成｜花费 {1}｜原状态=Looted ⇒ Normal｜户数 {2}（刻意不动，靠每日自然增长）｜归属={3}",
                    s.Name, RebuildCost, hearth,
                    s.OwnerClan != null && s.OwnerClan.Leader != null ? s.OwnerClan.Leader.Name.ToString() : "?"));

                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                    "{0} 已重建完成（花费 {1} 金币）。", s.Name, RebuildCost), Colors.Green));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("重建村庄：执行异常（若已扣钱未恢复状态，请看下面这行日志核对）", ex);
                if (s != null)
                {
                    MeritDebug.LogPermanent(LogTag, string.Format(
                        "{0} 重建失败｜状态={1}｜异常已记入错误日志", s.Name, s.Village != null ? s.Village.VillageState.ToString() : "?"));
                }
            }
            finally
            {
                // 无论成败都把菜单刷一次：成功 ⇒ 入口消失；失败 ⇒ 条件重新评估（不留在旧画面上）
                try
                {
                    // 原地刷新（照原生写法 `args.MenuContext.GameMenu.StringId`）：成功 ⇒ 入口消失；
                    // ⛔ 别硬切到 `village` —— 会把玩家从"废墟"画面拽回普通村菜单。
                    string cur = (args != null && args.MenuContext != null && args.MenuContext.GameMenu != null)
                        ? args.MenuContext.GameMenu.StringId : null;
                    if (!string.IsNullOrEmpty(cur)) GameMenu.SwitchToMenu(cur);
                }
                catch { }
                if (!ok) { /* 失败已由上面留痕 / 提示，这里不重复刷屏 */ }
            }
        }
    }
}
