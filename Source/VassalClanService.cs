using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Localization;

namespace MeritMod.Core
{
    /// <summary>
    /// 【骑士领分封】—— 分封流程的**唯一出口**（照 `MeritTitleService` / `HeroIdentitySwapService` 的"唯一出口"纪律）。
    ///
    /// 【设计依据】`内部资料` §2（分封条件与流程）+ §13（技术要点）。
    ///
    /// ⭐⭐ **本实现与原生那条路的关键区别（2026-10-02 维护者拍板）**：
    ///   原生"同伴 → 领主"走 `Clan.CreateCompanionToLordClan`（`Clan.cs:1340`），它**最后一步**是
    ///   `ChangeOwnerOfSettlementAction.ApplyByGift(settlement, hero)`（`Clan.cs:1352`）——
    ///   会把**整个村庄的所有权**送出去。而我们的设计是「**村庄归属不变，只把村庄绑在家族身上**（观感上是分封）」
    ///   ⇒ **只复用它的前半段**（建家族 / 改名 / 文化 / 旗帜 / 王国 / 等级 / 家族首页 / 转英雄 / 设族长 / IsNoble），
    ///   **绝不调用 `ApplyByGift`**，改用 `Clan.SetInitialHomeSettlement(village)` 做绑定。
    ///
    /// 【API 事实（2026-10-02 逐条反编译 + 编译器验证，别凭记忆改）】
    ///   · `Clan.CreateClan(string)` / `SetLeader(Hero)` / `ChangeClanName(TextObject,TextObject)` /
    ///     `SetInitialHomeSettlement(Settlement)` ⇒ **public** ✅
    ///   · `Clan.Kingdom` / `Culture` / `IsNoble` / `Banner`（setter）⇒ **public** ✅
    ///   · ⚠️ **`Clan.Tier` 是 `private set`** ⇒ 只能**反射写 `_tier`**，且必须自己按
    ///     `ClanTierModel.MinClanTier~MaxClanTier` 钳制（原生 setter 里就是干这个，反射会绕过）
    ///   · ⚠️ **`Village.Bound` 返回的是 `Settlement`**（不是 `Town`）
    ///   · ⚠️ **侍从等阶/战功在 `SquireRank` 类**（`SquireManager.cs:819`，与 `SquireManager` 同文件但**不同类**）：
    ///     `SquireRank.Rank3Merit` / `SquireRank.GetSquireMerit(Hero)`
    ///   · ⚠️ `Banner` **没有** `GetFirstIconMeshId()` ⇒ 图标 id 自己随机
    ///   · 扣钱 `GiveGoldAction.ApplyBetweenCharacters(from, to, amount, show)`；广播 `CampaignEventDispatcher.Instance.OnClanCreated(clan, bool)`（public ✅）
    /// </summary>
    public static class VassalClanService
    {
        public const string LogTag = "附庸";

        /// <summary>仪式费（设计 §2.1；后续可做成 MCM）</summary>
        public const int RitualCost = 5000;

        /// <summary>建设费（设计 §2.1；后续可做成 MCM）</summary>
        public const int BuildCost = 3000;

        /// <summary>受封最低关系（设计 §2.1）</summary>
        public const int MinRelation = 50;

        /// <summary>受封所需个人战功 = 三级侍从（见习骑士）门槛</summary>
        public static int RequiredMerit { get { return SquireRank.Rank3Merit; } }

        public static int TotalCost { get { return RitualCost + BuildCost; } }

        /// <summary>附庸家族数量上限 = 玩家家族等级 × 2（与 `SquireManager.GetSquirePartyCapacity` 同口径）</summary>
        public static int MaxVassals()
        {
            try
            {
                Clan pc = Clan.PlayerClan;
                return pc != null ? Math.Max(0, pc.Tier * 2) : 0;
            }
            catch { return 0; }
        }

        // ══════════════════════ 一、可封性检查（对话条件用） ══════════════════════

