using System;
using System.Collections.Generic;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.Core;

namespace MeritMod.Core
{
    /// <summary>
    /// 【生育兜底】—— 把「孩子出生时装备数据不可用」的硬崩，降级成"空装备/默认装备 + 一条永久日志"。
    ///
    /// 【为什么需要】
    ///   · 原版 `HeroCreator.DeliverOffSpring → Hero..ctor → SetInitialValuesFromCharacter` 会读
    ///     `CharacterObject.StealthEquipments`；该属性在「文化缺失 / 文化没有潜行装备表」时会对 null 解引用。
    ///   · v1.3 的 `DefaultHeroCreationModel.GetCivilianEquipment` 会筛「文化 + 贵族 + 儿童」装备表，
    ///     筛出空集时 `GetRandomElementInefficiently()` 返回 null，紧接着 `.GetCivilianEquipments()` 就是 NRE。
    ///   · 触发前提通常不是本 mod 的装备代码，而是**父母的文化不可用**（例如晋升兵种来自别的 mod 的文化、
    ///     或存档引用了当次未加载的模块）—— 但结果都是整局进程崩掉，代价太高。
    ///
    /// 【边界（务必守）】
    ///   · 只在这两个入口拦；正常路径一律返回 true，**零行为变化**。
    ///   · 命中后返回安全值：潜行表 ⇒ 空表（原生的 `SetInitialValuesFromCharacter` 本来就会退回
    ///     `neutral_culture` 的潜行表）；民用装备 ⇒ 孩子当前的 `Hero.CivilianEquipment`（非 null）。
    ///   · 每次命中写一条**永久日志**（`MeritDebug.LogPermanent`），按文化去重，避免刷屏。
    ///   · 自身异常一律吞掉放行 —— 绝不因为兜底再崩一次。
    /// </summary>
    public static class MeritChildbirthGuard
    {
        public const string LogTag = "生育兜底";

        private static bool _applied;

        /// <summary>已记过日志的键（文化/入口），防止同一个坏文化反复刷屏</summary>
        private static readonly HashSet<string> _logged = new HashSet<string>(StringComparer.Ordinal);

