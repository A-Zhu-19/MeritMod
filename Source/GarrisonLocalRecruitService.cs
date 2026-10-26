using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 【驻军本地补员 + 骑士领练兵】—— 2026-10-03 维护者拍板的新功能。
    ///
    /// 【要解决的问题】
    ///   荣军院驻军与骑士领驻军**都只能靠玩家手动搬兵**：两边的服务类里从来就没有"招募/补充"方法。
    ///   而原生的城镇驻军是**自动补员**的（`RecruitmentCampaignBehavior`：每天从头人志愿兵池往驻军送兵，
    ///   枚举 `VolunteerFromIndividualToGarrison`）—— 我们的驻军用的是 `CustomPartyComponent`
    ///   （当年为了躲 `GarrisonPartyComponent` 的三次 `0xC0000005` 才这么选），所以**享受不到**。
    ///
    /// 【维护者选定的口径】
    ///   · **兵源 = 本地自然增长**（**完全不碰头人志愿兵池**）⇒ 玩家自己招兵的兵源一点不受影响；
    ///   · **速度 = 每 100 户每天 1 人**，余数部分按概率再补 1 个
    ///     （例：240 户 ⇒ 每天 2 人，另有 40% 概率当天再补 1 个；不足 100 户的小村也能慢慢涨）；
    ///   · **兵种 = 该村文化的基础兵**（`CultureObject.BasicTroop`，取不到按兜底链降级）；
    ///   · **质量靠练兵解决**（维护者要的）：补进来的 1 级兵**自己练上去** ——
    ///     荣军院侧本来就有（`MeritHallTroopTraining`：贵族头人每天给驻军带 500 经验），
    ///     骑士领侧本类**接上同一条**（始祖每天给驻军带同样经验），复用同一个 `TrainParty` 唯一出口。
    ///
    /// ⚠️ **受驻军上限约束**：只在未满时补（荣军院 / 骑士领都是 50 / 100 / 150）。
    /// ⚠️ **纯本地人守本村**：与骑士领"粮草豁免"的设定同源，不消耗贮藏处、不影响任何玩家资源。
    /// ⚠️ 日志只在**真的补到兵**时打一行（每日巡检不能刷屏）。
    /// </summary>
    public static class GarrisonLocalRecruitService
    {
        public const string LogTag = "驻军补员";

        // ══════════════ 可调常量（维护者要改数字直接说，不用动逻辑）══════════════

        /// <summary>每多少户每天补 1 名驻军（维护者 2026-10-03 定：100）</summary>
        public const int HearthPerRecruit = 100;

        /// <summary>练兵经验：每天每支驻军获得多少（与荣军院贵族头人口径一致）</summary>
        public const int DrillXpPerDay = 500;

        /// <summary>
        /// ⭐ 2026-10-25（驻军成长改造 G-②）**普通村驻军**：每名**原生头人**（`Settlement.Notables`）
        /// 每天带来多少驻军。维护者原话：「每天增长数量 = 村里头人（原生 notable）的数量」⇒ **1 人 / 头人 / 天**。
        ///
        /// ⚠️ 这里的「头人」= **原生 notable**（`Hero.VolunteerTypes` 的那种），
        ///    ⛔ 不是荣军院的驻留侍从头人（那两个概念在 `村庄驻军.md` §9 有对照表，别混）。
        /// </summary>
        public const int RecruitPerNotableDaily = 1;

        /// <summary>
        /// ⭐ 2026-10-25（驻军成长改造 G-⑤）**荣军院 / 骑士领驻军**：每名**驻留侍从头人**
        /// 每天额外带来多少人。
        ///
        /// 【为什么加这一条】维护者原话：「让你荣军院每天加兵时别忘了头人给的增益，
        ///   导致荣军院的口径完全固定，我们加的侍从头人没有作用了」
        ///   ⇒ 改之前速度**只吃户数**（每 `HearthPerRecruit` 户 1 人），侍从头人对
        ///     「每天来几个人」零影响（只影响兵种与练兵经验）。
        ///
        /// ⚠️ 这里的「头人」= 荣军院里**占头人栏位**的驻留侍从（`GetStationedHeadmen`
        ///    判据 `HasHeadmanSlot`）⇒ 只当岗位的侍女**不算**（她们走酒馆 +10% 那条线）。
        /// </summary>
        public const int RecruitPerHeadmanDaily = 1;

        // ⚠️ 2026-10-25：这里**不要**再加"没有头人 ⇒ 不长兵"的去重集合 ——
        //   那个判定与它的日志都在 `VillageGarrisonService.GrowAndDrillDaily`（它才是决定"今天长不长"的地方），
        //   本类只负责"取头人 / 取兵种"。同一件事两处各留一份 = 两套口径（本批刚治过的病）。

        /// <summary>已经报过 `★兵源兜底★` 的村（每村每会话只报一次）</summary>
        private static readonly HashSet<string> _plainFallbackLogged = new HashSet<string>();

        /// <summary>已经报过骑士领 `★兵源兜底★` 的领（每领每会话只报一次）</summary>
        private static readonly HashSet<string> _estateFallbackLogged = new HashSet<string>();

        /// <summary>已经报过「未选头人 ⇒ 按本地基础兵补员」的院（每院每会话只报一次）。
        /// ⚠️ 这是上面那条"别在这里加 没有头人⇒不长兵"注释的**镜像**：荣军院驻军"没选头人"
        ///   现在**不再是"不长兵"**（⇒ `PickTroopBySource`），这里只记一行"用的什么兵源"，
        ///   ⛔ 不参与"今天长不长"的判定。</summary>
        private static readonly HashSet<string> _garrisonDefaultLogged = new HashSet<string>();

        // ══════════════════ 每日入口 ══════════════════

        /// <summary>荣军院驻军补员（由 `MeritCampaignBehavior` 的荣军院日流程调用）</summary>
        public static void RecruitDailyForHalls()
        {
            try
            {
                var halls = MeritHallManager.Halls;
                if (halls == null || halls.Count == 0) return;

                for (int i = 0; i < halls.Count; i++)
                {
                    try
                    {
                        MeritHallRecord rec = halls[i];
                        if (rec == null || string.IsNullOrEmpty(rec.SettlementId)) continue;

                        // ⚠️ 2026-10-15 新增：**每座院各自一个开关**（维护者要求"驻军与护民队招募分开调控"）。
                        //   面板「领地管理 → 荣军院 → 招募设置」里可单独关掉这一座院的驻军自动招募。
                        //   默认 true ⇒ 老档行为不变。
                        if (!rec.GarrisonAutoRecruit) continue;
                        Settlement village = Settlement.Find(rec.SettlementId);
                        if (village == null || village.Village == null) continue;

                        MobileParty garrison = MeritHallGarrisonService.GetGarrison(village);
                        if (garrison == null) continue;

                        int limit = MeritHallGarrisonService.GetGarrisonPartySizeLimit(garrison);
                        RecruitIntoGarrison(village, garrison, limit, "荣军院", rec, null);
                    }
                    catch (Exception ex) { MeritDebug.Log(LogTag, "荣军院补员单院异常: " + ex.Message); }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("GarrisonLocalRecruitService.RecruitDailyForHalls异常", ex); }
        }

        /// <summary>骑士领驻军补员 + 驻军练兵（由 `VassalEstateDailyService.DailyTick` 调用）</summary>
        public static void RecruitAndDrillDailyForEstates()
        {
            try
            {
                var estates = VassalClanManager.Estates;
                if (estates == null || estates.Count == 0) return;

                for (int i = 0; i < estates.Count; i++)
                {
                    try
                    {
                        KnightEstateRecord estate = estates[i];
                        if (estate == null || string.IsNullOrEmpty(estate.VillageId)) continue;
                        Settlement village = VassalClanManager.ResolveVillage(estate.VillageId);
                        if (village == null || village.Village == null) continue;

                        MobileParty garrison = VassalEstateGarrisonService.GetGarrison(village);
                        if (garrison == null) continue;

                        // ⭐ 2026-10-25（G 批）：**兵源 = 始祖那条线**（`村庄驻军.md` §9 对照表第 4 行）。
                        //   🔴 修掉的洞：此前这里传 `rec = null`，而 `PickTroopBySource` 对 `rec == null`
                        //      **直接 return null**（那是 2026-10-15「驻军只认被选中的驻留头人」改口径时留下的闸）
                        //      ⇒ **骑士领驻军从来补不进兵**，训练却有经验、日志也照打，等于天天空转。
                        Hero founder = null;
                        try
                        {
                            VassalClanRecord vassal = VassalClanManager.FindByClanId(estate.VassalClanId);
                            if (vassal != null) founder = VassalClanManager.ResolveHero(vassal.FounderHeroId);
                        }
                        catch (Exception fex) { MeritDebug.Log(LogTag, "骑士领解析始祖异常: " + fex.Message); }

                        int limit = VassalEstateGarrisonService.GetGarrisonPartySizeLimit(garrison);
                        RecruitIntoGarrison(village, garrison, limit, "骑士领", null, founder);

                        // ⭐ 练兵：始祖（附庸领主）给自己的驻军带经验 ⇒ 补进来的 1 级兵会自己练上去
                        //   ⚠️ 复用荣军院那套的唯一出口（加经验 + 按 UpgradeTargets 升级 + 档案跟着走）
                        int upgraded = MeritHallTroopTraining.TrainParty(garrison, estate.VillageId, DrillXpPerDay, village);
                        if (upgraded > 0)
                        {
                            MeritDebug.Log("练兵", string.Format(
                                "[练兵] {0}（骑士领 {1}）驻军升级 {2} 人（每日 {3} 经验）",
                                village.Name, estate.DisplayName, upgraded, DrillXpPerDay));
                        }
                    }
                    catch (Exception ex) { MeritDebug.Log(LogTag, "骑士领补员单家异常: " + ex.Message); }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("GarrisonLocalRecruitService.RecruitAndDrillDailyForEstates异常", ex); }
        }

        // ══════════════════ 核心：按户数补 1~n 人 ══════════════════

        /// <summary>
        /// 按「每 <see cref="HearthPerRecruit"/> 户每天 1 人」**+ 每名驻留侍从头人每天 <see cref="RecruitPerHeadmanDaily"/> 人**
        /// 给驻军补兵；余数按概率再补 1 个。
        /// ⚠️ **绝不碰头人志愿兵池**（兵源是本地自然增长）⇒ 玩家自己招兵完全不受影响。
        /// ⚠️ 只在**未满**时补。
        /// ⚠️ 兵种：荣军院走 `PickTroopBySource`（被选中的驻留头人）；骑士领走 `PickEstateTroop`（**始祖那条线**）。
        /// </summary>
        /// <param name="rec">荣军院记录（骑士领传 null）</param>
        /// <param name="estateFounder">骑士领始祖（荣军院传 null）—— 2026-10-25 加，见方法里 G 批注释</param>
        private static void RecruitIntoGarrison(Settlement village, MobileParty garrison, int limit, string who,
                                                MeritHallRecord rec, Hero estateFounder)
        {
            try
            {
                if (village == null || garrison == null || limit <= 0) return;

                int hearths = 0;
                try { hearths = (int)village.Village.Hearth; } catch { }
                if (hearths <= 0) return;

                int current = 0;
                try { current = garrison.MemberRoster != null ? garrison.MemberRoster.TotalManCount : 0; } catch { }
                int room = limit - current;
                if (room <= 0) return;                       // 已满 ⇒ 不补（也不打日志）

                // ── ① 基底：户数（整数部分 + 余数按概率）──
                int baseN = hearths / HearthPerRecruit;
                int rest = hearths % HearthPerRecruit;
                if (rest > 0 && MBRandom.RandomFloat < (rest / (float)HearthPerRecruit)) baseN++;

                // ── ② ⭐ 2026-10-25（G-⑤）头人增益：**驻留侍从头人**每人每天 +1 ──
                //   ⚠️ 判据走 `GetStationedHeadmenSafe`（= `HasHeadmanSlot` 占栏位）⇒ 只当岗位的侍女不算。
                //   ⚠️ 户数基底与头人增益**相加**，不是相乘 —— 维护者的抱怨是"头人对每天来几个人没作用"，
                //     所以要让头人**看得见地**改变这个数；乘法在户数 1 人时几乎看不出来（1×1.1 还是 1）。
                int headmen = 0;
                try { headmen = GetStationedHeadmenSafe(village).Count; } catch { }
                int bonus = headmen * RecruitPerHeadmanDaily;

                int n = baseN + bonus;
                if (n <= 0) return;
                if (n > room) n = room;                      // 不超上限

                // ── ③ 兵种 ──
                CharacterObject troop = (rec != null)
                    ? PickTroopBySource(rec, village, false)
                    : PickEstateTroop(estateFounder, village);
                if (troop == null) return;

                garrison.MemberRoster.AddToCounts(troop, n);
                MeritDebug.Log(LogTag, string.Format(
                    "[驻军补员] {0}（{1}）：户数 {2} ⇒ 基底 {3} 人 + 驻留头人 {4} 人×{5} = 共 {6} 人（{7}）｜驻军 {8}/{9}",
                    village.Name, who, hearths, baseN, headmen, RecruitPerHeadmanDaily, n, troop.Name,
                    current + n, limit));
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "补员异常: " + ex.Message);
            }
        }

        /// <summary>
        /// ⭐ 2026-10-25（G 批新增）**骑士领驻军的兵源 = 始祖那条线的一级兵**
        /// （`村庄驻军.md` §9 对照表：兵种来源「✅ 同左（始祖那条）」）。
        ///
        /// ⚠️ 取不到（始祖已阵亡且档案丢失 / 换过身份没同步 / 那条线没有 `is_basic_troop`）
        ///   ⇒ `★兵源兜底★` 退回该村文化基础兵，**打永久日志**（每领每会话一次），绝不静默不补员。
        /// </summary>
        public static CharacterObject PickEstateTroop(Hero founder, Settlement village)
        {
            try
            {
                if (founder != null)
                {
                    CharacterObject t = MeritTroopTreeService.ResolveHeadmanEntryTroop(founder);
                    if (t != null && !t.IsHero) return t;
                }
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "骑士领兵源解析异常: " + ex.Message); }

            CharacterObject fallback = PickLocalBasicTroop(village);
            if (fallback != null && village != null && _estateFallbackLogged.Add(village.StringId))
            {
                MeritDebug.LogPermanent(LogTag, string.Format(
                    "[驻军补员] ★兵源兜底★ 骑士领 {0}：始祖取不到一级兵（{1}）⇒ 退回该村文化基础兵 {2}",
                    village.StringId, founder == null ? "始祖解析为空" : founder.StringId, fallback.Name));
            }
            return fallback;
        }

        // ══════════════════ ⭐ 2026-10-25（G 批新增）：普通村驻军成长 ══════════════════

        /// <summary>
        /// 该村的**原生头人**（`Settlement.Notables`，判据 `Hero.IsNotable`）实际列表。
        /// ⚠️ 这就是待办 G-②③ 里的「村里头人」—— ⛔ 不是荣军院的驻留侍从头人。
        /// ⚠️ 空列表是**合法状态**（村子刚被占领 / 头人全灭）⇒ 调用方要能接受"今天不长兵"。
        /// </summary>
        public static List<Hero> GetVillageNotables(Settlement village)
        {
            var list = new List<Hero>();
            try
            {
                if (village == null) return list;
                var notables = village.Notables;
                if (notables == null) return list;
                for (int i = 0; i < notables.Count; i++)
                {
                    Hero h = notables[i];
                    if (h == null) continue;
                    list.Add(h);
                }
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "读村庄头人异常: " + ex.Message); }
            return list;
        }

        /// <summary>
        /// 原生头人 → 他这条线的**一级兵**（⛔ 只发初级兵，靠练兵慢慢升 —— 待办 G-④）。
        ///
        /// 取法（顺序有意义，别调换）：
        ///   ① `hero.VolunteerTypes`（原生志愿兵池，**只读**，⛔ 不消费 ⇒ 玩家自己招兵不受影响）；
        ///   ② ① 全空/取不到 ⇒ 顺着头人自己的兵种树找一级兵（`ResolveHeadmanEntryTroop`）。
        /// </summary>
        public static CharacterObject PickNotableEntryTroop(Hero notable)
        {
            if (notable == null) return null;

            try
            {
                CharacterObject[] vs = null;
                try { vs = notable.VolunteerTypes; } catch { }
                if (vs != null)
                {
                    for (int i = 0; i < vs.Length; i++)
                    {
                        CharacterObject t = vs[i];
                        if (t == null || t.IsHero) continue;
                        // ⭐ 志愿兵池里通常是 T1~T3 混杂 ⇒ 一律回到**这条线的一级兵**
                        CharacterObject root = MeritTroopTreeService.ResolveLineRoot(t);
                        if (root != null && !root.IsHero) return root;
                    }
                }
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "读头人志愿兵异常: " + ex.Message); }

            try
            {
                CharacterObject r = MeritTroopTreeService.ResolveHeadmanEntryTroop(notable);
                if (r != null && !r.IsHero) return r;
            }
            catch { }

            return null;
        }

        /// <summary>
        /// 普通村驻军的**兵源**：在原生头人之间轮流取一条线（按天数取模，⛔ 不存状态 —— 存状态就要进存档）。
        /// 全都取不到 ⇒ `★兵源兜底★` 该村文化基础兵（永久日志，每村每会话一次）。
        ///
        /// ⚠️ 「轮流」是刻意的：一个村有两三个头人，各自带不同兵种线；
        ///   天天只取第一个会让驻军变成单一兵种（且玩家看不出头人"有用"）。
        /// </summary>
        public static CharacterObject PickPlainVillageTroop(Settlement village, List<Hero> notables)
        {
            try
            {
                if (notables != null && notables.Count > 0)
                {
                    int start = 0;
                    try { start = (int)CampaignTime.Now.ToDays; } catch { }
                    if (start < 0) start = 0;
                    for (int k = 0; k < notables.Count; k++)
                    {
                        Hero h = notables[(start + k) % notables.Count];
                        CharacterObject t = PickNotableEntryTroop(h);
                        if (t != null) return t;
                    }
                }
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "普通村兵源异常: " + ex.Message); }

            CharacterObject fallback = PickLocalBasicTroop(village);
            if (fallback != null && village != null && _plainFallbackLogged.Add(village.StringId))
            {
                MeritDebug.LogPermanent(LogTag, string.Format(
                    "[驻军补员] ★兵源兜底★ 普通村 {0}：头人都取不到一级兵 ⇒ 退回该村文化基础兵 {1}（每村只报一次）",
                    village.StringId, fallback.Name));
            }
            return fallback;
        }


        // ══════════════════ 2026-10-15 新增：护民队自动招募（与驻军**分开调控**）══════════════════

        /// <summary>
        /// 护民队自动招募（由 `MeritCampaignBehavior` 的荣军院日流程调用）。
        ///
        /// ⚠️ 口径（维护者 2026-10-15 定）：**与驻军分开调控** —— 每座院自己一个开关
        ///   （`MeritHallRecord.EscortAutoRecruit`，默认 **false** = 保持改造前的行为：护民队只能手动拨兵）。
        /// 速度与驻军同口径（每 <see cref="HearthPerRecruit"/> 户每天 1 人），只在**未满编制**时补，
        /// 上限 = `MeritHallEscortService.GetEscortTroopCap(level)`（一级 25 / 二级 50 / 三级 100）。
        /// </summary>
        public static void RecruitDailyForEscorts()
        {
            try
            {
                var halls = MeritHallManager.Halls;
                if (halls == null || halls.Count == 0) return;

                for (int i = 0; i < halls.Count; i++)
                {
                    try
                    {
                        MeritHallRecord rec = halls[i];
                        if (rec == null || string.IsNullOrEmpty(rec.SettlementId)) continue;
                        if (!rec.EscortAutoRecruit) continue;      // 开关关着 ⇒ 完全不碰

                        Settlement village = Settlement.Find(rec.SettlementId);
                        if (village == null || village.Village == null) continue;

                        MobileParty escort = MeritHallEscortService.GetEscort(village);
                        if (escort == null) continue;

                        int limit = MeritHallEscortService.GetEscortTroopCap(rec.Level);
                        RecruitIntoEscort(village, escort, limit, rec);
                    }
                    catch (Exception ex) { MeritDebug.Log(LogTag, "护民队补员单院异常: " + ex.Message); }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("GarrisonLocalRecruitService.RecruitDailyForEscorts异常", ex); }
        }

        private static void RecruitIntoEscort(Settlement village, MobileParty escort, int limit, MeritHallRecord rec)
        {
            try
            {
                if (village == null || escort == null || limit <= 0) return;

                int hearths = 0;
                try { hearths = (int)village.Village.Hearth; } catch { }
                if (hearths <= 0) return;

                // ⭐ 人数口径必须是「**外派 + 留守**」(`CountEscortTotal`)，⛔ 不能只看自己 roster：
                //   护民队常年把健康兵拨给村民队伍护航，拨出去的兵一离开 roster 就"看不见"了，
                //   只看留守 ⇒ 每天又从 0 补到上限，而村民队伍那边照样留着那批兵 ⇒ **总量一直涨**。
                int current = 0;
                try { current = MeritHallEscortService.CountEscortTotal(village); } catch { }
                int here = 0;
                try { here = escort.MemberRoster != null ? escort.MemberRoster.TotalManCount : 0; } catch { }
                int room = limit - current;
                if (room <= 0) return;

                int n = hearths / HearthPerRecruit;
                int rest = hearths % HearthPerRecruit;
                if (rest > 0 && MBRandom.RandomFloat < (rest / (float)HearthPerRecruit)) n++;
                if (n <= 0) return;
                if (n > room) n = room;

                CharacterObject troop = PickTroopBySource(rec, village, true);
                if (troop == null) return;

                escort.MemberRoster.AddToCounts(troop, n);
                MeritDebug.Log(LogTag, string.Format(
                    "[护民队补员] {0}：户数 {1} ⇒ 补 {2} 人（{3}）｜护民队 {4}/{5}（留守 {6} + 外派 {7}）",
                    village.Name, hearths, n, troop.Name, current + n, limit, here, current - here));
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "护民队补员异常: " + ex.Message);
            }
        }

        // ⭐ **普通玩家村的护民队**（维护者定案：村庄自洽 = 驻军 + 护民队 + 护民外派）

        /// <summary>
        /// **普通玩家村护民队的每日流程**：没有就建一支 → 按户数自然生长（超上限不招、也不裁现役）。
        /// 口径照 `RecruitDailyForEscorts`（荣军院那套），两处不同：
        ///   · 遍历的是**普通玩家村**（`ShouldHavePlainGarrison`），不是荣军院；
        ///   · 兵源用 `PickPlainVillageTroop`（普通村没有头人、也没有院记录）。
        /// ⚠️ 上限 = `MeritHallEscortService.GetVillageEscortCap()` = 该村驻军上限的一半。
        /// ⚠️ 与驻军一样**自动建队**：玩家不点菜单也会有，只是从 0 人起步自然长。
        /// </summary>
        public static void RecruitDailyForPlainEscorts()
        {
            try
            {
                for (int i = 0; i < Settlement.All.Count; i++)
                {
                    try
                    {
                        Settlement s = Settlement.All[i];
                        if (s == null || s.Village == null) continue;
                        if (!VillageGarrisonService.ShouldHavePlainGarrison(s)) continue;
                        if (s.OwnerClan == null || s.OwnerClan.Leader == null) continue;

                        int limit = MeritHallEscortService.GetVillageEscortCap();
                        if (limit <= 0) continue;

                        MobileParty escort = MeritHallEscortService.GetEscort(s);
                        if (escort == null) escort = MeritHallEscortService.EnsureEscort(s);
                        if (escort == null) continue;

                        RecruitIntoPlainEscort(s, escort, limit);
                    }
                    catch (Exception ex) { MeritDebug.Log(LogTag, "普通村护民队补员单村异常: " + ex.Message); }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("GarrisonLocalRecruitService.RecruitDailyForPlainEscorts异常", ex); }
        }

        private static void RecruitIntoPlainEscort(Settlement village, MobileParty escort, int limit)
        {
            try
            {
                if (village == null || escort == null || limit <= 0) return;

                int hearths = 0;
                try { hearths = (int)village.Village.Hearth; } catch { }
                if (hearths <= 0) return;

                // ⭐ 同荣军院那条：口径 = 「**外派 + 留守**」，否则拨出去的兵看不见 ⇒ 天天补 ⇒ 总量一直涨。
                int current = 0;
                try { current = MeritHallEscortService.CountEscortTotal(village); } catch { }
                int here = 0;
                try { here = escort.MemberRoster != null ? escort.MemberRoster.TotalManCount : 0; } catch { }
                int room = limit - current;
                if (room <= 0) return;

                int n = hearths / HearthPerRecruit;
                int rest = hearths % HearthPerRecruit;
                if (rest > 0 && MBRandom.RandomFloat < (rest / (float)HearthPerRecruit)) n++;
                if (n <= 0) return;
                if (n > room) n = room;

                List<Hero> notables = GetVillageNotables(village);
                CharacterObject troop = PickPlainVillageTroop(village, notables);
                if (troop == null) return;

                escort.MemberRoster.AddToCounts(troop, n);
                MeritDebug.Log(LogTag, string.Format(
                    "[护民队补员·普通村] {0}：户数 {1} ⇒ 补 {2} 人（{3}）｜护民队 {4}/{5}（留守 {6} + 外派 {7}）",
                    village.Name, hearths, n, troop.Name, current + n, limit, here, current - here));
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "普通村护民队补员异常: " + ex.Message);
            }
        }

        /// <summary>
        /// 按本院记录里的**兵源设置**取兵种。
        ///   · 没设头人（空）⇒ **本地自然增长**：该村文化基础兵（= 原有口径，`PickLocalBasicTroop`）；
        ///   · 设了头人 ⇒ 那位**驻留头人兵种树的一级兵**（`MeritTroopTreeService.ResolveHeadmanEntryTroop`）。
        /// ⚠️ 走头人兵源**不消耗**他的 `VolunteerTypes` 权贵池 ⇒ **不抢玩家自己招兵的兵源**
        ///   （这是本服务从 2026-10-03 起就守着的纪律，见类注释）。
        /// ⚠️ 头人取不到（已离开/已阵亡）⇒ **退回本地自然增长**并留一行日志，绝不静默补错兵。
        /// </summary>
        public static CharacterObject PickTroopBySource(MeritHallRecord rec, Settlement village, bool escort)
        {
            try
            {
                // ⚠️ 驻军与护民队**两套口径**（2026-10-15 定，2026-10-25 改了驻军那一半）：
                //   · 驻军：认**多选列表** `GarrisonHeadmanIds`；⭐ **列表为空 ⇒ 默认全部招募**（退回本地自然增长）。
                //   · 护民队：仍旧单值 `EscortSourceHeadmanId`，没设就退回本地自然增长（保持原行为）。
                if (!escort)
                {
                    List<string> picked = rec == null ? null : rec.GarrisonHeadmanIds;
                    if (picked == null || picked.Count == 0)
                    {
                        // ⭐ 维护者定案（推翻本处 10-15 的"刻意不补"）：「没有选择头人，也就是初始状态下默认全部招募」
                        //   —— 刚建好院、还没挑头人时驻军不能一个兵都不长（那是像坏了，不是设计）。
                        //   ⛔ 仍然"不补"的只剩一种：**选了头人、但这些人已不在院驻留**（下面那一段）。
                        LogGarrisonDefaultSourceOnce(village);
                        return PickLocalBasicTroop(village);
                    }

                    var heads = GetStationedHeadmenSafe(village);
                    // 在**被选中且仍在驻留**的头人里轮流取一个（避免每天都只补同一条兵种线）
                    for (int k = 0; k < heads.Count; k++)
                    {
                        int idx = (_garrisonRotate + k) % heads.Count;
                        Hero h = heads[idx];
                        if (h == null) continue;
                        if (!picked.Contains(h.StringId)) continue;

                        CharacterObject t = MeritTroopTreeService.ResolveHeadmanEntryTroop(h);
                        if (t != null && !t.IsHero)
                        {
                            _garrisonRotate = (idx + 1) % heads.Count;
                            return t;
                        }
                    }

                    MeritDebug.Log(LogTag, string.Format(
                        "[兵源] {0} 选中的头人都已不在本院驻留（或取不到兵种树一级兵）⇒ 本次不补员",
                        village != null ? village.StringId : "?"));
                    return null;
                }

                string headmanId = (rec == null) ? null : rec.EscortSourceHeadmanId;
                if (!string.IsNullOrEmpty(headmanId))
                {
                    Hero headman = null;
                    try
                    {
                        var heads = MeritHallManager.GetStationedHeadmen(village);
                        if (heads != null)
                            for (int i = 0; i < heads.Count; i++)
                            {
                                if (heads[i] == null || heads[i].HeroStringId != headmanId) continue;
                                headman = heads[i].GetHero();
                                break;
                            }
                    }
                    catch (Exception ex) { MeritDebug.Log(LogTag, "读驻留头人异常: " + ex.Message); }

                    if (headman != null)
                    {
                        CharacterObject t = MeritTroopTreeService.ResolveHeadmanEntryTroop(headman);
                        if (t != null && !t.IsHero) return t;
                        MeritDebug.Log(LogTag, string.Format(
                            "[兵源] {0} 指定的头人 {1} 取不到兵种树一级兵（该线可能没有 is_basic_troop）⇒ 退回本地自然增长",
                            village != null ? village.StringId : "?", headmanId));
                    }
                    else
                    {
                        MeritDebug.Log(LogTag, string.Format(
                            "[兵源] {0} 指定的头人 {1} 已不在本院驻留 ⇒ 退回本地自然增长",
                            village != null ? village.StringId : "?", headmanId));
                    }
                }
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "兵源解析异常: " + ex.Message);
            }

            return PickLocalBasicTroop(village);
        }

        /// <summary>「未选头人 ⇒ 按本地基础兵补员」每院每会话只报一行（防每日刷屏）</summary>
        private static void LogGarrisonDefaultSourceOnce(Settlement village)
        {
            try
            {
                string id = (village != null) ? village.StringId : "?";
                if (!_garrisonDefaultLogged.Add(id)) return;
                MeritDebug.Log(LogTag, string.Format(
                    "[兵源] {0} 未选头人（初始状态）⇒ 按本地基础兵补员：默认全部招募", id));
            }
            catch { }
        }

        /// <summary>驻军的头人轮取游标（静态、仅本次会话；进程重启后从 0 开始，不影响正确性）</summary>
        private static int _garrisonRotate;

        /// <summary>取驻留头人的**实际 Hero 列表**（跳过解析不出的），供"多选兵源"使用</summary>
        public static List<Hero> GetStationedHeadmenSafe(Settlement village)
        {
            var list = new List<Hero>();
            try
            {
                var heads = MeritHallManager.GetStationedHeadmen(village);
                if (heads == null) return list;
                for (int i = 0; i < heads.Count; i++)
                {
                    if (heads[i] == null || string.IsNullOrEmpty(heads[i].HeroStringId)) continue;
                    Hero h = null;
                    try { h = heads[i].GetHero(); } catch { }
                    if (h != null) list.Add(h);
                }
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "读驻留头人列表异常: " + ex.Message); }
            return list;
        }

        /// <summary>
        /// 取该村的**基础兵**：`Culture.BasicTroop` ⇒ 取不到退 `EliteBasicTroop`（照 `MeritHallMaidService` 的兜底链）。
        /// ⚠️ 村庄文化优先用 `Settlement.Culture`，拿不到再退 `Village.Bound.Culture`。
        /// </summary>
        private static CharacterObject PickLocalBasicTroop(Settlement village)
        {
            try
            {
                CultureObject culture = null;
                try { culture = village.Culture; } catch { }
                if (culture == null)
                {
                    try { if (village.Village != null && village.Village.Bound != null) culture = village.Village.Bound.Culture; } catch { }
                }
                if (culture == null) return null;

                if (culture.BasicTroop != null && !culture.BasicTroop.IsHero) return culture.BasicTroop;
                if (culture.EliteBasicTroop != null && !culture.EliteBasicTroop.IsHero) return culture.EliteBasicTroop;
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "取本地兵种异常: " + ex.Message);
            }
            return null;
        }
    }
}
