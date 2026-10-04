using System;
using System.Collections.Generic;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.ObjectSystem;

namespace MeritMod.Core
{
    /// <summary>
    /// 【装备守卫】—— 2026-10-04 维护者拍板（方案 A：**检测 + 修正**）。
    ///
    /// ⚠️ 为什么挂在**这里**、而不是"写入侧"（2026-10-04 查证后的结论）：
    ///   · 场景里 agent 的装备**只有一个出口** —— `Mission.cs:4232`：
    ///     `Equipment.GetRandomEquipmentElements(agent.Character, …, Civilian/Battle, seed)`；
    ///     实现见 `Equipment.cs:549-595`：**头 / 身 / 腿 / 手 / 披风全部"逐槽"取自【随机挑中的那一套】**
    ///     （`weaponSetNo3`），而 `GetRandomizedEquipment`（`:604-616`）**没有任何兜底** ——
    ///     选中那套该槽为空，结果就是空。
    ///     ⇒ **同一角色每次 spawn 可能穿不同的套** ⇒ 这就是"衣服透明偶尔出现、触发不稳定"的机制来源。
    ///   · 所以在"装备即将交给 agent 的那一瞬间"检测/修正，**不管根因在谁**（原生模板缺套、我方旧污染、
    ///     别的 mod 覆盖）都能兜住；而且**一个全局热路径都不用碰**（`Equipment` 的槽写入是超高频，碰了风险极大）。
    ///
    /// ⚠️ **改动边界（务必守，别扩大）**：
    ///   · **只处理受管英雄**（`CharacterObject.HeroObject` 且 id 前缀 = `squire_` / `knight_` / `companion_`）；
    ///     其他英雄与所有普通兵 ⇒ **直接返回，零日志零改动**。
    ///   · `GetRandomEquipmentElements` 每次返回的都是 `new Equipment(equipmentType)`（`Equipment.cs:551`）
    ///     —— **全新的对象、不与任何 roster 共享** ⇒ 就地改它**不会污染任何兵种模板**。
    ///   · **修正只补「身」槽**（维护者报的是"衣服位置透明"）；其余空槽（头/披风/马…）**只记录、不补** ——
    ///     民用装备本来就常常没有头盔，补上反而变成"戴头盔的平民"。
    ///   · **修正一律留永远可见的日志**（`LogInfo`）；检测行受调试门控（它每次 spawn 都会打，属诊断）。
    ///   · 守卫自身**绝不把异常抛回原生**（那会让装备生成整条失败）—— 全部 catch 后放行原样。
    /// </summary>
    public static class MeritEquipmentGuard
    {
        public const string LogTag = "装备守卫";

        private static bool _applied = false;

        /// <summary>上一条检测行（抑制"连续重复"刷屏 —— 铁律：日志只在状态变化时打）</summary>
        private static string _lastLine = null;

        public static void Apply(Harmony harmony)
        {
            if (_applied) return;
            _applied = true;
            try
            {
                var mi = AccessTools.Method(typeof(Equipment), "GetRandomEquipmentElements",
                    new Type[] { typeof(BasicCharacterObject), typeof(bool), typeof(Equipment.EquipmentType), typeof(int) });
                if (mi == null)
                {
                    MeritModSubModule.LogError("装备守卫：找不到 Equipment.GetRandomEquipmentElements（守卫未挂）",
                        new MissingMethodException("Equipment.GetRandomEquipmentElements(BasicCharacterObject, bool, EquipmentType, int)"));
                    return;
                }

                harmony.Patch(mi, postfix: new HarmonyMethod(typeof(MeritEquipmentGuard), nameof(GetRandomEquipmentElementsPostfix)));

                // ⚠️ 注册结果必须走 LogInfo（永远可见）：模块加载期 [调试] 门控还没打开，
                //   走 MeritDebug.Log 的话这行在日志里**根本不会出现**，"守卫挂上没"就没法自证。
                MeritModSubModule.LogInfo(string.Format(
                    "[装备守卫] 已启用：受管前缀 3（{0}/{1}/{2}）｜检测+修正 1 处（Equipment.GetRandomEquipmentElements · Postfix）",
                    SquireManager.SquireIdPrefix, SquireManager.KnightIdPrefix, SquireManager.CompanionIdPrefix));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("装备守卫注册失败", ex);
            }
        }

