using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;

namespace MeritMod.Core
{
    /// <summary>
    /// 战团单场战斗明细记录（归属战团番号，随战团永久保存）。
    /// </summary>
    [Serializable]
    public class WarbandBattleRecord
    {
        public int Day { get; set; }
        public string ResultText { get; set; }
        public string OpponentName { get; set; }
        public string LocationName { get; set; }
        public int ParticipantCount { get; set; }
        public int TeamKills { get; set; }
        public int TeamLosses { get; set; }
        public string DetailText { get; set; }

        public string ToDisplayText()
        {
            string dayStr = MeritDataManager.FormatDay(Day);
            string loc = string.IsNullOrEmpty(LocationName) ? "野外" : LocationName;
            string opp = string.IsNullOrEmpty(OpponentName) ? "敌军" : OpponentName;
            string line = string.Format("[{0}] {1}｜对阵：{2}（{3}）｜参战{4}队｜杀敌{5} 战损{6}",
                dayStr, ResultText ?? "参战", opp, loc, ParticipantCount, TeamKills, TeamLosses);
            if (!string.IsNullOrEmpty(DetailText))
                line += "｜" + DetailText;
            return line;
        }
    }

    /// <summary>
    /// 侍从战团编制（永久番号）：只要玩家不主动解散/删除，番号与战功履历一直保留。
    /// </summary>
    [Serializable]
    public class SquireWarband
    {
        public string WarbandId { get; set; }
        public string Name { get; set; }
        public int CreatedDay { get; set; }
        /// <summary>战团队长 Hero.StringId（可为空，表示暂无队长待任命）</summary>
        public string LeaderHeroId { get; set; }
        /// <summary>战团下属队员 Hero.StringId 列表</summary>
        public List<string> MemberHeroIds { get; set; } = new List<string>();

        // ── 战团番号战功统计 ──
        public int TotalBattles { get; set; }
        public int TotalWins { get; set; }
        public int TotalKills { get; set; }
        public int TotalLosses { get; set; }
        public List<WarbandBattleRecord> BattleRecords { get; set; } = new List<WarbandBattleRecord>();

        public void EnsureDefaults()
        {
            if (string.IsNullOrEmpty(WarbandId)) WarbandId = Guid.NewGuid().ToString("N").Substring(0, 12);
            if (string.IsNullOrEmpty(Name)) Name = "侍从战团";
            if (LeaderHeroId == null) LeaderHeroId = "";
            if (MemberHeroIds == null) MemberHeroIds = new List<string>();
            if (BattleRecords == null) BattleRecords = new List<WarbandBattleRecord>();
        }
    }

    /// <summary>
    /// 侍从战团管理器（唯一入口）：
    /// - 战团容量 = 队长侍从等级 × 2（5级队长最多带 10 个下属侍从，共 11 人）；
    /// - 解除战功限制，所有侍从均可带队、也可担任战团队长或队员；
    /// - 战团作为永久番号保留，队长阵亡/离队仅空出队长位，不自动解散战团。
    /// </summary>
    public static class WarbandManager
    {
        public const string SaveKey = "Merit_Warbands";
        public const string LogTag = "战团";
        private const int MaxBattleRecordsPerWarband = 50;

        public static List<SquireWarband> Warbands { get; private set; } = new List<SquireWarband>();

        // 防止同场 MapEvent 重复结算战团战绩
        private static readonly HashSet<string> _settledMapEvents = new HashSet<string>(StringComparer.Ordinal);
        private static object _settledCampaign;

        private static void EnsureSessionCache()
        {
            object cur = Campaign.Current;
            if (!ReferenceEquals(cur, _settledCampaign))
            {
                _settledCampaign = cur;
                _settledMapEvents.Clear();
            }
        }

        public sealed class WarbandNameplateSnapshot
        {
            public bool IsLeader;
            public string WarbandName;
            public int HealthyTotal;
            public int ActiveParties;
        }

        private static volatile Dictionary<string, WarbandNameplateSnapshot> _nameplateSnapshots
            = new Dictionary<string, WarbandNameplateSnapshot>(StringComparer.Ordinal);

