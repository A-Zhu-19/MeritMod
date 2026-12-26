using System;
using System.Collections.Generic;
using MeritMod.Core.Formations;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;

namespace MeritMod.Core
{
    /// <summary>
    /// 侍从自动募兵的真实村庄内核：
    ///  · 只从当前定居点权贵 `VolunteerTypes` 的真实非空槽位取兵，并清空被取走的槽位；
    ///  · 统一编制时只选实际志愿者中可升级到达模板目标行的兵，按各行缺口容量分配（绝不生成目标 6 阶兵）；
    ///  · 逐人先检查侍从金库并扣款成功，再清槽、入队、触发原生 `OnTroopRecruited` 建档；钱不够立即停止，剩余槽位不消耗。
    /// 已付清的指令募兵仍走 `SquireVirtualRecruit` 的既有交付路径，不在此处改变已付款订单。
    /// </summary>
    internal static class SquireVillageRecruit
    {
        private sealed class VolunteerSlot
        {
            public Hero Notable;
            public int SlotIndex;
            public CharacterObject Troop;
            public string TroopId;
        }

        internal static int TryRecruit(MobileParty party, SquireInfo info, Settlement settlement, int want, string trigger)
        {
            try
            {
                if (party == null || info == null || settlement == null || !party.IsActive || want <= 0) return 0;
                if (!MeritModSettings.SquireSystemOn) return 0;
                Hero leader = party.LeaderHero;
                if (leader == null || leader.IsDead || !SquireManager.IsSquire(leader)) return 0;
                if (party.MapEvent != null || party.SiegeEvent != null) return 0;

                int limit = party.Party.PartySizeLimit;
                int current = party.Party.NumberOfAllMembers;
                int room = limit - current;
                int batch = Math.Min(want, SquireVirtualRecruit.BatchCap);
                if (batch > room) batch = room;
                if (batch <= 0) return 0;
                // 自动募兵目标人数（当前实际人数 + 剩余目标人数）；比例按完整目标算，batch 只限制本批选人。
                int autoRecruitTarget = current + want;

                var candidates = CollectVolunteerSlots(settlement);
                if (candidates.Count == 0) return 0;
                var selected = SelectCandidates(party, info, candidates, autoRecruitTarget, batch);
                if (selected.Count == 0) return 0;

                int recruited = 0, spent = 0, stoppedForGold = 0;
                long trainingReserve = 0;
                try
                {
                    var plan = FormationRecruitBridge.FindPlanForHero(info.HeroStringId);
                    // 已批准的在训任务在自动整编关闭后仍会继续推进/结业，因此仍预留未付侍从训练承诺；
                    // 仅最低人数暂停态的任务不推进、不预留。
                    if (plan != null && FormationRules.IsTrainingProgressActive(plan.PausedForMinimum))
                        trainingReserve = FormationService.GetUnpaidCaptainCommitment(plan);
                }
                catch { }
                var countByTroop = new Dictionary<string, int>(StringComparer.Ordinal);
                var orderByTroop = new List<string>();
                foreach (var pick in selected)
                {
                    if (recruited >= batch) break;
                    if (party.Party.NumberOfAllMembers >= party.Party.PartySizeLimit) break;
                    CharacterObject troop = pick.Troop;
                    if (troop == null || pick.Notable == null || pick.Notable.VolunteerTypes == null) continue;
                    CharacterObject[] pool = pick.Notable.VolunteerTypes;
                    if (pick.SlotIndex < 0 || pick.SlotIndex >= pool.Length || pool[pick.SlotIndex] != troop) continue;

                    int unit = SquireVirtualRecruit.UnitPrice(troop);
                    if (unit > 0 && FormationRules.SpendableGold(leader.Gold, trainingReserve) < unit)
                    {
                        stoppedForGold = unit;
                        break; // 不消耗槽位、不入队，剩余候选全部放弃。
                    }

                    int before = leader.Gold;
                    if (unit > 0)
                    {
                        try { GiveGoldAction.ApplyBetweenCharacters(leader, null, unit, true); }
                        catch (Exception gex)
                        {
                            try { MeritModSubModule.LogError("村内实招：扣款异常", gex); } catch { }
                            if (leader.Gold < before) Refund(leader, before - leader.Gold);
                            break;
                        }
                    }
                    int paid = before - leader.Gold;
                    if (unit > 0 && paid < unit)
                    {
                        // 已经先校验金库；若动作未扣足，则退还已扣部分，绝不出现少付/未付仍入队。
                        Refund(leader, paid);
                        stoppedForGold = unit;
                        break;
                    }

                    bool slotCleared = false;
                    try
                    {
                        pick.Notable.VolunteerTypes[pick.SlotIndex] = null;
                        slotCleared = true;
                    }
                    catch (Exception sex) { try { MeritModSubModule.LogError("村内实招：清槽异常", sex); } catch { } }
                    if (!slotCleared)
                    {
                        Refund(leader, paid);
                        break;
                    }

                    bool added = false;
                    try
                    {
                        party.AddElementToMemberRoster(troop, 1);
                        added = true;
                    }
                    catch (Exception aex) { try { MeritModSubModule.LogError("村内实招：入队异常", aex); } catch { } }
                    if (!added)
                    {
                        try { pick.Notable.VolunteerTypes[pick.SlotIndex] = troop; } catch { }
                        Refund(leader, paid);
                        break;
                    }

                    recruited++;
                    spent += paid;
                    if (!countByTroop.ContainsKey(troop.StringId))
                    {
                        countByTroop[troop.StringId] = 0;
                        orderByTroop.Add(troop.StringId);
                    }
                    countByTroop[troop.StringId]++;

                    // 入队/扣款/清槽都成功后触发原生招募事件：MeritCampaignBehavior.OnTroopRecruited
                    // 按侍从带队位置建档（origin「由X在Y招募」）；这里不能再直接 AddTroops，避免双建档。
                    try
                    {
                        CampaignEventDispatcher.Instance.OnTroopRecruited(leader, settlement, pick.Notable, troop, 1);
                    }
                    catch (Exception eex) { try { MeritModSubModule.LogError("村内实招：招募事件异常", eex); } catch { } }
                }

                if (recruited > 0)
                {
                    var parts = new List<string>();
                    for (int i = 0; i < orderByTroop.Count; i++)
                    {
                        string id = orderByTroop[i];
                        CharacterObject c = null;
                        try { c = SquireRecruitPartyService.FindTroopById(id); } catch { }
                        string name = c != null && c.Name != null ? c.Name.ToString() : id;
                        int price = c != null ? SquireVirtualRecruit.UnitPrice(c) : 0;
                        parts.Add(string.Format("{0} ×{1}（单价 {2}）", name, countByTroop[id], price));
                    }
                    MeritDebug.LogPermanent("募兵", string.Format(
                        "[募兵] 村内实招 {0} 在 {1} 招 {2} 人：{3}｜实扣 {4}｜金库 {5}｜{6}",
                        leader.Name != null ? leader.Name.ToString() : leader.StringId,
                        settlement.Name != null ? settlement.Name.ToString() : settlement.StringId,
                        recruited, string.Join("、", parts.ToArray()), spent, leader.Gold, trigger ?? "自动募兵"));
                }
                if (stoppedForGold > 0)
                {
                    MeritDebug.LogPermanent("募兵", string.Format(
                        "[募兵] 村内实招受金库限制：{0} 现有 {1} − 整编未付承诺 {2} < 单价 {3}，本次实招 {4} 人，剩余实际志愿者未消耗",
                        leader.Name != null ? leader.Name.ToString() : leader.StringId, leader.Gold, trainingReserve, stoppedForGold, recruited));
                }
                return recruited;
            }
            catch (Exception ex)
            {
                try { MeritModSubModule.LogError("SquireVillageRecruit.TryRecruit异常", ex); } catch { }
                return 0;
            }
        }

