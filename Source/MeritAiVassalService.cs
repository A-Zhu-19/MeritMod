using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.ObjectSystem;

namespace MeritMod.Core
{
    /// <summary>
    /// 【AI 领主的侍从附属家族】（⭐ 2026-10-18 **计划书 T6**，依据 `内部资料` §七）
    ///
    /// 维护者原话：「非玩家的原版领主也可以拥有侍从附属家族，直接给他们添加到对应的阵营中并且作为正常的领主存在。
    ///   只在百科以及身份认同中做出区分」＋「AI 领主的侍从默认为 3 级家族」＋
    ///   2026-10-18 定案：「根据**主家族领主的文化**，晋升**同文化中的贵族兵种**作为始祖，并且**下三路熟练度给的充裕一些**」
    ///   ＋ Q3：「**随天数渐现（少量）**」。
    ///
    /// 【三条硬纪律】（规范 §七）
    ///   1. ⛔ **不做 AI 侍从晋升链**：不从士兵模拟晋升，**凭空生一个始祖**然后登记一家附属家族；
    ///   2. ⛔ **AI 侧零逻辑**：附属家族**不成长、不跑每日结算**、决策交还原生 AI；
    ///   3. ⛔ **不改 `Occupation` 枚举**：始祖保持原生值（免得原生逻辑出错），血统差异只体现在**显示层**
    ///      —— 因为他是附属家族成员 ⇒ `MeritNobleRankService.IsSquireBlood` 自动命中 ⇒ 显示「军衔：传奇骑士」。
    ///
    /// 【为什么不需要 `squire_` 前缀】给了他就会被 `SquireManager` 名录接管（跟随 / 带队 / 募兵 / 军饷全来）
    ///   ⇒ 违反"AI 侧零逻辑"。而军衔显示靠的是**家族归属**（`IsSquireBlood` 三条判据之一），不需要前缀。
    ///
    /// ⚠️ **存档影响**：会**新增原生英雄与原生 Clan**（比其它批次危险）⇒ 必须**按名额**控制：
    ///   **每个宗主能养几家 = 按他的原生 `Clan.Tier` 决定**（见 `AllowanceForTier`），每天最多生成 1 家。
    ///   ⛔ **2026-10-19 维护者取消「全世界软上限 6 家」** ⇒ 总量改由"各家名额之和"自然封顶。
    /// </summary>
    internal static class MeritAiVassalService
    {
        /// <summary>日志标签（搜 `[AI附属]`）</summary>
        public const string LogTag = "AI附属";

        /// <summary>
        /// AI 附属家族的初始等级 = **宗主家族等级低一档**（2026-10-19 维护者定：「附属家族刷出来的家族等级刚好低于主家族一个等级」）。
        /// ⚠️ 折算口径：宗主是原生 `Clan.Tier`（0~6），我们只有 1~3 档 ⇒ 取 `Tier − 1` 再钳 1~3。
        ///   · Tier ≤2 ⇒ 1 级（村贵族）；Tier 3 ⇒ 2 级（男爵）；Tier ≥4 ⇒ 3 级（子爵）。
        ///   · 生成后**不成长**（规范 §七 第 3 条），玩家侧 `SyncNativeTier` 也不会碰它。
        /// </summary>
        public static int ResolveAiFamilyRank(Clan suzerain)
        {
            int tier = 1;
            try { if (suzerain != null) tier = suzerain.Tier; } catch { }
            int r = tier - 1;
            if (r < 1) r = 1;
            if (r > VassalFamilyRankService.MaxRank) r = VassalFamilyRankService.MaxRank;
            return r;
        }

        /// <summary>AI 附属家族的**成员数**（2026-10-19 维护者定：一对夫妻 + 两个孩子 = 4 人）</summary>
        public const int FamilyMemberCount = 4;
        /// <summary>夫妻年龄</summary>
        public const int ParentAge = 28;
        /// <summary>两个孩子年龄</summary>
        public const int ChildAgeElder = 10;
        public const int ChildAgeYounger = 6;

