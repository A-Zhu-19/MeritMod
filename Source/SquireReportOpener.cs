using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;

namespace MeritMod.Core
{
    /// <summary>
    /// 侍从任务完成后主动向玩家发起大地图对话（不经过相遇菜单，直接进对话）。
    /// 复刻原生 CompanionGrievanceBehavior 主动谈话的完整前置检查，再 RestartPlayerEncounter + OpenConversation。
    ///
    /// 【主动开对话易错点·必须全部满足】
    /// 1. 玩家必须在 MapState（不在城镇/菜单/对话/战斗过渡帧）
    /// 2. 双方都不在海上（海上要用 CampaignMission.OpenConversationMission）
    /// 3. 双方都不在战斗中（MapEvent == null）
    /// 4. 无正在进行的遭遇（PlayerEncounter.Current == null）
    /// 5. 无正在进行的一对一对话（Hero.OneToOneConversationHero == null）
    /// 6. 玩家不在游戏菜单中（CurrentMenuContext == null）
    /// 7. 侍从不在定居点/围城/劫掠/交战状态中
    /// 8. 双方距离在遭遇参战半径内
    /// 缺任一项都可能把 RestartPlayerEncounter 误判成战斗遭遇。
    /// </summary>
    public static class SquireReportOpener
    {
        /// <summary>
        /// 「本次遭遇是否由我们自己建立」标记（仅 TryOpenConversation 通过 RestartPlayerEncounter 建遭遇后置位）。
        /// 理由：PlayerEncounter.Finish() 会把 Campaign.Current.PlayerEncounter 与
        /// Campaign.Current.LocationEncounter 一并清成 null，而原生有十几处直接访问 LocationEncounter
        /// 且不判空（LocationComplex / PlayerTownVisit / HeroAgentSpawn / DefaultLocationModel …），
        /// 一旦清掉，随后退出/切换场景时必崩（0xC0000005）。
        /// 所以只有"我们建的遭遇"才允许由我们 Finish 收尾；玩家主动对话（大地图/城镇/港口/海上）
        /// 的遭遇属于原生，我们一律不碰。
        /// 带时效：防止"对话没走 OnSquireConversationLeave 就结束"时标记残留到下一次对话。
        /// </summary>
        private static bool _selfOpenedEncounter;
        private static double _selfOpenedAtSeconds;
        private const double SelfOpenedValidSeconds = 60.0;

        private static void MarkSelfOpenedEncounter()
        {
            _selfOpenedEncounter = true;
            _selfOpenedAtSeconds = CampaignTime.Now.ToSeconds;
        }

        /// <summary>消费标记：仅当"是我们建的、且仍在有效期内"返回 true；无论结果如何都会清除（一次即消费）</summary>
        public static bool ConsumeSelfOpenedEncounter()
        {
            bool v = _selfOpenedEncounter
                     && (CampaignTime.Now.ToSeconds - _selfOpenedAtSeconds) <= SelfOpenedValidSeconds;
            _selfOpenedEncounter = false;
            return v;
        }

