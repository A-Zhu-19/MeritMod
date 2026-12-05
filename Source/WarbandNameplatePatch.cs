using System;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using HarmonyLib;
using SandBox.ViewModelCollection;
using SandBox.ViewModelCollection.Nameplate;
using TaleWorlds.CampaignSystem.Party;

namespace MeritMod.Core
{
    /// <summary>
    /// 战团大地图名牌补丁（v1.3 / v1.4 / v1.5 签名一致，延迟到 OnGameStart 挂载）：
    /// - 战团队长显示军团样式旗帜框、战团番号与全团健康总兵力；
    /// - 战团队员复刻原生军团附着成员机制（_isInArmyBind=true, _isVisibleOnMapBind=false），
    ///   大地图仅保留 3D 部队与三角形队列，隐藏零散人数牌；
    /// - 退出战团、队长离队或加入原生军团时恢复原生显示。
    /// </summary>
    public static class WarbandNameplatePatch
    {
        private static bool _applied;

        public static void Apply(Harmony harmony)
        {
            if (_applied || harmony == null) return;
            try
            {
                var t = typeof(PartyNameplateVM);
                var mDyn = AccessTools.Method(t, "RefreshDynamicProperties");
                var mBind = AccessTools.Method(t, "RefreshBinding");
                if (mDyn != null)
                {
                    harmony.Patch(mDyn, postfix: new HarmonyMethod(
                        AccessTools.Method(typeof(WarbandNameplatePatch), nameof(RefreshDynamicPropertiesPostfix))));
                }
                if (mBind != null)
                {
                    harmony.Patch(mBind, postfix: new HarmonyMethod(
                        AccessTools.Method(typeof(WarbandNameplatePatch), nameof(RefreshBindingPostfix))));
                }
                _applied = true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("WarbandNameplatePatch.Apply异常", ex);
            }
        }

        private sealed class TagState
        {
            public bool WasWarbandLeader;
            public bool WasWarbandMember;
        }

        private static readonly ConditionalWeakTable<PartyNameplateVM, TagState> _states
            = new ConditionalWeakTable<PartyNameplateVM, TagState>();
        private static readonly Regex _warbandTagRx = new Regex(@"(?: \[\d+队\])+$", RegexOptions.Compiled);

        private static readonly AccessTools.FieldRef<PartyNameplateVM, bool> IsArmyBindRef =
            AccessTools.FieldRefAccess<PartyNameplateVM, bool>("_isArmyBind");
        private static readonly AccessTools.FieldRef<PartyNameplateVM, bool> IsInArmyBindRef =
            AccessTools.FieldRefAccess<PartyNameplateVM, bool>("_isInArmyBind");
        private static readonly AccessTools.FieldRef<PartyNameplateVM, bool> IsVisibleOnMapBindRef =
            AccessTools.FieldRefAccess<PartyNameplateVM, bool>("_isVisibleOnMapBind");
        private static readonly AccessTools.FieldRef<PartyNameplateVM, string> CountBindRef =
            AccessTools.FieldRefAccess<PartyNameplateVM, string>("_countBind");
        private static readonly AccessTools.FieldRef<PartyNameplateVM, string> FullNameBindRef =
            AccessTools.FieldRefAccess<PartyNameplateVM, string>("_fullNameBind");
        private static readonly AccessTools.FieldRef<PartyNameplateVM, string> ExtraInfoBindRef =
            AccessTools.FieldRefAccess<PartyNameplateVM, string>("_extraInfoTextBind");
        private static readonly AccessTools.FieldRef<PartyNameplateVM, string> FactionColorBindRef =
            AccessTools.FieldRefAccess<PartyNameplateVM, string>("_factionColorBind");

        private static string StripTag(string extra)
        {
            if (string.IsNullOrEmpty(extra)) return "";
            return _warbandTagRx.Replace(extra, "");
        }

