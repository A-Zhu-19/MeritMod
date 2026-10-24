using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 【村庄归附 · 武力接管的"落账"】（2026-10-24 晚·七/九 维护者定调：**是占领，不是掠夺**；**打完架就没事了**）
    ///
    /// 口径：点「武力接管」→ 原生敌对行动（宣战）→ 原生遭遇 ⇒ **村内战斗**（有守军才打）
    ///   → **打赢就落账**，随后立刻结束这次遭遇（`ForceRaid=false` + `PlayerEncounter.Finish()`）⇒ ⛔ 不进入劫掠。
    ///
    /// 【2026-10-24 晚·九 为什么又改一次】
    ///   真机日志显示：点了「武力接管」之后只剩一行 `★开始接管★ …守军=53 ⇒ 进入村内战斗`，**此后没有任何我方日志**
    ///   （既没有"没打赢"、也没有 `★兜底★`），而玩家看到的是**劫掠**。
    ///   ⇒ 说明 `MapEventEnded` 那条链在打日志之前就静默返回了（最可能是 `defender.LeaderParty.Settlement` 为 null，
    ///     或 `IsPlayerMapEvent`/`BattleState` 与预期不符）。
    ///   ⇒ 本次改成：① **结算点优先读 `mapEvent.MapEventSettlement`**（不再依赖防守方 leader 是不是定居点部队）；
    ///     ② 新增 `MapEventStarted` **快照日志**（战斗一开始就把双方部队与人数打出来）；
    ///     ③ 任何一次 raid MapEvent 结束、只要跟我方有关，都打一行**全字段诊断**（⛔ 不许再静默返回）。
    ///   依据 `_tools\元认知\README.md` §十四 的排障纪律：不许拿"可能是因为…"推进，先打全字段快照。
    ///
    /// ⚠️ 没有守军的村（`Militia <= 0`）在 `TryForceTake` 里就**直接占领**，根本不会走到这里。
    /// ⚠️ 只认**我们自己发起的那次**（`HasPendingCapture`，只存内存、3 天过期）。
    /// </summary>
    internal class VillageCaptureBehavior : CampaignBehaviorBase
    {
        public override void RegisterEvents()
        {
            CampaignEvents.MapEventStarted.AddNonSerializedListener(this, OnMapEventStarted);
            CampaignEvents.MapEventEnded.AddNonSerializedListener(this, OnMapEventEnded);
            CampaignEvents.VillageStateChanged.AddNonSerializedListener(this, OnVillageStateChanged);
        }

        public override void SyncData(IDataStore dataStore) { }

        /// <summary>**诊断**：接管中的那场战斗一开始就把全字段打出来（谁打谁、多少人、我方是不是攻方）。</summary>
        private void OnMapEventStarted(MapEvent mapEvent, PartyBase attackerParty, PartyBase defenderParty)
        {
            try
            {
                if (mapEvent == null || !mapEvent.IsRaid) return;
                Settlement s = ResolveSettlement(mapEvent);
                if (s == null || !VillageAllegianceManager.HasPendingCapture(s)) return;

                MeritDebug.Log(VillageAllegianceManager.LogTag, string.Format(
                    "[归附村] 接管战斗开始：{0}｜IsPlayerMapEvent={1}｜我方攻={2}｜攻方={3}｜守方={4}｜攻方人数={5}｜守方人数={6}",
                    SafeName(s), mapEvent.IsPlayerMapEvent, IsPlayerAttacker(mapEvent),
                    DescribeParty(attackerParty), DescribeParty(defenderParty),
                    SafeTroopCount(mapEvent, BattleSideEnum.Attacker),
                    SafeTroopCount(mapEvent, BattleSideEnum.Defender)));
            }
            catch (Exception ex) { MeritModSubModule.LogError("村庄归附：接管战斗开始诊断异常", ex); }
        }

        /// <summary>⭐ 主路径：接管中的那场村内战斗结束 ⇒ 赢了就落账 + 立刻结束这次遭遇（不掠夺）。</summary>
        private void OnMapEventEnded(MapEvent mapEvent)
        {
            try
            {
                if (mapEvent == null || !mapEvent.IsRaid) return;

                Settlement s = ResolveSettlement(mapEvent);
                bool pending = s != null && VillageAllegianceManager.HasPendingCapture(s);
                bool ours = IsPlayerAttacker(mapEvent) || pending;
                if (!ours) return;   // 既不关我们的事、也没接管登记 ⇒ 放行（⛔ 其余情况一律打日志）

                bool won = IsAttackerWin(mapEvent);

                MeritDebug.Log(VillageAllegianceManager.LogTag, string.Format(
                    "[归附村] 接管战斗结束：{0}｜IsPlayerMapEvent={1}｜我方攻={2}｜BattleState={3}｜WinningSide={4}｜我方胜={5}｜接管中={6}｜村状态={7}",
                    SafeName(s), mapEvent.IsPlayerMapEvent, IsPlayerAttacker(mapEvent),
                    mapEvent.BattleState, mapEvent.WinningSide, won, pending, SafeVillageState(s)));

                if (s == null || !pending) return;

                if (!won)
                {
                    MeritDebug.Log(VillageAllegianceManager.LogTag, string.Format(
                        "[归附村] 接管中的战斗没打赢：{0} ⇒ 本次接管不生效（3 天内可再点一次）", SafeName(s)));
                    return;
                }

                string detail;
                bool captured = VillageAllegianceManager.CompleteForcedCapture(s, "战斗胜利", out detail);
                if (captured)
                {
                    try
                    {
                        InformationManager.DisplayMessage(new InformationMessage(
                            string.IsNullOrEmpty(detail) ? "这座村庄已归你所有" : detail));
                    }
                    catch { }
                }

                EndRaidEncounter(s);
            }
            catch (Exception ex) { MeritModSubModule.LogError("村庄归附：战斗结束后接管异常", ex); }
        }

        /// <summary>
        /// **兜底**：万一走到"劫掠完成"（理论上不该发生 —— 打赢就 `Finish` 了）也比丢掉村庄好。
        /// ⚠️ 日志带 `★兜底★`，真机出现就说明 `EndRaidEncounter` 没生效。
        /// </summary>
        private void OnVillageStateChanged(Village village, Village.VillageStates oldState,
            Village.VillageStates newState, MobileParty raiderParty)
        {
            try
            {
                if (village == null || newState != Village.VillageStates.Looted) return;
                Settlement s = village.Settlement;
                if (s == null || !VillageAllegianceManager.HasPendingCapture(s)) return;
                if (raiderParty == null || MobileParty.MainParty == null || !ReferenceEquals(raiderParty, MobileParty.MainParty)) return;

                MeritDebug.LogPermanent(VillageAllegianceManager.LogTag,
                    "[归附村] ★兜底★ 接管中的村庄在落账前就被劫掠完成（EndRaidEncounter 没生效）⇒ 仍按占领处理：" + SafeName(s));

                string detail;
                if (VillageAllegianceManager.CompleteForcedCapture(s, "劫掠完成兜底", out detail))
                {
                    try
                    {
                        InformationManager.DisplayMessage(new InformationMessage(
                            string.IsNullOrEmpty(detail) ? "这座村庄已归你所有" : detail));
                    }
                    catch { }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("村庄归附：劫掠完成兜底异常", ex); }
        }

        /// <summary>
        /// 结束这次"接管遭遇"：不继续劫掠、不掠夺。照抄原生 End Raiding（`VillageHostileActionCampaignBehavior.cs:381-385`）。
        /// ⚠️ 必须在**落账之后**调用：先记下村子，再撤场。
        /// </summary>
        private static void EndRaidEncounter(Settlement s)
        {
            try
            {
                PlayerEncounter enc = PlayerEncounter.Current;
                if (enc != null) enc.ForceRaid = false;
                PlayerEncounter.Finish();
                MeritDebug.Log(VillageAllegianceManager.LogTag, string.Format(
                    "[归附村] 接管完成 ⇒ 已结束这次遭遇（不劫掠、不掠夺）：{0}", SafeName(s)));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("村庄归附：结束接管遭遇异常（村子已记录，但劫掠可能还在继续）", ex);
            }

            // 保一手状态：只把 BeingRaided 拉回 Normal（⛔ 不动 Looted —— 那是真被劫掠了）
            try
            {
                if (s != null && s.Village != null && s.Village.VillageState == Village.VillageStates.BeingRaided)
                {
                    ChangeVillageStateAction.ApplyBySettingToNormal(s);
                    MeritDebug.Log(VillageAllegianceManager.LogTag,
                        "[归附村] 村庄状态 BeingRaided ⇒ 已恢复 Normal（接管不是劫掠）：" + SafeName(s));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("村庄归附：恢复村庄状态异常", ex); }
        }

        // ══════════════════════ 小工具（全部带空值保护）══════════════════════

        /// <summary>
        /// 这场 MapEvent 打的是哪座定居点。
        /// ⚠️ **优先 `MapEventSettlement`**（原生专门为此留的属性）；只有它为空才退回"防守方 leader 的定居点"。
        ///   2026-10-24 晚·九 的静默返回就死在这里 —— 村庄 raid 的防守方 leader 不一定是定居点部队。
        /// </summary>
        private static Settlement ResolveSettlement(MapEvent mapEvent)
        {
            if (mapEvent == null) return null;
            try { if (mapEvent.MapEventSettlement != null) return mapEvent.MapEventSettlement; } catch { }
            try
            {
                MapEventSide def = mapEvent.GetMapEventSide(BattleSideEnum.Defender);
                if (def != null && def.LeaderParty != null) return def.LeaderParty.Settlement;
            }
            catch { }
            return null;
        }

        /// <summary>玩家是不是这场战斗的攻方（含"玩家是军团领袖"）。</summary>
        private static bool IsPlayerAttacker(MapEvent mapEvent)
        {
            try
            {
                if (MobileParty.MainParty == null) return false;
                MapEventSide atk = mapEvent.GetMapEventSide(BattleSideEnum.Attacker);
                if (atk == null || atk.LeaderParty == null) return false;
                if (ReferenceEquals(atk.LeaderParty, MobileParty.MainParty.Party)) return true;
                MobileParty leaderParty = atk.LeaderParty.MobileParty;
                if (leaderParty != null && ReferenceEquals(leaderParty, MobileParty.MainParty)) return true;
                try
                {
                    if (MobileParty.MainParty.Army != null && MobileParty.MainParty.Army.LeaderParty != null)
                        return ReferenceEquals(MobileParty.MainParty.Army.LeaderParty, leaderParty);
                }
                catch { }
            }
            catch { }
            return false;
        }

        /// <summary>我方是否赢了（多种表达都算：`AttackerVictory` / `WinningSide == Attacker` / 守方撤退）。</summary>
        private static bool IsAttackerWin(MapEvent mapEvent)
        {
            try
            {
                if (mapEvent.BattleState == BattleState.AttackerVictory) return true;
                if (mapEvent.WinningSide == BattleSideEnum.Attacker) return true;
                if (mapEvent.BattleState == BattleState.DefenderPullBack) return true;
            }
            catch { }
            return false;
        }

        private static int SafeTroopCount(MapEvent mapEvent, BattleSideEnum side)
        {
            try
            {
                MapEventSide s = mapEvent.GetMapEventSide(side);
                return s != null ? s.HealthyTroopCountAtMapEventStart : -1;
            }
            catch { return -1; }
        }

        private static string DescribeParty(PartyBase p)
        {
            try
            {
                if (p == null) return "null";
                if (p.MobileParty != null)
                    return "队:" + (p.MobileParty.Name != null ? p.MobileParty.Name.ToString() : p.MobileParty.StringId);
                if (p.Settlement != null)
                    return "地:" + (p.Settlement.Name != null ? p.Settlement.Name.ToString() : p.Settlement.StringId);
                return "unknown";
            }
            catch { return "?"; }
        }

        private static string SafeVillageState(Settlement s)
        {
            try { return (s != null && s.Village != null) ? s.Village.VillageState.ToString() : "null"; }
            catch { return "?"; }
        }

        private static string SafeName(Settlement s)
        {
            try { if (s != null && s.Name != null) return s.Name.ToString(); } catch { }
            return (s != null && s.StringId != null) ? s.StringId : "（无名）";
        }
    }
}