        /// <summary>
        /// Postfix：`Equipment.GetRandomEquipmentElements(character, randomModifier, equipmentType, seed)`。
        /// · **检测**：把"这一套到底是哪一套"打成一行（逐槽物品 id + 空槽列表）—— 这就是玩家眼睛看到的那套；
        /// · **修正**：**只补空的「身」槽**（从该角色同类型的其它装备套里取），并打永远可见的日志。
        /// </summary>
        public static void GetRandomEquipmentElementsPostfix(BasicCharacterObject character,
            Equipment.EquipmentType equipmentType, Equipment __result)
        {
            try
            {
                if (character == null || __result == null) return;

                Hero hero = null;
                try
                {
                    var co = character as CharacterObject;
                    if (co != null) hero = co.HeroObject;
                }
                catch { }
                if (hero == null) return;            // 普通兵 / 非英雄 ⇒ 零开销放行
                if (!IsManagedHero(hero)) return;    // 不是我们管辖的人 ⇒ 放行

                // `GetRandomEquipmentElements` 只对 Battle / Civilian 取套（Stealth 会返回空装备）
                // ⇒ 只有这两种类型谈得上"从同类型其它套里补"，其余只记录。
                List<Equipment> sets = SetsOf(character, equipmentType);

                // ── 修正：空的「身」槽，从同类型的其它套里补 ──
                if (sets != null && __result[EquipmentIndex.Body].Item == null)
                {
                    EquipmentElement donor = FindBodyInSets(sets);
                    if (donor.Item != null)
                    {
                        try
                        {
                            __result[EquipmentIndex.Body] = donor;
                            MeritModSubModule.LogInfo(string.Format(
                                "[装备守卫] ⛔ 拦下并修正：{0}｜{1}｜「身」槽本来是空的 ⇒ 补 {2}（取自同类型其它装备套；原生逐槽随机抽套无兜底）",
                                SafeName(hero), TypeName(equipmentType), MeritHeroProbe.SafeId(donor.Item)));
                        }
                        catch (Exception ex)
                        {
                            MeritDebug.Log(LogTag, "补「身」槽失败（已按原样放行）: " + ex.Message);
                        }
                    }
                    else
                    {
                        // 让位也要留痕：想补但同类型里没有可用的身甲 —— 这是硬故障信号。
                        MeritSubModuleLogNoDonor(hero, equipmentType);
                    }
                }

                // ── 检测：一行留痕（连续重复则抑制）──
                string line = string.Format("[装备守卫] {0}｜{1}｜同类型套数={2}｜{3}",
                    SafeName(hero), TypeName(equipmentType),
                    sets != null ? sets.Count.ToString() : "n/a",
                    MeritHeroProbe.DescribeEquipment(__result));
                if (line != _lastLine)
                {
                    _lastLine = line;
                    MeritDebug.Log(LogTag, line);
                }
            }
            catch (Exception ex)
            {
                // ⚠️ 绝不把异常抛回原生
                try { MeritDebug.Log(LogTag, "装备守卫异常（已按原样放行，不影响渲染）: " + ex.Message); } catch { }
            }
        }

        // ══════════════════════ 装备套整理（真修复 · 2026-10-04 维护者「修一下看看」）══════════════════════

        /// <summary>专属 roster 的 id 前缀 —— 兼作"已整理过"的幂等标记</summary>
        public const string OwnRosterPrefix = "merit_own_";

