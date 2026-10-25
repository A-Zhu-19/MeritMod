using System;
using System.Collections.Generic;
using Helpers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Map;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// ⭐【侍从部队自建 AI —— 第一阶段：照抄原生，**不接**】
    ///
    /// <para>【这是干什么的】把原版 <c>MobilePartyAi</c> 的决策循环**搬一份过来**，
    /// 让侍从部队将来可以整支脱离原生 AI（`Harmony Prefix on MobilePartyAi.Tick`），
    /// 在抄来的这套骨架上加我们自己的优先级链。归纳 ⇒ `内部资料` §B。</para>
    ///
    /// <para>【第一阶段纪律（务必先读）】
    ///   ① <b>本类没有任何调用点，也不准接</b> —— 现在它只是一个"可编译的原生副本"；
    ///      ⛔ 在 `MeritMobilePartyAIModel` / `SquireFollowPatches` 里引用它之前，先把未抄完的分支补齐；
    ///   ② <b>抄来的方法体尽量一字不改</b>，改过的每一处都用 `[抄改]` 标出来并写明理由
    ///      （否则将来没人分得清"这是原生的"还是"我们改的"）；
    ///   ③ <b>状态全部自己存</b>（见 <see cref="AiState"/>）—— 原生的 `_fleeingData` 等是 private 字段，
    ///      反射太脆；能公开读的（`AttackInitiative` / `AiBehaviorInteractable` / `DoNotMakeNewDecisions`）仍读原生。</para>
    ///
    /// <para>【源】`版本参考DLL\反编译源码\v1.4\…\TaleWorlds.CampaignSystem.Party\MobilePartyAi.cs`（v1.4.8 基线，1669 行）。
    /// 抄录进度见本类末尾的清单。</para>
    ///
    /// <para>⛔【别在这里做的事】不要改判定阈值、不要加业务分支（巡逻/烧村/斩首都不属于本类）——
    ///   那些属于第二阶段往"链头"插的东西；本类只负责**原生的通用能力**（进村 / 跟随 / 围城 / 逃跑 / 守城 / 绕行 / 找陆点）。</para>
    /// </summary>
    internal static class SquirePartyAi
    {
        /// <summary>
        /// 原 `MobilePartyAi` 私有字段的替身。**只放"我们确实需要跨帧记住"的东西**，别当成垃圾袋。
        /// 原字段对照：`_fleeingData`（33）/ `_attackInitiative`（13）/ `_avoidInitiative`（14）/
        /// `_initiativeRestoreTime`（15）/ `_nextAiCheckTime`（18）/ `DefaultBehaviorNeedsUpdate`（19）/ `_isDisabled`（2）。
        /// </summary>
        internal sealed class AiState
        {
            /// <summary>⇄ 原生 `_nextAiCheckTime`（下次重新决策的时刻，节流用）。</summary>
            public CampaignTime NextAiCheckTime;

            // ⚠️ 原生的 `_attackInitiative` / `_avoidInitiative` / `_initiativeRestoreTime` **不在这里存**：
            //   那三个都有 public 属性（`MobilePartyAi.AttackInitiative` / `.AvoidInitiative`，
            //   过期的判断在属性内部自己做）⇒ 直接读原生的即可，自己再存一份就是两份真源。

            /// <summary>⇄ 原生 `DefaultBehaviorNeedsUpdate`（默认行为需要重评）。</summary>
            public bool DefaultBehaviorNeedsUpdate;

            /// <summary>⇄ 原生 `IsAlerted`（`MobilePartyAi` 上只有 public getter，setter 是 private ⇒ 自己存）。</summary>
            public bool IsAlerted;

            /// <summary>⇄ 原生 `_fleeingData`。**类型是公开的** `MobilePartyAi.FleeingData`，所以直接 new 一个。</summary>
            public MobilePartyAi.FleeingData Fleeing = new MobilePartyAi.FleeingData();
        }

        // 按部队 StringId 存（不随档：第一阶段的临时态；接入后要评估哪些必须进存档）
        private static readonly Dictionary<string, AiState> _states = new Dictionary<string, AiState>();

        /// <summary>取（必要时新建）该部队的 AI 状态。</summary>
        internal static AiState GetState(MobileParty party)
        {
            if (party == null) return null;
            string id;
            try { id = party.StringId; } catch { return null; }
            if (string.IsNullOrEmpty(id)) return null;
            AiState st;
            if (!_states.TryGetValue(id, out st))
            {
                st = new AiState();
                _states[id] = st;
            }
            return st;
        }

        /// <summary>换档 / 退出战役时清空（静态缓存必须按 `Campaign.Current` 换档清理，见工作区规范 §五）。</summary>
        internal static void Clear()
        {
            _states.Clear();
        }

        /// <summary>丢掉某支部队的运行时状态（部队被毁 / 换了模式时用）。</summary>
        internal static void Reset(MobileParty party)
        {
            if (party == null) return;
            try { _states.Remove(party.StringId); } catch { }
        }

        // ───────────────────────────── ① Tick（照抄 MobilePartyAi.cs:311-333）─────────────────────────────

        /// <summary>
        /// 照抄原生 `MobilePartyAi.Tick(float dt)`：**只做节流**，真正的决策在 <see cref="TickInternal"/>。
        ///
        /// <para>【为什么连节流一起抄】这一段决定了"多久重新决策一次"，里面有一串**按处境打折的倍率**
        /// （追玩家 ×0.5、逃跑 ×0.75、海寇追玩家 ×5/×10、双向被堵 ×15、围城中 ×2）。
        /// 自己另发明一套 = 行为节奏与原生不一致，而这类差异极难在日志里看出来。</para>
        /// </summary>
        internal static void Tick(MobileParty party, float dt)
        {
            if (party == null) return;
            AiState st = GetState(party);
            if (st == null) return;

            if (st.DefaultBehaviorNeedsUpdate)
            {
                st.NextAiCheckTime = CampaignTime.Now;
                st.DefaultBehaviorNeedsUpdate = false;
            }
            if (st.NextAiCheckTime.IsFuture) return;

            TickInternal(party, st);

            float num = Campaign.Current.Models.MobilePartyAIModel.AiCheckInterval * (0.6f + 0.1f * MBRandom.RandomFloat);
            num *= ((party.ShortTermTargetParty == MobileParty.MainParty && party.ShortTermBehavior == AiBehavior.EngageParty) ? 0.5f : 1f);
            if (party.IsFleeing())
            {
                num *= ((party.ShortTermTargetParty == MobileParty.MainParty) ? 0.5f : 0.75f);
                num *= ((!party.IsBandit) ? 1f : ((party.ShortTermTargetParty == MobileParty.MainParty) ? 5f : 10f));
                num *= ((!party.IsBandit && st.Fleeing.CcwFleeDirectionIsBlocked && st.Fleeing.CwFleeDirectionIsBlocked) ? 15f : 1f);
            }
            num *= ((party.SiegeEvent != null) ? 2f : 1f);
            long valueInSeconds = (long)(num * (float)CampaignTime.MinutesInHour * (float)CampaignTime.SecondsInMinute);
            st.NextAiCheckTime = CampaignTime.Now + CampaignTime.Seconds(valueInSeconds);
        }

        // ───────────────────────────── ② TickInternal（照抄 MobilePartyAi.cs:427-449）─────────────────────────────

        /// <summary>
        /// 照抄原生 `MobilePartyAi.TickInternal()`：三条闸（战斗中 / 不活跃 / 军团附属）+ 一次决策。
        /// ⚠️ **军团附属那条闸必须保留**：军团长带的人不自己决策，否则军团里每支队都会跟军团长抢方向。
        /// </summary>
        private static void TickInternal(MobileParty party, AiState st)
        {
            if (party.MapEvent != null || !party.IsActive) return;

            // [抄改] 原生的判断是 `_mobileParty == MobileParty.MainParty`；侍从部队永远不会是主队 ⇒ 省略。
            //   保留注释是为了将来万一有人拿本类去接别的部队。

            if (party.Ai.IsDisabled)
            {
                // [抄改] 原生 `EnableAgainAtHourIsPast()` 读的是私有属性 `_enableAgainAtHour`；
                //   这里用公开的 `IsDisabled` + 时间到期由原生自己处理（我们不自建 enable 时钟）。
                return;
            }

            // ⚠️ 军团附属闸（照抄，别删）
            if (party.Army != null && party.Army.LeaderParty.AttachedParties.Contains(party)) return;

            AiBehavior bestAiBehavior;
            IInteractablePoint behaviorObject;
            CampaignVec2 bestTargetPoint;
            GetBehaviors(party, st, out bestAiBehavior, out behaviorObject, out bestTargetPoint);

            // [抄改] 原生在这里调 `SetAiBehavior(...)`（private）。
            //   我们**不在这里落地**：第一阶段不接；第二阶段由一个统一的"落地"函数把三元组交给
            //   `party.SetMoveXxx(...)`（public 那一套）。⚠️ 别在这里直接调 `SetShortTermBehavior`（internal，够不着）。
        }

        // ───────────────────────────── ③ GetBehaviors（照抄 MobilePartyAi.cs:477-649）─────────────────────────────

        /// <summary>
        /// 照抄原生 `MobilePartyAi.GetBehaviors(...)` —— **唯一决策出口**。
        ///
        /// <para>结构：① 先问 `MobilePartyAIModel.GetBestInitiativeBehavior` 要主动性建议（原生评分）；
        /// ② 再按 `AiBehavior` 分发到各分支；③ 最后统一算 `behaviorObject`。</para>
        ///
        /// <para>⚠️ 第二阶段我们的优先级链要插在 **①之前**（先看我们的指令，再落到 ①）。
        /// 现在保持原样，是为了"抄"这一步可验证。</para>
        /// </summary>
        private static void GetBehaviors(MobileParty party, AiState st,
            out AiBehavior bestAiBehavior, out IInteractablePoint behaviorObject, out CampaignVec2 bestTargetPoint)
        {
            behaviorObject = null;
            bestAiBehavior = party.DefaultBehavior;
            MobileParty mobileParty = party.TargetParty ?? party.ShortTermTargetParty;
            bestTargetPoint = party.TargetPosition;
            Vec2 averageEnemyVec = new Vec2(0f, 0f);

            if (Campaign.Current.GameStarted && Campaign.Current.Models.MobilePartyAIModel.ShouldPartyCheckInitiativeBehavior(party))
            {
                AiBehavior bestInitiativeBehavior;
                MobileParty bestInitiativeTargetParty;
                float bestInitiativeBehaviorScore;
                Campaign.Current.Models.MobilePartyAIModel.GetBestInitiativeBehavior(party,
                    out bestInitiativeBehavior, out bestInitiativeTargetParty,
                    out bestInitiativeBehaviorScore, out averageEnemyVec);

                if (!party.Ai.DoNotMakeNewDecisions
                    || (bestInitiativeTargetParty != null && party.TargetSettlement != null
                        && ((bestInitiativeTargetParty.MapEvent != null
                             && bestInitiativeTargetParty.MapEvent.MapEventSettlement == party.TargetSettlement)
                            || bestInitiativeTargetParty.BesiegedSettlement == party.TargetSettlement)))
                {
                    if (bestInitiativeBehaviorScore > 1f
                        && (party.DefaultBehavior != AiBehavior.DefendSettlement
                            || bestInitiativeTargetParty != party.TargetSettlement.LastAttackerParty))
                    {
                        bestAiBehavior = bestInitiativeBehavior;
                        mobileParty = bestInitiativeTargetParty;
                        if (bestInitiativeBehavior == AiBehavior.EngageParty
                            && bestInitiativeTargetParty.IsCurrentlyAtSea != party.IsCurrentlyAtSea
                            && !party.IsTransitionInProgress)
                        {
                            party.StartTransitionNextFrameToExitFromPort = true;
                        }
                    }
                    else if (MobileParty.IsFleeBehavior(bestInitiativeBehavior)
                             && MobileParty.IsFleeBehavior(party.ShortTermBehavior))
                    {
                        // [抄改] 原生读的是私有字段 `_lastCalculatedSpeed`，这里用公开的 `party.Speed`
                        //   （语义相同；`Speed` 会走模型计算，本分支极少命中，代价可接受）。
                        float num = party.AiBehaviorTarget.DistanceSquared(party.Position);
                        float lastCalculatedSpeed = party.Speed;
                        if (num >= lastCalculatedSpeed * lastCalculatedSpeed
                                   * Campaign.Current.Models.MobilePartyAIModel.AiCheckInterval
                                   * Campaign.Current.Models.MobilePartyAIModel.AiCheckInterval)
                        {
                            bestAiBehavior = party.ShortTermBehavior;
                            mobileParty = ((party.ShortTermBehavior != AiBehavior.FleeToGate)
                                ? (party.ShortTermTargetParty ?? bestInitiativeTargetParty)
                                : (party.TargetParty ?? bestInitiativeTargetParty));
                        }
                    }
                    if (MobileParty.IsFleeBehavior(party.ShortTermBehavior) && !MobileParty.IsFleeBehavior(bestAiBehavior))
                    {
                        st.Fleeing.Clear();
                    }
                    if (bestInitiativeBehavior == AiBehavior.DefendSettlement
                        && bestInitiativeTargetParty.DefaultBehavior == AiBehavior.DefendSettlement
                        && bestInitiativeTargetParty.MapEvent != null)
                    {
                        bestAiBehavior = AiBehavior.EngageParty;
                        mobileParty = bestInitiativeTargetParty.ShortTermTargetParty;
                    }
                }
            }

            st.IsAlerted = false;
            AiBehavior shortTermBehavior = bestAiBehavior;
            CampaignVec2 shortTermTargetPoint = bestTargetPoint;
            Settlement shortTermTargetSettlement = party.TargetSettlement;
            MobileParty shortTermTargetParty = mobileParty;

            switch (bestAiBehavior)
            {
                case AiBehavior.GoAroundParty:
                    shortTermTargetParty = party.TargetParty;
                    if (!TryGetGoAroundPartyBehavior(party, party.TargetParty, out shortTermBehavior, out shortTermTargetPoint))
                    {
                        shortTermBehavior = bestAiBehavior;     // 未抄：保持原样（本阶段不会被调用）
                    }
                    break;

                case AiBehavior.EngageParty:
                    shortTermTargetPoint = shortTermTargetParty.Position;
                    if (shortTermTargetParty.SiegeEvent != null && party.IsCurrentlyAtSea && party.IsTargetingPort)
                    {
                        shortTermTargetPoint = shortTermTargetSettlement.PortPosition;
                        shortTermBehavior = AiBehavior.GoToSettlement;
                        // [抄改] 原生这里 `party.SetShortTermBehavior(GoToSettlement, ...BesiegedSettlement.Party)`
                        //   —— `SetShortTermBehavior` 是 internal，我们够不着；改由第二阶段的"统一落地"负责。
                    }
                    else
                    {
                        // [抄改] 同上：原生的 `SetShortTermBehavior(EngageParty, ...)` 省略，落地交给调用方。
                    }
                    break;

                case AiBehavior.PatrolAroundPoint:
                {
                    bool forceUpdate = party.ShortTermBehavior == AiBehavior.FleeToPoint
                        || (!party.IsTransitionInProgress && shortTermTargetPoint.IsOnLand == party.IsCurrentlyAtSea)
                        || party.TargetPosition == party.MoveTargetPoint;
                    bool ok = shortTermTargetPoint.IsOnLand
                        ? TryGetLandPatrolBehavior(party, st, out shortTermBehavior, out shortTermTargetPoint, party.TargetPosition, forceUpdate)
                        : TryGetNavalPatrolBehavior(party, st, out shortTermBehavior, out shortTermTargetPoint, party.TargetPosition, forceUpdate);
                    if (!ok) shortTermBehavior = bestAiBehavior;   // 未抄：保持原样
                    shortTermTargetParty = null;
                    break;
                }

                case AiBehavior.FleeToPoint:
                case AiBehavior.FleeToGate:
                case AiBehavior.FleeToParty:
                    st.IsAlerted = true;
                    if (!TryGetFleeBehavior(party, st, out shortTermBehavior, out shortTermTargetPoint,
                            ref shortTermTargetSettlement, mobileParty, averageEnemyVec))
                    {
                        shortTermBehavior = bestAiBehavior;     // 未抄：保持原样
                        shortTermTargetPoint = bestTargetPoint;
                    }
                    break;

                case AiBehavior.EscortParty:
                    GetFollowBehavior(party, st, ref shortTermBehavior, ref shortTermTargetSettlement, mobileParty, out shortTermTargetPoint);
                    break;

                case AiBehavior.BesiegeSettlement:
                    if (!party.IsMainParty)
                    {
                        GetBesiegeBehavior(party, out shortTermBehavior, out shortTermTargetPoint, out shortTermTargetSettlement);
                    }
                    break;

                case AiBehavior.GoToSettlement:
                    if (party.CurrentSettlement == party.TargetSettlement)
                    {
                        GetInSettlementBehavior(party, ref shortTermBehavior, ref shortTermTargetParty);
                        shortTermTargetPoint = shortTermTargetParty != null ? shortTermTargetParty.Position : party.Position;
                    }
                    break;

                case AiBehavior.DefendSettlement:
                {
                    Settlement targetSettlement = party.TargetSettlement;
                    if (targetSettlement == null) targetSettlement = mobileParty.TargetSettlement;
                    if (targetSettlement.LastAttackerParty != null && targetSettlement.LastAttackerParty.IsActive)
                    {
                        if (!TryGetDefendSettlementBehavior(party, st, targetSettlement, out shortTermBehavior,
                                out shortTermTargetPoint, out shortTermTargetParty))
                        {
                            shortTermBehavior = bestAiBehavior;   // 未抄：保持原样
                        }
                        break;
                    }
                    shortTermBehavior = AiBehavior.GoToPoint;
                    shortTermTargetPoint = ((party.IsCurrentlyAtSea && targetSettlement.HasPort)
                        ? targetSettlement.PortPosition
                        : targetSettlement.GatePosition);
                    break;
                }

                case AiBehavior.MoveToNearestLandOrPort:
                    if (!TryGetBestMoveToNearestLandBehavior(party, out shortTermBehavior, out shortTermTargetPoint, out shortTermTargetSettlement))
                    {
                        shortTermBehavior = bestAiBehavior;       // 未抄：保持原样
                    }
                    break;
            }

            bestAiBehavior = shortTermBehavior;
            bestTargetPoint = shortTermTargetPoint;
            if (shortTermTargetParty != null) mobileParty = shortTermTargetParty;

            // ── 统一算 behaviorObject（照抄 MobilePartyAi.cs:606-648）──
            if (bestAiBehavior == AiBehavior.GoToSettlement || bestAiBehavior == AiBehavior.RaidSettlement
                || bestAiBehavior == AiBehavior.AssaultSettlement || bestAiBehavior == AiBehavior.BesiegeSettlement
                || (bestAiBehavior == AiBehavior.DefendSettlement && mobileParty == null))
            {
                behaviorObject = (shortTermTargetSettlement != null)
                    ? shortTermTargetSettlement.Party
                    : party.TargetSettlement.Party;
            }
            else if (bestAiBehavior == AiBehavior.EngageParty || bestAiBehavior == AiBehavior.FleeToParty
                     || bestAiBehavior == AiBehavior.GoAroundParty || bestAiBehavior == AiBehavior.EscortParty
                     || bestAiBehavior == AiBehavior.JoinParty || bestAiBehavior == AiBehavior.FleeToPoint
                     || (bestAiBehavior == AiBehavior.DefendSettlement && mobileParty != null))
            {
                behaviorObject = mobileParty != null ? mobileParty.Party : null;
            }
            else if (bestAiBehavior == AiBehavior.FleeToGate)
            {
                behaviorObject = shortTermTargetSettlement != null
                    ? shortTermTargetSettlement.Party
                    : party.ShortTermTargetSettlement.Party;
            }
            else if (bestAiBehavior == AiBehavior.MoveToNearestLandOrPort)
            {
                behaviorObject = party.Ai.AiBehaviorInteractable;
            }
            else if (bestAiBehavior == AiBehavior.Hold || bestAiBehavior == AiBehavior.None)
            {
                behaviorObject = null;
            }
            else if (bestAiBehavior == AiBehavior.GoToPoint)
            {
                behaviorObject = (shortTermTargetParty == null)
                    ? party.Ai.AiBehaviorInteractable
                    : (IInteractablePoint)shortTermTargetParty.Party;
            }
            else if (bestAiBehavior == AiBehavior.DoOperation)
            {
                // [抄改] 原生在这里 `Debug.FailedAssert`，我们只留空（该行为本 mod 不产生）
                behaviorObject = null;
            }
            else
            {
                behaviorObject = party.Ai.AiBehaviorInteractable;
            }
        }

        // ───────────────────────────── ④ 已抄的分支 ─────────────────────────────

        /// <summary>照抄原生 `GetInSettlementBehavior`（MobilePartyAi.cs:651-663）：在村里遭遇战 ⇒ 打。</summary>
        private static void GetInSettlementBehavior(MobileParty party, ref AiBehavior shortTermBehavior, ref MobileParty shortTermTargetParty)
        {
            shortTermTargetParty = null;
            if (party.MapEvent == null) return;
            MobileParty attackerLeader = party.MapEvent.AttackerSide.LeaderParty.MobileParty;
            if (FactionManager.IsAtWarAgainstFaction(attackerLeader.MapFaction, party.MapFaction))
            {
                shortTermBehavior = AiBehavior.EngageParty;
                shortTermTargetParty = attackerLeader;
            }
        }

        /// <summary>照抄原生 `GetFollowBehavior`（MobilePartyAi.cs:665-708）：护送某支队伍。</summary>
        private static void GetFollowBehavior(MobileParty party, AiState st, ref AiBehavior shortTermBehavior,
            ref Settlement shortTermTargetSettlement, MobileParty followedParty, out CampaignVec2 shortTermTargetPoint)
        {
            shortTermBehavior = AiBehavior.EscortParty;
            if (followedParty == null || !followedParty.IsActive)
            {
                shortTermBehavior = AiBehavior.Hold;
                shortTermTargetPoint = party.Position;
                return;
            }
            if (followedParty.CurrentSettlement != null)
            {
                shortTermBehavior = AiBehavior.GoToSettlement;
                shortTermTargetSettlement = followedParty.CurrentSettlement;
                shortTermTargetPoint = party.IsTargetingPort
                    ? followedParty.CurrentSettlement.PortPosition
                    : followedParty.CurrentSettlement.GatePosition;
                return;
            }
            shortTermTargetPoint = followedParty.Position;
            if (followedParty.IsCurrentlyAtSea && !party.HasNavalNavigationCapability)
            {
                CampaignVec2 moveTargetPoint = party.MoveTargetPoint;
                if (DistanceHelper.FindClosestDistanceFromMobilePartyToPoint(party, moveTargetPoint, party.NavigationCapability) > Campaign.MapDiagonal)
                {
                    shortTermBehavior = AiBehavior.Hold;
                    shortTermTargetPoint = party.Position;
                }
                else
                {
                    shortTermBehavior = AiBehavior.GoToPoint;
                    shortTermTargetPoint = party.MoveTargetPoint;
                }
            }
            else
            {
                shortTermBehavior = AiBehavior.GoToPoint;
                if (party.IsTransitionInProgress
                    && ((party.IsCurrentlyAtSea && !followedParty.IsCurrentlyAtSea && party.HasLandNavigationCapability)
                        || (!party.IsCurrentlyAtSea && followedParty.IsCurrentlyAtSea && party.HasNavalNavigationCapability)))
                {
                    shortTermTargetPoint = party.EndPositionForNavigationTransition;
                }
                else
                {
                    shortTermTargetPoint = followedParty.Position;
                }
            }
        }

        /// <summary>照抄原生 `GetBesiegeBehavior`（MobilePartyAi.cs:710-736）：围城三态（可攻 / 围住了 / 过去）。</summary>
        private static void GetBesiegeBehavior(MobileParty party, out AiBehavior shortTermBehavior,
            out CampaignVec2 shortTermTargetPoint, out Settlement shortTermTargetSettlement)
        {
            if (party.TargetSettlement != null)
            {
                if (party.TargetSettlement.SiegeEvent != null
                    && party.TargetSettlement.SiegeEvent.BesiegerCamp.LeaderParty == party
                    && party.TargetSettlement.SiegeEvent.BesiegerCamp.IsReadyToBesiege)
                {
                    shortTermTargetSettlement = party.TargetSettlement;
                    shortTermBehavior = AiBehavior.AssaultSettlement;
                }
                else if (party.BesiegedSettlement == party.TargetSettlement)
                {
                    shortTermTargetSettlement = null;
                    shortTermBehavior = AiBehavior.Hold;
                }
                else
                {
                    shortTermTargetSettlement = party.TargetSettlement;
                    shortTermBehavior = AiBehavior.GoToSettlement;
                }
            }
            else
            {
                shortTermTargetSettlement = null;
                shortTermBehavior = AiBehavior.GoToPoint;
            }
            shortTermTargetPoint = party.TargetSettlement.GatePosition;
        }

        // ───────────────────────────── ⑤ 未抄的分支（桩）─────────────────────────────
        // ⚠️ 全部返回 false = "本分支配不了，请保持调用方原有行为"。
        //    第一阶段本类不会被调用，所以 false 不会影响任何东西；
        //    第二阶段接入之前，这些桩必须逐个换成真正的照抄实现（否则接入即丢能力）。

        /// <summary>未抄：原生 `GetFleeBehavior`（MobilePartyAi.cs:738-804）+ `CalculateFleePosition`（MobilePartyAi.cs:804-963），约 210 行。</summary>
        private static bool TryGetFleeBehavior(MobileParty party, AiState st, out AiBehavior fleeBehaviorInternal,
            out CampaignVec2 fleeTargetPoint, ref Settlement fleeTargetSettlement, MobileParty partyToFleeFrom, Vec2 avarageEnemyVec)
        {
            fleeBehaviorInternal = AiBehavior.Hold;
            fleeTargetPoint = party.Position;
            return false;
        }

        /// <summary>未抄：原生 `GetLandPatrolBehavior`（约 MobilePartyAi.cs:1380）+ `GetNavalPatrolBehavior`（约 MobilePartyAi.cs:1345）。</summary>
        private static bool TryGetLandPatrolBehavior(MobileParty party, AiState st, out AiBehavior behavior,
            out CampaignVec2 point, CampaignVec2 patrolPoint, bool forceUpdate)
        {
            behavior = AiBehavior.PatrolAroundPoint;
            point = patrolPoint;
            return false;
        }

        /// <summary>未抄：同上（海上那支）。</summary>
        private static bool TryGetNavalPatrolBehavior(MobileParty party, AiState st, out AiBehavior behavior,
            out CampaignVec2 point, CampaignVec2 patrolPoint, bool forceUpdate)
        {
            behavior = AiBehavior.PatrolAroundPoint;
            point = patrolPoint;
            return false;
        }

        /// <summary>未抄：原生 `GetDefendSettlementBehavior`（MobilePartyAi.cs:963-1134）+ `GetNearbyPartyDataWhileDefendingSettlement`（MobilePartyAi.cs:1134-1258），约 290 行。</summary>
        private static bool TryGetDefendSettlementBehavior(MobileParty party, AiState st, Settlement targetSettlement,
            out AiBehavior shortTermBehavior, out CampaignVec2 shortTermTargetPoint, out MobileParty goAroundPartyTargetParty)
        {
            shortTermBehavior = AiBehavior.Hold;
            shortTermTargetPoint = party.Position;
            goAroundPartyTargetParty = null;
            return false;
        }

        /// <summary>未抄：原生 `GetGoAroundPartyBehavior`（MobilePartyAi.cs:1258-1282）。</summary>
        private static bool TryGetGoAroundPartyBehavior(MobileParty party, MobileParty targetParty,
            out AiBehavior goAroundPartyBehavior, out CampaignVec2 goAroundPartyTargetPoint)
        {
            goAroundPartyBehavior = AiBehavior.GoAroundParty;
            goAroundPartyTargetPoint = party.Position;
            return false;
        }

        /// <summary>未抄：原生 `GetBestMoveToNearestLandBehavior`（MobilePartyAi.cs:451-466）—— 这 16 行很短，下一批先补它。</summary>
        private static bool TryGetBestMoveToNearestLandBehavior(MobileParty party, out AiBehavior shortTermBehavior,
            out CampaignVec2 shortTermTargetPoint, out Settlement shortTermTargetSettlement)
        {
            shortTermBehavior = AiBehavior.GoToPoint;
            shortTermTargetPoint = party.Position;
            shortTermTargetSettlement = null;
            return false;
        }
    }
}
