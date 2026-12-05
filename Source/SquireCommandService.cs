using System;
using Helpers;
using MeritMod.UI;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 【侍从指令 · 共享出口】—— 军务台「侍从调度台」面板与侍从对话**共用同一套指令入口**。
    ///
    /// ⚠️⚠️ **为什么必须有这个类（不要再写第二套业务）**：
    ///   面板与对话原来各自持有一份逻辑，而对话那侧全是 `SquireDialogCampaignBehavior` 的 **private**
    ///   方法（`DoToggleAutoRecruit` / `DoOrderRecruitPref` / `DoCreateOwnParty` / `DoDisbandParty` /
    ///   `OpenManageTroops` / `OpenManageEquipment`）⇒ 面板根本调不到，只有两条路：
    ///   "在面板里照抄一遍"（= 两处判据必然分叉）或"抽成共享出口"（本类）。
    ///   本项目纪律是后者：**同一件事只有一个出口**（同 `MeritHallStationService.SetHeadmanIdentity` 的口径）。
    ///
    /// ⚠️ **本类不做任何新能力**：全部转调既有出口 ——
    ///   `SquirePartyBrain.OrderXxx / OrderCancel / SetMode`、`SquireFollowBehavior.ToggleFollow`、
    ///   `SquireOrderPicker.Open*Picker`、`SquireRecruitPartyService.*`、`SquirePartyDisbandService`、
    ///   `SquireRecruitPrefPanelManager`（以及原生 `PartyScreenHelper` / `InventoryScreenHelper`）。
    ///   尤其：**"玩家在定居点内不开原生分兵/装备界面"这条限制原样保留**（对话侧的历史结论，见 `SquireDialogCampaignBehavior.MainInSettlement` 的注释），
    ///   本类**不**借面板之名把它放开 —— 那是未经授权的远程新能力。
    ///
    /// ⚠️ **本类不关任何界面**：`OpenNative` 只负责"把原生界面推上去"。
    ///   关调度台层 / 收尾遭遇（`OnSquireConversationLeave` / `CancelSuppressNextOverlay`）由**调用方**做，
    ///   因为那两件是"对话侧 / 面板侧各自的收尾"，口径不同（见 `SquireMarriageDialogHelper.Register` 第 5 参数那条纪律）。
    ///   ⚠️ 原生 `OpenScreenAsManageTroops` 与 `OpenScreenAsCreateClanPartyForHero` 都是
    ///   **`GameStateManager.PushState`**（v1.3 `PartyScreenHelper.cs:251/534`、v1.4 `:267/550` 实测），
    ///   **不是替换** ⇒ 旧界面仍在栈下、关掉新界面会被原生恢复。
    /// </summary>
    public static class SquireCommandService
    {
        // ───────────────────────── action 常量（面板与对话都只用这些串，别写字面量） ─────────────────────────

        /// <summary>跟随玩家</summary>
        public const string Follow = "Follow";
        /// <summary>召回：返回玩家身边（ReturnHome；与「解散」相对，部队保留）</summary>
        public const string Recall = "Recall";
        /// <summary>中止当前任务：有募兵任务走 `AbortJob`，否则 `OrderCancel`</summary>
        public const string Cancel = "Cancel";
        /// <summary>巡逻（走定居点选择弹窗）</summary>
        public const string Patrol = "Patrol";
        /// <summary>驻守（走定居点选择弹窗；只列玩家自己的据点）</summary>
        public const string Garrison = "Garrison";
        /// <summary>劫掠（走敌方城镇/城堡选择弹窗）</summary>
        public const string Raid = "Raid";
        /// <summary>袭扰（走敌方城镇/城堡选择弹窗）</summary>
        public const string Harass = "Harass";
        /// <summary>斩首（走敌方领主选择弹窗）</summary>
        public const string Assassinate = "Assassinate";
        /// <summary>自动募兵开关（切换 `SquireInfo.AutoRecruit`）</summary>
        public const string AutoRecruit = "AutoRecruit";
        /// <summary>限定募兵兵种（开 `SquireRecruitPrefPanel` 全局层）</summary>
        public const string RecruitPrefs = "RecruitPrefs";
        /// <summary>替我招募一批（原生兵种多选弹窗 → 派无队长募兵队）</summary>
        public const string Recruit = "Recruit";
        /// <summary>组建独立部队（原生建队分兵界面）</summary>
        public const string Create = "Create";
        /// <summary>解散独立部队（原生给兵界面；二次确认由调用方处理）</summary>
        public const string Disband = "Disband";
        /// <summary>管理部队（原生给兵界面）</summary>
        public const string Troops = "Troops";
        /// <summary>管理装备（原生装备界面）</summary>
        public const string Equipment = "Equipment";

        public static bool IsAllowed(string action)
        {
            // ⭐ 指令合流：唯一真源在 `SquireCommandTable`，本方法只转调。
            return SquireCommandTable.IsKnown(action);
        }

        /// <summary>通用「这个侍从没有独立部队」提示（对话框与面板同一句话，避免两处文案分叉）</summary>
        private const string NoIndependentPartyReason = "该侍从当前没有独立部队，先让他带领一支部队再下达指令。";

        // ───────────────────────── ① 共享守卫 ─────────────────────────

        /// <summary>
        /// 【共享守卫 · 唯一出口】该侍从现在能不能执行这个 action。
        /// 返回 <c>""</c> = 可以；否则返回**给人看的拒绝理由**（面板置灰用它做 Tooltip、对话侧用它做提示，同一句话）。
        ///
        /// ⚠️ 判据全部**转调既有唯一出口**，本方法自己**不新造判据**（"同一概念多处判据 = 只改一处等于没改"）：
        ///   · 是不是我们的侍从 ⇒ `SquireManager.IsSquire`
        ///   · 有没有独立部队 ⇒ `SquireFollowBehavior.GetIndependentParty`
        ///   · 被俘 / 待重建 ⇒ `SquireInfo.CapturedAwaitRelease` / `PendingRebuild`
        ///   · 驻留荣军院 ⇒ `MeritHallStationService.IsStationed`
        ///   · 募兵任务在跑 ⇒ `SquireRecruitPartyService.HasActiveJob`
        ///   · 编制名额 / 位阶 ⇒ `SquireRank.GetSquirePartyCapacity` / `GetCurrentSquirePartyCount` / `GetRank`
        ///
        /// ⚠️ 日志走 `MeritDebug.Log`（**不再套门控自检**）：本方法会被面板每次刷新调用，
        ///   属热路径，按项目纪律"日志只在状态变化时打"由门面节流，这里不逐帧刷屏。
        /// </summary>
        public static string GetBlockedReason(Hero hero, string action)
        {
            try
            {
                // ⭐ 指令合流：规格集中在 `SquireCommandTable`（唯一真源）。本方法只按**固定顺序**查字段，
                //   ⛔ 不要再往下写 `action == Xxx` 的串 —— 要加指令就加表里一行。
                SquireCommandSpec spec = SquireCommandTable.Find(action);
                if (spec == null) return "未知指令，本次未执行。";
                if (!MeritModSettings.SquireSystemOn) return "侍从功能已关闭。";
                if (hero == null) return "没有指定侍从。";

                // ── 身份：只对"我们的人"开放（面板列表本身就只应列出侍从）──
                if (!SquireManager.IsSquire(hero))
                    return "这位不是您的侍从，无法从这里差遣。";

                SquireInfo info = SquireManager.GetSquireByHero(hero);
                if (info == null) return "这位侍从的档案还没建好，稍后再试。";

                string name = HeroName(hero);

                // ── 被俘 / 待重建：任何指令都没意义（但"召回"允许，与家族界面「召回部队」同口径）──
                if (!hero.IsAlive) return "该侍从已阵亡。";
                if (hero.IsPrisoner || hero.PartyBelongedToAsPrisoner != null || info.CapturedAwaitRelease)
                    return name + "眼下被俘未回，等他被放回来再差遣。";
                if (info.PendingRebuild && !spec.AllowWhenPendingRebuild)
                    return name + "的部队刚被击溃、正在重整，等他在您身边收拢好队伍再下令。";

                // ── 驻留荣军院：没有独立部队，且人不在编制里 ──
                if (MeritHallStationService.IsStationed(info))
                    return name + "正在荣军院当头人，先「召回」他回队再差遣。";

                // ── 募兵任务在跑：整体收口（对话侧本来就把选项截到只剩"中止"）──
                bool onRecruitJob = SquireRecruitPartyService.HasActiveJob(hero);
                if (onRecruitJob)
                {
                    if (spec.RecruitPolicy == RecruitJobPolicy.BlockAsJobAction)
                        return name + "手上的募兵任务还没结束，等他回来再说吧。";
                    if (spec.RecruitPolicy == RecruitJobPolicy.BlockAsOtherAction)
                        return name + "正在募兵途中，先「中止募兵」或等他回来，再给他别的差遣。";
                }

                // ── 带队类：必须有"他的"独立部队 ──
                if (spec.NeedsParty)
                {
                    MobileParty mp = SquireFollowBehavior.GetIndependentParty(info);
                    if (mp == null) return NoIndependentPartyReason;
                }

                // 战团队员协同期间由战团队长统一调度，屏蔽个人军事行动指令（防止假反馈）；保留建队/管兵/换装/召回/个人补兵
                if (WarbandManager.IsMember(hero))
                {
                    bool isMilitaryOrder = action == Follow || action == Cancel
                        || action == Patrol || action == Garrison
                        || action == Raid || action == Harass || action == Assassinate;
                    if (isMilitaryOrder)
                    {
                        var wb = WarbandManager.GetWarbandByHero(hero);
                        return string.Format("{0} 正在战团「{1}」中随队长协同行动，请通过「战团指令」统一调度或先移出战团。",
                            name, wb != null ? wb.Name : "战团");
                    }
                }

                // ── 组建：位阶 + 编制名额（与 `DoCreateOwnParty` 同判据、同阈值）──
                if (spec.IsCreateParty)
                {
                    if (hero.PartyBelongedTo != MobileParty.MainParty)
                        return name + "不在玩家主队，不能从这里组建部队。";
                    if (SquireFollowBehavior.GetIndependentParty(info) != null)
                        return name + "已经有自己的部队了。";
                    int cap = SquireRank.GetSquirePartyCapacity();
                    int cur = SquireRank.GetCurrentSquirePartyCount();
                    if (cur >= cap)
                        return string.Format("侍从部队已达上限（{0}/{1}），提升家族等级后可派出更多。", cur, cap);
                }

                // ── 城内限制：**原样保留**（2026-09 对话侧定案：定居点内开原生分兵/装备界面会锁大地图键盘）──
                //   ⚠️ 这只对"要自己开原生界面"的 action 生效，指令类（巡逻/劫掠…）在城内照旧可下。
                if (spec.BlockedInSettlement && MainInSettlement())
                    return "眼下在城里人多眼杂，点兵编伍、分发装备都施展不开，等出了城、回到大地图上再吩咐。";

                return "";
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireCommandService.GetBlockedReason异常", ex);
                return "指令校验出错，本次未执行。";
            }
        }

        // ───────────────────────── ② 只有指令的 action（不需要原生界面） ─────────────────────────

        /// <summary>
        /// 执行一个"纯指令" action。返回 false = 被守卫拦下或出口拒绝（理由已打到屏幕/日志），调用方只需刷新态势。
        /// ⚠️ 目标选择弹窗（`SquireOrderPicker.Open*`）**不在本方法里把关**：
        ///   原生 `MultiSelectionInquiry` 需要在自己的回调栈里跑，本方法只负责"把它弹出去"。
        /// </summary>
        public static bool Execute(Hero hero, string action)
        {
            try
            {
                string blocked = GetBlockedReason(hero, action);
                if (!string.IsNullOrEmpty(blocked))
                {
                    MeritDebug.Log("侍从AI", string.Format("[调度台] 指令被拦住：{0}｜action={1}｜{2}",
                        HeroName(hero), action, blocked));
                    InformationManager.DisplayMessage(new InformationMessage(blocked));
                    return false;
                }

                switch (action)
                {
                    // ── 通用 ──
                    case Follow:
                        // ⚠️ 与对话「跟随我 / 你自由行动吧」**同一个出口**（`ToggleFollow` 内部还会自愈被原生置空的队领袖）
                        SquirePartyBrain.SetMode(hero, SquirePartyMode.Follow);
                        return true;

                    case Recall:
                        if (SquireFollowBehavior.GetIndependentParty(SquireManager.GetSquireByHero(hero)) == null)
                        {
                            InformationManager.DisplayMessage(new InformationMessage(
                                HeroName(hero) + "眼下没有在外的部队，无需召回；先让他带一支部队吧。"));
                            return false;
                        }
                        // 召回 = 返回玩家身边（部队保留）；到位后由 `CheckReturnHomeArrivals` 自动转 Follow
                        SquirePartyBrain.SetMode(hero, SquirePartyMode.ReturnHome);
                        return true;

                    case Cancel:
                        // ⭐ 与家族界面「召回部队」/ 对话「中止募兵任务」共用 `AbortJob` 一条实现
                        if (SquireRecruitPartyService.HasActiveJob(hero))
                            return SquireRecruitPartyService.AbortJob(hero, "玩家中止（调度台）");
                        SquirePartyBrain.OrderCancel(hero);
                        return true;

                    // ── 防守（弹定居点单选窗）──
                    case Patrol:
                        SquireOrderPicker.OpenPatrolPicker(hero);
                        return true;
                    case Garrison:
                        SquireOrderPicker.OpenGarrisonPicker(hero);
                        return true;

                    // ── 进攻（弹目标单选窗）──
                    case Raid:
                        SquireOrderPicker.OpenRaidPicker(hero);
                        return true;
                    case Harass:
                        SquireOrderPicker.OpenHarassPicker(hero);
                        return true;
                    case Assassinate:
                        SquireOrderPicker.OpenAssassinatePicker(hero);
                        return true;

                    // ── 募兵三件套 ──
                    case AutoRecruit:
                    {
                        // ⚠️ 这一段原来只存在于 `SquireDialogCampaignBehavior.DoToggleAutoRecruit`（private）
                        //   ⇒ 抽到这里，对话侧改为转调，**避免第二套业务**。
                        SquireInfo info = SquireManager.GetSquireByHero(hero);
                        if (info == null) return false;
                        info.AutoRecruit = !info.AutoRecruit;
                        SetPlayerTitleVariable(hero);   // 对话紧跟的"切换结果"AI 行要用 `{PLAYER_TITLE}`
                        MeritDebug.Log("侍从AI", string.Format("[调度台] 自动募兵已{0}：{1}",
                            info.AutoRecruit ? "开启" : "关闭", HeroName(hero)));
                        return true;
                    }

                    case RecruitPrefs:
                        // 全局层（order=1000000），**不属于任何 Screen** ⇒ 不必延后到下一帧
                        SquireRecruitPrefPanelManager.OpenByHero(hero);
                        return true;

                    case Recruit:
                        // 原生兵种多选弹窗 → 派无队长募兵队（内部自带"已有任务就提示并退出"的守卫）
                        SquireRecruitPartyService.OpenTroopPicker(hero);
                        return true;

                    default:
                        MeritModSubModule.LogError(string.Format(
                            "SquireCommandService.Execute: 未知 action「{0}」（该走 OpenNative 的请勿传到这里）", action), null);
                        return false;
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError(string.Format("SquireCommandService.Execute异常（action={0}）", action), ex);
                return false;
            }
        }

        // ───────────────────────── ③ 需要"推原生界面"的 action ─────────────────────────

        /// <summary>
        /// 打开原生界面（组建 / 解散 / 管理部队 / 管理装备）。
        ///
        /// ⚠️⚠️ **只供"已经退出军务台 Hub（或本来就站在部队界面上）"的调用方使用**：
        ///   本方法**不关任何层、不收尾遭遇** —— 那两件由调用方做（见类注释）。
        ///   ⚠️ 原生这两个入口都是 `GameStateManager.PushState`，**旧界面不会被替换**，
        ///      关掉新界面后原生会把下面的界面恢复出来。
        ///
        /// ⚠️ `Disband` 的**二次确认由调用方（面板）负责** —— 原生对话那条二次确认节点
        ///   （`squire_disband_confirm`）是对话专属，本方法不复制它。
        /// ⚠️ `SquirePartyDisbandService` 内部是**单例待办**（`_pendingHeroId`）：重复 `Begin` 会整体覆盖上一笔，
        ///   所以这里先查 `HasPending` 并拒绝，属于"失败留痕"而不是静默。
        /// </summary>
        public static bool OpenNative(Hero hero, string action)
        {
            try
            {
                string blocked = GetBlockedReason(hero, action);
                if (!string.IsNullOrEmpty(blocked))
                {
                    MeritDebug.Log("侍从AI", string.Format("[调度台] 原生界面被拦住：{0}｜action={1}｜{2}",
                        HeroName(hero), action, blocked));
                    InformationManager.DisplayMessage(new InformationMessage(blocked));
                    return false;
                }

                SquireInfo info = SquireManager.GetSquireByHero(hero);
                if (info == null) return false;

                switch (action)
                {
                    case Create:
                    {
                        // 建队前唯一性守卫：清理非主队残留与主队重复计数，避免原生建队后主队留副本（复制人）
                        MeritStateSelfHealService.EnsureHeroUniqueInParties(hero, MobileParty.MainParty, "建队前");
                        // 建队分兵：精确转移时把玩家拨给新队的兵定向到该侍从的 clanparty 位置
                        // （与 `DoCreateOwnParty` 的收尾**同源**：撤掉「拦界面恢复」标记再开）
                        MeritScreenHelper.CancelSuppressNextOverlay();
                        PartyScreenSession.SetPendingCreateParty(hero.StringId);
                        PartyScreenHelper.OpenScreenAsCreateClanPartyForHero(hero);
                        MeritModSubModule.LogInfo(string.Format(
                            "[调度台] 已请求打开原生建队界面（{0}）—— 若界面没出现，问题在原生侧条件（本行是唯一判据）",
                            HeroName(hero)));
                        return true;
                    }

                    case Disband:
                    {
                        if (SquirePartyDisbandService.HasPending)
                        {
                            InformationManager.DisplayMessage(new InformationMessage(
                                "上一支部队的解散流程还没结束，先关掉部队界面再操作。"));
                            MeritModSubModule.LogError(
                                "SquireCommandService.OpenNative(Disband)：已有待收尾的解散流程，本次拒绝（防覆盖 _pendingHeroId）", null);
                            return false;
                        }
                        MobileParty mp = SquireFollowBehavior.GetIndependentParty(info);
                        if (mp == null) return false;
                        MeritScreenHelper.CancelSuppressNextOverlay();
                        if (!SquirePartyDisbandService.Begin(hero, mp))
                        {
                            InformationManager.DisplayMessage(new InformationMessage("没能打开部队界面，解散未执行。"));
                            return false;
                        }
                        return true;
                    }

                    case Troops:
                    {
                        MobileParty mp = SquireFollowBehavior.GetIndependentParty(info);
                        if (mp == null) return false;
                        MeritScreenHelper.CancelSuppressNextOverlay();
                        PartyScreenHelper.OpenScreenAsManageTroops(mp);
                        return true;
                    }

                    case Equipment:
                    {
                        MobileParty mp = SquireFollowBehavior.GetIndependentParty(info);
                        if (mp == null) return false;
                        if (hero.CharacterObject == null || PartyBase.MainParty == null) return false;
                        MeritScreenHelper.CancelSuppressNextOverlay();
                        // 左 = 侍从角色装备，右 = 玩家背包（与 `OpenManageEquipment` 同参数）
                        InventoryScreenHelper.OpenScreenAsInventoryOf(PartyBase.MainParty, mp.Party, hero.CharacterObject);
                        return true;
                    }

                    default:
                        MeritModSubModule.LogError(string.Format(
                            "SquireCommandService.OpenNative: 未知 action「{0}」（纯指令请走 Execute）", action), null);
                        return false;
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError(string.Format("SquireCommandService.OpenNative异常（action={0}）", action), ex);
                return false;
            }
        }

        // ───────────────────────── 工具 ─────────────────────────

        /// <summary>
        /// 玩家当前是否在定居点内（城镇/城堡/村庄菜单栈）。
        /// ⚠️ 判据与 `SquireDialogCampaignBehavior.MainInSettlement()` **完全一致**（同一句话：
        ///   此状态下开原生分兵/装备界面会造成大地图键盘输入被锁）—— 这里只是让共享出口也能读到它，
        ///   **不是放宽**：对话侧那条"城内走劝阻台词"的选项分支保持原样。
        /// </summary>
        public static bool MainInSettlement()
        {
            try
            {
                MobileParty main = MobileParty.MainParty;
                return main != null && main.CurrentSettlement != null;
            }
            catch { return false; }
        }

        /// <summary>
        /// 把该侍从对玩家的称呼写进对话全局变量 `PLAYER_TITLE`。
        /// ⚠️ 这是**对话专属副作用**（面板不需要），但取值的唯一出口在 `SquireInfo.PlayerTitle`
        ///   （兜底 `SquireInfo.DefaultPlayerTitle`）—— 与 `SquireDialogCampaignBehavior.GetSquireTitle` 同口径，
        ///   两处都读同一个属性，**不复制判据**。
        /// </summary>
        public static void SetPlayerTitleVariable(Hero hero)
        {
            try
            {
                SquireInfo info = SquireManager.GetSquireByHero(hero);
                GameTexts.SetVariable("PLAYER_TITLE",
                    (info != null && !string.IsNullOrEmpty(info.PlayerTitle))
                        ? info.PlayerTitle : SquireInfo.DefaultPlayerTitle);
            }
            catch { }
        }

        private static string HeroName(Hero h)
        {
            try
            {
                if (h == null) return "（未知）";
                if (h.Name != null) return h.Name.ToString();
            }
            catch { }
            return "侍从";
        }
    }
}
