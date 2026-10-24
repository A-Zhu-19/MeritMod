using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 【村庄归附 · 武力接管的"收尾"】（2026-10-24 晚·六）
    ///
    /// 【维护者原话】「武力接管没有打架的过程」—— 第一版是点一下直接登记，等于白拿一座村。
    /// 现在的口径：**点「武力接管」= 走原版敌对行动那条路**（宣战 + 强制劫掠），
    ///   **打架与劫掠全由原生跑**（`BeHostileAction.ApplyEncounterHostileAction` + `PlayerEncounter.ForceRaid` ⇒
    ///   原生 `encounter` 菜单 ⇒ 村内战斗 / 劫掠进度）⇒ 本类只在**打完之后**把这座村记到我名下。
    ///
    /// 【为什么挂在"劫掠完成"而不是"点按钮那一刻"】
    ///   · 点了就登记 = 玩家没付出任何代价（就是维护者点破的那个问题）；
    ///   · 挂在战斗胜利率先？（`MapEventEnded` + Raid）⇒ 村子会在**劫掠还在进行时**就变成我方阵营，
    ///     而正在进行的那场 `Raid` MapEvent 的防守方正是这座村 ⇒ 阵营当场打架，原生流程会扭曲。
    ///   ⇒ 所以统一在 **`VillageStateChanged → Looted`**（劫掠真正完成）那一刻落账：
    ///     打过了（有守军就一定有战斗）、也劫掠完了，村子才归你。
    ///
    /// ⚠️ 只认**我们自己发起的那次**：`VillageAllegianceManager.HasPendingCapture` 由「武力接管」写入，
    ///   过期自动失效（防止"以前点过一次，之后随便劫掠别的村也归我"）。
    /// ⚠️ 玩家自己用原生「采取敌对行动 → 劫掠」打下来的村**不会**自动归附（仍然需要先点「武力接管」）。
    /// </summary>
    internal class VillageCaptureBehavior : CampaignBehaviorBase
    {
        public override void RegisterEvents()
        {
            CampaignEvents.VillageStateChanged.AddNonSerializedListener(this, OnVillageStateChanged);
            CampaignEvents.MapEventEnded.AddNonSerializedListener(this, OnMapEventEnded);
        }

        public override void SyncData(IDataStore dataStore) { }

        /// <summary>劫掠完成（村子变 Looted）⇒ 落账。这是**主路径**。</summary>
        private void OnVillageStateChanged(Village village, Village.VillageStates oldState,
            Village.VillageStates newState, MobileParty raiderParty)
        {
            try
            {
                if (village == null || newState != Village.VillageStates.Looted) return;
                Settlement s = village.Settlement;
                if (s == null) return;
                if (!VillageAllegianceManager.HasPendingCapture(s)) return;

                // 必须是**玩家自己**干的
                bool byPlayer = raiderParty != null && MobileParty.MainParty != null
                    && ReferenceEquals(raiderParty, MobileParty.MainParty);
                if (!byPlayer)
                {
                    MeritDebug.Log(VillageAllegianceManager.LogTag,
                        "[归附村] 劫掠完成但不是玩家本人做的 ⇒ 不接管：" + SafeName(s));
                    return;
                }

                TryComplete(s, "劫掠完成");
            }
            catch (Exception ex) { MeritModSubModule.LogError("村庄归附：劫掠完成接管异常", ex); }
        }

        /// <summary>
        /// 劫掠战斗结束时的**过程日志**（不在这里落账，理由见类注释）。
        /// 作用：真机排查时能分清"打了但没打完"和"完全没打"。
        /// </summary>
        private void OnMapEventEnded(MapEvent mapEvent)
        {
            try
            {
                if (mapEvent == null || !mapEvent.IsRaid || !mapEvent.IsPlayerMapEvent) return;
                if (mapEvent.GetMapEventSide(BattleSideEnum.Attacker)?.LeaderParty?.MobileParty == null) return;
                if (!ReferenceEquals(mapEvent.GetMapEventSide(BattleSideEnum.Attacker).LeaderParty.MobileParty, MobileParty.MainParty)) return;

                PartyBase defender = mapEvent.GetMapEventSide(BattleSideEnum.Defender)?.LeaderParty;
                Settlement s = defender != null ? defender.Settlement : null;
                if (s == null || !VillageAllegianceManager.HasPendingCapture(s)) return;

                bool attackerWon = mapEvent.BattleState == BattleState.AttackerVictory;
                MeritDebug.Log(VillageAllegianceManager.LogTag, string.Format(
                    "[归附村] 接管中的劫掠战斗结束：{0}｜胜方={1}｜我方胜={2}｜状态={3} ⇒ {4}",
                    SafeName(s), mapEvent.BattleState,
                    attackerWon,
                    s.Village != null ? s.Village.VillageState.ToString() : "?",
                    attackerWon ? "抵抗已剿灭，等劫掠完成落账" : "没打赢，本次接管不生效（可再点一次）"));
            }
            catch (Exception ex) { MeritModSubModule.LogError("村庄归附：劫掠战斗结束处理异常", ex); }
        }

        private static void TryComplete(Settlement s, string reason)
        {
            string detail;
            if (VillageAllegianceManager.CompleteForcedCapture(s, reason, out detail))
            {
                try
                {
                    InformationManager.DisplayMessage(new InformationMessage(
                        string.IsNullOrEmpty(detail) ? "这座村庄已归你所有" : detail));
                }
                catch { }
            }
        }

        private static string SafeName(Settlement s)
        {
            try { if (s != null && s.Name != null) return s.Name.ToString(); } catch { }
            return "（无名）";
        }
    }
}