        /// <summary>主线程生成只读名牌快照（绝不调用 GetIndependentParty，绝不修改任何战役对象）</summary>
        public static void RefreshNameplateSnapshots()
        {
            try
            {
                var next = new Dictionary<string, WarbandNameplateSnapshot>(StringComparer.Ordinal);
                if (Campaign.Current != null && Warbands != null && Warbands.Count > 0)
                {
                    var partyByLeaderId = new Dictionary<string, MobileParty>(StringComparer.Ordinal);
                    foreach (MobileParty mp in MobileParty.All)
                    {
                        if (mp == null || !mp.IsActive || mp == MobileParty.MainParty || mp.LeaderHero == null) continue;
                        string lid = mp.LeaderHero.StringId;
                        if (!string.IsNullOrEmpty(lid) && !partyByLeaderId.ContainsKey(lid))
                            partyByLeaderId[lid] = mp;
                    }

                    foreach (var wb in Warbands)
                    {
                        if (wb == null || string.IsNullOrEmpty(wb.LeaderHeroId)) continue;
                        MobileParty lp;
                        if (!partyByLeaderId.TryGetValue(wb.LeaderHeroId, out lp) || lp == null || lp.Party == null) continue;

                        int healthy = lp.Party.NumberOfHealthyMembers;
                        int active = 1;
                        var activeMemberIds = new List<string>();
                        if (wb.MemberHeroIds != null)
                        {
                            for (int i = 0; i < wb.MemberHeroIds.Count; i++)
                            {
                                string mid = wb.MemberHeroIds[i];
                                MobileParty mp;
                                if (partyByLeaderId.TryGetValue(mid, out mp) && mp != null && mp.Party != null)
                                {
                                    healthy += mp.Party.NumberOfHealthyMembers;
                                    active++;
                                    activeMemberIds.Add(mid);
                                }
                            }
                        }

                        next[wb.LeaderHeroId] = new WarbandNameplateSnapshot
                        {
                            IsLeader = true,
                            WarbandName = wb.Name ?? "侍从战团",
                            HealthyTotal = healthy,
                            ActiveParties = active
                        };
                        for (int i = 0; i < activeMemberIds.Count; i++)
                        {
                            next[activeMemberIds[i]] = new WarbandNameplateSnapshot
                            {
                                IsLeader = false,
                                WarbandName = wb.Name ?? "侍从战团",
                                HealthyTotal = healthy,
                                ActiveParties = active
                            };
                        }
                    }
                }
                _nameplateSnapshots = next;
            }
            catch { }
        }

        public static bool TryGetNameplateSnapshot(string leaderHeroId, out WarbandNameplateSnapshot snapshot)
        {
            snapshot = null;
            if (string.IsNullOrEmpty(leaderHeroId)) return false;
            var dict = _nameplateSnapshots;
            return dict != null && dict.TryGetValue(leaderHeroId, out snapshot) && snapshot != null;
        }

        public static void ClearForNewGame()
        {
            Warbands = new List<SquireWarband>();
            _settledMapEvents.Clear();
            _settledCampaign = Campaign.Current;
            _nameplateSnapshots = new Dictionary<string, WarbandNameplateSnapshot>(StringComparer.Ordinal);
        }

        public static List<string> SaveToStrings()
        {
            try
            {
                return Warbands.Where(w => w != null)
                    .Select(w => JsonConvert.SerializeObject(w, Formatting.None))
                    .ToList();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("WarbandManager.SaveToStrings异常", ex);
                return new List<string>();
            }
        }

        public static void LoadFromStrings(List<string> strings)
        {
            Warbands = new List<SquireWarband>();
            _settledMapEvents.Clear();
            _settledCampaign = Campaign.Current;
            if (strings == null) return;
            foreach (string s in strings)
            {
                if (string.IsNullOrEmpty(s)) continue;
                try
                {
                    var wb = JsonConvert.DeserializeObject<SquireWarband>(s);
                    if (wb != null)
                    {
                        wb.EnsureDefaults();
                        Warbands.Add(wb);
                    }
                }
                catch { }
            }
        }

        /// <summary>读档或自愈时清理失效/非侍从的成员占位，战团番号本身永久保留</summary>
        public static void AuditAfterLoad()
        {
            if (Campaign.Current == null || Warbands == null) return;
            try
            {
                var seenHeroes = new HashSet<string>(StringComparer.Ordinal);
                foreach (var wb in Warbands)
                {
                    if (wb == null) continue;
                    wb.EnsureDefaults();
                    if (!string.IsNullOrEmpty(wb.LeaderHeroId))
                    {
                        Hero lh = MeritDataManager.FindBoundHero(wb.LeaderHeroId);
                        if (lh == null || !lh.IsAlive || !SquireManager.IsSquire(lh) || !seenHeroes.Add(wb.LeaderHeroId))
                        {
                            wb.LeaderHeroId = "";
                        }
                    }
                    for (int i = wb.MemberHeroIds.Count - 1; i >= 0; i--)
                    {
                        string mid = wb.MemberHeroIds[i];
                        Hero mh = MeritDataManager.FindBoundHero(mid);
                        if (mh == null || !mh.IsAlive || !SquireManager.IsSquire(mh) || !seenHeroes.Add(mid))
                        {
                            wb.MemberHeroIds.RemoveAt(i);
                        }
                    }
                }
                RefreshNameplateSnapshots();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("WarbandManager.AuditAfterLoad异常", ex);
            }
        }

