using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace MeritMod.Core
{
    /// <summary>
    /// 【村庄扩展 V4 · 普通玩家村的驻军】（2026-10-24 晚·九 维护者定案）
    ///
    /// 【维护者原话】「算了，普通村庄只保留50驻军，不要产业和押运队了」
    ///   ⇒ 普通玩家村（**没有荣军院、也没封给附庸**）只保留一支 **50 人驻军**；
    ///     ⛔ 不做"产业下沉"、⛔ 不做"押送队统一到原生村民队"（方案里 B1/B2 已标停）。
    ///
    /// 【判据（缺一不可）】
    ///   ① `VillageAllegianceManager.IsPlayerControlledVillage(s)` —— 这座村是我的（原生归我 **或** 已归附）
    ///   ② `!MeritHallManager.IsMeritHall(s)` —— 不是荣军院（荣军院有自己的驻军 100/200/300）
    ///   ③ `VassalClanManager.FindEstateByVillage(s.StringId) == null` —— 不是骑士领（骑士领有 50/100/150）
    ///   ⇒ 三者重叠时会**自动撤掉**这支普通驻军（避免一个村两支驻军）。
    ///
    /// 【建队配方】**跟荣军院/骑士领驻军完全同款**（⛔ 别自己发明）：
    ///   `CustomPartyComponent.CreateCustomPartyWithTroopRoster(...)` + `Ai.DisableAi()` + `Aggressiveness = 0`
    ///   + `DesiredAiNavigationType = None` + `EnterSettlementAction.ApplyForParty`
    ///   ⚠️ 必须用 `CustomPartyComponent`（`IsCustomParty`），**不是** `GarrisonPartyComponent`
    ///     （后者会让原生以为部队在城镇里，裸访问 `CurrentSettlement.Town` ⇒ 原生访问违例）。
    ///
    /// 【粮草 / 军饷】
    ///   · 粮草：`MeritMobilePartyFoodConsumptionModel.ShouldExempt` 已覆盖"老家是玩家村的部队"？
    ///     ⚠️ **没有**（它只豁免荣军院村/骑士领村）⇒ 本类自己补一条：见 `ShouldExempt` 里的第 ⑦ 条。
    ///   · 军饷：**不发**（与荣军院"从贮藏处扣饷"不同，普通村没有库房；维护者本轮只要求"保留 50 驻军"）。
    ///
    /// 【入口】本轮**不加菜单项**（自动维持），玩家在村里能看到这支驻军；解散/开关等 UI 等维护者点名再加。
    /// </summary>
    internal static class VillageGarrisonService
    {
        /// <summary>日志标签（搜 `[村庄驻军]`）</summary>
        public const string LogTag = "村庄驻军";

        /// <summary>普通玩家村的驻军编制（维护者 2026-10-24 定：**50**）</summary>
        public const int PlainVillageGarrisonLimit = 50;

        /// <summary>驻军部队显示名（玩家可见）</summary>
        private const string GarrisonDisplayName = "村庄驻军";

        // ══════════════════════ 判据 ══════════════════════

        /// <summary>这座村**该有**普通驻军吗（= 我的村 + 不是荣军院 + 不是骑士领）。</summary>
        public static bool ShouldHavePlainGarrison(Settlement s)
        {
            if (s == null || s.Village == null) return false;
            try
            {
                if (!VillageAllegianceManager.IsPlayerControlledVillage(s)) return false;
                if (MeritHallManager.IsMeritHall(s)) return false;
                if (VassalClanManager.FindEstateByVillage(s.StringId) != null) return false;
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("村庄驻军：判据异常（" + SafeName(s) + "）", ex);
                return false;
            }
        }

        /// <summary>这支部队是不是某座普通玩家村的驻军（**唯一识别口径**：自定义部队 + 老家就是这座村）。</summary>
        public static bool IsPlainVillageGarrison(MobileParty mp, Settlement s)
        {
            if (mp == null || s == null) return false;
            try
            {
                if (!mp.IsCustomParty) return false;
                if (!ReferenceEquals(mp.HomeSettlement, s)) return false;
                return ShouldHavePlainGarrison(s);
            }
            catch { return false; }
        }

        public static MobileParty GetGarrison(Settlement s)
        {
            if (s == null) return null;
            try
            {
                for (int i = 0; i < MobileParty.All.Count; i++)
                {
                    MobileParty mp = MobileParty.All[i];
                    if (mp == null || !mp.IsActive) continue;
                    if (!mp.IsCustomParty) continue;
                    if (ReferenceEquals(mp.HomeSettlement, s)) return mp;
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("村庄驻军：查询驻军异常", ex); }
            return null;
        }

        public static int CountGarrison(Settlement s)
        {
            MobileParty mp = GetGarrison(s);
            try { return mp != null ? mp.MemberRoster.TotalManCount : 0; } catch { return 0; }
        }

        // ══════════════════════ 建立 / 撤销 ══════════════════════

        /// <summary>确保这座村有驻军部队（幂等）。返回部队（失败为 null）。</summary>
        public static MobileParty EnsureGarrison(Settlement s)
        {
            try
            {
                if (!ShouldHavePlainGarrison(s)) return null;

                MobileParty exist = GetGarrison(s);
                if (exist != null) return exist;

                Clan ownerClan = Clan.PlayerClan;
                Hero owner = Hero.MainHero;
                if (ownerClan == null || ownerClan.Leader == null || owner == null)
                {
                    MeritDebug.Log(LogTag, "无法建驻军：玩家家族/主角为空");
                    return null;
                }

                MobileParty party = CustomPartyComponent.CreateCustomPartyWithTroopRoster(
                    s.GatePosition,
                    0f,
                    s,
                    new TextObject(GarrisonDisplayName),
                    ownerClan,
                    TroopRoster.CreateDummyTroopRoster(),
                    TroopRoster.CreateDummyTroopRoster(),
                    owner);

                if (party == null)
                {
                    MeritModSubModule.LogError("VillageGarrisonService.EnsureGarrison：CreateCustomParty 返回 null",
                        new InvalidOperationException("CustomPartyComponent.CreateCustomPartyWithTroopRoster returned null"));
                    return null;
                }

                // 原地不动四步（与荣军院/骑士领驻军同款，逐项独立 try）
                try { party.Ai.DisableAi(); } catch (Exception e) { MeritDebug.Log(LogTag, "禁用AI失败：" + e.Message); }
                try { party.Aggressiveness = 0f; } catch { }
                try { party.DesiredAiNavigationType = MobileParty.NavigationType.None; } catch { }
                try { EnterSettlementAction.ApplyForParty(party, s); } catch (Exception e) { MeritDebug.Log(LogTag, "驻军进村失败：" + e.Message); }

                MeritDebug.LogPermanent(LogTag, string.Format(
                    "[村庄驻军] 已建立：{0}｜编制上限 {1}｜部队 {2}",
                    SafeName(s), PlainVillageGarrisonLimit, party.StringId));
                return party;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("村庄驻军：建立驻军异常（" + SafeName(s) + "）", ex);
                return null;
            }
        }

        /// <summary>撤掉这座村的普通驻军（转成荣军院/骑士领、或不再是玩家的村时调用）。</summary>
        public static bool RemoveGarrison(Settlement s, string reason)
        {
            try
            {
                MobileParty mp = GetGarrison(s);
                if (mp == null) return false;
                DestroyPartyAction.Apply(null, mp);
                MeritDebug.LogPermanent(LogTag, string.Format(
                    "[村庄驻军] 已撤销：{0}（原因：{1}）", SafeName(s), reason ?? "?"));
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("村庄驻军：撤销驻军异常（" + SafeName(s) + "）", ex);
                return false;
            }
        }

        // ══════════════════════ 每日维护 ══════════════════════

        /// <summary>
        /// 每天一次：给该有的村补驻军、把人数补到 50；不该有的村撤掉。日志只在**数量变化/建撤**时打。
        /// 由 `MeritCampaignBehavior.OnDailyTick` 调。
        /// </summary>
        public static void DailyTick()
        {
            try
            {
                int ensured = 0, filled = 0, removed = 0;

                for (int i = 0; i < Settlement.All.Count; i++)
                {
                    Settlement s = Settlement.All[i];
                    if (s == null || s.Village == null) continue;

                    bool should = ShouldHavePlainGarrison(s);

                    if (!should)
                    {
                        // 只在"有我们的驻军却已经不该有"时撤（别误撤荣军院/骑士领的部队）
                        MobileParty stale = GetGarrison(s);
                        if (stale != null && stale.IsCustomParty && ReferenceEquals(stale.HomeSettlement, s))
                        {
                            DestroyPartyAction.Apply(null, stale);
                            removed++;
                            MeritDebug.LogPermanent(LogTag, string.Format(
                                "[村庄驻军] 已撤销：{0}（该村已是荣军院/骑士领，或不再是你的村）", SafeName(s)));
                        }
                        continue;
                    }

                    MobileParty mp = EnsureGarrison(s);
                    if (mp == null) continue;
                    if (CountGarrison(s) <= 0) ensured++;

                    int add = FillToLimit(mp);
                    if (add > 0) filled++;
                }

                if (ensured > 0 || filled > 0 || removed > 0)
                {
                    MeritDebug.Log(LogTag, string.Format(
                        "[村庄驻军] 每日维护：新建 {0} 支｜补员 {1} 支｜撤销 {2} 支｜编制 {3}",
                        ensured, filled, removed, PlainVillageGarrisonLimit));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VillageGarrisonService.DailyTick异常", ex);
            }
        }

        /// <summary>把驻军补到编制上限（本地文化基础兵）。返回补了多少人（0 = 没补）。</summary>
        private static int FillToLimit(MobileParty mp)
        {
            try
            {
                Settlement home = mp != null ? mp.HomeSettlement : null;
                if (home == null) return 0;

                int have = mp.MemberRoster.TotalManCount;
                int need = PlainVillageGarrisonLimit - have;
                if (need <= 0) return 0;

                CharacterObject troop = null;
                try { troop = home.Culture != null ? home.Culture.BasicTroop : null; } catch { }
                if (troop == null)
                {
                    MeritDebug.Log(LogTag, "补员跳过：取不到本地文化基础兵（" + SafeName(home) + "）");
                    return 0;
                }

                mp.MemberRoster.AddToCounts(troop, need);
                MeritDebug.Log(LogTag, string.Format("[村庄驻军] {0} 补员 {1} 人（{2} → {3}）",
                    SafeName(home), need, have, have + need));
                return need;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("村庄驻军：补员异常", ex);
                return 0;
            }
        }

        private static string SafeName(Settlement s)
        {
            try { if (s != null && s.Name != null) return s.Name.ToString(); } catch { }
            return "（无名）";
        }
    }
}
