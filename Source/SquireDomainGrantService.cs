using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Settlements;

namespace MeritMod.Core
{
    /// <summary>
    /// 【传奇骑士 · 领地级分封与剥夺】（⭐ 2026-10-18 **计划书 T7**，依据 `内部资料` §四 T7）
    ///
    /// 维护者原话：「直到传奇骑士，**接受领地级别分封**，方式和**原版同伴一样**，不过按照中央集权的设想，
    ///   **也可以随时剥夺**。」＋ 2026-10-18 补充：「**剥夺不扣关系**」。
    ///
    /// 【两条范式，别混】
    ///   · **村庄级 = 骑士领**：只把村庄**绑在家族身上**（`Clan.SetInitialHomeSettlement`），**主权不变**；
    ///     ⛔ 那条路**仍然绝不调** `ChangeOwnerOfSettlementAction`（`KnightEstateRecord` 的铁律只管这一条）。
    ///   · **领地级（城镇/城堡）= 本服务**：**真的转移主权**（`ChangeOwnerOfSettlementAction.ApplyByGift`，
    ///     与原生"同伴分封"**同一个动作**），所以**必须落档**才知道该剥夺谁 ⇒ `VassalClanRecord.DomainSettlementIds`。
    ///
    /// 【为什么不用改任何拦截补丁】（2026-10-18 核查）
    ///   · `VassalNativeFiefBlockPatch` 拦的是原生「同伴→领主」**对话条件**，不是 `ApplyByGift` 本身；
    ///   · `VassalSettlementGrantBlockPatch` 只挂 `ApplyByKingDecision`，不拦 `ApplyByGift`；
    ///   ⇒ 本服务直接调 `ApplyByGift` **不会被任何补丁拦住**，也**不需要**改动那两条补丁。
    ///
    /// 【唯一的写入口】`GrantDomain` / `RevokeDomain` —— ⛔ 不许别处直接调 `ApplyByGift`。
    /// </summary>
    internal static class SquireDomainGrantService
    {
        /// <summary>日志标签（搜 `[领地]`）</summary>
        public const string LogTag = "领地";

        /// <summary>接受领地级分封所需的军衔档（**5 = 传奇骑士**）</summary>
        public const int MinRankForDomain = 5;

        // ══════════════════════ 只读查询 ══════════════════════

        /// <summary>该侍从是否够格接受领地级分封（军衔 ≥ 5 且已是附庸家族始祖）</summary>
        public static bool IsEligible(Hero squire, out string reason)
        {
            reason = null;
            if (squire == null) { reason = "找不到该侍从"; return false; }
            if (!SquireManager.IsSquire(squire)) { reason = "他不是侍从"; return false; }

            int rank = SquireRank.GetRank(squire);
            if (rank < MinRankForDomain)
            {
                reason = string.Format("他的军衔只有「{0}」（需要「{1}」才能受领地级封地）",
                    SquireRank.GetRankName(rank), SquireRank.GetRankName(MinRankForDomain));
                return false;
            }

            // ⚠️ 必须是**已有附庸家族**的始祖：领地要落到他的家族上，而不是玩家家族
            VassalClanRecord rec = VassalClanManager.FindByHero(squire);
            if (rec == null || !rec.IsActive)
            {
                reason = "他还没有自己的附庸家族（先给他封一处村庄骑士领，再来谈领地）";
                return false;
            }
            if (!squire.IsClanLeader)
            {
                reason = "他目前不是自己家族的领袖（领地只能封给家族领袖）";
                return false;
            }
            return true;
        }

