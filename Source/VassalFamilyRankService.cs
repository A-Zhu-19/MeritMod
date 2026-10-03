using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 【附庸家族 · 战功与等级】—— 家族战功汇总 + 等级 1~5 判定 + 升级公告（2026-10-03，闭环第二轮）。
    ///
    /// 【口径（依据 `内部资料` §4）】
    ///   · **家族战功** = 家族所有成员的**个人战功之和**（遍历 `Clan.Heroes` 逐个取档）；
    ///   · **只增不减**：成员阵亡 / 被俘 / 离开都不会扣已积累的战功（我们取"历史最大值"，不因成员消失而回落）；
    ///   · **等级阈值**：1 村贵族家 0 ／ 2 骑士家 20,000 ／ 3 男爵家 50,000 ／ 4 伯爵家 120,000 ／ 5 公爵家 300,000；
    ///   · 达到阈值**自动升级**并写公告行；**等级不下降**。
    ///
    /// 【战功从哪里取】`: HeroMeritArchiveService.FindRecord(hero).MeritScore` 是 `[JsonIgnore]` **实时计算**属性
    ///   ⇒ 我们不需要维护任何"战功累加器"，取一次就是最新值（与全项目战功口径一致）。
    ///   没有档案的成员 ⇒ 退回侍从口径 `SquireRank.GetSquireMerit(hero)`（始祖受封时正是见习骑士）。
    ///
    /// ⚠️ **原生 `Clan.Tier` 的处理**：策划的 1~5 级是**我们自己的概念**（名字 / 阈值都不同），
    ///   但"家族规模 / 私兵部队上限"这些原生行为由 `Clan.Tier` 管 ⇒ 升级时**顺手同步反射写一次 `Clan._tier`**
    ///   （`Tier` 是 private set，骨架里已用同款写法），并把"写前 → 写后"打进日志。
    ///   ⚠️ **原生可能在别处自己重算 tier** ⇒ 若验收时发现 tier 被覆盖回去，说明要改成每日重写（日志里能直接看到）。
    /// </summary>
    internal static class VassalFamilyRankService
    {
        /// <summary>日志标签（搜 `[家族等级]`）</summary>
        public const string LogTag = "家族等级";

        /// <summary>等级阈值（下标 = 等级 - 1；策划 §4.2）</summary>
        public static readonly int[] RankThresholds = { 0, 20000, 50000, 120000, 300000 };

        /// <summary>等级名（下标 = 等级 - 1）</summary>
        public static readonly string[] RankNames = { "村贵族家", "骑士家", "男爵家", "伯爵家", "公爵家" };

        /// <summary>最高等级</summary>
        public const int MaxRank = 5;

        // ══════════════════════ 规则（纯函数） ══════════════════════

        /// <summary>战功 → 等级（1~5）</summary>
        public static int GetRankForMerit(int merit)
        {
            int rank = 1;
            for (int i = 0; i < RankThresholds.Length; i++)
            {
                if (merit >= RankThresholds[i]) rank = i + 1;
            }
            return rank;
        }

        /// <summary>等级名（越界一律当作 1 级）</summary>
        public static string GetRankName(int rank)
        {
            if (rank < 1 || rank > MaxRank) rank = 1;
            return RankNames[rank - 1];
        }

        /// <summary>下一级所需战功（已满级返回 0）</summary>
        public static int GetNextThreshold(int rank)
        {
            if (rank < 1) rank = 1;
            if (rank >= MaxRank) return 0;
            return RankThresholds[rank];   // rank=1 ⇒ 下标 1 = 2 级阈值
        }

        /// <summary>单个英雄的个人战功（档案口径优先，无档案退回侍从口径）</summary>
        public static int GetHeroMerit(Hero hero)
        {
            if (hero == null) return 0;
            try
            {
                VeteranRecord rec = HeroMeritArchiveService.FindRecord(hero);
                if (rec != null) return rec.MeritScore;
            }
            catch { }
            try { return SquireRank.GetSquireMerit(hero); }
            catch { return 0; }
        }

        /// <summary>
        /// 家族战功 = 家族全体成员的个人战功之和。
        /// ⚠️ **只读遍历 `Clan.Heroes`**（绝不在遍历里增删集合 —— 原生缓存会炸）。
        /// </summary>
        public static int ComputeFamilyMerit(VassalClanRecord rec)
        {
            if (rec == null) return 0;
            int total = 0;
            try
            {
                Clan clan = VassalClanManager.ResolveClan(rec.ClanId);
                if (clan != null)
                {
                    // ⭐ 先给成员补档案（策划 §5）：家族战功按档案实时算 ⇒ 没档案的成员战功恒为 0
                    EnsureMemberArchives(clan);

                    foreach (Hero h in clan.Heroes)
                    {
                        if (h == null) continue;
                        total += GetHeroMerit(h);
                    }
                }
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "家族战功汇总异常（按 0 计）: " + ex.Message);
            }
            return total;
        }

        /// <summary>
        /// 给家族成员补档案（策划 §5：每个成员一份独立档案）—— 走 `HeroMeritArchiveService.EnsureVassalRecord`
        /// （⚠️ **不能**用 `EnsureRecord`：它的门槛 `IsTrackedHero` 只认玩家家族）。返回本次新建条数。
        /// </summary>
        public static int EnsureMemberArchives(Clan clan)
        {
            int created = 0;
            if (clan == null) return 0;
            try
            {
                foreach (Hero h in clan.Heroes)
                {
                    if (h == null || !h.IsAlive) continue;
                    try
                    {
                        if (HeroMeritArchiveService.FindRecord(h) == null
                            && HeroMeritArchiveService.EnsureVassalRecord(h) != null)
                            created++;
                    }
                    catch { }
                }
                if (created > 0)
                    MeritDebug.Log(LogTag, string.Format("[家族等级] {0}：新建家族成员档案 {1} 份", DisplayName(clan), created));
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "补家族成员档案异常: " + ex.Message); }
            return created;
        }

        // ══════════════════════ 每日流程 ══════════════════════

        /// <summary>每日：重算家族战功 → 判定升级 → 同步原生 tier。由 `VassalEstateDailyService` 调（一天一次）。</summary>
        public static void DailyTick()
        {
            try
            {
                List<VassalClanRecord> list = VassalClanManager.Vassals;
                if (list == null || list.Count == 0) return;

                foreach (VassalClanRecord rec in new List<VassalClanRecord>(list))
                {
                    if (rec == null || !rec.IsActive) continue;
                    rec.EnsureDefaults();

                    Clan clan = VassalClanManager.ResolveClan(rec.ClanId);
                    if (clan == null) continue;   // 家族没了 ⇒ 交给读档体检去作废

                    int computed = ComputeFamilyMerit(rec);
                    bool meritChanged = computed > rec.FamilyMerit;
                    if (meritChanged) rec.FamilyMerit = computed;   // ⭐ 只增不减

                    int newRank = GetRankForMerit(rec.FamilyMerit);
                    if (newRank > rec.FamilyRank)
                    {
                        int oldRank = rec.FamilyRank;
                        rec.FamilyRank = newRank;
                        MeritDebug.Log(LogTag, string.Format(
                            "[家族等级] {0} 晋级：{1} ⇒ {2}（战功 {3}，第 {4} 天）",
                            DisplayName(rec), GetRankName(oldRank), GetRankName(newRank), rec.FamilyMerit,
                            (int)CampaignTime.Now.ToDays));
                        try
                        {
                            InformationManager.DisplayMessage(new InformationMessage(string.Format(
                                "{0} 已晋为「{1}」（家族战功 {2}）", DisplayName(rec), GetRankName(newRank), rec.FamilyMerit)));
                        }
                        catch { }
                        SyncNativeTier(clan, newRank);
                    }
                    else if (meritChanged)
                    {
                        int next = GetNextThreshold(rec.FamilyRank);
                        MeritDebug.Log(LogTag, string.Format(
                            "[家族等级] {0}：战功 {1}（{2}{3}）",
                            DisplayName(rec), rec.FamilyMerit, GetRankName(rec.FamilyRank),
                            next > 0 ? string.Format("，距下一级还差 {0}", Math.Max(0, next - rec.FamilyMerit)) : "，已满级"));
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalFamilyRankService.DailyTick异常", ex);
            }
        }

        /// <summary>
        /// 把自建等级同步进原生 `Clan.Tier`（`Tier` 是 private set ⇒ 反射写 `_tier`，并自己按 `ClanTierModel` 钳制）。
        /// 映射：tier = clamp(MinClanTier + 等级 − 1, Min, Max)。
        /// </summary>
        private static void SyncNativeTier(Clan clan, int rank)
        {
            if (clan == null) return;
            try
            {
                int before = clan.Tier;
                int min = 1, max = 6;
                try
                {
                    var model = Campaign.Current != null ? Campaign.Current.Models.ClanTierModel : null;
                    if (model != null) { min = model.MinClanTier; max = model.MaxClanTier; }
                }
                catch { }

                int want = Math.Max(min, Math.Min(max, min + rank - 1));
                var field = typeof(Clan).GetField("_tier",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                if (field != null)
                {
                    field.SetValue(clan, want);
                    MeritDebug.Log(LogTag, string.Format(
                        "[家族等级] {0}：原生 tier {1} → {2}（对应「{3}」；⚠️ 若日后日志显示被打回，说明原生会自己重算）",
                        DisplayName(clan), before, clan.Tier, GetRankName(rank)));
                }
                else MeritDebug.Log(LogTag, "[家族等级] 找不到 Clan._tier ⇒ 只保留自建等级（不影响其它功能）");
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "同步原生 tier 失败（只保留自建等级）: " + ex.Message);
            }
        }

        private static string DisplayName(VassalClanRecord rec)
        {
            if (rec == null) return "（空）";
            try
            {
                Clan clan = VassalClanManager.ResolveClan(rec.ClanId);
                if (clan != null && clan.Name != null) return clan.Name.ToString();
            }
            catch { }
            return string.IsNullOrEmpty(rec.ClanNameSnapshot) ? "（未命名家族）" : rec.ClanNameSnapshot;
        }

        private static string DisplayName(Clan clan)
        {
            try
            {
                if (clan != null && clan.Name != null) return clan.Name.ToString();
            }
            catch { }
            return "（未命名家族）";
        }
    }
}