        /// <summary>
        /// 战团内的所有侍从默认组建独立部队：被任命为队长或编入队员时，若尚未带队则自动从主队出列并建起 1 人侍从部队。
        /// </summary>
        public static MobileParty EnsureSquireHasIndependentParty(Hero hero, string reason)
        {
            if (hero == null || !hero.IsAlive || !SquireManager.IsSquire(hero)) return null;
            if (hero.IsPrisoner || hero.PartyBelongedToAsPrisoner != null) return null;
            SquireInfo info = SquireManager.GetSquireByHero(hero);
            if (info == null) return null;

            MobileParty existing = SquireFollowBehavior.GetIndependentParty(info);
            if (existing != null && existing.IsActive) return existing;

            try
            {
                // 若正在荣军院驻留，先清理驻留状态
                if (MeritHallStationService.IsStationed(info))
                    MeritHallStationService.FinishExternalRecall(hero, info, reason ?? "战团编入自动建队");

                if (!hero.IsActive)
                {
                    try { hero.ChangeState(Hero.CharacterStates.Active); } catch { }
                }

                MobileParty main = MobileParty.MainParty;
                if (main != null && hero.CharacterObject != null && main.MemberRoster != null
                    && main.MemberRoster.GetTroopCount(hero.CharacterObject) > 0)
                {
                    main.MemberRoster.RemoveTroop(hero.CharacterObject, main.MemberRoster.GetTroopCount(hero.CharacterObject));
                }

                if (hero.CurrentSettlement != null)
                {
                    try { LeaveSettlementAction.ApplyForCharacterOnly(hero); } catch { }
                }
                hero.StayingInSettlement = null;

                CampaignVec2 spawnPos = main != null ? main.Position : (hero.GetCampaignPosition());
                string partyId = hero.CharacterObject.StringId + "_wb_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                MobileParty np = LordPartyComponent.CreateLordParty(partyId, hero, spawnPos, 1f, null, hero);
                if (np == null) return null;

                MeritStateSelfHealService.EnsureHeroUniqueInParties(hero, np, reason ?? "战团自动建队");
                SquireNavalHelper.EnsureShipsForParty(np);
                if (!info.AutoRecruit) info.AutoRecruit = true;
                info.PendingRebuild = false;
                SquirePartyBrain.SetMode(hero, SquirePartyMode.Follow);

                // 独立带队自动撤销主队战斗职位释放名额
                try
                {
                    VeteranRecord rec = HeroMeritArchiveService.FindRecord(hero);
                    MeritCombatRoleKind had = rec != null ? MeritCombatRoleService.GetKind(rec) : null;
                    if (had != null) MeritCombatRoleService.Revoke(rec);
                }
                catch { }

                MeritModSubModule.LogInfo(string.Format("[{0}] 已为 {1} 自动建立独立侍从部队（{2}｜{3}）",
                    LogTag, hero.Name, np.StringId, reason ?? ""));
                return np;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("WarbandManager.EnsureSquireHasIndependentParty异常", ex);
                return null;
            }
        }

        public static int GetCapacityForRank(int rank)
        {
            int effRank = MeritModSettings.WarbandCheatMaxRankOn ? 5 : Math.Max(0, rank);
            return effRank * MeritModSettings.WarbandCapacityMultiplierVal;
        }

        public static int GetCapacity(SquireWarband wb)
        {
            if (wb == null || string.IsNullOrEmpty(wb.LeaderHeroId)) return 0;
            Hero leader = MeritDataManager.FindBoundHero(wb.LeaderHeroId);
            if (leader == null || !leader.IsAlive || !SquireManager.IsSquire(leader)) return 0;
            return GetCapacityForRank(SquireRank.GetRank(leader));
        }

        public static SquireWarband FindById(string warbandId)
        {
            if (string.IsNullOrEmpty(warbandId)) return null;
            return Warbands.FirstOrDefault(w => w != null && w.WarbandId == warbandId);
        }

