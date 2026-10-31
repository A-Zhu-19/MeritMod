using System;
using System.Collections.Generic;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Settlements;

namespace MeritMod.Core
{
    /// <summary>
    /// 附庸封地的「带队总督」：直接写 `Town.Governor`（public setter，会同步 `Hero.GovernorOf`），
    /// 绕过原生 `ChangeGovernorAction`（会把不在城的总督延迟传送）。
    /// ⚠️ 只限**自己封地**、只认**始祖本人**；原生每日改派由 `VassalGovernorDailySkipPatch` 跳过。
    /// ⚠️ 死亡/继承：按方案「不自动转给新族长」，只清旧总督 + 永久日志。
    /// </summary>
    public static class VassalGovernorService
    {
        public const string LogTag = "封臣总督";

        private static readonly HashSet<string> _loggedSkip = new HashSet<string>(StringComparer.Ordinal);
        private static readonly HashSet<string> _loggedNoLeader = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>把玩家所有附庸封地的总督重新核一遍（日常/读档/授予后）。</summary>
        public static void ReassertAll()
        {
            try
            {
                List<VassalClanRecord> vassals = VassalClanManager.PlayerVassals;
                if (vassals == null || vassals.Count == 0) return;
                for (int i = 0; i < vassals.Count; i++)
                {
                    VassalClanRecord rec = vassals[i];
                    if (rec == null || !rec.IsActive) continue;
                    List<Settlement> domains = SquireDomainGrantService.GetGrantedDomains(rec);
                    for (int j = 0; j < domains.Count; j++)
                    {
                        Settlement s = domains[j];
                        if (s == null) continue;
                        Hero governor = ResolveGovernor(rec);
                        if (governor == null)
                        {
                            ClearIfGovernorFrom(rec, s);
                            if (_loggedNoLeader.Add(rec.ClanId))
                                MeritDebug.LogPermanent(LogTag, "★不自动转移总督★ "
                                    + (rec.ClanNameSnapshot ?? rec.ClanId) + "：始祖已不在族长位/已阵亡，按约定不转给新族长");
                            continue;
                        }
                        SetForDomain(rec, s, governor);
                    }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("VassalGovernorService.ReassertAll异常", ex); }
        }

        /// <summary>授予/迁移后设一次（只认始祖本人；无资格则清）。</summary>
        public static void SetForDomain(VassalClanRecord rec, Settlement s)
        {
            try
            {
                if (rec == null || s == null) return;
                Hero governor = ResolveGovernor(rec);
                if (governor == null) { ClearIfGovernorFrom(rec, s); return; }
                SetForDomain(rec, s, governor);
            }
            catch (Exception ex) { MeritModSubModule.LogError("VassalGovernorService.SetForDomain异常", ex); }
        }

        private static void SetForDomain(VassalClanRecord rec, Settlement s, Hero governor)
        {
            try
            {
                if (rec == null || s == null || governor == null) return;
                if (!s.IsFortification) return;
                if (s.OwnerClan == null || s.OwnerClan.StringId != rec.ClanId) return;
                Town town = s.Town;
                if (town == null) return;
                if (town.Governor == governor) return;

                // 若他正挂着别处的总督，先清旧城，避免 Hero.GovernorOf 指旧城而旧城还挂着他
                if (governor.GovernorOf != null && governor.GovernorOf != town)
                {
                    try { governor.GovernorOf.Governor = null; } catch { }
                }
                town.Governor = governor;
                MeritDebug.Log(LogTag, string.Format("[封臣总督] {0} 就任「{1}」总督（带队；只限自己封地）",
                    SafeName(governor), SafeName(s)));
            }
            catch (Exception ex) { MeritModSubModule.LogError("VassalGovernorService.SetForDomain(rec,s,hero)异常", ex); }
        }

        /// <summary>撤封/失地/读档清理时：只有该城总督来自这个家族才清。</summary>
        public static void ClearIfGovernorFrom(VassalClanRecord rec, Settlement s)
        {
            try
            {
                if (rec == null || s == null) return;
                Town town = s.Town;
                if (town == null || town.Governor == null) return;
                Hero gov = town.Governor;
                if (gov.Clan == null || gov.Clan.StringId != rec.ClanId) return;
                town.Governor = null;
                MeritDebug.Log(LogTag, string.Format("[封臣总督] 清空「{0}」总督（{1}）", SafeName(s), SafeName(gov)));
            }
            catch (Exception ex) { MeritModSubModule.LogError("VassalGovernorService.ClearIfGovernorFrom异常", ex); }
        }

        /// <summary>只认始祖本人 + 仍是族长 + 活着（不自动转给新族长）。</summary>
        private static Hero ResolveGovernor(VassalClanRecord rec)
        {
            try
            {
                if (rec == null) return null;
                Hero founder = VassalClanManager.ResolveHero(rec.FounderHeroId);
                if (founder == null || !founder.IsAlive) return null;
                Clan clan = VassalClanManager.ResolveClan(rec.ClanId);
                if (clan == null || clan.Leader != founder) return null;
                return founder;
            }
            catch { return null; }
        }

        /// <summary>原生每日改派的 Prefix 判定：玩家附庸家族 ⇒ 自己 Reassert 并让原生跳过。</summary>
        public static bool HandleNativeUpdate(Clan clan)
        {
            try
            {
                if (clan == null) return false;
                VassalClanRecord rec = VassalClanManager.FindByClanId(clan.StringId);
                if (rec == null || !rec.IsActive || !VassalClanManager.IsPlayerSuzerain(rec)) return false;
                ReassertAll();
                if (_loggedSkip.Add(rec.ClanId))
                    MeritDebug.LogPermanent(LogTag, "跳过原生每日改派：" + (rec.ClanNameSnapshot ?? rec.ClanId));
                return true;
            }
            catch { return false; }
        }

        /// <summary>手动挂原生每日改派 Prefix（方法不存在就只报告，不让 PatchAll 整批失败）。</summary>
        public static void Apply(Harmony harmony)
        {
            try
            {
                if (harmony == null) return;
                var method = AccessTools.Method(typeof(ClanVariablesCampaignBehavior), "UpdateGovernorsOfClan",
                    new Type[] { typeof(Clan) });
                if (method == null)
                {
                    MeritDebug.LogPermanent(LogTag, "★补丁未挂★ 找不到 ClanVariablesCampaignBehavior.UpdateGovernorsOfClan(Clan) ⇒ 原生每日改派未跳过");
                    return;
                }
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(VassalGovernorService), nameof(SkipNativePrefix)));
                MeritDebug.LogPermanent(LogTag, "原生每日改派 Prefix 已挂（玩家附庸家族由本模组自己核总督）");
            }
            catch (Exception ex) { MeritModSubModule.LogError("VassalGovernorService.Apply异常", ex); }
        }

        private static bool SkipNativePrefix(Clan clan)
        {
            try { return !HandleNativeUpdate(clan); }
            catch { return true; }
        }

        private static string SafeName(Hero h)
        {
            try { return h != null && h.Name != null ? h.Name.ToString() : "（他）"; }
            catch { return "（他）"; }
        }

        private static string SafeName(Settlement s)
        {
            try { return s != null && s.Name != null ? s.Name.ToString() : "（未知据点）"; }
            catch { return "（未知据点）"; }
        }
    }
}
