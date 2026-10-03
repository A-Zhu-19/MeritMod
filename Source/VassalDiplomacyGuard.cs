using System;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 【附庸外交与生存守卫】—— 2026-10-03 维护者反馈那一串问题的机制层兜底：
    ///
    /// 「在没有王国的情况下分封会导致家族没有归属，然后转头就加入其他帝国了，而且如果没有加入其他帝国
    ///   就有可能失踪覆灭，我们该怎么样让他们作为友方，而不是中立，我现在甚至可以和他们战斗。」
    ///
    /// ⚠️⚠️ **先说清一个原生硬事实（决定了本类为什么只能这么做）**：
    ///   骑砍 2 里「友方」只有一种实现 —— **同一个 `Kingdom`**。而 `FactionManager` 只提供
    ///   `DeclareWar` / `SetNeutral` / `IsAtWarAgainstFaction` / `IsNeutralWithFaction`，**没有 `SetAlly`**；
    ///   `Clan.MapFaction` 的实现是 `Kingdom ?? this`（反编译 `Clan.cs:339`）
    ///   ⇒ **玩家没有王国时，玩家家族与附庸家族是两个各自独立的 map faction，原生不可能让它们"友方"**。
    ///   ⇒ 所以「作为友方」在本 mod 里落成**四件能被验证的事**：
    ///     ① 不许加入别国（`ChangeKingdomAction` 的三个入口全拦）；
    ///     ② 永远不与你交战（每日巡检强制 `SetNeutral`）；
    ///     ③ **你不能对他们发起遭遇/战斗**（拦 `EncounterManager.StartPartyEncounter`）；
    ///     ④ **他们不会因领袖阵亡而覆灭**（拦 `DestroyClanAction`）。
    ///   ⭐ 玩家**有自己的王国**时一切照原生（分封时就把他们并入你的王国 ⇒ 原生的友军/外交全自动生效）。
    /// </summary>
    public static class VassalDiplomacyGuard
    {
        public const string LogTag = "附庸外交";

        private static bool _applied = false;

        public static void Apply(Harmony harmony)
        {
            if (_applied) return;
            _applied = true;
            int hooked = 0;
            try
            {
                // ══════ ① 「加入其它王国」的三个总入口（反编译 `ChangeKingdomAction.cs:164/169/195`）══════
                hooked += PatchPrefix(harmony, typeof(ChangeKingdomAction), "ApplyByJoinToKingdom",
                    new Type[] { typeof(Clan), typeof(Kingdom), typeof(CampaignTime), typeof(bool) },
                    nameof(BlockJoinKingdomPrefix));

                hooked += PatchPrefix(harmony, typeof(ChangeKingdomAction), "ApplyByJoinToKingdomByDefection",
                    new Type[] { typeof(Clan), typeof(Kingdom), typeof(Kingdom), typeof(CampaignTime), typeof(bool) },
                    nameof(BlockJoinKingdomPrefix));

                hooked += PatchPrefix(harmony, typeof(ChangeKingdomAction), "ApplyByJoinFactionAsMercenary",
                    new Type[] { typeof(Clan), typeof(Kingdom), typeof(CampaignTime), typeof(int), typeof(bool) },
                    nameof(BlockJoinKingdomPrefix));

                // ══════ ② 玩家 ↔ 附庸 的遭遇（一切战斗的必经之路，反编译 `EncounterManager.cs:56`）══════
                hooked += PatchPrefix(harmony, typeof(EncounterManager), "StartPartyEncounter",
                    new Type[] { typeof(PartyBase), typeof(PartyBase) },
                    nameof(BlockEncounterPrefix));

                // ══════ ③ 附庸家族不允许被销毁（反编译 `DestroyClanAction.cs:73/83`）══════
                hooked += PatchPrefix(harmony, typeof(DestroyClanAction), "Apply",
                    new Type[] { typeof(Clan) }, nameof(BlockDestroyClanPrefix));

                hooked += PatchPrefix(harmony, typeof(DestroyClanAction), "ApplyByClanLeaderDeath",
                    new Type[] { typeof(Clan) }, nameof(BlockDestroyClanPrefix));

                MeritDebug.Log(LogTag, string.Format(
                    "附庸外交守卫已注册（{0} 处）：拦加入他国 3 / 拦玩家遭遇 1 / 拦家族销毁 2", hooked));
            }
            catch (Exception ex) { MeritModSubModule.LogError("VassalDiplomacyGuard注册失败", ex); }
        }

        private static int PatchPrefix(Harmony harmony, Type type, string methodName, Type[] args, string prefixName)
        {
            try
            {
                var mi = AccessTools.Method(type, methodName, args);
                if (mi == null) return 0;
                harmony.Patch(mi, prefix: new HarmonyMethod(typeof(VassalDiplomacyGuard), prefixName));
                return 1;
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, string.Format("挂 {0}.{1} 失败: {2}", type.Name, methodName, ex.Message));
                return 0;
            }
        }

        // ══════════════════════ 判据（唯一出口）══════════════════════

        /// <summary>这个家族是不是**有效附庸家族**（唯一判据，三处拦截共用）</summary>
        private static bool IsActiveVassalClan(Clan clan)
        {
            try
            {
                if (clan == null) return false;
                if (clan == Clan.PlayerClan) return false;          // 玩家自己的家族不算
                if (!VassalClanManager.IsVassalClan(clan)) return false;
                VassalClanRecord rec = VassalClanManager.FindByClanId(clan.StringId);
                return rec != null && rec.IsActive;
            }
            catch { return false; }
        }

        private static string VassalLogName(Clan clan)
        {
            try
            {
                VassalClanRecord rec = VassalClanManager.FindByClanId(clan.StringId);
                if (rec != null && !string.IsNullOrEmpty(rec.ClanNameSnapshot)) return rec.ClanNameSnapshot;
                if (clan.Name != null) return clan.Name.ToString();
            }
            catch { }
            return "附庸家族";
        }

        // ══════════════════════ ① 拦「加入其它王国」══════════════════════

        /// <summary>
        /// Prefix（三个「加入王国」入口共用，首个参数都是 `Clan clan`）。
        /// ⚠️ 返回 false = 跳过原生 ⇒ 附庸家族**永远不会**加入别的王国。
        /// ⚠️ 我们自己在分封/巡检里给附庸设王国是**直接赋 `Clan.Kingdom`**，不走这三个动作，所以不受影响。
        /// </summary>
        private static bool BlockJoinKingdomPrefix(Clan clan)
        {
            try
            {
                if (!IsActiveVassalClan(clan)) return true;
                MeritDebug.Log(LogTag, string.Format(
                    "[附庸外交] 拦下「加入王国」：{0} 是你的附庸，不允许投靠其他王国（原生动作已跳过）", VassalLogName(clan)));
                return false;
            }
            catch { return true; }
        }

        // ══════════════════════ ② 拦「玩家 ↔ 附庸」遭遇 ══════════════════════

        /// <summary>
        /// Prefix：遭遇双方只要一方是玩家主队、另一方属于附庸家族 ⇒ 拒绝（维护者：「我现在甚至可以和他们战斗」）。
        /// ⚠️ 只拦"与附庸"的遭遇，**其它遭遇一律放行**（别的战斗不受影响）。
        /// ⚠️ 失败绝不静默：拦下时写明是谁，并在屏幕上给一条提示。
        /// </summary>
        private static bool BlockEncounterPrefix(PartyBase attackerParty, PartyBase defenderParty)
        {
            try
            {
                if (attackerParty == null || defenderParty == null) return true;

                bool attackerIsPlayer = attackerParty == PartyBase.MainParty;
                bool defenderIsPlayer = defenderParty == PartyBase.MainParty;
                if (!attackerIsPlayer && !defenderIsPlayer) return true;      // 与我们无关的遭遇，放行

                PartyBase other = attackerIsPlayer ? defenderParty : attackerParty;
                Clan otherClan = ResolvePartyClan(other);
                if (!IsActiveVassalClan(otherClan)) return true;              // 不是附庸 ⇒ 放行

                string name = VassalLogName(otherClan);
                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                    "「{0}」是你的附庸家族，不能对他动武。", name)));
                MeritDebug.Log(LogTag, string.Format(
                    "[附庸外交] 拦下与附庸「{0}」的遭遇 —— 他不是你的敌人", name));
                return false;
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "遭遇拦截异常（已放行）: " + ex.Message);
                return true;
            }
        }

        /// <summary>取一支部队所属的家族（`Clan.MapFaction` 在无王国时就是它自己；有王国时退回领袖家族）</summary>
        private static Clan ResolvePartyClan(PartyBase party)
        {
            try
            {
                Clan c = party.MapFaction as Clan;
                if (c != null) return c;
            }
            catch { }
            try
            {
                Hero leader = party.LeaderHero;
                if (leader != null) return leader.Clan;
            }
            catch { }
            return null;
        }

        // ══════════════════════ ③ 拦「附庸家族被销毁」══════════════════════

        /// <summary>
        /// Prefix：附庸家族**不允许被销毁**（维护者：「如果没有加入其他帝国就有可能失踪覆灭」）。
        /// ⚠️ 最常见的触发是**家族领袖阵亡**（`KillCharacterAction:137 ⇒ DestroyClanAction.ApplyByClanLeaderDeath`）
        ///   ⇒ 拦下后家族与骑士领仍在、记录不脏，玩家还能在面板上看到他/收回封地。
        /// ⚠️ 副作用（如实写在这里）：领袖已死时家族会处于**无领袖**状态 ——
        ///   `Clan.Gold => Leader?.Gold ?? 0` ⇒ 金库读作 0（我们的代码本来就 null-safe）。
        ///   真要"传承"（自动选新领袖）是另一件事，需要维护者另外拍板，本类不做。
        /// </summary>
        private static bool BlockDestroyClanPrefix(Clan destroyedClan)
        {
            try
            {
                if (!IsActiveVassalClan(destroyedClan)) return true;
                MeritDebug.Log(LogTag, string.Format(
                    "[附庸外交] 拦下家族销毁：{0} 是你的附庸，家族与骑士领予以保留（原生销毁动作已跳过）",
                    VassalLogName(destroyedClan)));
                return false;
            }
            catch { return true; }
        }

        // ══════════════════════ ④ 每日巡检（纠偏 + 量具）══════════════════════

        /// <summary>
        /// 每日巡检（由 `VassalEstateDailyService` 的日结算调用）：
        /// · ① 若某个附庸与玩家家族**处于交战状态** ⇒ 强制 `SetNeutral`（"附庸不打宗主"）；
        /// · ② 若某个附庸**挂在了非玩家的王国**上（旧档遗留 / 我们上线之前跑掉的）⇒ 拉回来
        ///   （玩家有王国 ⇒ 并回玩家王国；玩家无王国 ⇒ 脱离王国回归独立）。
        /// ⚠️ 只在**真的纠偏**时打日志（每日巡检不能刷屏）。
        /// </summary>
        public static void DailyGuard()
        {
            try
            {
                Clan pc = Clan.PlayerClan;
                if (pc == null) return;

                int neutralFixed = 0, kingdomFixed = 0;
                foreach (VassalClanRecord rec in VassalClanManager.Vassals)
                {
                    if (rec == null || !rec.IsActive) continue;
                    Clan clan = VassalClanManager.ResolveClan(rec.ClanId);
                    if (clan == null) continue;

                    // ① 不允许交战
                    try
                    {
                        if (FactionManager.IsAtWarAgainstFaction(pc, clan))
                        {
                            FactionManager.SetNeutral(pc, clan);
                            neutralFixed++;
                            MeritDebug.Log(LogTag, string.Format(
                                "[附庸外交] {0} 与你处于交战状态 ⇒ 已恢复中立（附庸不打宗主）", rec.ClanNameSnapshot));
                        }
                    }
                    catch { }

                    // ② 王国归属纠偏
                    try
                    {
                        Kingdom expected = pc.Kingdom;                 // ⚠️ 玩家没王国时就是 null
                        if (clan.Kingdom != expected)
                        {
                            string before = clan.Kingdom != null && clan.Kingdom.Name != null
                                ? clan.Kingdom.Name.ToString() : "无王国";
                            clan.Kingdom = expected;                    // 直接赋 setter（不走被我们拦掉的 ChangeKingdomAction）
                            kingdomFixed++;
                            MeritDebug.Log(LogTag, string.Format(
                                "[附庸外交] {0} 的归属由「{1}」纠正为「{2}」",
                                rec.ClanNameSnapshot, before,
                                expected != null && expected.Name != null ? expected.Name.ToString() : "独立（玩家暂无王国）"));
                        }
                    }
                    catch { }
                }

                if (neutralFixed > 0 || kingdomFixed > 0)
                {
                    MeritDebug.Log(LogTag, string.Format(
                        "[附庸外交] 每日巡检：纠正交战 {0} 起｜纠正归属 {1} 起", neutralFixed, kingdomFixed));
                }
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "每日巡检异常: " + ex.Message); }
        }
    }
}
