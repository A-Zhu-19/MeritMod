using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using M = MeritMod.Core.MeritDataManager;

namespace MeritMod.Core.Formations
{
    internal sealed class FormationPartyContext
    {
        public MobileParty Party;
        public string Key;
        public Hero Leader;
        public string DisplayName;
        public bool IsPlayerMain;
        public bool IsSquireParty;
        public SquireInfo Squire;
    }

    /// <summary>编制队伍范围与安全时机：主队、侍从独立部队、玩家家族分队；不含驻军/商队/任务专用队伍。</summary>
    internal static class FormationParties
    {
        public const string MainKeyFallback = "player_party";

        public static string MainKey
        {
            get
            {
                try { if (!string.IsNullOrEmpty(M.PlayerPartyLocation)) return M.PlayerPartyLocation; } catch { }
                return MainKeyFallback;
            }
        }

        public static string KeyOf(MobileParty party)
        {
            try
            {
                if (party == null || party.Party == null || !party.IsActive || party.IsDisbanding) return null;
                if (party == MobileParty.MainParty) return MainKey;
                var h = party.LeaderHero;
                if (h == null || h == Hero.MainHero || h.Clan != Clan.PlayerClan || h.PartyBelongedTo != party) return null;
                if (party.IsCurrentlyUsedByAQuest) return null;
                bool squire = SquireManager.IsSquire(h);
                if (!party.IsLordParty && !squire) return null;
                if (!M.IsPlayerClanLedParty(party)) return null;
                string loc = M.ResolvePartyLocationId(party.Party);
                return loc != null && loc == M.GetClanPartyLocationId(h) ? loc : null;
            }
            catch { return null; }
        }

        public static FormationPartyContext Resolve(MobileParty party)
        {
            try
            {
                string key = KeyOf(party);
                if (string.IsNullOrEmpty(key)) return null;
                Hero h = party.LeaderHero;
                var ctx = new FormationPartyContext
                {
                    Party = party, Key = key, Leader = h, IsPlayerMain = party == MobileParty.MainParty,
                };
                if (ctx.IsPlayerMain)
                {
                    ctx.DisplayName = "主队";
                    ctx.Leader = Hero.MainHero;
                }
                else
                {
                    try { ctx.Squire = SquireManager.GetSquireByHero(h); } catch { }
                    ctx.IsSquireParty = ctx.Squire != null || (h != null && SquireManager.IsSquire(h));
                    string name = h != null && h.Name != null ? h.Name.ToString() : party.Name.ToString();
                    ctx.DisplayName = ctx.IsSquireParty ? "侍从 · " + name : "家族 · " + name;
                }
                return ctx;
            }
            catch { return null; }
        }

        public static List<FormationPartyContext> All()
        {
            var result = new List<FormationPartyContext>();
            try
            {
                var seen = new HashSet<MobileParty>();
                Action<MobileParty> add = delegate(MobileParty mp)
                {
                    if (mp == null || !seen.Add(mp)) return;
                    var ctx = Resolve(mp);
                    if (ctx != null) result.Add(ctx);
                };
                add(MobileParty.MainParty);
                if (Clan.PlayerClan != null && Clan.PlayerClan.Heroes != null)
                    foreach (var h in Clan.PlayerClan.Heroes) if (h != null) add(h.PartyBelongedTo);
                var squires = SquireManager.GetAllSquireHeroes();
                if (squires != null) foreach (var h in squires) if (h != null) add(h.PartyBelongedTo);
            }
            catch (Exception ex)
            {
                try { MeritModSubModule.LogError("FormationParties.All异常", ex); } catch { }
            }
            return result;
        }

        public static FormationPartyContext FindByKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            foreach (var c in All()) if (c.Key == key) return c;
            return null;
        }

        public static bool IsMapIdle()
        {
            try
            {
                var map = GameStateManager.Current != null ? GameStateManager.Current.ActiveState as MapState : null;
                return map != null && !map.AtMenu && Mission.Current == null && Campaign.Current != null
                    && !Campaign.Current.SaveHandler.IsSaving && MobileParty.MainParty != null
                    && MobileParty.MainParty.MapEvent == null && !TroopFreezeGuard.IsFrozen
                    && !PartyScreenSession.IsOpen && M.CurrentBattle == null && !RosterChangeTracker.HasPendingLoss;
            }
            catch { return false; }
        }

        public static bool IsPartySafe(FormationPartyContext ctx)
        {
            try
            {
                var mp = ctx != null ? ctx.Party : null;
                if (mp == null || !mp.IsActive || mp.IsDisbanding || mp.MemberRoster == null) return false;
                if (mp.LeaderHero == null || !mp.LeaderHero.IsAlive) return false;
                if (mp.MapEvent != null || mp.SiegeEvent != null || mp.IsPartyTradeActive) return false;
                if (mp.IsCurrentlyUsedByAQuest) return false;
                if (M.Veterans == null) return false;
                return true;
            }
            catch { return false; }
        }

        public static bool SafeForFormationWrite(FormationPartyContext ctx)
        {
            return IsMapIdle() && IsPartySafe(ctx);
        }
    }
}