        /// <summary>对指定侍从部队发起对话；任一前置不满足返回false，等下一tick再试</summary>
        public static bool TryOpenConversation(MobileParty squireParty)
        {
            try
            {
                if (squireParty == null || !squireParty.IsActive) return false;
                if (Campaign.Current == null || MobileParty.MainParty == null) return false;

                // 1. 玩家必须在大地图自由状态
                if (!(GameStateManager.Current?.ActiveState is MapState)) return false;
                // 2. 双方都不在海上
                if (MobileParty.MainParty.IsCurrentlyAtSea || squireParty.IsCurrentlyAtSea) return false;
                // 2b. 玩家不在定居点内：城镇/城堡/村庄里的对话走原生 PlayerEncounter.LocationEncounter 路径，
                //     此时若由我们 RestartPlayerEncounter（内部先 Finish → 清 Campaign.Current.LocationEncounter），
                //     会破坏城镇场景遭遇，导致退出场景时 0xC0000005。主动汇报只应发生在大地图。
                if (MobileParty.MainParty.CurrentSettlement != null) return false;
                // 3. 双方都不在战斗中
                if (squireParty.MapEvent != null || MobileParty.MainParty.MapEvent != null) return false;
                // 4. 无正在进行的遭遇
                if (PlayerEncounter.Current != null) return false;
                // 5. 无正在进行的一对一对话
                if (Hero.OneToOneConversationHero != null) return false;
                // 6. 玩家不在游戏菜单（城镇/酒馆/部队界面等）
                if (Campaign.Current.CurrentMenuContext != null) return false;
                // 7. 侍从不在定居点/围城中
                if (squireParty.CurrentSettlement != null || squireParty.SiegeEvent != null) return false;
                // 7b. 侍从还在劫掠/交战/任何逃离行为中时不开，等AI切换到正常移动状态
                AiBehavior sb = squireParty.ShortTermBehavior;
                if (sb == AiBehavior.RaidSettlement
                    || sb == AiBehavior.EngageParty
                    || sb == AiBehavior.FleeToParty
                    || sb == AiBehavior.FleeToPoint
                    || sb == AiBehavior.FleeToGate)
                    return false;

                PartyBase defender = squireParty.Party;
                if (defender == null || defender.LeaderHero == null) return false;

                // 8. 双方距离在遭遇参战半径内（兜底；调用方通常已查过）
                float joinR = Campaign.Current.Models.EncounterModel.GetEncounterJoiningRadius;
                if (squireParty.Position.DistanceSquared(MobileParty.MainParty.Position) > joinR * joinR)
                    return false;

                // 开对话前强制把侍从AI切到向玩家移动，清除残留的劫掠/逃离状态
                squireParty.SetMoveGoToPoint(MobileParty.MainParty.Position, MobileParty.NavigationType.All);

                // 建立相遇上下文（玩家为攻方、侍从为守方）；该方法只 Start+SetupFields，不会自动弹菜单。
                // ⚠️ 显式传 forcePlayerOutFromSettlement: false —— 该参数默认 true，会让内部先执行的
                // Finish(true) 在定居点内调用 LeaveSettlement() 把玩家强制踢出（与上面第 1 条前置检查
                // 的意图一致：定居点/菜单场景根本不该走到这里；这里再按原生定居点内的用法保守传 false）。
                PlayerEncounter.RestartPlayerEncounter(defender, PartyBase.MainParty, forcePlayerOutFromSettlement: false);

                Campaign.Current.CurrentConversationContext = ConversationContext.PartyEncounter;
                ConversationCharacterData playerData =
                    new ConversationCharacterData(CharacterObject.PlayerCharacter, PartyBase.MainParty);
                CharacterObject leaderChar = ConversationHelper.GetConversationCharacterPartyLeader(defender);
                ConversationCharacterData partnerData = new ConversationCharacterData(leaderChar, defender);
                PlayerEncounter.SetMeetingDone();
                CampaignMapConversation.OpenConversation(playerData, partnerData);
                // 记下"当前遭遇由我们建立"，供 OnSquireConversationLeave 判断是否由我们收尾
                MarkSelfOpenedEncounter();
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireReportOpener.TryOpenConversation异常", ex);
                return false;
            }
        }

        /// <summary>对在玩家部队中的英雄（如刚晋升的侍从）发起对话；前置不满足返回false</summary>
        public static bool TryOpenConversationWithHeroInParty(Hero hero)
        {
            try
            {
                if (hero == null || !hero.IsAlive) return false;
                if (Campaign.Current == null || MobileParty.MainParty == null) return false;
                if (!(GameStateManager.Current?.ActiveState is MapState)) { MeritDebug.Log("晋升", "开对话失败：非MapState"); return false; }
                if (MobileParty.MainParty.IsCurrentlyAtSea) return false;
                // 玩家不在定居点内（理由同 TryOpenConversation 的第 2b 条）
                if (MobileParty.MainParty.CurrentSettlement != null) { MeritDebug.Log("晋升", "开对话失败：玩家在定居点内"); return false; }
                if (MobileParty.MainParty.MapEvent != null) return false;
                if (PlayerEncounter.Current != null) return false;
                if (Hero.OneToOneConversationHero != null) return false;
                if (Campaign.Current.CurrentMenuContext != null) return false;
                if (hero.PartyBelongedTo != MobileParty.MainParty) { MeritDebug.Log("晋升", "开对话失败：英雄不在玩家部队"); return false; }

                ConversationCharacterData playerData =
                    new ConversationCharacterData(CharacterObject.PlayerCharacter, PartyBase.MainParty);
                ConversationCharacterData partnerData = new ConversationCharacterData(hero.CharacterObject, PartyBase.MainParty);
                CampaignMapConversation.OpenConversation(playerData, partnerData);
                MeritDebug.Log("晋升", "CampaignMapConversation.OpenConversation 已调用");
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("TryOpenConversationWithHeroInParty异常", ex);
                return false;
            }
        }
    }
}