        /// <summary>
        /// **给受管英雄一份专属 `MBEquipmentRoster`**：克隆他现有的战斗 / 民用套 ⇒ **不再与兵种模板共享**，
        /// 然后**清掉民用套里 `ItemType == Banner` 的槽**（`备用` 位）。
        ///
        /// ⚠️ 为什么要这么修（2026-10-04 查证 + 实测）：
        ///   · 维护者报「骑士领的驻留领主**头像 + 村子对话**都透明」，而他的装备数据**逐槽完整**（体检证明）
        ///     ⇒ 问题不在"缺什么"，而在**渲染**；
        ///   · ⭐ **原生自己就忌惮装备里的旗帜**：`MapConversationTableau.cs:330-336` 在**建对话模型之前**
        ///     专门 `if (item.Type == ItemObject.ItemTypeEnum.Banner) equipment[i] = EquipmentElement.Invalid;`，
        ///     而**头像那条路（`CharacterViewModel.FillFrom`）不清** ⇒ 两条路口径不一致，这是唯一"有原生背书的可疑物"；
        ///   · ⚠️ 但**不能就地清共享 roster 里的那一套**（会污染整个兵种模板 —— ⑩ 的旧坑）
        ///     ⇒ 所以先换成**克隆出来的专属 roster**，再在专属副本上整理。
        ///
        /// ⚠️ **幂等**：靠新 roster 的 id 前缀 `merit_own_` 判定，已整理过直接返回（不会反复克隆）。
        /// ⚠️ **读档会丢**：`BasicCharacterObject.InitializeEquipmentsOnLoad` 是**引用赋值**（`:173-176`）
        ///     ⇒ 每次读档 roster 又指回模板那份 ⇒ **必须在「读档后 / 每日巡检 / 受封安置」时重跑**。
        /// ⚠️ 任何失败都留日志、**绝不抛回原生**。
        /// </summary>
        public static void SanitizeRoster(Hero hero)
        {
            if (hero == null) return;
            try
            {
                if (!IsManagedHero(hero)) return;
                CharacterObject co = hero.CharacterObject;
                if (co == null) return;
                if (MBObjectManager.Instance == null) return;

                System.Reflection.FieldInfo fRoster = typeof(BasicCharacterObject).GetField("_equipmentRoster",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                System.Reflection.FieldInfo fList = typeof(MBEquipmentRoster).GetField("_equipments",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                if (fRoster == null || fList == null) return;   // 结构变了 ⇒ 静默让位

                MBEquipmentRoster cur = fRoster.GetValue(co) as MBEquipmentRoster;
                if (cur != null && !string.IsNullOrEmpty(cur.StringId)
                    && cur.StringId.StartsWith(OwnRosterPrefix, StringComparison.Ordinal))
                    return;                                     // ✅ 已整理过（幂等）

                MBEquipmentRoster own = MBObjectManager.Instance.CreateObject<MBEquipmentRoster>(
                    OwnRosterPrefix + co.StringId);
                if (own == null) return;

                int nBattle = 0, nCivil = 0;
                var list = new MBList<Equipment>();

                // 供体池：**只从"同类型"的套里取**（战斗套只由战斗套补、民用套只由民用套补），
                // 最后一层兜底 = 该文化的默认 roster（`Culture.DefaultBattle/CivilianEquipmentRoster`）。
                List<Equipment> battleDonors = CollectDonors(co, hero, true);
                List<Equipment> civilDonors = CollectDonors(co, hero, false);

                int cleared = 0, filled = 0;
                foreach (Equipment e in co.BattleEquipments)
                {
                    if (e == null) continue;
                    nBattle++;
                    Equipment c = e.Clone();
                    filled += FillKeySlots(c, battleDonors);
                    list.Add(c);
                }
                foreach (Equipment e in co.CivilianEquipments)
                {
                    if (e == null) continue;
                    nCivil++;
                    Equipment c = e.Clone();
                    // ① 民用套去旗（照抄原生 `MapConversationTableau.cs:330-336` 对"对话模型"的做法）
                    for (int i = 0; i < 12; i++)
                    {
                        try
                        {
                            EquipmentElement el = c[i];
                            if (!el.IsEmpty && el.Item != null && el.Item.Type == ItemObject.ItemTypeEnum.Banner)
                            {
                                c[i] = EquipmentElement.Invalid;
                                cleared++;
                            }
                        }
                        catch { }
                    }
                    // ② 补空槽（⭐ 维护者报的"部分装备透明" = 民用套缺「头」「披风」）
                    filled += FillKeySlots(c, civilDonors);
                    list.Add(c);
                }
                if (list.Count == 0) return;                    // 一套都没有 ⇒ 保持现状

                fList.SetValue(own, list);
                fRoster.SetValue(co, own);

                MeritModSubModule.LogInfo(string.Format(
                    "[装备守卫] ✅ 已换专属装备套：{0}｜战斗 {1} 套 + 民用 {2} 套（共 {3}）｜民用去旗 {4} 处｜补空槽 {5} 处｜roster={6}（不再与兵种模板共享）",
                    SafeName(hero), nBattle, nCivil, list.Count, cleared, filled, own.StringId));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("装备守卫：换专属装备套失败（已保持原样）", ex);
            }
        }

        // ══════════════════════ 内部工具 ══════════════════════

        /// <summary>受管英雄 = 我们建的人（id 前缀 `squire_` / `knight_` / `companion_`）—— 唯一判据</summary>
        private static bool IsManagedHero(Hero hero)
        {
            try
            {
                string id = hero.StringId;
                if (string.IsNullOrEmpty(id)) return false;
                return id.StartsWith(SquireManager.SquireIdPrefix, StringComparison.Ordinal)
                    || id.StartsWith(SquireManager.KnightIdPrefix, StringComparison.Ordinal)
                    || id.StartsWith(SquireManager.CompanionIdPrefix, StringComparison.Ordinal);
            }
            catch { return false; }
        }

        /// <summary>
        /// 供体池：**同类型**的套（战斗套只喂战斗池、民用套只喂民用池），外加该英雄**文化的默认 roster** 兜底
        /// （`Culture.DefaultBattleEquipmentRoster` / `DefaultCivilianEquipmentRoster` —— 例：巴旦尼亚的默认民用 roster
        /// 就是 `bat_civ_template_default`，见 `SandBoxCore\spcultures.xml:2657-2658`）。
        /// ⚠️ **只读**供体，绝不改它们。
        /// </summary>
        private static List<Equipment> CollectDonors(CharacterObject co, Hero hero, bool battle)
        {
            var donors = new List<Equipment>();
            try
            {
                IEnumerable<Equipment> src = battle ? co.BattleEquipments : co.CivilianEquipments;
                foreach (Equipment e in src) if (e != null) donors.Add(e);

                CultureObject cul = null;
                try { cul = hero.Culture; } catch { }
                if (cul != null)
                {
                    MBEquipmentRoster def = battle ? cul.DefaultBattleEquipmentRoster : cul.DefaultCivilianEquipmentRoster;
                    if (def != null && def.AllEquipments != null)
                        foreach (Equipment e in def.AllEquipments) if (e != null) donors.Add(e);
                }
            }
            catch { }
            return donors;
        }

        /// <summary>
        /// 关键防具槽（**头 / 身 / 腿 / 手 / 披风** = `EquipmentIndex.Head..Cape`）为空时，
        /// 从供体池里补一件**同槽位**的物品。返回补了几处。
        /// ⚠️ 只补这五个槽：武器/马/备用（旗帜位）一律不碰（动它们会影响数值与战斗表现）。
        /// </summary>
        private static int FillKeySlots(Equipment target, List<Equipment> donors)
        {
            if (target == null || donors == null || donors.Count == 0) return 0;
            int filled = 0;
            for (int i = (int)EquipmentIndex.Head; i <= (int)EquipmentIndex.Cape; i++)
            {
                try
                {
                    if (!target[i].IsEmpty) continue;
                    for (int d = 0; d < donors.Count; d++)
                    {
                        EquipmentElement el = donors[d][i];
                        if (el.IsEmpty || el.Item == null) continue;
                        target[i] = el;
                        filled++;
                        break;
                    }
                }
                catch { }   // `IsItemFitsToSlot` 可能拒绝某件 ⇒ 跳过继续试下一件
            }
            return filled;
        }

        /// <summary>
        /// 该角色在**本装备类型**下的所有装备套（与 `GetRandomEquipmentElements` 内部的 list 同源）。
        /// ⚠️ 只支持 `Battle` / `Civilian` —— 原生那个 switch 也只处理这两种，其余返回 null（调用方据此只记录不修正）。
        /// </summary>
        private static List<Equipment> SetsOf(BasicCharacterObject c, Equipment.EquipmentType t)
        {
            try
            {
                IEnumerable<Equipment> src;
                if (t == Equipment.EquipmentType.Battle) src = c.BattleEquipments;
                else if (t == Equipment.EquipmentType.Civilian) src = c.CivilianEquipments;
                else return null;

                var list = new List<Equipment>();
                foreach (var e in src) if (e != null) list.Add(e);
                return list;
            }
            catch { return null; }
        }

        /// <summary>在这些套里找第一件非空的「身」——用于补空槽（找不到返回 `EquipmentElement.Invalid`）</summary>
        private static EquipmentElement FindBodyInSets(List<Equipment> sets)
        {
            try
            {
                for (int i = 0; i < sets.Count; i++)
                {
                    EquipmentElement el = sets[i][EquipmentIndex.Body];
                    if (el.Item != null) return el;
                }
            }
            catch { }
            return EquipmentElement.Invalid;
        }

        private static void MeritSubModuleLogNoDonor(Hero hero, Equipment.EquipmentType t)
        {
            try
            {
                MeritDebug.Log(LogTag, string.Format(
                    "{0}｜{1}｜「身」槽为空，但同类型的所有装备套里也**找不到**可用的身甲 ⇒ 无法修正（这是硬故障信号，请把本行发我）",
                    SafeName(hero), TypeName(t)));
            }
            catch { }
        }

        private static string SafeName(Hero hero)
        {
            try
            {
                if (hero == null) return "（空英雄）";
                if (hero.Name != null) return hero.Name.ToString();
                return hero.StringId;
            }
            catch { return "（名字读异常）"; }
        }

        private static string TypeName(Equipment.EquipmentType t)
        {
            if (t == Equipment.EquipmentType.Battle) return "军用";
            if (t == Equipment.EquipmentType.Civilian) return "民用";
            return t.ToString();
        }
    }
}