        public static void RefreshDynamicPropertiesPostfix(PartyNameplateVM __instance, bool forceUpdate)
        {
            try
            {
                if (__instance == null) return;
                MobileParty party = __instance.Party;
                if (party == null) return;

                var st = _states.GetOrCreateValue(__instance);
                if (party.Army != null)
                {
                    if (st.WasWarbandLeader)
                    {
                        st.WasWarbandLeader = false;
                        int armyHealthy = SandBoxUIHelper.GetPartyHealthyCount(party);
                        CountBindRef(__instance) = party.IsInfoHidden ? "?" : armyHealthy.ToString();
                        ExtraInfoBindRef(__instance) = StripTag(ExtraInfoBindRef(__instance));
                    }
                    if (st.WasWarbandMember)
                    {
                        st.WasWarbandMember = false;
                    }
                    return;
                }

                string leaderId = party.LeaderHero != null ? party.LeaderHero.StringId : null;
                WarbandManager.WarbandNameplateSnapshot snap = null;
                bool hasSnap = !string.IsNullOrEmpty(leaderId)
                    && WarbandManager.TryGetNameplateSnapshot(leaderId, out snap);

                if (hasSnap && snap.IsLeader)
                {
                    st.WasWarbandLeader = true;
                    st.WasWarbandMember = false;
                    IsInArmyBindRef(__instance) = false;
                    IsArmyBindRef(__instance) = true;
                    if (!string.IsNullOrEmpty(PartyNameplateVM.PositiveArmyIndicator))
                        FactionColorBindRef(__instance) = PartyNameplateVM.PositiveArmyIndicator;

                    CountBindRef(__instance) = party.IsInfoHidden ? "?" : snap.HealthyTotal.ToString();
                    FullNameBindRef(__instance) = snap.WarbandName;

                    string cleanExtra = StripTag(ExtraInfoBindRef(__instance));
                    ExtraInfoBindRef(__instance) = snap.ActiveParties > 1
                        ? (cleanExtra + string.Format(" [{0}队]", snap.ActiveParties))
                        : cleanExtra;
                }
                else if (hasSnap && !snap.IsLeader)
                {
                    // 战团队员：复刻原生军团附着成员隐藏零散数字牌
                    st.WasWarbandMember = true;
                    if (st.WasWarbandLeader)
                    {
                        st.WasWarbandLeader = false;
                        IsArmyBindRef(__instance) = false;
                        ExtraInfoBindRef(__instance) = StripTag(ExtraInfoBindRef(__instance));
                    }
                    IsInArmyBindRef(__instance) = true;
                    IsVisibleOnMapBindRef(__instance) = false;
                }
                else
                {
                    if (st.WasWarbandLeader)
                    {
                        st.WasWarbandLeader = false;
                        IsArmyBindRef(__instance) = false;
                        if (!string.IsNullOrEmpty(PartyNameplateVM.PositiveIndicator))
                            FactionColorBindRef(__instance) = PartyNameplateVM.PositiveIndicator;
                        int selfHealthy = SandBoxUIHelper.GetPartyHealthyCount(party);
                        CountBindRef(__instance) = party.IsInfoHidden ? "?" : selfHealthy.ToString();
                        FullNameBindRef(__instance) = party.LeaderHero != null && party.LeaderHero.Name != null
                            ? party.LeaderHero.Name.ToString()
                            : (party.Name != null ? party.Name.ToString() : "");
                        ExtraInfoBindRef(__instance) = StripTag(ExtraInfoBindRef(__instance));
                    }
                    if (st.WasWarbandMember)
                    {
                        st.WasWarbandMember = false;
                        IsInArmyBindRef(__instance) = false;
                        __instance.DetermineIsVisibleOnMap();
                    }
                }
            }
            catch { }
        }

