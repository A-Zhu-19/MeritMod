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
    /// 【村庄归附 · 武力接管的"落账"】（2026-10-24 晚·七 维护者定调：**是占领，不是掠夺**）
    ///
    /// 【维护者原话】「接管不需要进行掠夺啊，是占领，为什么加个掠夺。打完架就没事了」
    /// ⇒ 所以本类的口径是：
    ///   · 点「武力接管」→ 走原版敌对行动（宣战）+ 原生遭遇 ⇒ **村内战斗**（有守军才打）；
    ///   · **打赢就落账，打完就结束** —— ⛔ 不进入"劫掠等待/掠夺"那一段，村子**不会**被打成 `Looted`。
    ///
    /// 【怎么保证不掠夺】
    /// 战斗结束（`CampaignEvents.MapEventEnded` + `IsRaid` + 我方为进攻方 + `AttackerVictory`）后立刻：
    ///   ① `CompleteForcedCapture` 落账（建记录 / 挂旗 / 永久日志）；
    ///   ② 照抄原生「End Raiding」那个动作（`VillageHostileActionCampaignBehavior.cs:381-385`）：
    ///      `PlayerEncounter.Current.ForceRaid = false; PlayerEncounter.Finish();`
    ///   ③ 保一手村子状态：若仍是 `BeingRaided` ⇒ `ChangeVillageStateAction.ApplyBySettingToNormal`。
    ///      （正常路径其实由 `RaidEventComponent.OnBeforeFinalize`（`:126-136`）自动处理：
    ///        村血条 > 0 ⇒ `Normal`、== 0 才 `Looted`；我们不劫掠 ⇒ 血条满 ⇒ 必然是 `Normal`。）
    ///
    /// ⚠️ **没有守军的村不打仗**：`TryForceTake` 里 `Militia <= 0` 就直接占领（"没架可打 = 打完了"），
    ///   不进入遭遇，也不会产生 `Raid` MapEvent。
    /// ⚠️ 仍只认**我们自己发起的那次**（`HasPendingCapture`，只存内存、3 天过期）。
    /// </summary>
    internal class VillageCaptureBehavior : CampaignBehaviorBase
    {
        public override void RegisterEvents()
        {
            CampaignEvents.MapEventEnded.AddNonSerializedListener(this, OnMapEventEnded);
            CampaignEvents.VillageStateChanged.AddNonSerializedListener(this, OnVillageStateChanged);
        }

        public override void SyncData(IDataStore dataStore) { }

        /// <summary>⭐ 主路径：接管中的那场村内战斗结束 ⇒ 赢了就落账 + 立刻结束这次遭遇（不掠夺）。</summary>
        private void OnMapEventEnded(MapEvent mapEvent)
        {
            try
            {
                if (mapEvent == null || !mapEvent.IsRaid || !mapEvent.IsPlayerMapEvent) return;

                MapEventSide attacker = mapEvent.GetMapEventSide(BattleSideEnum.Attacker);
                if (attacker == null || attacker.LeaderParty == null || attacker.LeaderParty.MobileParty == null) return;
                if (!ReferenceEquals(attacker.LeaderParty.MobileParty, MobileParty.MainParty)) return;   // 只认玩家本人

                MapEventSide defender = mapEvent.GetMapEventSide(BattleSideEnum.Defender);
                PartyBase defParty = defender != null ? defender.LeaderParty : null;
                Settlement s = defParty != null ? defParty.Settlement : null;
                if (s == null || !VillageAllegianceManager.HasPendingCapture(s)) return;

                bool won = mapEvent.BattleState == BattleState.AttackerVictory;
                if (!won)
                {
                    MeritDebug.Log(VillageAllegianceManager.LogTag, string.Format(
                        "[归附村] 接管中的战斗没打赢：{0}｜状态={1} ⇒ 本次接管不生效（3 天内可再点一次）",
                        SafeName(s), mapEvent.BattleState));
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
        /// **兜底**：万一走到"劫掠完成"（理论上不该发生 —— 我们打赢就 `Finish` 了）也比丢掉村庄好。
        /// ⚠️ 日志带 `★兜底★`，真机上出现就说明 `EndRaidEncounter` 没生效。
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

                MeritDebug.LogPermanent(VillageAllegianceManager.LogTag, "[归附村] ★兜底★ 接管中的村庄在落账前就被劫掠完成（EndRaidEncounter 没生效）⇒ 仍按占领处理：" + SafeName(s));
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
        /// ⚠️ 必须在**落账之后**调用：先记下村子，再撤场，否则村子先回 Normal 会让"这场战斗属于谁"变模糊。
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

        private static string SafeName(Settlement s)
        {
            try { if (s != null && s.Name != null) return s.Name.ToString(); } catch { }
            return "（无名）";
        }
    }
}
