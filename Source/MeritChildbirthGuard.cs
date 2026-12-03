using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.Core;
using TaleWorlds.ObjectSystem;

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
    ///   · 只在这四个入口拦；正常路径一律返回 true，**零行为变化**。
    ///   · 命中后返回安全值：潜行表 ⇒ 空表（原生的 `SetInitialValuesFromCharacter` 本来就会退回
    ///     `neutral_culture` 的潜行表）；民用装备 ⇒ 孩子当前的 `Hero.CivilianEquipment`（非 null）；
    ///     身体属性范围 ⇒ `DynamicBodyProperties.Default`（20 / 0.5 / 0.5）；静态体型 ⇒
    ///     `BodyProperties.Default.StaticProperties`（原生默认）。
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

            // ③ 身体属性范围（实测根因：BodyPropertyRange == null 时
            //    HeroCreator.HeroInitializationArgs..ctor → CharacterHelper.GetDynamicBodyPropertiesBetweenMinMaxRange NRE）
            try
            {
                Type helperType = AccessTools.TypeByName("Helpers.CharacterHelper");
                MethodInfo body = helperType != null
                    ? AccessTools.Method(helperType, "GetDynamicBodyPropertiesBetweenMinMaxRange",
                        new Type[] { typeof(CharacterObject) })
                    : null;
                if (body != null)
                {
                    harmony.Patch(body,
                        prefix: new HarmonyMethod(typeof(MeritChildbirthGuard), nameof(BodyPropertyRangePrefix)));
                    ok++;
                }
                else
                {
                    MeritModSubModule.LogError(
                        "生育兜底：找不到 Helpers.CharacterHelper.GetDynamicBodyPropertiesBetweenMinMaxRange（该守卫未挂）",
                        new MissingMethodException("Helpers.CharacterHelper.GetDynamicBodyPropertiesBetweenMinMaxRange(CharacterObject)"));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("生育兜底：身体属性范围守卫注册失败", ex); }

            // ④ 静态体型（实测第二层根因：BodyPropertyRange == null 时
            //    DefaultHeroCreationModel.GetStaticBodyProperties 第 142 行直接读 HairTags ⇒ NRE）
            try
            {
                var stat = AccessTools.Method(typeof(DefaultHeroCreationModel), "GetStaticBodyProperties",
                    new Type[] { typeof(Hero), typeof(bool), typeof(float) });
                if (stat != null)
                {
                    harmony.Patch(stat,
                        prefix: new HarmonyMethod(typeof(MeritChildbirthGuard), nameof(StaticBodyPropertiesPrefix)));
                    ok++;
                }
                else
                {
                    MeritModSubModule.LogError(
                        "生育兜底：找不到 DefaultHeroCreationModel.GetStaticBodyProperties（该守卫未挂）",
                        new MissingMethodException("DefaultHeroCreationModel.GetStaticBodyProperties(Hero, bool, float)"));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("生育兜底：静态体型守卫注册失败", ex); }

            // ⑤ 数据源修复（根因）：出生前给父母双方的 CharacterObject 补 BodyPropertyRange。
            //    ⚠️ 这不是拦截型守卫，是**补数据**；普通英雄已有值时零改动。
            try
            {
                var birth = AccessTools.Method(typeof(HeroCreator), "DeliverOffSpring",
                    new Type[] { typeof(Hero), typeof(Hero), typeof(bool) });
                if (birth != null)
                {
                    harmony.Patch(birth,
                        prefix: new HarmonyMethod(typeof(MeritChildbirthGuard), nameof(BodyPropertyRangeRepairPrefix)));
                    MeritModSubModule.LogInfo("[生育兜底] 身体属性范围数据修复已挂载：HeroCreator.DeliverOffSpring");
                }
                else
                {
                    MeritModSubModule.LogError(
                        "生育兜底：找不到 HeroCreator.DeliverOffSpring（数据修复未挂）",
                        new MissingMethodException("HeroCreator.DeliverOffSpring(Hero, Hero, bool)"));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("生育兜底：数据修复注册失败", ex); }

            MeritModSubModule.LogInfo(string.Format(
                "[生育兜底] 已启用：{0}/4 处（潜行装备表空引用 + 新生儿民用装备筛空 + 身体属性范围空引用 + 静态体型空引用）", ok));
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

        // ───────────────────── ③ 身体属性范围 ─────────────────────

        /// <summary>
        /// Prefix：`Helpers.CharacterHelper.GetDynamicBodyPropertiesBetweenMinMaxRange(CharacterObject)`。
        /// 原逻辑第 48 行直接解引用 `character.BodyPropertyRange.BodyPropertyMin`；
        /// 孩子模板文化为空时 `BodyPropertyRange == null` ⇒ NRE（rgl_log_13428 实锤）。
        /// 只在这个空引用上兜底，其余一律 return true 走原生。
        /// </summary>
        private static bool BodyPropertyRangePrefix([HarmonyArgument(0)] CharacterObject character, ref DynamicBodyProperties __result)
        {
            try
            {
                if (character == null || character.BodyPropertyRange == null)
                {
                    CultureObject culture = null;
                    try { culture = character != null ? character.Culture : null; } catch { }

                    __result = DynamicBodyProperties.Default;
                    LogOnce("body:" + (culture != null ? culture.StringId : "null"), string.Format(
                        "★拦下身体属性范围空引用★ 模板={0}｜文化={1} ⇒ 用 DynamicBodyProperties.Default 放行",
                        SafeId(character), culture != null ? culture.StringId : "空"));
                    return false;
                }
                return true;
            }
            catch
            {
                return true;
            }
        }

        // ───────────────────── ④ 静态体型 ─────────────────────

        /// <summary>
        /// Prefix：`DefaultHeroCreationModel.GetStaticBodyProperties(Hero, bool, float)`。
        /// 原逻辑第 142 行读 `hero.CharacterObject.BodyPropertyRange.HairTags`；
        /// 孩子模板文化为空时 `BodyPropertyRange == null` ⇒ 同一个空字段引发的第二处 NRE
        /// （rgl_log_22320 实锤）。其余一律 return true 走原生。
        /// </summary>
        private static bool StaticBodyPropertiesPrefix([HarmonyArgument(0)] Hero hero,
            [HarmonyArgument(1)] bool isOffspring, [HarmonyArgument(2)] float variationAmount,
            ref StaticBodyProperties __result)
        {
            try
            {
                CharacterObject character = hero != null ? hero.CharacterObject : null;
                if (character == null || character.BodyPropertyRange == null)
                {
                    CultureObject culture = null;
                    try { culture = character != null ? character.Culture : null; } catch { }

                    __result = BodyProperties.Default.StaticProperties;
                    LogOnce("static:" + (culture != null ? culture.StringId : "null"), string.Format(
                        "★拦下静态体型空引用★ 模板={0}｜文化={1} ⇒ 用 BodyProperties.Default 放行",
                        SafeId(character), culture != null ? culture.StringId : "空"));
                    return false;
                }
                return true;
            }
            catch
            {
                return true;
            }
        }

        // ───────────────────── ⑤ 数据源修复：补 BodyPropertyRange ─────────────────────

        /// <summary>
        /// HeroCreator.DeliverOffSpring 的 Prefix：**只补数据，不拦截**。
        /// 根因：收编英雄的 CharacterObject.BodyPropertyRange 为 null ⇒ 孩子模板复制到 null ⇒
        /// 出生链上每个读 BodyPropertyRange 的点都会 NRE。这里在原生动作前给父母双方补上。
        /// 普通英雄已有值 ⇒ RepairOne 直接跳过，零改动。
        /// </summary>
        private static void BodyPropertyRangeRepairPrefix([HarmonyArgument(0)] Hero mother,
            [HarmonyArgument(1)] Hero father)
        {
            try
            {
                MBBodyProperty motherRange = null;
                MBBodyProperty fatherRange = null;
                try { motherRange = mother != null && mother.CharacterObject != null ? mother.CharacterObject.BodyPropertyRange : null; } catch { }
                try { fatherRange = father != null && father.CharacterObject != null ? father.CharacterObject.BodyPropertyRange : null; } catch { }

                // 两侧独立补：一侧失败不影响另一侧。
                try { RepairOne(mother, fatherRange); } catch { }
                try { RepairOne(father, motherRange); } catch { }
            }
            catch
            {
                // 数据修复失败也要放行原生；绝不因为兜底再崩一次。
            }
        }

        /// <summary>
        /// 给单个人补 BodyPropertyRange；已有值直接跳过。
        /// fallback 有值 ⇒ 直接共享对方引用（与原生 FillFrom 同款）；没有 ⇒ 显式 Guid id 新建并 Init。
        /// ⚠️ 不拦截、不改其它字段；绝不 CreateFrom / RegisterPresumedObject。
        /// </summary>
        private static void RepairOne(Hero hero, MBBodyProperty fallback)
        {
            if (hero == null) return;
            CharacterObject co = hero.CharacterObject;
            if (co == null || co.BodyPropertyRange != null) return;

            // ① 先取 protected setter 并校验：拿不到就**不创建**，避免留下无人引用的已注册对象。
            PropertyInfo prop = typeof(BasicCharacterObject).GetProperty(
                "BodyPropertyRange", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            MethodInfo setter = prop != null ? prop.GetSetMethod(true) : null;
            if (setter == null)
            {
                LogOnce("bpr-noset:" + (co.StringId ?? "null"), string.Format(
                    "★补身体属性范围跳过★ 英雄={0}｜阶段=setter不可用（未创建对象）", SafeId(co)));
                return;
            }

            MBBodyProperty bpr = fallback;
            bool createdHere = false;
            string source = fallback != null ? "对方模板" : "默认";
            if (bpr == null)
            {
                string bprId = "bpr_" + Guid.NewGuid().ToString("N").Substring(0, 12);
                // ②-A 创建：只有这一步抛错时才可能"注册了但拿不到引用" ⇒ 记所有权未知。
                try
                {
                    bpr = MBObjectManager.Instance.CreateObject<MBBodyProperty>(bprId);
                    createdHere = true;
                }
                catch (Exception cex)
                {
                    MeritModSubModule.LogError(
                        "★补身体属性范围·无法确认所有权（创建未返回）★ id=" + bprId + "，请按日志核查对象表", cex);
                    return;
                }
                // ②-B 初始化：创建已返回、持有确切引用；失败就撤销**这一个**对象（尚未进 setter）。
                try
                {
                    BodyProperties bp = new BodyProperties(
                        new DynamicBodyProperties(20f, 0.5f, 0.5f), default(StaticBodyProperties));
                    bpr.Init(bp, bp);
                }
                catch (Exception iex)
                {
                    bool revoked = false;
                    try { MBObjectManager.Instance.UnregisterObject(bpr); revoked = true; }
                    catch (Exception uex) { MeritModSubModule.LogError("补身体属性范围：Init 失败后撤销本次对象失败 id=" + (bpr.StringId ?? "?"), uex); }
                    LogOnce("bpr-initfail:" + (co.StringId ?? "null"), string.Format(
                        "★补身体属性范围失败（阶段=Init）★ 英雄={0}｜来源={1}｜撤销本次对象={2}｜异常={3}",
                        SafeId(co), source, revoked ? "是" : "否", iex.GetType().Name));
                    return;
                }
            }

            // ③ 赋值（失败按三态处理：同 ⇒ 成功；不同 ⇒ 仅撤销本次对象；读不到 ⇒ 不注销、报未知）。
            try { setter.Invoke(co, new object[] { bpr }); }
            catch (Exception ex)
            {
                int state = ReadBack(co, bpr);
                if (state == 0)
                {
                    LogOnce("bpr:" + (co.StringId ?? "null"), string.Format(
                        "★补身体属性范围★ 英雄={0}｜来源={1}｜备注=setter抛异常但回读一致（按成功收）",
                        SafeId(co), source));
                    return;
                }
                if (state == 2)
                {
                    LogOnce("bpr-unknown:" + (co.StringId ?? "null"), string.Format(
                        "★补身体属性范围：挂接状态未知（阶段=setter异常后回读失败，未注销）★ 英雄={0}｜来源={1}｜异常={2}",
                        SafeId(co), source, ex.GetType().Name));
                    return;
                }
                bool revoked1 = false;
                if (createdHere)
                {
                    try { MBObjectManager.Instance.UnregisterObject(bpr); revoked1 = true; }
                    catch (Exception uex) { MeritModSubModule.LogError("补身体属性范围：setter 失败后撤销本次对象失败 id=" + (bpr.StringId ?? "?"), uex); }
                }
                LogOnce("bpr-fail:" + (co.StringId ?? "null"), string.Format(
                    "★补身体属性范围失败（阶段=setter，回读明确不同）★ 英雄={0}｜来源={1}｜撤销本次对象={2}",
                    SafeId(co), source, revoked1 ? "是" : "否"));
                return;
            }

            // ④ 回读三态。
            int after = ReadBack(co, bpr);
            if (after == 0)
            {
                LogOnce("bpr:" + (co.StringId ?? "null"), string.Format(
                    "★补身体属性范围★ 英雄={0}｜来源={1}", SafeId(co), source));
                return;
            }
            if (after == 2)
            {
                LogOnce("bpr-unknown:" + (co.StringId ?? "null"), string.Format(
                    "★补身体属性范围：挂接状态未知（阶段=回读失败，未注销）★ 英雄={0}｜来源={1}",
                    SafeId(co), source));
                return;
            }
            bool revoked2 = false;
            if (createdHere)
            {
                try { MBObjectManager.Instance.UnregisterObject(bpr); revoked2 = true; }
                catch (Exception uex) { MeritModSubModule.LogError("补身体属性范围：回读不一致后撤销失败 id=" + (bpr.StringId ?? "?"), uex); }
            }
            LogOnce("bpr-readback:" + (co.StringId ?? "null"), string.Format(
                "★补身体属性范围失败（阶段=回读不一致）★ 英雄={0}｜撤销本次对象={1}", SafeId(co), revoked2 ? "是" : "否"));
        }

        /// <summary>回读三态：0=确认相同，1=确认不同，2=读不到（未知，不得据此注销）。</summary>
        private static int ReadBack(CharacterObject co, MBBodyProperty bpr)
        {
            try { return ReferenceEquals(co.BodyPropertyRange, bpr) ? 0 : 1; }
            catch { return 2; }
        }

        /// <summary>
        /// 给单个英雄补一次（供 HeroMeritArchiveService.EnsureSquireRecord 新收编时调用）。
        /// 修复功能常开（不再受开关控制），失败静默放行。
        /// </summary>
        public static void EnsureBodyPropertyRange(Hero hero)
        {
            try
            {
                RepairOne(hero, null);
            }
            catch { }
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