        public static void RefreshBindingPostfix(PartyNameplateVM __instance)
        {
            try
            {
                if (__instance == null) return;
                MobileParty party = __instance.Party;
                if (party == null) return;

                var st = _states.GetOrCreateValue(__instance);
                if (party.Army != null)
                {
                    if (st.WasWarbandLeader)
                    {
                        st.WasWarbandLeader = false;
                        int armyHealthy = SandBoxUIHelper.GetPartyHealthyCount(party);
                        string cntStr = party.IsInfoHidden ? "?" : armyHealthy.ToString();
                        string cleanExtra = StripTag(__instance.ExtraInfoText);
                        CountBindRef(__instance) = cntStr;
                        ExtraInfoBindRef(__instance) = StripTag(ExtraInfoBindRef(__instance));
                        __instance.Count = cntStr;
                        __instance.ExtraInfoText = cleanExtra;
                    }
                    if (st.WasWarbandMember)
                    {
                        st.WasWarbandMember = false;
                    }
                    return;
                }

                string leaderId = party.LeaderHero != null ? party.LeaderHero.StringId : null;
                WarbandManager.WarbandNameplateSnapshot snap = null;
                bool hasSnap = !string.IsNullOrEmpty(leaderId)
                    && WarbandManager.TryGetNameplateSnapshot(leaderId, out snap);

                if (hasSnap && snap.IsLeader)
                {
                    st.WasWarbandLeader = true;
                    st.WasWarbandMember = false;
                    IsInArmyBindRef(__instance) = false;
                    __instance.IsInArmy = false;
                    __instance.IsArmy = true;
                    __instance.Count = party.IsInfoHidden ? "?" : snap.HealthyTotal.ToString();
                    __instance.FullName = snap.WarbandName;
                    string cleanExtra = StripTag(__instance.ExtraInfoText);
                    __instance.ExtraInfoText = snap.ActiveParties > 1
                        ? (cleanExtra + string.Format(" [{0}队]", snap.ActiveParties))
                        : cleanExtra;
                }
                else if (hasSnap && !snap.IsLeader)
                {
                    st.WasWarbandMember = true;
                    if (st.WasWarbandLeader)
                    {
                        st.WasWarbandLeader = false;
                        IsArmyBindRef(__instance) = false;
                        __instance.IsArmy = false;
                        ExtraInfoBindRef(__instance) = StripTag(ExtraInfoBindRef(__instance));
                        __instance.ExtraInfoText = StripTag(__instance.ExtraInfoText);
                    }
                    IsInArmyBindRef(__instance) = true;
                    IsVisibleOnMapBindRef(__instance) = false;
                    __instance.IsInArmy = true;
                    __instance.IsVisibleOnMap = false;
                }
                else
                {
                    if (st.WasWarbandLeader)
                    {
                        st.WasWarbandLeader = false;
                        int selfHealthy = SandBoxUIHelper.GetPartyHealthyCount(party);
                        string cntStr = party.IsInfoHidden ? "?" : selfHealthy.ToString();
                        string origName = party.LeaderHero != null && party.LeaderHero.Name != null
                            ? party.LeaderHero.Name.ToString()
                            : (party.Name != null ? party.Name.ToString() : "");
                        string cleanExtra = StripTag(__instance.ExtraInfoText);
                        IsArmyBindRef(__instance) = false;
                        CountBindRef(__instance) = cntStr;
                        FullNameBindRef(__instance) = origName;
                        ExtraInfoBindRef(__instance) = StripTag(ExtraInfoBindRef(__instance));
                        __instance.IsArmy = false;
                        __instance.Count = cntStr;
                        __instance.FullName = origName;
                        __instance.ExtraInfoText = cleanExtra;
                    }
                    if (st.WasWarbandMember)
                    {
                        st.WasWarbandMember = false;
                        IsInArmyBindRef(__instance) = false;
                        __instance.IsInArmy = false;
                        __instance.DetermineIsVisibleOnMap();
                        __instance.IsVisibleOnMap = IsVisibleOnMapBindRef(__instance);
                    }
                }
            }
            catch { }
        }
    }
}