        /// <summary>
        /// 这个人现在能不能受封。**只读、无副作用**（对话条件里会被频繁调用）。
        /// ⚠️ 失败一律给出人话理由（`reason` 会进日志 / 显示给玩家），**绝不静默 false**。
        /// </summary>
        public static bool CanEnfeoff(Hero squire, out string reason)
        {
            reason = "";
            try
            {
                if (squire == null) { reason = "没有对话对象"; return false; }
                if (!SquireManager.IsSquire(squire)) { reason = "他不在侍从体系内（已受封或已是家族成员）"; return false; }
                if (!squire.IsAlive) { reason = "他已阵亡"; return false; }
                if (squire.IsPrisoner) { reason = "他目前被俘"; return false; }

                // ⭐ 验收调试开关（MCM「分封调试：忽略条件」）：把前置门槛全放宽，只保留"村庄未被占 + 数量上限"。
                //    ⚠️ 开着它测出来的结果**不能当正式验收**（正式门槛见下面各分支）。
                bool debug = false;
                try { var cfg = MeritModSettings.Instance; debug = cfg != null && cfg.VassalEnfeoffDebug; } catch { }
                if (debug)
                {
                    int activeDbg = VassalClanManager.CountActive();
                    int capDbg = MaxVassals();
                    if (activeDbg >= capDbg)
                    {
                        reason = string.Format("附庸家族已达上限（{0}/{1}）——即使开着调试开关也受这条限制", activeDbg, capDbg);
                        return false;
                    }
                    reason = "（调试模式：已忽略战功/关系/金币；**领地归属仍然检查**）";
                    MeritDebug.Log(LogTag, "[附庸] ⚠️ 调试模式生效：本次分封不检查战功/关系/金币/领地归属");
                    return true;
                }

                int merit = SquireRank.GetSquireMerit(squire);
                // ⭐ 2026-10-03 维护者要求：MCM「解除战功限制」开启时，跳过 10000 战功的受封门槛
                if (merit < RequiredMerit && !MeritModSettings.VassalIgnoreMeritLimitsOn)
                {
                    reason = string.Format("他的个人战功只有 {0}（需要 {1} 才能受封为见习骑士）", merit, RequiredMerit);
                    return false;
                }

                Hero player = Hero.MainHero;
                if (player == null) { reason = "找不到玩家"; return false; }

                if (squire.GetRelation(player) < MinRelation)
                {
                    reason = string.Format("他对你的关系只有 {0}（需要 {1} 以上）", squire.GetRelation(player), MinRelation);
                    return false;
                }

                if (player.Gold < TotalCost)
                {
                    reason = string.Format("金币不足（需要 {0}，你现在 {1}）", TotalCost, player.Gold);
                    return false;
                }

                if (VassalClanManager.CountActive() >= MaxVassals())
                {
                    reason = string.Format("附庸家族已达上限（家族等级 {0} × 2 = {1} 个）",
                        Clan.PlayerClan != null ? Clan.PlayerClan.Tier : 0, MaxVassals());
                    return false;
                }

                if (GetAvailableVillages().Count == 0)
                {
                    reason = "你名下没有可用的村庄（需要「你拥有的城镇/城堡」下属、且尚未建骑士领、**也不是荣军院**的村庄）";
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                reason = "可封性检查异常（已写日志）";
                MeritModSubModule.LogError("VassalClanService.CanEnfeoff异常", ex);
                return false;
            }
        }

        /// <summary>
        /// 可受封村庄 = **玩家家族拥有的城镇/城堡**下属的村庄，且该村**还没有骑士领**、**也不是荣军院**。
        /// ⚠️ 用结构化字段判归属（`Village.Bound.OwnerClan`），**不解析任何文本**（同"不解析 OriginText"的纪律）。
        /// ⚠️ 逐村判据统一走 `CanEnfeoffVillage`（**唯一出口**）—— 别在这里另写一份（同一概念两处判据 = 口径分裂）。
        /// </summary>
        public static List<Settlement> GetAvailableVillages()
        {
            var result = new List<Settlement>();
            try
            {
                Clan pc = Clan.PlayerClan;
                if (pc == null) return result;

                // ⚠️ 2026-10-03 维护者反馈后**取消**这项放宽：调试开关只放宽战功/关系/金币，**领地归属照旧要求**
                bool debug = false;
                try { var cfg = MeritModSettings.Instance; debug = cfg != null && cfg.VassalEnfeoffDebug; } catch { }

                foreach (Settlement s in Settlement.All)
                {
                    try
                    {
                        if (s == null || !s.IsVillage) continue;
                        Village v = s.Village;
                        if (v == null) continue;
                        Settlement bound = v.Bound;                 // ⚠️ 是 Settlement，不是 Town
                        bool ownedByPlayer = bound != null && bound.OwnerClan == pc;
                        if (!ownedByPlayer) continue;   // ⭐ 2026-10-03 维护者反馈：调试开关**不再**放宽领地归属（只能选自己家族的村庄）

                        string skipReason;
                        if (!CanEnfeoffVillage(s, out skipReason)) continue;   // ⭐ 唯一判据（已有骑士领 / 已是荣军院 都排除）
                        result.Add(s);
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalClanService.GetAvailableVillages异常", ex);
            }
            return result;
        }

        /// <summary>
        /// **「这个村庄能不能建骑士领」的唯一判据**
        /// （2026-10-03 维护者拍板：**骑士领与荣军院是同一种建筑、互斥，不能共存**）。
        ///
        /// 调用点全部走这里（改一处即全局一致）：
        /// · `GetAvailableVillages()` —— 分封时的村庄列表（直接把荣军院村排除掉）；
        /// · `TryEnfeoff()` —— **执行前兜底**（防止绕过列表直接调用）；
        /// · 将来任何新入口。
        /// ⚠️ 反向判据（"这个村能不能改荣军院"）在 `MeritHallManager.CanConvert` 里 ——
        ///   两处**互为对方的检查**，别在任何一边另写第三份。
        /// </summary>
        public static bool CanEnfeoffVillage(Settlement village, out string reason)
        {
            reason = null;
            try
            {
                if (village == null || !village.IsVillage) { reason = "这不是一个村庄"; return false; }

                string villageName = (village.Name != null) ? village.Name.ToString() : "该村";

                // ① 已经是骑士领
                if (VassalClanManager.FindEstateByVillage(village.StringId) != null)
                {
                    reason = string.Format("「{0}」已经建有骑士领了", villageName);
                    return false;
                }

                // ② 已经是荣军院（⭐ 维护者 2026-10-03：两者互斥）
                if (MeritHallManager.IsMeritHall(village))
                {
                    reason = string.Format("「{0}」已经是荣军院了（骑士领与荣军院不能共存）", villageName);
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalClanService.CanEnfeoffVillage异常", ex);
                reason = "村庄校验异常（已写日志）";
                return false;
            }
        }

        // ══════════════════════ 二、分封主流程 ══════════════════════

        /// <summary>
        /// 受封：把 `squire` 封为该村骑士领的领主（建立附庸家族）。
        /// ⚠️ **顺序铁律**：① 先换身份（`HeroIdentitySwapService` 会把他设回**玩家家族** + `Occupation.Lord` + 注销侍从档案）
        ///   ⇒ ② 再建家族并把他转进新家族。⛔ 顺序反了会被换身份那一步拉回玩家家族。
        /// ⚠️ 任一步失败 ⇒ **退款**并返回 false（绝不留下"钱扣了、家族没建"）。
        /// </summary>
        public static bool TryEnfeoff(Hero squire, Settlement village, string clanName, out string detail)
        {
            detail = "";
            bool paid = false;
            Clan created = null;

            try
            {
                if (!CanEnfeoff(squire, out detail)) return false;
                if (village == null) { detail = "没有选择村庄"; return false; }

                // ⭐ 2026-10-03 维护者拍板：骑士领与荣军院**互斥** ⇒ 执行前**兜底校验**
                //    （分封列表已经排除掉了，这里防的是"绕过列表直接调用"）
                //    ⚠️ 必须放在**扣钱之前** —— 否则要么白扣一次、要么得走退款路径
                string villageReason;
                if (!CanEnfeoffVillage(village, out villageReason))
                {
                    detail = villageReason;
                    MeritDebug.Log(LogTag, string.Format(
                        "[附庸] 分封被拦：村庄 {0}（{1}）不能建骑士领 —— {2}",
                        village.Name, village.StringId, villageReason));
                    return false;
                }

                Hero player = Hero.MainHero;
                string displayClanName = string.IsNullOrWhiteSpace(clanName)
                    ? (squire.Name != null ? squire.Name.ToString() : "无名") + "家族"
                    : clanName.Trim();
                if (displayClanName.Length > 8) displayClanName = displayClanName.Substring(0, 8);   // 设计 §2.3：限 8 字

                int day = (int)CampaignTime.Now.ToDays;
                MeritDebug.Log(LogTag, string.Format(
                    "[附庸] 开始受封：{0}（战功 {1}）⇒ 村庄 {2}（{3}）｜家族名 {4}｜费用 {5}",
                    SafeName(squire), SquireRank.GetSquireMerit(squire), village.Name, village.StringId,
                    displayClanName, TotalCost));

                // ① 扣钱（失败要退）
                GiveGoldAction.ApplyBetweenCharacters(player, null, TotalCost, true);
                paid = true;
                MeritDebug.Log(LogTag, string.Format("[附庸] 已扣费 {0}（余额 {1}）", TotalCost, player.Gold));

                // ② 换身份：侍从 ⇒ 我们的"领主"形态（回玩家家族 + Occupation.Lord + 注销侍从档案）
                //    ⚠️ 复用唯一出口，本文件不自己写身份逻辑
                string swapDetail;
                if (!HeroIdentitySwapService.TrySwap(squire, SquireManager.PromoteIdentity.Lord, out swapDetail))
                {
                    detail = "身份转换失败：" + swapDetail;
                    Refund(player, paid);
                    return false;
                }
                MeritDebug.Log(LogTag, "[附庸] 已换身份（侍从 ⇒ 领主形态）：" + swapDetail);

                // ③ 建附庸家族（只复用原生前半段，跳过 ApplyByGift）
                created = CreateVassalClan(squire, village, displayClanName);
                if (created == null)
                {
                    detail = "创建附庸家族失败（已写日志）";
                    Refund(player, paid);
                    return false;
                }

                // ④ 建 1 级骑士领 + 家族记录
                var estate = new KnightEstateRecord
                {
                    VillageId = village.StringId,
                    VassalClanId = created.StringId,
                    DisplayName = displayClanName + "领",
                    Level = 1,
                    BuiltDay = day,
                    LastUpgradeDay = day
                };
                estate.EnsureDefaults();
                VassalClanManager.Estates.Add(estate);

                var rec = new VassalClanRecord
                {
                    ClanId = created.StringId,
                    SuzerainClanId = Clan.PlayerClan != null ? Clan.PlayerClan.StringId : "",
                    FounderHeroId = squire.StringId,
                    EstateVillageId = village.StringId,
                    TributeRatio = 0.1f,
                    IsActive = true,
                    EnfeoffDay = day,
                    ClanNameSnapshot = displayClanName,
                    FounderNameSnapshot = SafeName(squire),
                    FamilyMerit = SquireRank.GetSquireMerit(squire)
                };
                rec.EnsureDefaults();
                VassalClanManager.Vassals.Add(rec);

                detail = string.Format("{0} 已受封为骑士，在{1}建立「{2}」", SafeName(squire), village.Name, estate.DisplayName);
                MeritDebug.Log(LogTag, string.Format(
                    "[附庸] 受封完成：家族 {0}（{1}）｜骑士领 {2}（村 {3}）｜始祖 {4}｜第 {5} 天",
                    displayClanName, created.StringId, estate.DisplayName, village.StringId, SafeName(squire), day));
                MeritDebug.Log(LogTag, string.Format(
                    "[附庸] 当前附庸家族 {0}/{1} 个｜骑士领 {2} 个",
                    VassalClanManager.CountActive(), MaxVassals(), VassalClanManager.Estates.Count));

                // ⭐ 建一支**空驻军**（玩家随后可用「管理驻军」往里放兵；上限按骑士领等级 50/100/150）
                //    用 CustomPartyComponent（普通部队），不是 GarrisonPartyComponent —— 见 `VassalEstateGarrisonService` 顶部说明
                try
                {
                    var garrison = VassalEstateGarrisonService.EnsureGarrison(rec, estate, village);
                    MeritDebug.Log(LogTag, garrison != null
                        ? string.Format("[附庸] 骑士领驻军已就位：{0}（上限 {1}）", garrison.StringId, VassalEstateGarrisonService.GetPartySizeLimit(estate))
                        : "[附庸] 骑士领驻军未能建立（不影响分封本身，详见日志）");
                }
                catch (Exception ex) { MeritDebug.Log(LogTag, "[附庸] 建立骑士领驻军异常（不影响分封本身）: " + ex.Message); }

                // ⭐⭐ 2026-10-03 补上「**让他真的出列**」—— 照原生 `CompanionRolesCampaignBehavior.ClanNameSelectionIsDone`
                //    的 ④⑤⑥ 三步（原文件 `CompanionRolesCampaignBehavior.cs:267-282` 原文照抄口径）：
                //      ④ 还在玩家队里 ⇒ 从主队名册移除；
                //      ⑤ 他**没有**自己的部队 ⇒ 建一支领主部队（含文化基础兵/精锐兵，数量同原生 12~15 / 10~15）；
                //      ⑥ 他**已有**部队（= 侍从时期带队那支）⇒ **整支部队改归属到新家族**（维护者 2026-10-03 拍板 A：部队跟着他走）。
                //    ⚠️ 为什么之前人还在队里：分封只改了 `Hero.Clan`，而"出列 + 建/收部队"在**调用方**那条链里
                //       （`Clan.CreateCompanionToLordClan` 本身只有 15 行、不含这些）⇒ 上一版漏抄了调用方。
                try
                {
                    var hisParty = squire.PartyBelongedTo;

                    if (hisParty == MobileParty.MainParty)
                    {
                        MobileParty.MainParty.MemberRoster.AddToCounts(squire.CharacterObject, -1);
                        hisParty = null;
                        MeritDebug.Log(LogTag, string.Format("[附庸] {0} 已离开玩家队伍（从主队名册移除）", SafeName(squire)));
                    }

                    if (hisParty == null)
                    {
                        var newParty = TaleWorlds.CampaignSystem.Party.PartyComponents.LordPartyComponent.CreateLordParty(
                            squire.CharacterObject.StringId, squire, MobileParty.MainParty.Position, 3f, village, squire);
                        if (newParty != null)
                        {
                            newParty.MemberRoster.AddToCounts(created.Culture.BasicTroop, MBRandom.RandomInt(12, 15));
                            newParty.MemberRoster.AddToCounts(created.Culture.EliteBasicTroop, MBRandom.RandomInt(10, 15));
                            MeritDebug.Log(LogTag, string.Format(
                                "[附庸] 已为 {0} 建立领主部队（{1}，初始兵力 {2}）",
                                SafeName(squire), newParty.StringId, newParty.MemberRoster.TotalManCount));
                        }
                        else MeritDebug.Log(LogTag, "[附庸] 领主部队建立失败（他会以无部队领主身份存在，原生会自行处理）");
                    }
                    else
                    {
                        hisParty.ActualClan = created;
                        try { hisParty.Party.SetVisualAsDirty(); } catch { }
                        MeritDebug.Log(LogTag, string.Format(
                            "[附庸] {0} 原有的部队已整支改归新家族（{1}，{2} 人）",
                            SafeName(squire), hisParty.StringId, hisParty.MemberRoster != null ? hisParty.MemberRoster.TotalManCount : 0));
                    }
                }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("附庸：出列/建部队失败（分封本身已完成）", ex);
                }

                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalClanService.TryEnfeoff异常（已尝试退款）", ex);
                Refund(Hero.MainHero, paid);
                if (created != null)
                {
                    try
                    {
                        var r = VassalClanManager.FindByClanId(created.StringId);
                        if (r != null) r.IsActive = false;
                    }
                    catch { }
                }
                detail = "受封失败（已退款，详情见日志）";
                return false;
            }
        }

        /// <summary>
        /// 建家族：**照 `Clan.CreateCompanionToLordClan` 的写法，但跳过 `ApplyByGift`**。
        /// ⚠️ `Clan.Tier` 是 private set ⇒ 反射写 `_tier`（自己钳制）。
        /// </summary>
        private static Clan CreateVassalClan(Hero founder, Settlement village, string clanName)
        {
            try
            {
                Clan playerClan = Clan.PlayerClan;
                string suffix = Guid.NewGuid().ToString("N").Substring(0, 8);
                string clanId = (playerClan != null ? playerClan.StringId : "player_clan") + "_vassal_" + suffix;

                Clan clan = Clan.CreateClan(clanId);
                if (clan == null) { MeritDebug.Log(LogTag, "[附庸] CreateClan 返回 null"); return null; }

                var name = new TextObject(clanName);
                clan.ChangeClanName(name, name);
                // ⭐ 2026-10-03 维护者拍板：家族文化 = **始祖本人**的文化（"侍从文化"），不是村庄/玩家文化
                CultureObject founderCulture = null;
                try { founderCulture = founder.Culture; } catch { }
                if (founderCulture == null) founderCulture = village.Culture;   // 兜底：读不到才退回村庄文化
                if (founderCulture != null) clan.Culture = founderCulture;
                MeritDebug.Log(LogTag, string.Format("[附庸] 家族文化 = {0}", founderCulture != null ? founderCulture.StringId : "null"));

                // 旗帜：底色/图标色沿用该村所属派系，图标 id 自己随机（⚠️ Bootstrap.Banner 没有 GetFirstIconMeshId）
                try
                {
                    uint bgColor = village.MapFaction != null ? village.MapFaction.Banner.GetPrimaryColor() : 0u;
                    uint iconColor = village.MapFaction != null ? village.MapFaction.Banner.GetFirstIconColor() : 0u;
                    // ⚠️⚠️ 图标 id **必须**从该文化的 `PossibleClanBannerIconsIDs` 里取（原生 `CompanionRolesCampaignBehavior.AddBannerIdToUsedIcons` 同款）；
                    //   旧写法 `MBRandom.RandomInt(1, 60)` 给的多半是无效 id ⇒ 家族旗「**纯单色、没有任何图案**」（维护者实测）
                    var bannerIconIds = founderCulture != null ? founderCulture.PossibleClanBannerIconsIDs : null;
                    int iconMeshId = (bannerIconIds != null && bannerIconIds.Count > 0)
                        ? bannerIconIds.GetRandomElement() : 1;
                    MeritDebug.Log(LogTag, string.Format("[附庸] 家族旗帜：图标 id={0}（从文化 {1} 的 {2} 个候选里取）",
                        iconMeshId, founderCulture != null ? founderCulture.StringId : "null",
                        bannerIconIds != null ? bannerIconIds.Count : 0));
                    clan.Banner = Banner.CreateOneColoredBannerWithOneIcon(bgColor, iconColor, iconMeshId);
                }
                catch (Exception ex) { MeritDebug.Log(LogTag, "[附庸] 设旗帜失败（用默认，不影响分封）: " + ex.Message); }

                // 加入玩家所在王国（玩家没有王国 ⇒ 保持无王国，不算错误）
                try
                {
                    if (playerClan != null && playerClan.Kingdom != null)
                    {
                        // ⭐ 2026-10-03 深夜：**必须走原生动作**，不能直接赋 `clan.Kingdom` ——
                        //   原生 `ApplyByJoinToKingdom` 才会维护 `Kingdom.Clans` 列表、
                        //   并同步外交战争状态（`FactionHelper.AdjustFactionStancesForClanJoiningKingdom`）。
                        //   直接赋 setter 会让家族"名义上属于王国、实际不在名单里"，可能出现
                        //   **关系仍显示中立**、王国战事不同步等问题。
                        //   ⚠️ `showNotification: false`：分封本身已有自己的提示，别再叠一条。
                        //   ⚠️ 我们的外交守卫对"加入玩家自己的王国"是放行的，不会被拦。
                        ChangeKingdomAction.ApplyByJoinToKingdom(clan, playerClan.Kingdom, default(CampaignTime), false);
                        MeritDebug.Log(LogTag, string.Format("[附庸] 家族已并入你的王国（{0}）⇒ 关系为友军",
                            playerClan.Kingdom.Name != null ? playerClan.Kingdom.Name.ToString() : playerClan.Kingdom.StringId));
                    }
                    else MeritDebug.Log(LogTag, "[附庸] 玩家家族不属于任何王国 ⇒ 附庸家族同样不加入王国（原生的「友方」只认同一个王国，此时只可能是中立）");
                }
                catch (Exception ex) { MeritDebug.Log(LogTag, "[附庸] 设王国失败: " + ex.Message); }

                // ⚠️ Tier 是 private set ⇒ 反射写字段，并自己钳制
                try
                {
                    int tier = 1;
                    var model = Campaign.Current != null ? Campaign.Current.Models.ClanTierModel : null;
                    if (model != null) tier = Math.Max(model.MinClanTier, Math.Min(model.MaxClanTier, tier));
                    var field = typeof(Clan).GetField("_tier",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    if (field != null)
                    {
                        field.SetValue(clan, tier);
                        MeritDebug.Log(LogTag, "[附庸] 家族等级设为 " + tier + "（反射写 _tier）");
                    }
                    else MeritDebug.Log(LogTag, "[附庸] 找不到 _tier 字段 ⇒ 家族等级沿用默认（" + clan.Tier + "）");
                }
                catch (Exception ex) { MeritDebug.Log(LogTag, "[附庸] 设家族等级失败: " + ex.Message); }

                // ⭐ 绑定村庄（**不改归属**）：这就是"观感上是分封"的落点
                try { clan.SetInitialHomeSettlement(village); }
                catch (Exception ex) { MeritDebug.Log(LogTag, "[附庸] SetInitialHomeSettlement 失败: " + ex.Message); }

                // 英雄转入新家族 + 设族长（顺序照原生：先转人，再设领袖）
                founder.Clan = clan;
                clan.SetLeader(founder);
                try { clan.IsNoble = true; } catch { }

                try { CampaignEventDispatcher.Instance.OnClanCreated(clan, true); }
                catch (Exception ex) { MeritDebug.Log(LogTag, "[附庸] 广播 OnClanCreated 失败: " + ex.Message); }

                MeritDebug.Log(LogTag, string.Format(
                    "[附庸] 家族已建立：{0}（{1}）｜文化 {2}｜王国 {3}｜家族首页 {4}｜**未调用 ApplyByGift：村庄归属未变**",
                    clanName, clanId,
                    clan.Culture != null ? clan.Culture.StringId : "null",
                    clan.Kingdom != null ? clan.Kingdom.StringId : "null",
                    village.StringId));
                return clan;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalClanService.CreateVassalClan异常", ex);
                return null;
            }
        }

        /// <summary>
        /// 收回封地（策划 §11.3）：**拆除骑士领 + 附庸家族作废 + 他与你的关系 −30**。
        ///
        /// ⚠️ 本轮只做**数据层**：驻军部队**不强制销毁**（留原生自然清理）。
        ///   理由：销毁部队要走 `DestroyPartyAction`（"真解散"语义），容易与原生记账 / 战利品结算打架；
        ///   而一支空壳驻军停在村里是无害的 —— 数据上骑士领已经不存在，驻军管理入口自然消失。
        /// ⚠️ 家族记录**只标记作废、不删除**（与读档体检同口径：历史战功/纳贡记录留着）。
        /// </summary>
        public static bool TryRevoke(VassalClanRecord rec, out string detail)
        {
            detail = "";
            try
            {
                if (rec == null || !rec.IsActive) { detail = "这个家族已经不在册了。"; return false; }

                Hero founder = VassalClanManager.ResolveHero(rec.FounderHeroId);
                Hero player = Hero.MainHero;

                // ① 拆除骑士领
                KnightEstateRecord estate = VassalClanManager.FindEstateByClan(rec.ClanId);
                if (estate != null)
                {
                    VassalClanManager.Estates.Remove(estate);
                    MeritDebug.Log(LogTag, string.Format("[附庸] 骑士领已拆除：{0}（村 {1}）", estate.DisplayName, estate.VillageId));
                }

                // ② 家族作废
                rec.IsActive = false;

                // ③ 关系惩罚（−30）
                if (founder != null && player != null)
                {
                    try
                    {
                        ChangeRelationAction.ApplyRelationChangeBetweenHeroes(founder, player, -30, true);
                        MeritDebug.Log(LogTag, string.Format("[附庸] {0} 因封地被收回：对玩家关系 −30", rec.ClanNameSnapshot));
                    }
                    catch (Exception ex) { MeritDebug.Log(LogTag, "[附庸] 关系惩罚失败: " + ex.Message); }
                }

                detail = string.Format("已收回 {0} 的封地（骑士领拆除，他对你的关系 −30）。", rec.ClanNameSnapshot);
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalClanService.TryRevoke异常", ex);
                detail = "收回失败（详见运行日志）。";
                return false;
            }
        }

        private static void Refund(Hero player, bool paid)
        {
            if (!paid || player == null) return;
            try
            {
                GiveGoldAction.ApplyBetweenCharacters(null, player, TotalCost, true);
                MeritDebug.Log(LogTag, string.Format("[附庸] 已退款 {0}（余额 {1}）", TotalCost, player.Gold));
            }
            catch (Exception ex) { MeritModSubModule.LogError("VassalClanService.Refund异常", ex); }
        }

        private static string SafeName(Hero h)
        {
            try
            {
                if (h == null) return "（空）";
                return h.Name != null ? h.Name.ToString() : h.StringId;
            }
            catch { return "（名字读取失败）"; }
        }
    }
}