        public static void Apply(Harmony harmony)
        {
            if (_applied) return;
            _applied = true;
            int ok = 0;

            // ① 潜行装备表（v1.3 / v1.4 都有这个属性）
            try
            {
                var stealth = AccessTools.PropertyGetter(typeof(CharacterObject), "StealthEquipments");
                if (stealth != null)
                {
                    harmony.Patch(stealth,
                        prefix: new HarmonyMethod(typeof(MeritChildbirthGuard), nameof(StealthEquipmentsPrefix)));
                    ok++;
                }
                else
                {
                    MeritModSubModule.LogError("生育兜底：找不到 CharacterObject.StealthEquipments（该守卫未挂）",
                        new MissingMethodException("CharacterObject.StealthEquipments"));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("生育兜底：潜行装备表守卫注册失败", ex); }

            // ② 新生儿民用装备（v1.3 / v1.4 的方法体不同，前缀里按版本分支）
            try
            {
                var civ = AccessTools.Method(typeof(DefaultHeroCreationModel), "GetCivilianEquipment",
                    new Type[] { typeof(Hero) });
                if (civ != null)
                {
                    harmony.Patch(civ,
                        prefix: new HarmonyMethod(typeof(MeritChildbirthGuard), nameof(CivilianEquipmentPrefix)));
                    ok++;
                }
                else
                {
                    MeritModSubModule.LogError("生育兜底：找不到 DefaultHeroCreationModel.GetCivilianEquipment（该守卫未挂）",
                        new MissingMethodException("DefaultHeroCreationModel.GetCivilianEquipment(Hero)"));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("生育兜底：新生儿装备守卫注册失败", ex); }

            MeritModSubModule.LogInfo(string.Format(
                "[生育兜底] 已启用：{0}/2 处（潜行装备表空引用 + 新生儿民用装备筛空）", ok));
        }

        // ───────────────────────── ① 潜行装备表 ─────────────────────────

        /// <summary>
        /// Prefix：`CharacterObject.StealthEquipments`。
        /// 原逻辑：英雄 ⇒ `{ HeroObject.StealthEquipment }`；非英雄 ⇒ `Culture.DefaultStealthEquipmentRoster.AllEquipments`。
        /// ⚠️ 非英雄分支里 `Culture` 为 null、或潜行表为 null 时会 NRE。这里只在**确实会炸**时返回空表。
        /// </summary>
        private static bool StealthEquipmentsPrefix(CharacterObject __instance, ref IEnumerable<Equipment> __result)
        {
            try
            {
                if (__instance == null || __instance.IsHero) return true;

                CultureObject culture = __instance.Culture;
                if (culture != null && culture.DefaultStealthEquipmentRoster != null) return true;

                __result = new List<Equipment>();
                LogOnce("stealth:" + (culture != null ? culture.StringId : "null"), string.Format(
                    "★拦下潜行装备表空引用★ 模板={0}｜文化={1} ⇒ 已返回空表（后续由 neutral_culture 兜底）",
                    SafeId(__instance), culture != null ? culture.StringId : "空"));
                return false;
            }
            catch
            {
                return true;
            }
        }

        // ───────────────────── ② 新生儿民用装备 ─────────────────────

        /// <summary>
        /// Prefix：`DefaultHeroCreationModel.GetCivilianEquipment(Hero)`。
        /// v1.3：先筛 roster 列表，空 ⇒ `.GetCivilianEquipments()` 在 null 上调用（NRE）。
        /// v1.4：`GetEquipmentForDeliveredOffspring` 可能返回 null，随后 `EquipmentHelper.AssignHeroEquipmentFromEquipment`
        ///       直接对 null 解引用（`equipment.IsStealth`）。
        /// 两版共用同一套兜底：拿不到就退回孩子当前的 `Hero.CivilianEquipment`（非 null）。
        /// </summary>
        private static bool CivilianEquipmentPrefix(Hero hero, ref Equipment __result)
        {
            try
            {
                if (hero == null) return true;

#if VERSION_1_3
                if (hero.Mother == null) return true;
                var rosters = Campaign.Current.Models.EquipmentSelectionModel.GetEquipmentRostersForDeliveredOffspring(hero);
                if (rosters != null && rosters.Count > 0) return true;
#else
                if (hero.Age >= (float)Campaign.Current.Models.AgeModel.HeroComesOfAge) return true;

                Equipment picked = null;
                try { picked = Campaign.Current.Models.EquipmentSelectionModel.GetEquipmentForDeliveredOffspring(hero); }
                catch (Exception ex) { MeritDebug.Log(LogTag, "筛选新生儿装备时异常（转兜底）: " + ex.Message); }
                if (picked != null)
                {
                    __result = picked;
                    return false;
                }
#endif

                Equipment fallback = null;
                try { fallback = hero.CivilianEquipment; } catch { }
                if (fallback == null) return true;

                __result = fallback;
                LogOnce("civilian:" + (hero.Culture != null ? hero.Culture.StringId : "null"), string.Format(
                    "★拦下新生儿装备筛选空★ 孩子={0}｜文化={1} ⇒ 用默认民用装备放行（原版这里会 NRE）",
                    SafeId(hero), hero.Culture != null ? hero.Culture.StringId : "空"));
                return false;
            }
            catch
            {
                return true;
            }
        }

        // ───────────────────────── 工具 ─────────────────────────

        private static void LogOnce(string key, string message)
        {
            try
            {
                if (key != null && !_logged.Add(key)) return;
            }
            catch { }
            try { MeritDebug.LogPermanent(LogTag, message); } catch { }
        }

        private static string SafeId(CharacterObject character)
        {
            try { return character != null ? character.StringId : "null"; } catch { return "?"; }
        }

        private static string SafeId(Hero hero)
        {
            try { return hero != null ? hero.StringId : "null"; } catch { return "?"; }
        }
    }
}