        /// <summary>指定据点能不能封给该侍从（主键判据，唯一出口）</summary>
        public static bool CanGrantDomain(Hero squire, Settlement s, out string reason)
        {
            reason = null;
            if (!IsEligible(squire, out reason)) return false;
            // ⭐ 一户一地：村 / 城/堡只能有一处；有地时换地走迁移，不能直接再加
            VassalClanRecord rec = VassalClanManager.FindByHero(squire);
            if (rec != null && !VassalClanManager.IsLandless(rec))
            {
                reason = "他名下已有封地（村或城/堡）；一户一地，换地请走迁移。";
                return false;
            }
            if (s == null) { reason = "目标据点为空"; return false; }

            if (!s.IsFortification)
            {
                reason = "只能封**城镇 / 城堡**级领地（村庄请走骑士领那条路）";
                return false;
            }
            if (s.OwnerClan == null) { reason = "该据点没有归属家族"; return false; }
            if (s.OwnerClan != Clan.PlayerClan)
            {
                reason = string.Format("「{0}」不属于你的家族，不能拿来封", SafeName(s));
                return false;
            }
            if (s.Town != null && s.Town.IsOwnerUnassigned)
            {
                reason = "该据点当前处于无主状态，暂不能封";
                return false;
            }
            if (IsAlreadyGranted(s))
            {
                reason = "该据点已经封给某个附庸家族了";
                return false;
            }
            return true;
        }

        /// <summary>该侍从现在可以受封的据点清单（城镇/城堡，玩家家族名下，未封出）</summary>
        public static List<Settlement> GetGrantableDomains(Hero squire)
        {
            var list = new List<Settlement>();
            string reason;
            if (!IsEligible(squire, out reason)) return list;
            // 一户一地：已有村/城/堡 ⇒ 不能直接加，换地走迁移（P0-1）
            var existing = VassalClanManager.FindByHero(squire);
            if (existing != null && !VassalClanManager.IsLandless(existing)) return list;
            try
            {
                Clan playerClan = Clan.PlayerClan;
                if (playerClan == null) return list;
                foreach (Settlement s in Settlement.All)
                {
                    if (s == null || !s.IsFortification) continue;
                    if (s.OwnerClan != playerClan) continue;
                    if (IsAlreadyGranted(s)) continue;
                    list.Add(s);
                }
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "取可封据点异常（按空处理）: " + ex.Message);
            }
            return list;
        }

        /// <summary>某个附庸家族名下的领地（可剥夺清单）</summary>
        public static List<Settlement> GetGrantedDomains(VassalClanRecord rec)
        {
            var list = new List<Settlement>();
            if (rec == null || rec.DomainSettlementIds == null) return list;
            for (int i = 0; i < rec.DomainSettlementIds.Count; i++)
            {
                string id = rec.DomainSettlementIds[i];
                if (string.IsNullOrEmpty(id)) continue;
                try
                {
                    Settlement s = Settlement.Find(id);
                    if (s != null) list.Add(s);
                }
                catch { }
            }
            return list;
        }

        /// <summary>该据点是否已被某个附庸家族受封（查全部记录）</summary>
        public static bool IsAlreadyGranted(Settlement s)
        {
            if (s == null) return false;
            try
            {
                List<VassalClanRecord> all = VassalClanManager.Vassals;
                if (all == null) return false;
                for (int i = 0; i < all.Count; i++)
                {
                    VassalClanRecord rec = all[i];
                    if (rec == null || !rec.IsActive || rec.DomainSettlementIds == null) continue;
                    for (int j = 0; j < rec.DomainSettlementIds.Count; j++)
                        if (rec.DomainSettlementIds[j] == s.StringId) return true;
                }
            }
            catch { }
            return false;
        }

        // ══════════════════════ 写入口 ══════════════════════

        /// <summary>
        /// ⭐ **授予领地（唯一写入口）**：调原生 `ApplyByGift` 把据点主权交给该侍从的家族 + 落档 + 日志。
        /// ⚠️ 判据一律走 `CanGrantDomain`（⛔ 别在这里另写一份）。
        /// </summary>
        public static bool GrantDomain(Hero squire, Settlement s, out string detail)
        {
            detail = null;
            string reason;
            if (!CanGrantDomain(squire, s, out reason)) { detail = reason; return false; }
            try
            {
                VassalClanRecord rec = VassalClanManager.FindByHero(squire);
                if (rec == null) { detail = "找不到他的附庸家族记录"; return false; }

                string before = SafeName(s);
                Clan beforeClan = s.OwnerClan;

                // ⭐ 原生动作（与"同伴分封"同一个）：真的把据点主权转给他的家族
                ChangeOwnerOfSettlementAction.ApplyByGift(s, squire);

                if (rec.DomainSettlementIds == null) rec.DomainSettlementIds = new List<string>();
                if (!rec.DomainSettlementIds.Contains(s.StringId)) rec.DomainSettlementIds.Add(s.StringId);

                MeritDebug.Log(LogTag, string.Format(
                    "[领地] {0} 受封领地「{1}」：归属 {2} ⇒ {3}（军衔 {4}；⚠️ 这是**真转移主权**，与村庄骑士领的「只绑定」不同）",
                    squire.Name, before,
                    beforeClan != null && beforeClan.Name != null ? beforeClan.Name.ToString() : "（无）",
                    squire.Clan != null && squire.Clan.Name != null ? squire.Clan.Name.ToString() : "（无）",
                    SquireRank.GetRankName(SquireRank.GetRank(squire))));
                detail = string.Format("已把「{0}」封给他", before);
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireDomainGrantService.GrantDomain异常", ex);
                detail = "授予异常（已写日志）";
                return false;
            }
        }

