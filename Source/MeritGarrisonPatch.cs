using System;
using System.Reflection;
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
    ///
    /// ⚠️⚠️ 2026-09-15 加固（两次 `0xC0000005` 排查）：这两处 patch 打在一个 **virtual override**
    ///   身上，一旦 MonoMod 的 detour 被派生类（`LordPartyComponent` / `CaravanPartyComponent` …）
    ///   的调用命中，参数会被硬转成 `GarrisonPartyComponent`，随后读写它**专有的 `Settlement` 字段**
    ///   就落到不属于该对象的内存上 → **原生访问违例 0xC0000005**（不是托管异常，try-catch 抓不到）。
    ///   实测两次崩溃都发生在 `creating hero from template: lord_1_68` 之后约 1.3 秒
    ///   （新领主部队创建路径），时间点高度吻合 ⇒ Prefix 第一步改成**精确运行时类型校验**，
    ///   类型不符立刻放行、绝不触碰任何专有字段；同时把 patch 目标的真实身份写进运行日志。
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

                MethodInfo onInit = AccessTools.Method(typeof(GarrisonPartyComponent), "OnInitialize");
                MethodInfo onFinal = AccessTools.Method(typeof(GarrisonPartyComponent), "OnFinalize");
                if (onInit == null || onFinal == null)
                {
                    MeritModSubModule.LogError("MeritGarrisonPatch：找不到 GarrisonPartyComponent.OnInitialize/OnFinalize",
                        new MissingMethodException("GarrisonPartyComponent.OnInitialize/OnFinalize"));
                    return false;
                }

                // 【诊断】把补丁目标的真实身份写出来：确认命中的是不是 GarrisonPartyComponent
                // 自己声明的那两个方法（而不是被 AccessTools 兜到基类 PartyComponent 的空方法上）。
                LogTarget("OnInitialize", onInit);
                LogTarget("OnFinalize", onFinal);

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

        /// <summary>诊断：打印补丁目标的声明类型 / 是否虚方法 / 最基定义（用于确认 patch 命中正确的方法）</summary>
        private static void LogTarget(string label, MethodInfo mi)
        {
            try
            {
                MethodInfo baseDef = mi.GetBaseDefinition();
                MeritDebug.Log("荣军院", string.Format(
                    "驻军补丁目标[{0}]：{1}.{2} | 声明类型={3} | 虚方法={4} | 最基定义={5}.{6}",
                    label,
                    mi.DeclaringType != null ? mi.DeclaringType.FullName : "null",
                    mi.Name,
                    mi.DeclaringType != null ? mi.DeclaringType.FullName : "null",
                    mi.IsVirtual,
                    baseDef != null && baseDef.DeclaringType != null ? baseDef.DeclaringType.FullName : "null",
                    baseDef != null ? baseDef.Name : "null"));
            }
            catch (Exception ex)
            {
                MeritDebug.Log("荣军院", "驻军补丁目标诊断失败：" + ex.Message);
            }
        }

        /// <summary>村庄（无 Town）→ 跳过原生 `Settlement.Town.GarrisonPartyComponent = this`</summary>
        private static bool SkipTownInitializePrefix(GarrisonPartyComponent __instance)
        {
            try
            {
                if (__instance == null) return true;

                // ⚠️ 精确运行时类型校验（加固，务必留作第一道）：类型不符立刻放行，
                //    绝不触碰 GarrisonPartyComponent 专有的 `Settlement` 字段。
                if (__instance.GetType() != typeof(GarrisonPartyComponent)) return true;

                if (__instance.Settlement != null && __instance.Settlement.Town == null)
                {
                    // 村庄：无 Town 可挂 —— 跳过原生（基类 OnInitialize 是空方法，无副作用）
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
                if (__instance == null) return true;

                // ⚠️ 同上：精确类型校验先行
                if (__instance.GetType() != typeof(GarrisonPartyComponent)) return true;

                if (__instance.Settlement != null && __instance.Settlement.Town == null)
                {
                    MeritDebug.Log("荣军院", string.Format("{0} 驻军销毁：村庄无 Town，已跳过原生 Town 清空",
                        __instance.Settlement.StringId));
                    return false;
                }
            }
            catch { }
            return true;
        }
    }
}