        public static SquireWarband GetWarbandByHero(Hero hero)
        {
            if (hero == null || string.IsNullOrEmpty(hero.StringId)) return null;
            return GetWarbandByHeroId(hero.StringId);
        }

        public static SquireWarband GetWarbandByHeroId(string heroId)
        {
            if (string.IsNullOrEmpty(heroId)) return null;
            for (int i = 0; i < Warbands.Count; i++)
            {
                var wb = Warbands[i];
                if (wb == null) continue;
                if (wb.LeaderHeroId == heroId) return wb;
                if (wb.MemberHeroIds != null && wb.MemberHeroIds.Contains(heroId)) return wb;
            }
            return null;
        }

        public static bool IsLeader(Hero hero)
        {
            if (hero == null || string.IsNullOrEmpty(hero.StringId)) return false;
            var wb = GetWarbandByHeroId(hero.StringId);
            return wb != null && wb.LeaderHeroId == hero.StringId;
        }

        public static bool IsMember(Hero hero)
        {
            if (hero == null || string.IsNullOrEmpty(hero.StringId)) return false;
            var wb = GetWarbandByHeroId(hero.StringId);
            return wb != null && wb.LeaderHeroId != hero.StringId && wb.MemberHeroIds != null && wb.MemberHeroIds.Contains(hero.StringId);
        }

        public static string DescribeMembership(Hero hero)
        {
            if (hero == null) return "无";
            var wb = GetWarbandByHero(hero);
            if (wb == null) return "无（独立编制）";
            return wb.LeaderHeroId == hero.StringId
                ? string.Format("{0}（队长）", wb.Name)
                : string.Format("{0}（队员）", wb.Name);
        }

        public static SquireWarband CreateWarband(string name, Hero leader, out string reason)
        {
            reason = "";
            if (leader != null)
            {
                if (!leader.IsAlive || !SquireManager.IsSquire(leader))
                {
                    reason = "只有存活侍从才能担任战团队长。";
                    return null;
                }
                if (GetWarbandByHero(leader) != null)
                {
                    reason = string.Format("{0} 已隶属其他战团，请先退出或更换。", leader.Name);
                    return null;
                }
            }

            string finalName = string.IsNullOrWhiteSpace(name)
                ? (leader != null ? (leader.Name + "战团") : ("第" + (Warbands.Count + 1) + "战团"))
                : name.Trim();

            var wb = new SquireWarband
            {
                WarbandId = Guid.NewGuid().ToString("N").Substring(0, 12),
                Name = finalName,
                CreatedDay = MeritDataManager.GetCurrentDay(),
                LeaderHeroId = leader != null ? leader.StringId : "",
                MemberHeroIds = new List<string>(),
                BattleRecords = new List<WarbandBattleRecord>()
            };
            Warbands.Add(wb);
            if (leader != null) EnsureSquireHasIndependentParty(leader, "任命为战团队长");
            RefreshNameplateSnapshots();
            MeritModSubModule.LogInfo(string.Format("[{0}] 建立战团「{1}」（队长={2}）",
                LogTag, wb.Name, leader != null ? leader.Name.ToString() : "待任命"));
            return wb;
        }

        public static bool RenameWarband(SquireWarband wb, string newName, out string reason)
        {
            reason = "";
            if (wb == null) { reason = "未指定战团。"; return false; }
            if (string.IsNullOrWhiteSpace(newName)) { reason = "战团名称不能为空。"; return false; }
            string oldName = wb.Name;
            wb.Name = newName.Trim();
            RefreshNameplateSnapshots();
            MeritModSubModule.LogInfo(string.Format("[{0}] 战团改名：「{1}」⇒「{2}」", LogTag, oldName, wb.Name));
            return true;
        }

        public static bool DeleteWarband(SquireWarband wb, out string reason)
        {
            reason = "";
            if (wb == null) { reason = "未指定战团。"; return false; }
            if (Warbands.Remove(wb))
            {
                RefreshNameplateSnapshots();
                MeritModSubModule.LogInfo(string.Format("[{0}] 解散战团「{1}」（原队员已恢复独立编制）", LogTag, wb.Name));
                return true;
            }
            reason = "未找到该战团。";
            return false;
        }