        /// <summary>
        /// ⭐ **剥夺领地（唯一写入口）**：把据点主权交回**玩家家族** + 清档 + 日志。
        /// ⚠️ **不扣关系**（维护者 2026-10-18 定；与骑士领"收回封地"的调动语义一致）。
        /// </summary>
        public static bool RevokeDomain(Settlement s, out string detail)
        {
            detail = null;
            if (s == null) { detail = "目标据点为空"; return false; }
            Hero player = Hero.MainHero;
            if (player == null) { detail = "找不到玩家"; return false; }
            if (player.Clan == null) { detail = "玩家没有家族"; return false; }

            VassalClanRecord owner = FindRecordByDomain(s);
            if (owner == null) { detail = "这处领地不是封给附庸家族的（无法剥夺）"; return false; }

            try
            {
                string name = SafeName(s);
                Clan beforeClan = s.OwnerClan;

                ChangeOwnerOfSettlementAction.ApplyByGift(s, player);

                if (owner.DomainSettlementIds != null) owner.DomainSettlementIds.Remove(s.StringId);

                MeritDebug.Log(LogTag, string.Format(
                    "[领地] 剥夺「{0}」：归属 {1} ⇒ {2}（★不扣关系，维护者定案；被剥夺家族仍保留家族与骑士领）",
                    name,
                    beforeClan != null && beforeClan.Name != null ? beforeClan.Name.ToString() : "（无）",
                    player.Clan.Name != null ? player.Clan.Name.ToString() : "（你的家族）"));
                detail = string.Format("已收回「{0}」", name);
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireDomainGrantService.RevokeDomain异常", ex);
                detail = "剥夺异常（已写日志）";
                return false;
            }
        }

        /// <summary>该据点被哪个附庸家族持有（没有返回 null）</summary>
        public static VassalClanRecord FindRecordByDomain(Settlement s)
        {
            if (s == null) return null;
            try
            {
                List<VassalClanRecord> all = VassalClanManager.Vassals;
                if (all == null) return null;
                for (int i = 0; i < all.Count; i++)
                {
                    VassalClanRecord rec = all[i];
                    if (rec == null || !rec.IsActive || rec.DomainSettlementIds == null) continue;
                    for (int j = 0; j < rec.DomainSettlementIds.Count; j++)
                        if (rec.DomainSettlementIds[j] == s.StringId) return rec;
                }
            }
            catch { }
            return null;
        }

        /// <summary>给他一句话摘要（面板/日志用）：例 `领地：2 处（XX城 / YY堡）`</summary>
        public static string DescribeDomains(VassalClanRecord rec)
        {
            List<Settlement> list = GetGrantedDomains(rec);
            if (list.Count == 0) return "领地：无";
            var sb = new System.Text.StringBuilder();
            sb.Append("领地：");
            sb.Append(list.Count);
            sb.Append(" 处（");
            for (int i = 0; i < list.Count; i++)
            {
                if (i > 0) sb.Append(" / ");
                sb.Append(SafeName(list[i]));
            }
            sb.Append("）");
            return sb.ToString();
        }

        private static string SafeName(Settlement s)
        {
            try
            {
                if (s != null && s.Name != null) return s.Name.ToString();
            }
            catch { }
            return "（未知据点）";
        }
    }
}
