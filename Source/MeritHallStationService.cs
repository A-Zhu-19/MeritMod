using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 荣军院 · 侍从驻留服务（模块2 第一步）
    ///
    /// 【定位】驻留者 = 荣军院的**私人头人 / 直控的村庄领导者**：
    ///   · 真·原生头人身份（`Occupation.Headman`），走原生名流体系（会出现在村庄场景/人物列表/招募栏位）
    ///   · 但**禁止发布任务**（见 MeritHallIssueBlocker）
    ///   · 用 `squire_` 前缀天然区分「侍从头人」与「普通头人」
    ///   · **不计入原生头人数量**（原生统计读 `CharacterObject.Occupation`，侍从那个仍是 Lord）⇒ 天然是"额外头人"
    ///
    /// 【唯一允许驻留的前提】侍从**本人进了玩家队伍**（`PartyBelongedTo == MainParty`）。
    ///   ⚠️ `SquirePartyMode` 的 0~7 与 9 **全部**是"侍从带着自己的队伍"的状态（`Follow` 也只是他的队在跟着玩家跑），
    ///      这些状态一律**不允许**驻留 ⇒ 因此驻留全程**不涉及销毁部队**（他本来就没有自己的部队）。
    ///
    /// 【驻留动作顺序（不能错）】见 Station()：
    ///   ① 从玩家队伍移出 → ② 进入荣军院 → ③ 设头人身份 → ④ Power 拉满（规避每天 2% 被抹除）
    ///
    /// 【依据（反编译 v1.4.8）】
    ///   · `Hero.SetNewOccupation`（Hero.cs:1278-1283）—— 唯一职业写入口，会发 HeroOccupationChangedEvent
    ///   · `Hero.AddPower`（Hero.cs:1296，public）
    ///   · `EnterSettlementAction.ApplyForCharacterOnly(Hero, Settlement)`（EnterSettlementAction.cs:96-100）
    ///     —— 内部就是 `hero.StayingInSettlement = settlement`（setter 自带 Add/RemoveHeroWithoutParty）
    ///   · `Hero.PartyBelongedTo`（判断"人在玩家队伍里"；原生同款用法见 DefaultHeroAgentLocationModel.cs:16）
    ///   · `MobileParty.MemberRoster.RemoveTroop(CharacterObject)`（原生同款见 DisableHeroAction.cs:19）
    ///   · 抹除分支：`NotablesCampaignBehavior.CheckAndMakeNotableDisappear`（:295-307），
    ///     触发条件是 `Power < NotableDisappearPowerLimit`（=100，DefaultNotablePowerModel.cs:41），
    ///     概率 `(100-Power)/100 × 0.02` ⇒ **Power 拉高即永不触发**
    /// </summary>
    public static class MeritHallStationService
    {
        /// <summary>驻留时给头人加到的 Power 下限。原生抹除阈值是 100（NotableDisappearPowerLimit），
        /// 留足余量避免被其它逻辑扣下去。</summary>
        private const float HeadmanPowerFloor = 150f;

        // ───────────────────────── 查询 ─────────────────────────

        /// <summary>该侍从档案是否处于驻留状态（给遍历 SquireManager.Squires 的地方用）</summary>
        public static bool IsStationed(SquireInfo info)
        {
            try
            {
                return info != null
                    && info.PartyModeRaw == (int)SquirePartyMode.Stationed
                    && !string.IsNullOrEmpty(info.StationedHallId);
            }
            catch { return false; }
        }

        /// <summary>该侍从是否处于驻留状态</summary>
        public static bool IsStationed(Hero hero)
        {
            try
            {
                SquireInfo info = SquireManager.GetSquireByHero(hero);
                return info != null
                    && info.PartyModeRaw == (int)SquirePartyMode.Stationed
                    && !string.IsNullOrEmpty(info.StationedHallId);
            }
            catch { return false; }
        }

        /// <summary>该英雄是否「荣军院侍从头人」（= 驻留中的侍从）。
        /// 这就是"区分侍从头人与普通头人"的唯一判定：<c>IsHeadman &amp;&amp; IsSquire</c>。</summary>
        public static bool IsHallHeadman(Hero hero)
        {
            try { return hero != null && hero.IsHeadman && SquireManager.IsSquire(hero); }
            catch { return false; }
        }

        /// <summary>某荣军院（或全部，hall 传 null）当前驻留的侍从数。
        /// ⚠️ 2026-09-27：**侍女不算头人** ⇒ 这里跳过她（她的 +10% 由 `MeritTavernIncomeService` 单独加，
        ///    避免"既算头人又算侍女"重复给加成）。</summary>
        public static int CountStationed(Settlement hall = null)
        {
            int n = 0;
            try
            {
                if (SquireManager.Squires == null) return 0;
                for (int i = 0; i < SquireManager.Squires.Count; i++)
                {
                    SquireInfo info = SquireManager.Squires[i];
                    if (info == null || string.IsNullOrEmpty(info.StationedHallId)) continue;
                    if (hall != null && info.StationedHallId != hall.StringId) continue;
                    if (IsMaidInfo(info)) continue;        // 侍女是"职位"，不是头人
                    n++;
                }
            }
            catch { }
            return n;
        }

        /// <summary>该档案是不是"正在当值的侍女"（职位，不是头人）。
        /// ⚠️ 被玩家带走后就不再算职位（见 `MeritHallMaidService.IsActiveMaid`）。</summary>
        private static bool IsMaidInfo(SquireInfo info)
        {
            return MeritHallMaidService.IsActiveMaid(info);
        }

        /// <summary>能否驻留。reason 为不能的原因（可直接给玩家看）</summary>
        public static bool CanStation(Hero hero, Settlement hall, out string reason)
        {
            reason = null;
            if (hero == null) { reason = "无效的侍从"; return false; }
            if (!SquireManager.IsSquire(hero)) { reason = "只有侍从可以驻留荣军院"; return false; }
            if (!hero.IsAlive) { reason = "该侍从已不在人世"; return false; }
            if (hero.IsPrisoner) { reason = "该侍从正处于被俘状态"; return false; }
            if (hall == null || !MeritHallManager.IsMeritHall(hall)) { reason = "这里不是荣军院"; return false; }
            if (IsStationed(hero)) { reason = "该侍从已经在荣军院驻留中"; return false; }

            // ⚠️ 唯一允许：本人就在玩家队伍里（没有自己的部队）
            if (hero.PartyBelongedTo != MobileParty.MainParty)
            {
                reason = "该侍从正带着自己的部队。请先解除带队（让他回到你的队伍）再驻留。";
                return false;
            }
            return true;
        }

        // ───────────────────────── 驻留 / 召回 ─────────────────────────

        /// <summary>
        /// 自愈：确保驻留头人的支持者始终是玩家家族。
        /// 原生每日 tick（`NotablesCampaignBehavior.UpdateNotableSupport`）按「与原支持家族领袖的关系」
        /// 随机清空支持者（概率 `(50-r)/500`），清空后同一天还会遍历其他家族尝试投靠。
        /// 我们晋升时已把侍从与玩家关系设为 100 ⇒ 原生公式恒为假，正常永不触发；
        /// 本方法只兜「玩家误点解除约定对话」等意外路径。返回被修正的人数。
        /// </summary>
        public static int EnsureStationedSupporters()
        {
            int fixedCount = 0;
            try
            {
                foreach (SquireInfo info in SquireManager.Squires)
                {
                    if (info == null || !IsStationed(info)) continue;
                    if (IsMaidInfo(info)) continue;      // 侍女不是权贵，不参与"支持者"那套
                    Hero hero = MeritDataManager.FindBoundHero(info.HeroStringId);
                    if (hero == null || !hero.IsAlive) continue;
                    try
                    {
                        if (hero.SupporterOf != Clan.PlayerClan)
                        {
                            hero.SupporterOf = Clan.PlayerClan;
                            fixedCount++;
                            MeritDebug.Log("荣军院", string.Format(
                                "支持者自愈：{0} 的支持者被重置为玩家家族", hero.StringId));
                        }
                    }
                    catch { /* 单个失败不影响其余 */ }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("EnsureStationedSupporters异常", ex);
            }
            return fixedCount;
        }

        /// <summary>
        /// 驻留：把侍从变成荣军院的私人头人。
        /// ⚠️ 步骤顺序不能改（先把人从玩家队伍移出，再进定居点，最后改身份）。
        /// </summary>
        public static bool Station(Hero hero, Settlement hall, out string reason)
        {
            if (!CanStation(hero, hall, out reason)) return false;

            SquireInfo info = SquireManager.GetSquireByHero(hero);
            if (info == null) { reason = "找不到该侍从的档案"; return false; }

            try
            {
                // ① 从玩家队伍移出（他本来就没有自己的部队，所以无需 DestroyPartyAction）
                MobileParty.MainParty.MemberRoster.RemoveTroop(hero.CharacterObject);

                // ② ⚠️⚠️ 必须**先改身份、再进定居点**！顺序反了头人就进不了 Settlement.Notables（招募栏位也不会出现）。
                //    原因：`Settlement.AddHeroWithoutParty` 内部会调 `CollectNotablesToCache()`，
                //    它按 `item.IsNotable` 过滤（Settlement.cs:933-943）。若先驻留，那一刻 Occupation 还是 Lord ⇒ 不进 Notables；
                //    而 `SetNewOccupation` 自己**不会**触发 Notables 重建（只有 Add/RemoveHeroWithoutParty 会）。
                hero.SetNewOccupation(Occupation.Headman);

                // ③ 进入荣军院（= hero.StayingInSettlement = hall；setter 自动 AddHeroWithoutParty
                //    → CollectNotablesToCache，此刻 IsNotable 已为 true ⇒ 正确进入 Notables / 招募栏位）
                EnterSettlementAction.ApplyForCharacterOnly(hero, hall);

                // ④ 加固：Power 拉高 ⇒ 永不进入「名流消失」分支（每天 2% 抹除）
                //    HomeSettlement 由原生 Hero.UpdateHomeSettlement 依 IsNotable + CurrentSettlement 自动设置，
                //    这里不动它（避免额外风险）。
                try
                {
                    if (hero.Power < HeadmanPowerFloor) hero.AddPower(HeadmanPowerFloor - hero.Power);
                }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("MeritHallStationService 加固Power异常", ex);
                }

                // ④-2 支持者固定为玩家家族：头人属权贵（`IsNotable` 含 Headman），若留 null，
                //      反会被原生每日 tick 遍历 NonBanditFactions 分配给别的家族。
                //      设成玩家家族后，原生流失公式 `(50-r)/500` 在关系 100 时恒为假 ⇒ 永远不变。
                try
                {
                    hero.SupporterOf = Clan.PlayerClan;
                    MeritDebug.Log("荣军院", string.Format("设置支持者=玩家家族（与玩家关系={0}）",
                        (int)hero.GetRelation(Clan.PlayerClan.Leader)));
                }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("MeritHallStationService 设置支持者异常", ex);
                }

                // ⑤ 落库状态
                info.StationedHallId = hall.StringId;
                info.PartyModeRaw = (int)SquirePartyMode.Stationed;

                MeritDebug.Log("荣军院", string.Format("{0} 已驻留荣军院 {1}，成为私人头人（Power={2:F0}）",
                    hero.StringId, hall.StringId, hero.Power));
                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                    "{0} 已驻留荣军院，成为这里的头人。", hero.Name)));
                return true;
            }
            catch (Exception ex)
            {
                reason = "驻留过程中发生异常（详见运行日志）";
                MeritModSubModule.LogError("MeritHallStationService.Station异常", ex);
                return false;
            }
        }

        // ───────────────────── 头人身份（**唯一出口** · 2026-10-09 收口）─────────────────────

        /// <summary>
        /// 本院现在还能不能再封一位**贵族**头人（= 三级院 + 贵族栏位未满）。
        /// ⚠️ **唯一出口** —— 侍从对话的选项条件、村庄菜单、头人管理面板**一律调它**，禁止各写一份。
        /// </summary>
        public static bool CanBeNobleHeadman(Settlement hall, out string reason)
        {
            reason = null;
            if (hall == null || !MeritHallManager.IsMeritHall(hall)) { reason = "这里不是荣军院"; return false; }
            MeritHallRecord rec = MeritHallManager.FindHall(hall);
            if (rec == null) { reason = "找不到这座荣军院的记录"; return false; }
            int slots = MeritHallManager.GetNobleSlots(rec.Level);
            if (slots <= 0) { reason = "贵族栏位要三级荣军院才有，先扩建吧"; return false; }
            int nobles = MeritHallManager.CountNobleHeadmen(hall);
            if (nobles >= slots) { reason = string.Format("贵族栏位已满（{0}/{1}）", nobles, slots); return false; }
            return true;
        }

        /// <summary>
        /// 切换某位驻留头人的身份（平民 ⇄ 贵族）—— **身份的唯一出口**（2026-10-09 收口）。
        ///
        /// 【为什么要收口】改之前"设/换身份"写在**两处**：驻留那一刻在侍从对话行为里直接
        ///   `info.IsNobleHeadman = _pendingNobleStation`（**无任何校验**），切换那一刻在村庄菜单的私有方法里
        ///   （自带贵族栏位校验）⇒ 同一件事两套口径；而且新增入口只要"忘了设"，新头人就会**静默按平民**
        ///   （不报错、不提示 —— 典型的"接口不一导致状态不一致"）。现在一律走这里：
        ///   **栏位校验 / 日志 / 屏幕提示全在本方法内**。
        /// </summary>
        /// <param name="hall">他驻留的那座荣军院（**由调用方传入**：村庄菜单与对话都知道当前村，
        /// 免得再写一处"按 id 反查院"的旁路）</param>
        public static bool SetHeadmanIdentity(Hero hero, Settlement hall, bool asNoble, out string reason)
        {
            reason = null;
            if (hero == null) { reason = "无效的侍从"; return false; }
            if (!IsStationed(hero)) { reason = "该侍从并未驻留荣军院（头人身份只在当值这一刻才有意义）"; return false; }
            if (hall == null || !MeritHallManager.IsMeritHall(hall)) { reason = "这里不是荣军院"; return false; }

            SquireInfo info = SquireManager.GetSquireByHero(hero);
            if (info == null) { reason = "找不到该侍从的档案"; return false; }

            // ⚠️ **当值中**的侍女是「职位」不是头人（她本来就不该出现在头人列表里；这里是防回归的兜底）
            if (MeritHallMaidService.IsActiveMaid(info))
            {
                reason = "她是本院的侍女（职位），不属于头人身份，不能切换。";
                return false;
            }

            // 已经是目标身份 ⇒ 幂等成功（不重复写、不重复刷屏）
            if (info.IsNobleHeadman == asNoble) return true;

            if (asNoble && !CanBeNobleHeadman(hall, out reason)) return false;

            try
            {
                info.IsNobleHeadman = asNoble;
                MeritDebug.Log("荣军院", string.Format("头人身份：{0} → {1}（{2}）",
                    hero.StringId, asNoble ? "贵族" : "平民", hall.StringId));
                InformationManager.DisplayMessage(new InformationMessage(asNoble
                    ? "这位头人现在是贵族身份了" : "这位头人改回平民身份了"));
                return true;
            }
            catch (Exception ex)
            {
                reason = "切换头人身份时发生异常（详见运行日志）";
                MeritModSubModule.LogError("MeritHallStationService.SetHeadmanIdentity异常", ex);
                return false;
            }
        }

        /// <summary>
        /// 驻留（**带身份**版本）—— 2026-10-09 起**所有入口都用它**。
        /// ⚠️ 与三参版 `Station` 的唯一区别：把「驻留 + 设身份」做成**一次事务**，
        ///   且**贵族栏位不可行时直接拒绝、不驻留**（避免产生"人进来了、身份却没落上"的中间态）。
        /// </summary>
        public static bool Station(Hero hero, Settlement hall, bool asNoble, out string reason)
        {
            // ① 先判身份可行性 —— 在动任何状态之前
            if (asNoble && !CanBeNobleHeadman(hall, out reason)) return false;

            // ② 驻留（走既有三参版，步骤顺序一行不改）
            if (!Station(hero, hall, out reason)) return false;

            // ③ 设身份（此时已确认可行；失败只可能是异常 ⇒ 如实回报，但**不回退驻留** —— 人已经进村了）
            string idReason;
            if (!SetHeadmanIdentity(hero, hall, asNoble, out idReason))
            {
                reason = idReason;
                MeritDebug.Log("荣军院", string.Format(
                    "⚠️ {0} 已驻留，但身份设置未成功：{1}", hero.StringId, idReason));
            }
            return true;
        }

        /// <summary>召回：把驻留的侍从恢复成普通侍从（回到玩家队伍）。
        /// 反向执行：清头人身份 → 离开定居点 → 加回玩家队伍 → 落库 Follow。
        /// ⚠️ 侍女也**允许被召回**（维护者 2026-09-27：「玩家也可以把她带在身边，带走的话就取消一切限制，
        ///   作为普通侍女侍从」）⇒ 带走之后她不再当值：酒馆 +10% 与酒馆侍女位自动失效（判据都是
        ///   `MeritHallMaidService.IsPostActive`），她也恢复成能带队/能跟随/能改派的普通侍从。
        ///   唯一保留的一条：**那座院全局只出过这一位**（`MaidHeroStringId` 不因召回而清空 ⇒ 不会再招第二个）。
        /// ⚠️ `force` 仍保留给**搬迁/撤销**这类内部流程（语义上等同普通召回，留参数是为了以后有特殊策略时不改签名）。</summary>
        public static bool Recall(Hero hero, out string reason, bool force = false)
        {
            reason = null;
            if (hero == null) { reason = "无效的侍从"; return false; }
            if (!IsStationed(hero)) { reason = "该侍从并未驻留荣军院"; return false; }

            SquireInfo info = SquireManager.GetSquireByHero(hero);
            if (info == null) { reason = "找不到该侍从的档案"; return false; }

            // 侍女：带走 = 她不再当值（不留日志噪声，但留一行便于排查"她为什么没有 +10%"）
            try
            {
                if (MeritHallMaidService.IsHallMaid(hero))
                    MeritDebug.Log("侍从AI", string.Format(
                        "侍女 {0} 已被召回 ⇒ 不再当值（本院酒馆 +10% 与侍女位随之失效；本院不会再出第二位）",
                        hero.StringId));
            }
            catch { }

            try
            {
                // ① 先恢复职业（否则读档时的 clan 缓存重建路径会按 Headman 走）
                hero.SetNewOccupation(Occupation.Lord);

                // ①-2 解除支持者关系：不再是权贵，就不该留在玩家家族的支持者缓存里
                //      （否则 Clan.PlayerClan.SupporterNotables 会残留幽灵条目）
                try { hero.SupporterOf = null; } catch { }

                // ② 离开荣军院
                if (hero.StayingInSettlement != null)
                    LeaveSettlementAction.ApplyForCharacterOnly(hero);

                // ③ 加回玩家队伍。
                // ⚠️ 必须用**官方 Action**：`MemberRoster.AddToCounts(heroCharacter, 1)` 对英雄
                //    只加名册计数、**不会建立 PartyBelongedTo 绑定**，会留下"游离英雄"——
                //    表现为 SquireInfo 说 Follow、但 PartyBelongedTo/StayingInSettlement 都是 null，
                //    家族界面状态异常、英雄点不动、不可用（2026-09-14 实测踩过）。
                TaleWorlds.CampaignSystem.Actions.AddHeroToPartyAction.Apply(
                    hero, MobileParty.MainParty, false);

                // 兜底：官方 Action 未生效时（满员等外部拦截）显式补一次
                if (hero.PartyBelongedTo != MobileParty.MainParty)
                {
                    MobileParty.MainParty.MemberRoster.AddToCounts(hero.CharacterObject, 1, false);
                    TaleWorlds.CampaignSystem.Actions.AddHeroToPartyAction.Apply(
                        hero, MobileParty.MainParty, false);
                }

                ClearStationFlags(info);

                MeritDebug.Log("荣军院", string.Format("{0} 已从荣军院召回", hero.StringId));
                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                    "{0} 已被召回，回到你的队伍。", hero.Name)));
                return true;
            }
            catch (Exception ex)
            {
                reason = "召回过程中发生异常（详见运行日志）";
                MeritModSubModule.LogError("MeritHallStationService.Recall异常", ex);
                return false;
            }
        }
        /// <summary>召回收尾（**内部共用**）：清掉"驻留"标记并落库 Follow。
        /// ⚠️ `Recall`（正门）与 `FinishExternalRecall`（外部路径补做）共用这一处 ⇒ 口径唯一。</summary>
        private static void ClearStationFlags(SquireInfo info)
        {
            if (info == null) return;
            info.StationedHallId = null;
            info.PartyModeRaw = (int)SquirePartyMode.Follow;
        }

        /// <summary>
        /// 【外部路径召回】的收尾（2026-10-05 维护者报的 bug）：
        /// 英雄被**我们之外的入口**带回队伍时（原生 `AddHeroToPartyAction.Apply` —— 例如大地图上下文菜单
        /// 的「接受英雄入队」），原生**不会**碰我们的 `SquireInfo` ⇒ 档案里 `StationedHallId` 还挂着、
        /// `PartyModeRaw` 还是 `Stationed`，系统一直以为他还在村里当值（维护者原话："英雄状态没有刷新"）。
        /// 这里补做"人已经进队之后"该做的那几件：恢复职业 → 解支持者 → 清驻留标记 / 落库 Follow。
        /// ⚠️ 不重复做"加进队伍"（调用方保证人已经在队伍里了）。
        /// </summary>
        /// <param name="source">触发方说明（写进日志，便于分辨是哪条路径送进来的）</param>
        /// <returns>真的补做了收尾 ⇒ true（调用方据此打日志）</returns>
        public static bool FinishExternalRecall(Hero hero, SquireInfo info, string source)
        {
            if (hero == null || info == null) return false;
            if (!IsStationed(info)) return false;

            try
            {
                // ① 他可能还挂着 Headman 职业：原生那条路只在"他还在名流里"时才 LeaveSettlement，职业从没复位
                bool wasHeadman = hero.IsHeadman;
                if (wasHeadman) hero.SetNewOccupation(Occupation.Lord);

                // ② 不再是权贵 ⇒ 不该留在玩家家族的支持者缓存里（否则残留幽灵条目）
                try { if (hero.SupporterOf != null) hero.SupporterOf = null; } catch { }

                // ③ 清驻留标记 + 落库 Follow（与正门 Recall 共用同一处写入）
                ClearStationFlags(info);

                MeritDebug.Log("荣军院", string.Format(
                    "{0} 经外部路径（{1}）回到队伍 ⇒ 已补做召回收尾（清驻留标记、落库 Follow；职业{2}）",
                    hero.StringId, source ?? "未知", wasHeadman ? "已由头人复位为领主" : "本来就是对的"));
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallStationService.FinishExternalRecall异常", ex);
                return false;
            }
        }

        /// <summary>
        /// 【每日兜底对账】（2026-10-05 维护者要求）：遍历所有侍从档案，凡是"**档案说驻留、人却已经不在
        /// 定居点、而且已经在某支部队里**"的 ⇒ 判定为被外部路径带走了，就地补一次召回收尾。
        /// 为什么要有它：补丁只覆盖走 `AddHeroToPartyAction` 的路径；万一还有别的写法（兵役结算 / 囚禁
        /// 释放之类），这道扫描能兜住，而且**命中必留正面日志**（铁律：长期结论要落进代码并留下痕迹）。
        /// </summary>
        /// <returns>本次补做收尾的人数</returns>
        public static int SweepExternalRecalled()
        {
            int fixedCount = 0;
            try
            {
                var all = SquireManager.Squires;
                if (all == null) return 0;

                for (int i = 0; i < all.Count; i++)
                {
                    SquireInfo info = all[i];
                    if (info == null || !IsStationed(info)) continue;
                    if (string.IsNullOrEmpty(info.HeroStringId)) continue;

                    Hero hero = null;
                    try { hero = Hero.Find(info.HeroStringId); } catch { }
                    if (hero == null) continue;

                    // 判据（保守）：不在任何定居点驻留 + 已经在某支部队里 ⇒ 明确是"被带走了"
                    if (hero.StayingInSettlement != null) continue;
                    if (hero.PartyBelongedTo == null) continue;

                    if (FinishExternalRecall(hero, info, "每日兜底对账"))
                    {
                        fixedCount++;
                        MeritModSubModule.LogInfo(string.Format(
                            "[驻留] 每日兜底：{0} 的档案挂着驻留、人已在部队（{1}）⇒ 已补做召回收尾",
                            hero.StringId, hero.PartyBelongedTo.StringId));
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallStationService.SweepExternalRecalled异常", ex);
            }
            return fixedCount;
        }
    }
}