        /// <summary>每天最多生成几家（**渐现**：一天一家，不刷爆世界）</summary>
        public const int DailyCreateLimit = 1;

        // ══════════════════════ 名额（⭐ 2026-10-19 维护者定案）══════════════════════
        //
        // 维护者原话：「取消软上限，……让 6 级家族有 3 个附属，5 级家族有 2 个」，追问后补：「之下不给」。
        //   ⇒ **6 级 = 3 家｜5 级 = 2 家｜4 级及以下 = 0（不给）**。
        // ⚠️ **全世界软上限已取消**（原 `MaxAiVassalFamilies = 6` 删除）⇒ 总量 = Σ 各家名额。
        // ⚠️ 名额按**宗主自己的原生 `Clan.Tier`** 算，和"附属家族的 1~3 档"是两回事：
        //   · 名额看 `Clan.Tier`（原生 0~6，AI 家族我们从不改写）；
        //   · 附属家族自身等级看 `ResolveAiFamilyRank`（Tier − 1 钳 1~3）。
        // ⚠️ 旧档里已生成的家族**保留并计入各自宗主名额**（维护者 2026-10-19 选「照旧保留、计入名额」）
        //   ⇒ 旧宗主若已超配（如 Tier≤4 却有 1 家），只是**不再补生**，绝不删除。

        /// <summary>6 级宗主可拥有几家侍从附属家族（⭐ 维护者定：**3**）</summary>
        public const int AllowanceTier6 = 3;

        /// <summary>5 级宗主可拥有几家侍从附属家族（⭐ 维护者定：**2**）</summary>
        public const int AllowanceTier5 = 2;

        /// <summary>
        /// 宗主家族等级 → 可拥有的附属家族**家数名额**（唯一出口）。
        /// · `Tier ≥ 6` ⇒ **3**；`Tier == 5` ⇒ **2**；`Tier ≤ 4` ⇒ **0**（维护者：「之下不给」）。
        /// ⚠️ 名额只看**宗主自己的原生 Tier**，不看我们生成的附属家族等级。
        /// ⚠️ 想调曲线只改这里与上面两个常量（⛔ 别在调用点各写一份）。
        /// </summary>
        public static int AllowanceForTier(int suzerainTier)
        {
            if (suzerainTier >= 6) return AllowanceTier6;
            if (suzerainTier == 5) return AllowanceTier5;
            return 0;
        }

        /// <summary>
        /// 「下三路」= **原版人物界面最下面三行**的 9 项熟练度
        /// （社交：魅力/领导力/交易｜狡诈：侦察/战术/流氓｜管理：管理/医术/工程）。
        /// ⚠️ 与侍从晋升的"随机士兵底子"**同一套技能清单与分配算法**
        /// （唯一出口 = `SquirePromotionService.DistributeRandomBase`）。
        /// </summary>
        public const string NineSkillSource = "SquirePromotionService.DistributeRandomBase（9 项 / 三档 50-30-20 / 档内随机）";

        /// <summary>AI 附属家族始祖的九项总池（⭐ 维护者 2026-10-18 定：**2000**）</summary>
        public const int NineSkillPool = 2000;

        /// <summary>AI 附属家族始祖的单点上限（⭐ 维护者 2026-10-18 定：**300**，与侍从同）</summary>
        public const int NineSkillCap = 300;

        /// <summary>始祖年龄（固定 28，避免 CreateSpecialHero 的 age=-1 走到随机出生日期）</summary>
        public const int FounderAge = 28;

        // ══════════════════════ 每日入口 ══════════════════════

