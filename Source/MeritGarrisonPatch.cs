using System;
using HarmonyLib;
using TaleWorlds.CampaignSystem.Party.PartyComponents;

namespace MeritMod.Core
{
    /// <summary>
    /// 让原生 `GarrisonPartyComponent` 能安全地挂在**村庄**上（模块 H 荣军院驻军的地基）。
    ///
    /// 原生 `GarrisonPartyComponent` 只服务城镇 / 城堡，两处硬写 `Settlement.Town`：
    ///   · `OnInitialize()` → `Settlement.Town.GarrisonPartyComponent = this;`
    ///   · `OnFinalize()`   → `Settlement.Town.GarrisonPartyComponent = null;`
    /// 而 `Settlement.Town` 是 **public 字段、村庄恒为 null**（`Settlement.cs:84`）
    /// ⇒ 村庄驻军「创建」与「销毁」时必 NRE。荣军院驻军恰恰建在村庄上，所以这两处必须拦掉。
    ///
    /// ⚠️ 为什么能拦：`MobileParty.CreateParty` 的调用链是
    ///   `Create(party)` → `OnMobilePartySetOnCreation()`（这里才 `CurrentSettlement = settlement`
    ///   + `InitializeMobilePartyAtPosition(settlement.GatePosition)`，村庄的 GatePosition 有效）
    ///   之后才 `Initialize(party)` → `OnInitialize()`。所以只要让 `OnInitialize` 提前返回，
    ///   部队该做的前置初始化**已经做完**，丢掉的只有那一行 `Town` 赋值。
    ///
    /// ⚠️ 挂载时机：**不在模块加载期挂**（遵守「绝不在模块加载期 patch 引擎方法」的铁律），
    ///   改为第一次真正要创建 / 拆除荣军院驻军之前惰性挂载；卸载随 `UnpatchAll` 一起走。
    /// </summary>
    internal static class MeritGarrisonPatch
    {
        private static bool _installed;

        /// <summary>惰性挂载（幂等；失败不抛，由调用方决定要不要放弃建驻军）</summary>
        public static bool EnsureInstalled()
        {
            if (_installed) return true;
            try
            {
                Harmony harmony = MeritModSubModule.HarmonyInstance;
                if (harmony == null)
                {
                    MeritModSubModule.LogError("MeritGarrisonPatch：Harmony 实例为空，驻军补丁未挂载",
                        new InvalidOperationException("HarmonyInstance == null"));
                    return false;
                }

                System.Reflection.MethodInfo onInit = AccessTools.Method(typeof(GarrisonPartyComponent), "OnInitialize");
                System.Reflection.MethodInfo onFinal = AccessTools.Method(typeof(GarrisonPartyComponent), "OnFinalize");
                if (onInit == null || onFinal == null)
                {
                    MeritModSubModule.LogError("MeritGarrisonPatch：找不到 GarrisonPartyComponent.OnInitialize/OnFinalize",
                        new MissingMethodException("GarrisonPartyComponent.OnInitialize/OnFinalize"));
                    return false;
                }

                // 危险补丁 → 手动挂载 + 单独 try/catch（不用 PatchAll 兜底，一个找不到会连累全部）
                harmony.Patch(onInit, prefix: new HarmonyMethod(
                    AccessTools.Method(typeof(MeritGarrisonPatch), "SkipTownInitializePrefix")));
                harmony.Patch(onFinal, prefix: new HarmonyMethod(
                    AccessTools.Method(typeof(MeritGarrisonPatch), "SkipTownFinalizePrefix")));

                _installed = true;
                MeritDebug.Log("荣军院", "驻军补丁已挂载：GarrisonPartyComponent 的 Town 赋值对村庄放行跳过");
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritGarrisonPatch.EnsureInstalled异常", ex);
                return false;
            }
        }

        /// <summary>村庄（无 Town）→ 跳过原生 `Settlement.Town.GarrisonPartyComponent = this`</summary>
        private static bool SkipTownInitializePrefix(GarrisonPartyComponent __instance)
        {
            try
            {
                if (__instance == null) return true;
                if (__instance.Settlement != null && __instance.Settlement.Town == null)
                {
                    // 村庄：无 Town 可挂 —— 跳过原生（基类 OnInitialize 是空方法，无副作用）
                    // TODO(临时调试)：确认村庄能建驻军后可改为不打；这里保留一行可检索的正面日志，
                    //   否则「补丁没生效」与「没走到这条路」分不开。
                    MeritDebug.Log("荣军院", string.Format("{0} 驻军创建：村庄无 Town，已跳过原生 Town 赋值",
                        __instance.Settlement.StringId));
                    return false;
                }
            }
            catch { }
            return true;
        }

        /// <summary>村庄（无 Town）→ 跳过原生 `Settlement.Town.GarrisonPartyComponent = null`</summary>
        private static bool SkipTownFinalizePrefix(GarrisonPartyComponent __instance)
        {
            try
            {
                if (__instance != null && __instance.Settlement != null && __instance.Settlement.Town == null)
                    return false;
            }
            catch { }
            return true;
        }
    }
}