        private static void Refund(Hero leader, int paid)
        {
            if (leader == null || paid <= 0) return;
            try { GiveGoldAction.ApplyBetweenCharacters(null, leader, paid, false); }
            catch (Exception ex) { try { MeritModSubModule.LogError("村内实招：退款异常", ex); } catch { } }
        }

        private static List<VolunteerSlot> CollectVolunteerSlots(Settlement settlement)
        {
            var slots = new List<VolunteerSlot>();
            try
            {
                var notables = settlement.Notables;
                if (notables == null) return slots;
                foreach (Hero notable in notables)
                {
                    if (notable == null || !notable.IsAlive) continue;
                    CharacterObject[] pool = notable.VolunteerTypes;
                    if (pool == null) continue;
                    for (int i = 0; i < pool.Length; i++)
                    {
                        CharacterObject troop = pool[i];
                        if (troop == null || string.IsNullOrEmpty(troop.StringId)) continue;
                        slots.Add(new VolunteerSlot { Notable = notable, SlotIndex = i, Troop = troop, TroopId = troop.StringId });
                    }
                }
            }
            catch (Exception ex) { try { MeritModSubModule.LogError("SquireVillageRecruit.CollectVolunteerSlots异常", ex); } catch { } }
            return slots;
        }

        private static List<VolunteerSlot> SelectCandidates(MobileParty party, SquireInfo info,
            List<VolunteerSlot> candidates, int autoRecruitTarget, int batch)
        {
            var selected = new List<VolunteerSlot>();
            if (candidates == null || candidates.Count == 0 || batch <= 0) return selected;
            try
            {
                var plan = FormationRecruitBridge.FindPlanForHero(info != null ? info.HeroStringId : null);
                if (FormationRecruitBridge.IsUnified(plan))
                {
                    List<string> slotTroopIds; int[] gaps; string error;
                    if (!FormationRecruitBridge.TryBuildUnifiedBatch(party, plan, autoRecruitTarget, out slotTroopIds, out gaps, out error))
                    {
                        return selected;
                    }
                    var ids = new List<string>(candidates.Count);
                    for (int i = 0; i < candidates.Count; i++) ids.Add(candidates[i].TroopId);
                    var assignment = FormationRecruitPlanner.AssignCandidates(gaps, ids, slotTroopIds,
                        (candidateId, slotId) => FormationCatalog.IsValidId(candidateId) && FormationCatalog.Reachable(candidateId, slotId),
                        batch);
                    for (int i = 0; i < candidates.Count && i < assignment.Length; i++)
                        if (assignment[i] >= 0) selected.Add(candidates[i]);
                    return selected;
                }

                // 无统一编制（旧偏好/未保存新配置）：真实志愿者都可招，按当前村庄权贵槽位顺序取前 batch 个。
                int take = Math.Min(batch, candidates.Count);
                for (int i = 0; i < take; i++) selected.Add(candidates[i]);
                return selected;
            }
            catch (Exception ex)
            {
                try { MeritModSubModule.LogError("SquireVillageRecruit.SelectCandidates异常", ex); } catch { }
                return selected;
            }
        }
    }
}
