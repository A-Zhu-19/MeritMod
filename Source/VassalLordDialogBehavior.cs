using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 【附庸家族 · 领袖对话】—— 附庸领袖的自然对话入口（2026-10-03，闭环第四批）。
    ///
    /// 四项：**调整纳贡比例（0/10/20/30%）/ 随我出征 / 查看封地情况 / 收回封地（二次确认）**。
    ///
    /// 挂法照 `IdentityConvertDialogBehavior`（原生范式 `CompanionRolesCampaignBehavior`）：
    ///   入口 = `AddPlayerLine(id, "hero_main_options", "merit_vassal_root", 文本, 条件, null)`。
    /// ⚠️ 附庸领袖不是侍从（`IsSquire == false`）⇒ **走的就是原生树**，不需要再挂 `squire_root`。
    /// ⚠️ 本类只调 `VassalClanManager` / `VassalClanService` 的公开 API，不自己动存档数据。
    /// </summary>
    internal sealed class VassalLordDialogBehavior : CampaignBehaviorBase
    {
        public const string LogTag = "附庸对话";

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
                    MeritDebug.Log(LogTag, "[附庸对话] 附庸家族功能总开关已关闭 ⇒ 领袖对话未注册");
                    return;
                }

                // ── 入口（原生树）──
                starter.AddPlayerLine("merit_vassal_entry", "hero_main_options", "merit_vassal_root",
                    "{=!}谈谈你的封地。", IsVassalLeader, null);

                // ── 根节点提示 ──
                starter.AddDialogLine("merit_vassal_prompt", "merit_vassal_root", "merit_vassal_root",
                    "{=!}大人请讲，我听着。", null, null);

                starter.AddPlayerLine("merit_vassal_tribute", "merit_vassal_root", "merit_vassal_tribute_node",
                    "{=!}纳贡的事，我想调整一下。", IsVassalLeader, null);
                starter.AddPlayerLine("merit_vassal_sortie", "merit_vassal_root", "close_window",
                    "{=!}随我出征。", IsVassalLeader, OnSortie);
                starter.AddPlayerLine("merit_vassal_info", "merit_vassal_root", "close_window",
                    "{=!}你的封地情况如何？", IsVassalLeader, OnShowInfo);
                starter.AddPlayerLine("merit_vassal_revoke", "merit_vassal_root", "merit_vassal_revoke_node",
                    "{=!}我要收回你的封地。", IsVassalLeader, null);
                starter.AddPlayerLine("merit_vassal_leave", "merit_vassal_root", "close_window",
                    "{=!}没事了。", null, null);

                // ── 纳贡子节点 ──
                starter.AddDialogLine("merit_vassal_tribute_prompt", "merit_vassal_tribute_node", "merit_vassal_tribute_node",
                    "{=!}您说个数，我照办。", null, null);
                AddTributeOption(starter, "merit_vassal_tribute_0", 0f, "不用纳贡了，你自己留着用。");
                AddTributeOption(starter, "merit_vassal_tribute_10", 0.1f, "还是老规矩，一成。");
                AddTributeOption(starter, "merit_vassal_tribute_20", 0.2f, "交两成上来。");
                AddTributeOption(starter, "merit_vassal_tribute_30", 0.3f, "交三成，我知道你撑得住。");
                starter.AddPlayerLine("merit_vassal_tribute_back", "merit_vassal_tribute_node", "merit_vassal_root",
                    "{=!}算了，这事以后再说。", null, null);

                // ── 收回封地：二次确认 ──
                starter.AddDialogLine("merit_vassal_revoke_confirm", "merit_vassal_revoke_node", "merit_vassal_revoke_node",
                    "{=!}……大人，这是要收回去吗？（收回会拆除骑士领，他也会记恨你）", null, null);
                starter.AddPlayerLine("merit_vassal_revoke_yes", "merit_vassal_revoke_node", "close_window",
                    "{=!}是，收回。", IsVassalLeader, OnRevoke);
                starter.AddPlayerLine("merit_vassal_revoke_no", "merit_vassal_revoke_node", "merit_vassal_root",
                    "{=!}不，当我没说。", null, null);

                MeritDebug.Log(LogTag, "[附庸对话] 已注册：调整纳贡 / 随我出征 / 查看封地 / 收回封地（二次确认）");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalLordDialogBehavior.OnSessionLaunched异常", ex);
            }
        }

        private void AddTributeOption(CampaignGameStarter starter, string id, float ratio, string text)
        {
            starter.AddPlayerLine(id, "merit_vassal_tribute_node", "merit_vassal_root",
                "{=!}" + text, IsVassalLeader, () => OnSetTribute(ratio));
        }

        // ══════════════════════ 条件 ══════════════════════

        /// <summary>对话对象是不是某个**有效附庸家族**的领袖（四项共用一个判据）</summary>
        private static bool IsVassalLeader()
        {
            try
            {
                Hero h = Hero.OneToOneConversationHero;
                if (h == null) return false;
                VassalClanRecord rec = VassalClanManager.FindByFounder(h.StringId);
                if (rec == null || !rec.IsActive) return false;
                if (VassalClanManager.ResolveClan(rec.ClanId) == null) return false;
                return h.IsClanLeader;
            }
            catch { return false; }
        }

        private static VassalClanRecord CurrentVassal()
        {
            try
            {
                Hero h = Hero.OneToOneConversationHero;
                return h != null ? VassalClanManager.FindByFounder(h.StringId) : null;
            }
            catch { return null; }
        }

        // ══════════════════════ 各项行为 ══════════════════════

        private void OnSetTribute(float ratio)
        {
            try
            {
                VassalClanRecord rec = CurrentVassal();
                if (rec == null) return;
                rec.TributeRatio = ratio;
                MeritDebug.Log(LogTag, string.Format("[附庸对话] {0}：纳贡比例改为 {1}%",
                    rec.ClanNameSnapshot, (int)Math.Round(ratio * 100f)));
                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                    "{0} 的纳贡比例已改为 {1}%。", rec.ClanNameSnapshot, (int)Math.Round(ratio * 100f))));
            }
            catch (Exception ex) { MeritModSubModule.LogError("VassalLordDialogBehavior.OnSetTribute异常", ex); }
        }

        /// <summary>「随我出征」：让附庸部队把玩家部队设为**护送目标**（原生 AI 的 EscortParty 行为）</summary>
        private void OnSortie()
        {
            try
            {
                VassalClanRecord rec = CurrentVassal();
                if (rec == null) return;
                Hero founder = VassalClanManager.ResolveHero(rec.FounderHeroId);
                MobileParty follower = founder != null ? founder.PartyBelongedTo : null;
                MobileParty main = MobileParty.MainParty;
                if (follower == null || main == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("他现在没有带兵，无从出征。"));
                    return;
                }

                follower.SetMoveEscortParty(main, MobileParty.NavigationType.Default, true);
                MeritDebug.Log(LogTag, string.Format("[附庸对话] {0}：已令其部队护送玩家（{1} ⇒ {2}）",
                    rec.ClanNameSnapshot, follower.StringId, main.StringId));
                InformationManager.DisplayMessage(new InformationMessage(
                    rec.ClanNameSnapshot + " 已领命，率部随你出征。"));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalLordDialogBehavior.OnSortie异常（若为 API 不匹配，请把日志发我）", ex);
                InformationManager.DisplayMessage(new InformationMessage("下令出征失败，详见运行日志。"));
            }
        }

        private void OnShowInfo()
        {
            try
            {
                VassalClanRecord rec = CurrentVassal();
                if (rec == null) return;
                KnightEstateRecord estate = VassalClanManager.FindEstateByClan(rec.ClanId);
                int garrison = 0;
                if (estate != null)
                {
                    var village = VassalClanManager.ResolveVillage(estate.VillageId);
                    garrison = village != null ? VassalEstateGarrisonService.CountGarrison(village) : 0;
                }
                int gold = 0;
                try
                {
                    Clan clan = VassalClanManager.ResolveClan(rec.ClanId);
                    if (clan != null) gold = clan.Gold;
                }
                catch { }
                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                    "{0}：{1}｜驻军 {2}｜家族金库 {3}｜家族战功 {4}｜累计纳贡 {5}",
                    rec.ClanNameSnapshot, VassalFamilyRankService.GetRankName(rec.FamilyRank),
                    garrison, gold, rec.FamilyMerit, rec.TotalTribute)));
                MeritDebug.Log(LogTag, string.Format("[附庸对话] 查看封地：{0}（{1}）｜战功 {2}｜累计纳贡 {3}",
                    rec.ClanNameSnapshot, VassalFamilyRankService.GetRankName(rec.FamilyRank), rec.FamilyMerit, rec.TotalTribute));
            }
            catch (Exception ex) { MeritModSubModule.LogError("VassalLordDialogBehavior.OnShowInfo异常", ex); }
        }

        private void OnRevoke()
        {
            try
            {
                VassalClanRecord rec = CurrentVassal();
                if (rec == null) return;
                string detail;
                bool ok = VassalClanService.TryRevoke(rec, out detail);
                InformationManager.DisplayMessage(new InformationMessage(detail));
                MeritDebug.Log(LogTag, string.Format("[附庸对话] 收回封地：{0} ⇒ {1}｜{2}",
                    rec.ClanNameSnapshot, ok ? "成功" : "失败", detail));
            }
            catch (Exception ex) { MeritModSubModule.LogError("VassalLordDialogBehavior.OnRevoke异常", ex); }
        }
    }
}