        public static bool SetLeader(SquireWarband wb, Hero newLeader, out string reason)
        {
            reason = "";
            if (wb == null) { reason = "未指定战团。"; return false; }
            if (newLeader == null || !newLeader.IsAlive || !SquireManager.IsSquire(newLeader))
            {
                reason = "只有存活侍从才能担任战团队长。";
                return false;
            }
            if (wb.LeaderHeroId == newLeader.StringId)
            {
                reason = newLeader.Name + " 已经是本战团队长。";
                return false;
            }
            var other = GetWarbandByHero(newLeader);
            if (other != null && other != wb)
            {
                reason = string.Format("{0} 已隶属战团「{1}」，请先移出。", newLeader.Name, other.Name);
                return false;
            }

            // 任命前预算新容量：绝不允许换帅后现有下属人数超过新队长容量
            int newRank = SquireRank.GetRank(newLeader);
            int newCap = GetCapacityForRank(newRank);
            string oldLeaderId = wb.LeaderHeroId;
            Hero oldLeader = (!string.IsNullOrEmpty(oldLeaderId) && oldLeaderId != newLeader.StringId)
                ? MeritDataManager.FindBoundHero(oldLeaderId) : null;
            bool oldLeaderStaysAsMember = oldLeader != null && oldLeader.IsAlive && SquireManager.IsSquire(oldLeader)
                && !wb.MemberHeroIds.Contains(oldLeaderId);
            int existingRemain = wb.MemberHeroIds.Count - (wb.MemberHeroIds.Contains(newLeader.StringId) ? 1 : 0);
            int projectedCount = existingRemain + (oldLeaderStaysAsMember ? 1 : 0);
            if (projectedCount > newCap)
            {
                int needRemove = projectedCount - newCap;
                reason = string.Format("新队长 {0}（{1}）容量为 {2} 名，换帅后下属将达 {3} 名；请先移出至少 {4} 名成员后再任命。",
                    newLeader.Name, SquireRank.GetRankName(newRank), newCap, projectedCount, needRemove);
                return false;
            }

            wb.MemberHeroIds.Remove(newLeader.StringId);
            wb.LeaderHeroId = newLeader.StringId;
            if (oldLeaderStaysAsMember) wb.MemberHeroIds.Add(oldLeaderId);

            EnsureSquireHasIndependentParty(newLeader, "就任战团队长");
            RefreshNameplateSnapshots();
            MeritModSubModule.LogInfo(string.Format("[{0}] 战团「{1}」任命新队长：{2}（容量={3}）",
                LogTag, wb.Name, newLeader.Name, newCap));
            return true;
        }

        public static bool AddMember(SquireWarband wb, Hero member, out string reason)
        {
            reason = "";
            if (wb == null) { reason = "未指定战团。"; return false; }
            if (member == null || !member.IsAlive || !SquireManager.IsSquire(member))
            {
                reason = "只有存活侍从才能编入战团。";
                return false;
            }
            if (wb.LeaderHeroId == member.StringId)
            {
                reason = member.Name + " 已经是本战团队长。";
                return false;
            }
            if (wb.MemberHeroIds.Contains(member.StringId))
            {
                reason = member.Name + " 已经在本战团中。";
                return false;
            }
            var other = GetWarbandByHero(member);
            if (other != null && other != wb)
            {
                reason = string.Format("{0} 已隶属战团「{1}」，请先将其移出。", member.Name, other.Name);
                return false;
            }
            if (string.IsNullOrEmpty(wb.LeaderHeroId))
            {
                reason = "该战团暂无队长，请先任命队长后再编入下属侍从。";
                return false;
            }
            int cap = GetCapacity(wb);
            if (wb.MemberHeroIds.Count >= cap)
            {
                reason = string.Format("战团下属已满（{0}/{1}，当前容量=有效等级×{2}）。提升队长军衔或调整 MCM 容量系数可扩容。",
                    wb.MemberHeroIds.Count, cap, MeritModSettings.WarbandCapacityMultiplierVal);
                return false;
            }

            wb.MemberHeroIds.Add(member.StringId);
            EnsureSquireHasIndependentParty(member, "编入战团队员");
            RefreshNameplateSnapshots();
            MeritModSubModule.LogInfo(string.Format("[{0}] 战团「{1}」编入队员：{2}（{3}/{4}）",
                LogTag, wb.Name, member.Name, wb.MemberHeroIds.Count, cap));
            return true;
        }

        public static bool RemoveMember(Hero member, out string reason)
        {
            if (member == null || string.IsNullOrEmpty(member.StringId))
            {
                reason = "未指定侍从。";
                return false;
            }
            var wb = GetWarbandByHero(member);
            return RemoveMemberFromWarband(wb, member, out reason);
        }

