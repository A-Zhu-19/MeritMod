using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    // 本文件把原先 4 个 Harmony 补丁改为「替换原生 GameModel」这一官方扩展点：
    //   SquirePartyLimitPatch        → MeritClanTierModel
    //   SquireRankPartySizePatch     → MeritPartySizeLimitModel.GetPartyMemberSizeLimit
    //   SquireRankAssumedSizePatch   → MeritPartySizeLimitModel.GetAssumedPartySizeForLordParty
    //   SquireWagePatch(独立文件)     → MeritPartyWageModel
    //
    // 好处：绑定的是 ComponentInterfaces 里的抽象接口（跨版本稳定），不再拦 Default* 实现类的具体方法体。
    // 代价：Model 是独占式替换 —— 若其它 mod 也替换同一 Model，后注册者生效（Harmony 补丁则可叠加）。
    // 因此 PartyBase.get_PartySizeLimit 上的保险补丁（SquireRankSizeLimitGetterPatch）予以保留。

    /// <summary>
    /// 家族带队名额：侍从独立带队部队也计入 clan.WarPartyComponents，会占用原生带队名额。
    /// 对玩家家族把上限 += 当前侍从带队部队数，做到「侍从部队不占正常同伴部队名额」。
    /// 原生签名见 DefaultClanTierModel.cs:117。
    /// </summary>
    /// <summary>
    /// 荣军院**贵族头人的军事增益**（模块 C）：本村志愿兵的产出概率每人 +10%。
    ///
    /// 走官方扩展点 `VolunteerModel`（同文件其它 Model 的做法），不拦 `Default*` 的方法体 ——
    /// 绑定 ComponentInterfaces 的抽象接口，跨版本更稳。
    /// ⚠️ Model 是**独占式替换**：若其它 mod 也替换 `VolunteerModel`，后注册者生效。
    /// 原生签名见 DefaultVolunteerModel.cs:87。
    /// </summary>
    public class MeritVolunteerModel : DefaultVolunteerModel
    {
        public override float GetDailyVolunteerProductionProbability(Hero hero, int index, Settlement settlement)
        {
            float result = base.GetDailyVolunteerProductionProbability(hero, index, settlement);
            try
            {
                if (settlement == null || settlement.Village == null) return result;

                int nobles = MeritHallManager.CountNobleHeadmen(settlement);
                if (nobles > 0) result *= 1f + 0.10f * nobles;   // 贵族每人 +10%
            }
            catch { }
            return result;
        }

        /// <summary>
        /// 【模块E-1】贵族头人提升**玩家从权贵处招募的档位上限**。
        /// 原生：`Min(6, 基础1 + 关系档位(0..7) + 定居点同阵营+1 + ...)`（见 `DefaultVolunteerModel.cs:24`）。
        /// 我方：seller 是荣军院的**贵族头人** ⇒ 再加「本村贵族头人数」档。
        /// ⚠️ 封顶必须保持 `Min(6, ...)` 与原生一致 —— `Hero.VolunteerTypes` 是 **`CharacterObject[6]`**
        ///   （`Hero.cs:1503`，索引 0..5），越界就是新的坑。
        /// </summary>
        public override int MaximumIndexHeroCanRecruitFromHero(Hero buyerHero, Hero sellerHero, int useValueAsRelation = -101)
        {
            int result = base.MaximumIndexHeroCanRecruitFromHero(buyerHero, sellerHero, useValueAsRelation);
            try
            {
                string sid; int nobles, level;
                if (TryGetNobleHeadmanHall(sellerHero, out sid, out nobles, out level) && nobles > 0)
                {
                    int boosted = result + nobles;
                    if (boosted > 6) boosted = 6;
                    MeritDebug.Log("荣军院", string.Format("{0} 贵族头人 {1} 位 → 招募档位 {2} → {3}",
                        sid, nobles, result, boosted));
                    result = boosted;
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritVolunteerModel.档位异常", ex); }
            return result;
        }

        /// <summary>
        /// 【模块E-2】三级荣军院的贵族头人，其权贵志愿兵池出**贵族兵**。
        /// 照抄原生同款先例（`DefaultVolunteerModel.cs:111`）：
        ///   城堡附属村庄的乡村权贵 → `Culture.EliteBasicTroop`，否则 → `Culture.BasicTroop`。
        /// ⚠️ 生效时机：`GetBasicVolunteer` 全项目只在 `RecruitmentCampaignBehavior.cs:228` 一处被调用
        ///   （权贵**志愿兵池填充**时）⇒ **不是立刻生效，要等池子刷新**。
        /// ⚠️ 文化没有贵族兵（`EliteBasicTroop == null`）时回退原生结果，不崩。
        /// </summary>
        public override CharacterObject GetBasicVolunteer(Hero sellerHero)
        {
            try
            {
                string sid; int nobles, level;
                if (TryGetNobleHeadmanHall(sellerHero, out sid, out nobles, out level) && level >= 3)
                {
                    CharacterObject elite = sellerHero.Culture != null ? sellerHero.Culture.EliteBasicTroop : null;
                    if (elite != null)
                    {
                        MeritDebug.Log("荣军院", string.Format("{0}（三级）贵族头人 {1} → 志愿兵池改用贵族兵 {2}",
                            sid, sellerHero.StringId, elite.StringId));
                        return elite;
                    }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritVolunteerModel.贵族兵异常", ex); }
            return base.GetBasicVolunteer(sellerHero);
        }

        /// <summary>
        /// 该权贵是不是**荣军院的贵族头人**：是则返回他所在的荣军院记录，否则 null。
        /// ⚠️ 判定要便宜并**宽松早退** —— `GetDailyVolunteerProductionProbability` 每天对**所有权贵**调用，
        ///   所以先用 `CurrentSettlement?.Village != null` 挡掉绝大多数（城镇/城堡权贵、无据点英雄）。
        /// </summary>
        private static bool TryGetNobleHeadmanHall(Hero hero, out string settlementId, out int nobleCount, out int level)
        {
            settlementId = null; nobleCount = 0; level = 0;
            if (hero == null) return false;
            Settlement s = hero.CurrentSettlement;
            if (s == null || s.Village == null) return false;
            MeritHallRecord rec = MeritHallManager.FindHall(s);
            if (rec == null) return false;

            // 只认"本人就在驻留名单里且挂了贵族名分"的 —— 路过的权贵不算
            var list = MeritHallManager.GetStationedHeadmen(s);
            for (int i = 0; i < list.Count; i++)
            {
                var info = list[i];
                if (info != null && info.IsNobleHeadman && info.HeroStringId == hero.StringId)
                {
                    settlementId = rec.SettlementId;
                    level = rec.Level;
                    nobleCount = MeritHallManager.CountNobleHeadmen(s);
                    return true;
                }
            }
            return false;
        }
    }

    public class MeritClanTierModel : DefaultClanTierModel
    {
        public override int GetPartyLimitForTier(Clan clan, int clanTierToCheck)
        {
            int result = base.GetPartyLimitForTier(clan, clanTierToCheck);
            try
            {
                if (clan == null || clan != Clan.PlayerClan || clan.WarPartyComponents == null) return result;
                int squireParties = 0;
                int recruitParties = 0;
                foreach (WarPartyComponent comp in clan.WarPartyComponents)
                {
                    Hero leader = comp?.MobileParty?.LeaderHero;
                    if (leader != null && SquireManager.IsSquire(leader)) squireParties++;

                    // 【专属募兵队】也是 `CustomPartyComponent`（= `WarPartyComponent`）⇒ 原生
                    // `Clan.WarPartyComponents.Count` 会把它算进去、顶掉一个名额
                    // （原生判定就写在 `CompanionRolesCampaignBehavior.cs:798`
                    //  与 `ClanPartiesVM.cs:491`：`WarPartyLimit > WarPartyComponents.Count`）。
                    // 所以这里一并补回，做到「建了募兵队不会少一个侍从队名额」，与侍从队的处理一致。
                    if (comp != null && comp.MobileParty != null
                        && SquireRecruitPartyService.HasRecruitPartyMark(comp.MobileParty))
                        recruitParties++;
                }
                result += squireParties + recruitParties;
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritClanTierModel异常", ex); }
            return result;
        }
    }

    /// <summary>
    /// 部队规模：侍从带队成员上限按位阶固定为 一级25/二级50/三级100（0级旧档战功不足1000时不覆盖）。
    /// 原生签名见 DefaultPartySizeLimitModel.cs:81 / :260。
    /// </summary>
    public class MeritPartySizeLimitModel : DefaultPartySizeLimitModel
    {
        public override ExplainedNumber GetPartyMemberSizeLimit(PartyBase party, bool includeDescriptions = false)
        {
            ExplainedNumber result = base.GetPartyMemberSizeLimit(party, includeDescriptions);
            try
            {
                if (party == null || !party.IsMobile) return result;

                // 模块H：荣军院驻军用的是 CustomPartyComponent（普通部队，不是 garrison），
                // 原生普通部队上限只有基础 20 上下，根本装不下驻军
                // ⇒ 命中荣军院驻军时直接返回荣军院等级对应的规格。
                // ⚠️ 2026-09-16：同村庄还有一支同型的「巡逻队」，其判定条件与驻军重合，
                //    两个服务内部已用双标记互相排除，这里先问巡逻队（它是驻军上限的一半）。
                int escortCap = MeritHallEscortService.GetEscortPartySizeLimit(party.MobileParty);
                if (escortCap > 0) return new ExplainedNumber(escortCap);

                int hallCap = MeritHallGarrisonService.GetGarrisonPartySizeLimit(party.MobileParty);
                if (hallCap > 0) return new ExplainedNumber(hallCap);

                // 【专属募兵队】同样是 CustomPartyComponent（普通部队上限只有 20 上下，装不下 100）。
                // ⚠️ 顺序要紧：必须在下面 `LeaderHero` 判定**之前** —— 它没有队长，一旦掉到下面
                //    就会直接被 return result（原生 20 人上限），永远招不满。
                int recruitCap = SquireRecruitPartyService.GetRecruitPartySizeLimit(party.MobileParty);
                if (recruitCap > 0) return new ExplainedNumber(recruitCap);

                Hero leader = party.MobileParty?.LeaderHero;
                if (leader == null || !SquireManager.IsSquire(leader)) return result;
                int cap = SquireRank.GetLeaderCap(leader);
                // 【募兵任务的临时上限】任务在跑时放宽到「下令那一刻的队伍人数 + 本次需求」，
                // 让侍从队装得下要招的人（他招的兵现在直接进自己的队，不再另建募兵队）。
                // ⚠️ 上限**完全由任务行推导**：任务行一消失（交付完 / 中止 / 超时 / 读档丢失）这里立刻归零
                //    ⇒ 维护者要的「交付完立即撤掉」天然成立，不需要任何额外的回收状态或读档自愈。
                int grant = SquireRecruitPartyService.GetCapGrant(leader);
                if (grant > cap) cap = grant;
                if (cap > 0) return new ExplainedNumber(cap);
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritPartySizeLimitModel异常", ex); }
            return result;
        }

        public override int GetAssumedPartySizeForLordParty(Hero leaderHero, IFaction partyMapFaction, Clan actualClan)
        {
            int result = base.GetAssumedPartySizeForLordParty(leaderHero, partyMapFaction, actualClan);
            try
            {
                if (leaderHero == null || !SquireManager.IsSquire(leaderHero)) return result;
                int cap = SquireRank.GetLeaderCap(leaderHero);
                if (cap > 0) return cap;
            }
            catch (Exception ex) { MeritModSubModule.LogError("GetAssumedPartySizeForLordParty异常", ex); }
            return result;
        }
    }

    /// <summary>
    /// 侍从军饷：原生 DefaultPartyWageModel.GetTotalWage 对「玩家主力 + 属于玩家家族 + Occupation.Lord」
    /// 的英雄故意不计工资（家族领主走封地税收，不领军饷）；而侍从晋升后正是 PlayerClan + Occupation.Lord
    /// （为了能独立带队、不占同伴上限），因此位于玩家主力时会被原生豁免、不扣军饷。
    ///
    /// 注意原生英雄的 CharacterObject.TroopWage 也不能直接用 —— DefaultCharacterStatsModel.GetTier 对英雄
    /// 恒返回 0，走 0 档只值 1 第纳尔（占位）。原生在算英雄战力时用「等效档位 = 等级/4 + 1」
    /// （见 CharacterObject.GetPowerImp），这里复用同一等效档位再查原生档位工资表。
    /// 仅对【玩家主力】中的侍从补薪；侍从自己带队时 IsMainParty=false，原生家族军费本就正常计薪，不重复补。
    /// 可在 MCM「侍从带队功能 - 向侍从发放日薪」一键开关（「侍从带队功能」总开关关掉时一律不发）。
    /// 原生签名见 DefaultPartyWageModel.cs:43。
    /// </summary>
    public class MeritPartyWageModel : DefaultPartyWageModel
    {
        // 原生 DefaultPartyWageModel.GetCharacterWage 的档位工资表（下标=等效档位）
        private static readonly int[] TierWageTable = { 1, 2, 3, 5, 8, 12, 17 };
        private const int HighTierWage = 23;

        public override ExplainedNumber GetTotalWage(MobileParty mobileParty, TroopRoster troopRoster, bool includeDescriptions = false)
        {
            ExplainedNumber result = base.GetTotalWage(mobileParty, troopRoster, includeDescriptions);
            try
            {
                // MCM 总开关
                // MCM 总开关（⭐【侍从带队功能总开关】关闭时整系统都不发军饷，这里一并生效）
                if (!MeritModSettings.SquireSystemOn) return result;
                if (MeritModSettings.Instance != null && !MeritModSettings.Instance.SquireWageEnabled) return result;
                if (mobileParty == null || troopRoster == null) return result;
                // 只补玩家主力被原生豁免的那部分；其它部队原生已正常计算
                if (!mobileParty.IsMainParty) return result;

                for (int i = 0; i < troopRoster.Count; i++)
                {
                    TroopRosterElement element = troopRoster.GetElementCopyAtIndex(i);
                    CharacterObject character = element.Character;
                    if (character == null || !character.IsHero || character.HeroObject == null) continue;
                    if (!SquireManager.IsSquire(character.HeroObject)) continue;

                    int wage = HeroWageByLevel(character.Level);
                    if (wage > 0) result.Add(wage);
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritPartyWageModel异常", ex); }
            return result;
        }

        /// <summary>按英雄等级计算日薪：等效档位 = 等级/4 + 1（与原生英雄战力等效档位一致），再查原生工资档表</summary>
        private static int HeroWageByLevel(int level)
        {
            int tier = level / 4 + 1;
            if (tier < 0) tier = 0;
            return tier < TierWageTable.Length ? TierWageTable[tier] : HighTierWage;
        }
    }
}