        /// <summary>
        /// 每日巡检：在**名额**内给一个 AI 领主家族生成一家侍从附属家族。
        /// 由 `MeritCampaignBehavior.OnDailyTick()` 调（**一天一次**，紧跟附庸日结算之后）。
        /// ⚠️ 受 **MCM「附庸家族功能总开关」** 门控（关掉就整块不跑）。
        /// ⭐ 2026-10-19：全世界软上限已取消 ⇒ 改判「**全世界还有没有空名额**」+「**这个宗主还有没有名额**」两层。
        /// </summary>
        public static void DailyTick()
        {
            try
            {
                if (Clan.PlayerClan == null) return;

                // ① 全世界层面：还有没有空名额（= Σ 各家名额 − 现有总数）
                //    ⚠️ 状态变化时才打日志（原来这里是"到顶静默返回"，导致日志查不出为什么不生成）
                int allowed = TotalAllowance();
                int have = CountAiVassalFamilies();
                if (have >= allowed)
                {
                    LogCapacityIfChanged(allowed, have,
                        allowed <= 0 ? "全世界没有够格的宗主（只有 Tier 5/6 才有名额）" : "已满额");
                    return;
                }

                int made = 0;
                List<Clan> candidates = GetCandidateSuzerains();
                if (candidates.Count == 0)
                {
                    LogCapacityIfChanged(allowed, have, "有空名额但没有合格宗主");
                    return;
                }
                _lastCapacitySignature = -1;   // 有候选 ⇒ 下次满额时重新报一次

                // ② 随机挑一个（不然总是同一个王国先长出来，世界看着很怪）
                while (made < DailyCreateLimit && candidates.Count > 0)
                {
                    int idx = MBRandom.RandomInt(candidates.Count);
                    Clan suzerain = candidates[idx];
                    candidates.RemoveAt(idx);
                    if (TryCreateOne(suzerain)) made++;
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritAiVassalService.DailyTick异常", ex);
            }
        }

        // ══════════════════════ 名额盘点（唯一出口） ══════════════════════

        /// <summary>上次报过的「名额签名」，用来做**状态变化才打**的去重（-1 = 没报过）</summary>
        private static int _lastCapacitySignature = -1;

        /// <summary>
        /// **全世界的 AI 附属家族名额总量** = Σ 所有非玩家家族的 `AllowanceForTier(Tier)`。
        /// ⚠️ 这是我们自己的附属家族**不算宗主**（`IsOurVassalClan`）⇒ 不会"套娃"占名额。
        /// </summary>
        public static int TotalAllowance()
        {
            int sum = 0;
            try
            {
                Clan playerClan = Clan.PlayerClan;
                foreach (Clan c in Clan.All)
                {
                    if (c == null || c == playerClan) continue;
                    if (IsOurVassalClan(c)) continue;
                    sum += AllowanceForTier(c.Tier);
                }
            }
            catch { }
            return sum;
        }

        /// <summary>名额盘点日志：**只在数字变化时打一次**（避免每天刷屏，又不会查不出原因）</summary>
        private static void LogCapacityIfChanged(int allowed, int have, string reason)
        {
            try
            {
                int sig = allowed * 100000 + have;
                if (sig == _lastCapacitySignature) return;
                _lastCapacitySignature = sig;
                MeritDebug.Log(LogTag, string.Format(
                    "[AI附属] {0}：全世界名额 {1} 家（6级 {2} 家×{3} + 5级 {4} 家×{5}），现有 {6} 家 ⇒ 空 {7} 家",
                    reason, allowed, CountSuzerainsByTier(6), AllowanceTier6,
                    CountSuzerainsByTier(5), AllowanceTier5, have, Math.Max(0, allowed - have)));
            }
            catch { }
        }

        /// <summary>某原生 Tier 的非玩家、非我方氏族的家族数（只给盘点日志用）</summary>
        private static int CountSuzerainsByTier(int tier)
        {
            int n = 0;
            try
            {
                Clan playerClan = Clan.PlayerClan;
                foreach (Clan c in Clan.All)
                {
                    if (c == null || c == playerClan) continue;
                    if (IsOurVassalClan(c)) continue;
                    if (c.Tier == tier) n++;
                }
            }
            catch { }
            return n;
        }

        /// <summary>
        /// 这个 `Clan` 是不是**我们自己生成的侍从附属家族**（⇒ 不能当宗主、不占名额）。
        /// ⚠️ 为什么不只靠 Tier 判断：我们的家族 Tier 被硬钳 ≤3 ⇒ 按当前名额曲线自然是 0，
        ///   但那是"两条规则凑巧一致"；万一以后改曲线或原生重算 Tier，就会长出"侍从家族再养侍从家族"。
        ///   ⇒ 按登记表判是**结构上**关掉这条路。
        /// </summary>
        public static bool IsOurVassalClan(Clan c)
        {
            if (c == null) return false;
            try
            {
                List<VassalClanRecord> all = VassalClanManager.Vassals;
                if (all == null) return false;
                for (int i = 0; i < all.Count; i++)
                {
                    VassalClanRecord rec = all[i];
                    if (rec == null || !rec.IsActive) continue;
                    if (rec.ClanId == c.StringId) return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>现有 AI 附属家族数量（宗主不是玩家家族的）</summary>
        public static int CountAiVassalFamilies()
        {
            int n = 0;
            try
            {
                List<VassalClanRecord> all = VassalClanManager.Vassals;
                if (all == null) return 0;
                for (int i = 0; i < all.Count; i++)
                {
                    VassalClanRecord rec = all[i];
                    if (rec == null || !rec.IsActive) continue;
                    if (!VassalClanManager.IsPlayerSuzerain(rec)) n++;
                }
            }
            catch { }
            return n;
        }

        /// <summary>
        /// 某宗主**名下已有几家** AI 附属家族（按 `SuzerainClanId` 数记录）。
        /// ⚠️ 唯一口径 —— 别再写 `HasAiVassal` 那种布尔版本（两份口径必然分叉）。
        /// </summary>
        public static int CountAiVassalsOf(Clan suzerain)
        {
            if (suzerain == null) return 0;
            int n = 0;
            try
            {
                List<VassalClanRecord> all = VassalClanManager.Vassals;
                if (all == null) return 0;
                for (int i = 0; i < all.Count; i++)
                {
                    VassalClanRecord rec = all[i];
                    if (rec == null || !rec.IsActive) continue;
                    if (rec.SuzerainClanId == suzerain.StringId) n++;
                }
            }
            catch { }
            return n;
        }

        /// <summary>
        /// 候选宗主：AI 家族、有活的领主领袖、属于某个王国、**还有名额**、
        /// 且领袖的文化里能取到**贵族兵种**模板。⚠️ 我们自己生成的侍从家族一律排除（不套娃）。
        /// </summary>
        public static List<Clan> GetCandidateSuzerains()
        {
            var list = new List<Clan>();
            try
            {
                Clan playerClan = Clan.PlayerClan;
                foreach (Clan c in Clan.All)
                {
                    if (c == null || c == playerClan) continue;
                    if (IsOurVassalClan(c)) continue;             // ⛔ 侍从家族不养侍从家族
                    if (c.Leader == null || !c.Leader.IsAlive) continue;
                    if (!c.Leader.IsLord) continue;
                    if (c.Kingdom == null) continue;              // 只给"正常的王国领主"（规范 §七：作为正常领主存在）
                    int quota = AllowanceForTier(c.Tier);         // Tier ≤4 ⇒ 0 ⇒ 一个 continue 就挡掉
                    if (quota <= 0) continue;
                    if (CountAiVassalsOf(c) >= quota) continue;   // 名额满（旧档已有的也计入）
                    if (GetNobleTroopTemplate(c.Leader) == null) continue;
                    list.Add(c);
                }
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "取候选宗主异常（按空处理）: " + ex.Message);
            }
            return list;
        }

        // ══════════════════════ 贵族兵种模板 ══════════════════════

        /// <summary>
        /// 取"该英雄文化里的**贵族兵种**"当始祖模板。
        /// ⚠️ 用 `CultureObject.EliteBasicTroop`（原生就是**贵族基础兵**，如 Vlandian Squire）——
        ///   这是原生唯一稳定的"贵族系"入口；取不到就不用这家宗主（绝不退回普通兵，否则"贵族兵种"名不副实）。
        /// </summary>
        public static CharacterObject GetNobleTroopTemplate(Hero leader)
        {
            if (leader == null) return null;
            try
            {
                CultureObject culture = leader.Culture;
                if (culture == null) return null;
                CharacterObject t = culture.EliteBasicTroop;
                if (t != null && t.IsHero == false) return t;
            }
            catch { }
            return null;
        }

        // ══════════════════════ 生成（唯一写入口） ══════════════════════

        /// <summary>
        /// 给一个 AI 领主家族生成一家侍从附属家族。**名额闸门在入口再判一次**（候选池只是预筛）：
        /// 宗主自己没名额 / 名额已满 ⇒ 返回 false。⚠️ 会同时创建**原生英雄 + 原生 Clan** ⇒ 每一步单独兜底。
        /// </summary>
        public static bool TryCreateOne(Clan suzerain)
        {
            if (suzerain == null) return false;
            if (IsOurVassalClan(suzerain)) return false;            // ⛔ 侍从家族不养侍从家族
            int quota = AllowanceForTier(suzerain.Tier);
            if (quota <= 0) return false;                           // Tier ≤4 ⇒ 不给
            int owned = CountAiVassalsOf(suzerain);
            if (owned >= quota) return false;                       // 名额已满（旧档已有的计入）

            CharacterObject template = GetNobleTroopTemplate(suzerain.Leader);
            if (template == null) return false;

            try
            {
                CultureObject culture = suzerain.Leader.Culture;

                // ① 出生定居点：宗主家族的首个据点（没有就用任意一个属于该家族的）
                Settlement born = null;
                try
                {
                    if (suzerain.HomeSettlement != null) born = suzerain.HomeSettlement;
                    else if (suzerain.Fiefs != null) { Town t0 = suzerain.Fiefs.FirstOrDefault(); if (t0 != null) born = t0.Settlement; }
                }
                catch { }

                // ② 凭空生成**夫妻两人**（⚠️ 用贵族兵种当模板；age 固定，避免随机出生日期）
                //    ⚠️ 2026-10-19 维护者定：一家 4 人 = 一对夫妻 + 两个孩子。
                Hero founder = HeroCreator.CreateSpecialHero(template, born, null, null, ParentAge);
                if (founder == null)
                {
                    MeritDebug.Log(LogTag, string.Format("[AI附属] CreateSpecialHero 返回 null（宗主 {0}）", SafeName(suzerain)));
                    return false;
                }
                try { founder.IsFemale = false; } catch { }        // 始祖 = 丈夫
                RenameByGender(founder, culture);

                Hero wife = HeroCreator.CreateSpecialHero(template, born, null, null, ParentAge);
                if (wife == null)
                {
                    MeritDebug.Log(LogTag, "[AI附属] 生成妻子失败（只有始祖，家族照建）");
                }
                else
                {
                    try { wife.IsFemale = true; } catch { }
                    RenameByGender(wife, culture);
                }

                // ③ 「下三路」九项熟练度：**总池 2000、单点上限 300、随机分配**（维护者 2026-10-18 定）
                ApplyNineSkills(founder, template);

                // ④ 建家族并把始祖转进去
                string clanId = suzerain.StringId + "_aivassal_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                Clan clan = Clan.CreateClan(clanId);
                if (clan == null)
                {
                    MeritDebug.Log(LogTag, "[AI附属] CreateClan 返回 null");
                    return false;
                }
                string clanName = SafeName(suzerain) + "的侍从家";
                try
                {
                    var name = new TaleWorlds.Localization.TextObject(clanName);
                    clan.ChangeClanName(name, name);
                }
                catch { }
                if (culture != null) clan.Culture = culture;
                try { clan.IsNoble = true; } catch { }

                founder.Clan = clan;
                clan.SetLeader(founder);

                // ③-b 妻子入族 + 结婚（⚠️ `Hero.Spouse` 的 setter **自动双向**，只需设一次）
                if (wife != null)
                {
                    try { wife.Clan = clan; } catch { }
                    try { founder.Spouse = wife; } catch (Exception ex) { MeritDebug.Log(LogTag, "[AI附属] 设置夫妻关系失败: " + ex.Message); }
                }

                // ③-c 两个孩子（`CreateChild` 处理婴幼儿初始化；`Father/Mother` 的 setter 会自动写进 `Children`）
                for (int ci = 0; ci < 2; ci++)
                {
                    try
                    {
                        Hero child = HeroCreator.CreateChild(template, born, clan, ci == 0 ? ChildAgeElder : ChildAgeYounger);
                        if (child == null) continue;
                        child.Father = founder;
                        if (wife != null) child.Mother = wife;
                        RenameByGender(child, culture);
                    }
                    catch (Exception ex) { MeritDebug.Log(LogTag, "[AI附属] 生成孩子失败（跳过）: " + ex.Message); }
                }

                try { CampaignEventDispatcher.Instance.OnClanCreated(clan, true); } catch { }

                // ⑤ 阵营跟随宗主（⚠️ 必须走原生动作，别直接赋 clan.Kingdom）
                try
                {
                    ChangeKingdomAction.ApplyByJoinToKingdom(clan, suzerain.Kingdom, default(CampaignTime), false);
                }
                catch (Exception ex) { MeritDebug.Log(LogTag, "[AI附属] 并入宗主王国失败: " + ex.Message); }

                // ⑥ 原生 Tier 硬钳（与玩家侧同口径：≤ 3）
                try
                {
                    var field = typeof(Clan).GetField("_tier",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    // ⭐ 原生埋点：`Clan._tier` 反射硬写（与 TitularGovernor / FiefAdministration 共用同一字段）
                    MeritModNativeCrashGuard.MarkNativeStep("MeritAiVassalService 写 Clan._tier");
                    if (field != null) field.SetValue(clan, Math.Min(VassalFamilyRankService.MaxRank, 3));
                }
                catch { }

                // ⑦ 登记记录（**SuzerainClanId = AI 家族** ⇒ 玩家侧结算全部走 PlayerVassals 过滤，不会污染）
                var rec = new VassalClanRecord
                {
                    ClanId = clan.StringId,
                    SuzerainClanId = suzerain.StringId,
                    FounderHeroId = founder.StringId,
                    FounderNameSnapshot = SafeName(founder),
                    ClanNameSnapshot = clanName,
                    FamilyRank = ResolveAiFamilyRank(suzerain),
                    FamilyMerit = 0,
                    IsActive = true,
                    EnfeoffDay = (int)CampaignTime.Now.ToDays,
                    TributeRatio = 0f,          // ⚠️ AI 附属家族**不给玩家纳贡**（0 是合法值）
                };
                rec.EnsureDefaults();
                VassalClanManager.Vassals.Add(rec);

                int clanRank = ResolveAiFamilyRank(suzerain);
                MeritDebug.Log(LogTag, string.Format(
                    "[AI附属] 已为 {0} 生成侍从家族「{1}」：{2} 人（夫妻+2孩）｜始祖 {3}（模板 {4}｜文化 {5}｜家族等级 {6} = {7}｜宗主 Tier {8} ⇒ 低一档）｜宗主名额 {9}/{10} ⇒ 不成长、不跑每日",
                    SafeName(suzerain), clanName, FamilyMemberCount, SafeName(founder), template.StringId,
                    culture != null ? culture.StringId : "null",
                    clanRank, VassalFamilyRankService.GetRankName(clanRank), suzerain.Tier,
                    CountAiVassalsOf(suzerain), AllowanceForTier(suzerain.Tier)));
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritAiVassalService.TryCreateOne异常（宗主 " + SafeName(suzerain) + "）", ex);
                return false;
            }
        }

        /// <summary>
        /// 按性别重新取名（⚠️ `CreateSpecialHero` 内部是**先生名、后改性别**，不重取就会出现"男名女身"）。
        /// 走项目统一入口 `NameLibrary.GetRandomName(cultureId, isFemale)`；取不到就保留原名（绝不抛）。
        /// </summary>
        private static void RenameByGender(Hero h, CultureObject culture)
        {
            if (h == null) return;
            try
            {
                string cid = culture != null ? culture.StringId : null;
                string given = NameLibrary.GetRandomName(cid, h.IsFemale);
                string surname = NameLibrary.GetRandomName(cid, h.IsFemale);
                if (string.IsNullOrEmpty(given)) return;
                var fullNameObj = new TaleWorlds.Localization.TextObject(
                    string.IsNullOrEmpty(surname) ? given : given + " " + surname, null);
                var firstNameObj = new TaleWorlds.Localization.TextObject(given, null);
                h.SetName(fullNameObj, firstNameObj);
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "按性别取名失败（保留原名）: " + ex.Message); }
        }
        /// <summary>
        /// 给始祖铺「下三路」9 项熟练度：**总池 2000 / 单点上限 300 / 随机分配**（维护者 2026-10-18 定）。
        /// ⚠️ 算法**不在这里重写** —— 一律走 `SquirePromotionService.DistributeRandomBase`（唯一出口），
        ///   与侍从晋升的"随机士兵底子"同一套（9 项、三档 50-30-20、档内随机、上限溢出兜底）。
        /// ⚠️ `skipExisting = false`：即使贵族兵种模板在这 9 项上有零星初值，也要**给足 2000**。
        /// </summary>
        private static void ApplyNineSkills(Hero hero, CharacterObject template)
        {
            if (hero == null || template == null) return;
            try
            {
                Dictionary<string, int> dist = SquirePromotionService.DistributeRandomBase(
                    NineSkillPool, template, NineSkillCap, false, LogTag);
                if (dist == null || dist.Count == 0)
                {
                    MeritDebug.Log(LogTag, "[AI附属] 九项分配为空（模板或技能表异常）⇒ 跳过");
                    return;
                }

                int applied = 0;
                foreach (var kv in dist)
                {
                    try
                    {
                        SkillObject skill = Game.Current != null && Game.Current.ObjectManager != null
                            ? Game.Current.ObjectManager.GetObject<SkillObject>(kv.Key) : null;
                        if (skill == null || kv.Value <= 0) continue;
                        try
                        {
                            if (hero.HeroDeveloper != null) hero.HeroDeveloper.SetInitialSkillLevel(skill, kv.Value);
                            else hero.SetSkillValue(skill, kv.Value);
                        }
                        catch
                        {
                            // 兜底：HeroDeveloper 路径失败就直写（与 `SquirePromotionService` 同款回退）
                            try { hero.SetSkillValue(skill, kv.Value); } catch { }
                        }
                        applied++;
                    }
                    catch (Exception ex)
                    {
                        MeritDebug.Log(LogTag, "设九项熟练度失败（" + kv.Key + "）: " + ex.Message);
                    }
                }
                MeritDebug.Log(LogTag, string.Format(
                    "[AI附属] 始祖九项熟练度已设：{0} 项（池 {1}，单点上限 {2}）",
                    applied, NineSkillPool, NineSkillCap));
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "ApplyNineSkills异常: " + ex.Message);
            }
        }

        private static string SafeName(Hero h)
        {
            try { if (h != null && h.Name != null) return h.Name.ToString(); } catch { }
            return "（无名）";
        }

        private static string SafeName(Clan c)
        {
            try { if (c != null && c.Name != null) return c.Name.ToString(); } catch { }
            return "（无名家族）";
        }
    }
}