        /// <summary>从指定战团移除成员（校验成员归属，不匹配时零写入）</summary>
        public static bool RemoveMemberFromWarband(SquireWarband wb, Hero member, out string reason)
        {
            reason = "";
            if (wb == null)
            {
                reason = "未指定战团。";
                return false;
            }
            if (member == null || string.IsNullOrEmpty(member.StringId))
            {
                reason = "未指定侍从。";
                return false;
            }
            if (wb.LeaderHeroId == member.StringId)
            {
                wb.LeaderHeroId = "";
                RefreshNameplateSnapshots();
                MeritModSubModule.LogInfo(string.Format("[{0}] {1} 已卸任战团「{2}」队长（战团番号保留）",
                    LogTag, member.Name, wb.Name));
                return true;
            }
            if (wb.MemberHeroIds != null && wb.MemberHeroIds.Remove(member.StringId))
            {
                RefreshNameplateSnapshots();
                MeritModSubModule.LogInfo(string.Format("[{0}] {1} 已离开战团「{2}」",
                    LogTag, member.Name, wb.Name));
                return true;
            }
            reason = string.Format("{0} 不属于战团「{1}」，未作任何改动。", member.Name, wb.Name);
            return false;
        }

        public static MobileParty GetLeaderParty(SquireWarband wb)
        {
            if (wb == null || string.IsNullOrEmpty(wb.LeaderHeroId)) return null;
            SquireInfo info = SquireManager.GetSquireByStringId(wb.LeaderHeroId);
            return info != null ? SquireFollowBehavior.GetIndependentParty(info) : null;
        }

        public static List<MobileParty> GetActiveMemberParties(SquireWarband wb)
        {
            var list = new List<MobileParty>();
            if (wb == null || wb.MemberHeroIds == null) return list;
            for (int i = 0; i < wb.MemberHeroIds.Count; i++)
            {
                SquireInfo info = SquireManager.GetSquireByStringId(wb.MemberHeroIds[i]);
                MobileParty mp = info != null ? SquireFollowBehavior.GetIndependentParty(info) : null;
                if (mp != null && mp.IsActive) list.Add(mp);
            }
            return list;
        }

        /// <summary>获取战团当前独立带队的所有部队（队长在前 + 队员）</summary>
        public static List<MobileParty> GetAllActiveParties(SquireWarband wb)
        {
            var list = new List<MobileParty>();
            MobileParty lp = GetLeaderParty(wb);
            if (lp != null) list.Add(lp);
            list.AddRange(GetActiveMemberParties(wb));
            return list;
        }

        /// <summary>获取战团大地图总健康兵力、总伤兵、总上限与活跃队伍数</summary>
        public static void GetStrengthSummary(SquireWarband wb, out int healthy, out int wounded, out int limit, out int activeParties)
        {
            healthy = 0;
            wounded = 0;
            limit = 0;
            activeParties = 0;
            var parties = GetAllActiveParties(wb);
            for (int i = 0; i < parties.Count; i++)
            {
                MobileParty mp = parties[i];
                if (mp == null || !mp.IsActive || mp.Party == null) continue;
                activeParties++;
                healthy += mp.Party.NumberOfHealthyMembers;
                wounded += mp.Party.NumberOfWoundedTotalMembers;
                limit += mp.Party.PartySizeLimit;
            }
        }

