using System;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem.Party.PartyComponents;

namespace MeritMod.Core
{
    /// <summary>
    /// 【**仅用于迁移清理**，不再常驻】
    ///
    /// 第一版模块 H 用原生 `GarrisonPartyComponent` 把驻军挂在村庄上，并在它的
    /// `OnInitialize` / `OnFinalize` 上打补丁拦住那两行 `Settlement.Town`（村庄恒为 null）——
    /// 那套做法已被证伪并废弃（`IsGarrison == true` 会让原生到处裸访问 `CurrentSettlement.Town`，
    /// 详见 `MeritHallGarrisonService` 顶部注释；三次 `0xC0000005` 就是它）。
    ///
    /// 但**旧存档里可能还留着那种部队**，而销毁它们（`DestroyPartyAction` → `RemoveParty()`
    /// → `PartyComponent.Finish()` → `OnFinalize()`）同样会走到 `Settlement.Town.GarrisonPartyComponent = null`
    /// ⇒ 清理过程中还会 NRE。
    /// ⇒ 所以本补丁保留，但改成**只在清理旧部队的那一小段时间里挂上，清完立刻卸掉**，
    ///   **平时绝不常驻**（常驻既有风险又没必要）。
    ///
    /// ⚠️ 新的荣军院驻军（`CustomPartyComponent`）**完全不需要这个补丁**。
    /// </summary>
    internal static class MeritGarrisonPatch
    {
        private static bool _installed;

        /// <summary>临时挂载（幂等）。返回是否处于「已挂载」状态。</summary>
        public static bool InstallTemporary()
        {
            if (_installed) return true;
            try
            {
                Harmony harmony = MeritModSubModule.HarmonyInstance;
                if (harmony == null) return false;

                MethodInfo onInit = AccessTools.Method(typeof(GarrisonPartyComponent), "OnInitialize");
                MethodInfo onFinal = AccessTools.Method(typeof(GarrisonPartyComponent), "OnFinalize");
                if (onInit == null || onFinal == null) return false;

                harmony.Patch(onInit, prefix: new HarmonyMethod(
                    AccessTools.Method(typeof(MeritGarrisonPatch), "SkipTownInitializePrefix")));
                harmony.Patch(onFinal, prefix: new HarmonyMethod(
                    AccessTools.Method(typeof(MeritGarrisonPatch), "SkipTownFinalizePrefix")));

                _installed = true;
                MeritDebug.Log("荣军院", "旧驻军清理：临时补丁已挂载（仅用于放过村庄的 Town 赋值/清空）");
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritGarrisonPatch.InstallTemporary异常", ex);
                return false;
            }
        }

        /// <summary>临时卸载（幂等）—— 清理完必须调，别让补丁留在引擎方法上。</summary>
        public static void UninstallTemporary()
        {
            if (!_installed) return;
            try
            {
                Harmony harmony = MeritModSubModule.HarmonyInstance;
                if (harmony != null)
                {
                    // 精确卸载指定方法（不要整类/全局 Unpatch，避免误伤其它补丁）
                    MethodInfo onInit = AccessTools.Method(typeof(GarrisonPartyComponent), "OnInitialize");
                    MethodInfo onFinal = AccessTools.Method(typeof(GarrisonPartyComponent), "OnFinalize");
                    if (onInit != null) harmony.Unpatch(onInit, HarmonyPatchType.All, MeritModSubModule.ModUniqueId);
                    if (onFinal != null) harmony.Unpatch(onFinal, HarmonyPatchType.All, MeritModSubModule.ModUniqueId);
                }
                MeritDebug.Log("荣军院", "旧驻军清理：临时补丁已卸载");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritGarrisonPatch.UninstallTemporary异常", ex);
            }
            finally
            {
                _installed = false;
            }
        }

        /// <summary>村庄（无 Town）→ 跳过原生 `Settlement.Town.GarrisonPartyComponent = this`</summary>
        private static bool SkipTownInitializePrefix(GarrisonPartyComponent __instance)
        {
            try
            {
                if (__instance == null) return true;
                if (__instance.GetType() != typeof(GarrisonPartyComponent)) return true;   // 精确类型校验
                if (__instance.Settlement != null && __instance.Settlement.Town == null) return false;
            }
            catch { }
            return true;
        }

        /// <summary>村庄（无 Town）→ 跳过原生 `Settlement.Town.GarrisonPartyComponent = null`</summary>
        private static bool SkipTownFinalizePrefix(GarrisonPartyComponent __instance)
        {
            try
            {
                if (__instance == null) return true;
                if (__instance.GetType() != typeof(GarrisonPartyComponent)) return true;   // 精确类型校验
                if (__instance.Settlement != null && __instance.Settlement.Town == null) return false;
            }
            catch { }
            return true;
        }
    }
}
