using System;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;

namespace MeritMod.Core
{
    /// <summary>
    /// 【原生「独立家族 28 天倒计时」的两道闸门】
    ///
    /// 背景：附庸家族退出时，我们把 `Clan.Kingdom` 直接置空（见 `VassalClanManager.DetachFromKingdom`），
    ///   走的是 `LeaveKingdomInternal`，**不派发 `OnClanChangedKingdom`** ⇒ 正常情况下不会进那张倒计时表。
    /// 但旧存档 / 别的 mod / 原生自己的路径都可能让一个家族**早已**被踢出王国并记进了表里，
    ///   那时 `FactionDiscontinuationCampaignBehavior` 会在 28 天后 `DestroyClanAction.Apply`，
    ///   把**除领袖外所有活着的成员**按"失踪"抹掉 —— 正是 `VassalDiplomacyGuard` 拦下来要避免的那种「整族覆灭、成员已失踪」。
    ///
    /// 两道闸门（缺一不可）：
    ///   ① `CanClanBeDiscontinued` Postfix：已灭家族不再被**新**记进倒计时表；
    ///   ② `DailyTickClan` Prefix：已灭家族**即使早就在表里**也不再走到点销毁 ——
    ///      ⚠️ 这一道必须单独做，因为 `DailyTickClan` 不会再查一次 `CanClanBeDiscontinued`。
    ///
    /// 判据只用 `Clan.IsEliminated`（原生字段，我们已退出家族会置 true；活着的普通家族一律不受影响）。
    /// 签名在 v1.3 / v1.4 / v1.5 反编译里逐字一致 ⇒ 六版本共用一份，不需要 `#if`。
    /// </summary>
    [HarmonyPatch(typeof(FactionDiscontinuationCampaignBehavior), "CanClanBeDiscontinued")]
    internal static class FactionDiscontinuationBlockNewPatch
    {
        private static void Postfix(Clan clan, ref bool __result)
        {
            try
            {
                if (!__result || clan == null) return;
                if (clan.IsEliminated) __result = false;
            }
            catch { }
        }
    }

    /// <summary>② 到点销毁的闸门 —— 见上一条的说明（`DailyTickClan` 不重查新家族判据）。</summary>
    [HarmonyPatch(typeof(FactionDiscontinuationCampaignBehavior), "DailyTickClan")]
    internal static class FactionDiscontinuationBlockTickPatch
    {
        private static bool Prefix(Clan clan)
        {
            try
            {
                if (clan != null && clan.IsEliminated) return false;
            }
            catch { }
            return true;
        }
    }
}