        public static int SyncHeroId(string oldId, string newId)
        {
            if (string.IsNullOrEmpty(oldId) || string.IsNullOrEmpty(newId) || oldId == newId) return 0;
            int changed = 0;
            try
            {
                foreach (var wb in Warbands)
                {
                    if (wb == null) continue;
                    if (wb.LeaderHeroId == oldId) { wb.LeaderHeroId = newId; changed++; }
                    if (wb.MemberHeroIds != null)
                    {
                        for (int i = 0; i < wb.MemberHeroIds.Count; i++)
                        {
                            if (wb.MemberHeroIds[i] == oldId) { wb.MemberHeroIds[i] = newId; changed++; }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("WarbandManager.SyncHeroId异常", ex);
            }
            return changed;
        }

        public static bool HasHeroReference(string heroId)
        {
            if (string.IsNullOrEmpty(heroId)) return false;
            return GetWarbandByHeroId(heroId) != null;
        }

        /// <summary>
        /// 战斗结束结算战团番号战功与战斗明细：
        /// 只要该战团有至少 1 支侍从部队（队长或队员）参与本场 MapEvent，即为该战团记一笔战绩。
        /// </summary>
        public static void RecordMapEventBattle(MapEvent mapEvent)
        {
            if (mapEvent == null || Campaign.Current == null || Warbands == null || Warbands.Count == 0) return;
            try
            {
                EnsureSessionCache();
                string eventKey = string.Format("{0}_{1}_{2}",
                    mapEvent.StringId ?? "", (int)mapEvent.EventType, mapEvent.GetHashCode());
                if (!_settledMapEvents.Add(eventKey)) return;

                var byWarband = new Dictionary<SquireWarband, List<MapEventParty>>();
                BattleSideEnum[] sides = { BattleSideEnum.Attacker, BattleSideEnum.Defender };
                for (int si = 0; si < sides.Length; si++)
                {
                    var side = mapEvent.GetMapEventSide(sides[si]);
                    if (side == null || side.Parties == null) continue;
                    foreach (var mep in side.Parties)
                    {
                        MobileParty mp = mep?.Party?.MobileParty;
                        if (mp == null || mp.LeaderHero == null || !SquireManager.IsSquire(mp.LeaderHero)) continue;
                        var wb = GetWarbandByHero(mp.LeaderHero);
                        if (wb == null) continue;
                        List<MapEventParty> list;
                        if (!byWarband.TryGetValue(wb, out list))
                        {
                            list = new List<MapEventParty>();
                            byWarband[wb] = list;
                        }
                        list.Add(mep);
                    }
                }

                if (byWarband.Count == 0) return;

                int day = MeritDataManager.GetCurrentDay();
                string locName = mapEvent.MapEventSettlement != null
                    ? (mapEvent.MapEventSettlement.Name?.ToString() ?? "")
                    : "野外";

                // 按作战边做整侧守恒分摊（最大余数法）：友军也占自己份额，杀敌只取敌方 DiedInBattle.TotalManCount
                var allocatedKillsByWarband = new Dictionary<SquireWarband, int>();
                var sideGroups = byWarband.GroupBy(kv => kv.Value[0].Party.Side);
                var oppNameBySide = new Dictionary<BattleSideEnum, string>();

                foreach (var sideGroup in sideGroups)
                {
                    BattleSideEnum ourSide = sideGroup.Key;
                    BattleSideEnum enemySide = ourSide == BattleSideEnum.Attacker
                        ? BattleSideEnum.Defender : BattleSideEnum.Attacker;

                    var ourSideObj = mapEvent.GetMapEventSide(ourSide);
                    var enemySideObj = mapEvent.GetMapEventSide(enemySide);

                    string oppName = "敌军";
                    int enemyDiedTotal = 0;
                    try
                    {
                        var enemyLead = enemySideObj?.LeaderParty;
                        if (enemyLead != null && enemyLead.Name != null)
                            oppName = enemyLead.Name.ToString();
                        if (enemySideObj != null && enemySideObj.Parties != null)
                        {
                            foreach (var ep in enemySideObj.Parties)
                            {
                                if (ep != null && ep.DiedInBattle != null)
                                    enemyDiedTotal += Math.Max(0, ep.DiedInBattle.TotalManCount);
                            }
                        }
                    }
                    catch { }
                    oppNameBySide[ourSide] = oppName;

                    // 统计己方整侧贡献（各战团 + 非战团友军份额）；全侧零贡献时按真实参战队伍数赋等权，绝不虚构友军槽
                    int totalSideContrib = 0;
                    int warbandContribSum = 0;
                    int warbandPartySum = 0;
                    var wbContribs = new List<KeyValuePair<SquireWarband, int>>();
                    var wbPartyCounts = new List<KeyValuePair<SquireWarband, int>>();
                    foreach (var kv in sideGroup)
                    {
                        int wc = 0;
                        for (int i = 0; i < kv.Value.Count; i++)
                            wc += Math.Max(0, kv.Value[i].ContributionToBattle);
                        wbContribs.Add(new KeyValuePair<SquireWarband, int>(kv.Key, wc));
                        wbPartyCounts.Add(new KeyValuePair<SquireWarband, int>(kv.Key, kv.Value.Count));
                        warbandContribSum += wc;
                        warbandPartySum += kv.Value.Count;
                    }
                    int totalSideParties = 0;
                    if (ourSideObj != null && ourSideObj.Parties != null)
                    {
                        foreach (var sp in ourSideObj.Parties)
                        {
                            if (sp == null) continue;
                            totalSideParties++;
                            totalSideContrib += Math.Max(0, sp.ContributionToBattle);
                        }
                    }

                    bool useEqualPartyWeights = totalSideContrib <= 0;
                    int denom = useEqualPartyWeights ? Math.Max(1, totalSideParties > 0 ? totalSideParties : warbandPartySum) : totalSideContrib;
                    int allyWeight = useEqualPartyWeights
                        ? Math.Max(0, totalSideParties - warbandPartySum)
                        : Math.Max(0, totalSideContrib - warbandContribSum);

                    var slots = new List<Tuple<SquireWarband, double, int>>();
                    int floorSum = 0;
                    for (int i = 0; i < wbContribs.Count; i++)
                    {
                        int w = useEqualPartyWeights ? wbPartyCounts[i].Value : wbContribs[i].Value;
                        double exact = enemyDiedTotal * (double)w / denom;
                        int fl = (int)Math.Floor(exact);
                        floorSum += fl;
                        slots.Add(Tuple.Create(wbContribs[i].Key, exact - fl, fl));
                    }
                    if (allyWeight > 0)
                    {
                        double exactAlly = enemyDiedTotal * (double)allyWeight / denom;
                        int flAlly = (int)Math.Floor(exactAlly);
                        floorSum += flAlly;
                        slots.Add(Tuple.Create((SquireWarband)null, exactAlly - flAlly, flAlly));
                    }

                    int rem = Math.Max(0, enemyDiedTotal - floorSum);
                    var orderedSlots = slots
                        .OrderByDescending(s => s.Item2)
                        .ThenBy(s => s.Item1 != null ? s.Item1.WarbandId : "zzz", StringComparer.Ordinal)
                        .ToList();
                    for (int i = 0; i < orderedSlots.Count; i++)
                    {
                        int add = i < rem ? 1 : 0;
                        if (orderedSlots[i].Item1 != null)
                            allocatedKillsByWarband[orderedSlots[i].Item1] = orderedSlots[i].Item3 + add;
                    }
                }

                foreach (var kv in byWarband)
                {
                    SquireWarband wb = kv.Key;
                    List<MapEventParty> ourParties = kv.Value;
                    if (ourParties.Count == 0) continue;

                    BattleSideEnum ourSide = ourParties[0].Party.Side;
                    BattleSideEnum enemySide = ourSide == BattleSideEnum.Attacker
                        ? BattleSideEnum.Defender : BattleSideEnum.Attacker;

                    bool won = mapEvent.HasWinner && mapEvent.WinningSide == ourSide;
                    bool lost = mapEvent.HasWinner && mapEvent.WinningSide == enemySide;
                    string resultText = won ? "胜利" : (lost ? "战败" : "平局/撤离");

                    int losses = 0;
                    for (int i = 0; i < ourParties.Count; i++)
                    {
                        var mep = ourParties[i];
                        int died = mep.DiedInBattle != null ? mep.DiedInBattle.TotalManCount : 0;
                        int wnd = mep.WoundedInBattle != null ? mep.WoundedInBattle.TotalManCount : 0;
                        losses += Math.Max(0, died + wnd);
                    }

                    string oppName = oppNameBySide.TryGetValue(ourSide, out string oname) ? oname : "敌军";
                    int kills = allocatedKillsByWarband.TryGetValue(wb, out int ak) ? ak : 0;

                    wb.TotalBattles++;
                    if (won) wb.TotalWins++;
                    wb.TotalKills += kills;
                    wb.TotalLosses += losses;

                    var rec = new WarbandBattleRecord
                    {
                        Day = day,
                        ResultText = resultText,
                        OpponentName = oppName,
                        LocationName = locName,
                        ParticipantCount = ourParties.Count,
                        TeamKills = kills,
                        TeamLosses = losses,
                        DetailText = string.Format("类型={0}", mapEvent.EventType)
                    };
                    wb.BattleRecords.Insert(0, rec);
                    if (wb.BattleRecords.Count > MaxBattleRecordsPerWarband)
                        wb.BattleRecords.RemoveRange(MaxBattleRecordsPerWarband, wb.BattleRecords.Count - MaxBattleRecordsPerWarband);

                    MeritModSubModule.LogInfo(string.Format(
                        "[{0}] 战团战绩落账：「{1}」{2}｜对手={3}｜参战={4}队｜杀={5} 损={6}",
                        LogTag, wb.Name, resultText, oppName, ourParties.Count, kills, losses));
                }
                AuditAfterLoad();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("WarbandManager.RecordMapEventBattle异常", ex);
            }
        }
    }
}
