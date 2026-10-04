using System;
using System.Text;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.Core;

namespace MeritMod.Core
{
    /// <summary>
    /// 【英雄外观 + 装备体检】—— 量具，用来定位"角色模型部件透明 / 缺部件"（维护者 2026-10-04 报）。
    ///
    /// ⚠️ 为什么要它：维护者实测「衣服部分变成透明的，模型脑袋还在，其他部位有的在有的不在」，
    ///   而且**每个场景都是**、**新建英雄与原生转来的都可能**、**玩家自己从没出过错**。
    ///   我按三条线排查（位置↔民用/军用、词缀装备实例、我方写装备的两处代码）**都不成立**，
    ///   而"哪些槽位空着 / 体型参数是什么"这类现场数据**只有发生现场才有** ⇒ 只能先补量具。
    ///
    /// 【两条可能的成因，都体现在本体检的输出里】
    ///   · **装备侧**：`Hero.BodyProperties` 与装备无关，但**渲染时按槽位取装备**；
    ///     某一槽 `Item == null` ⇒ 那个部位就不渲染（= 透明）；
    ///   · **体型侧**：`Hero.cs:178` 的
    ///     `public BodyProperties BodyProperties => new BodyProperties(new DynamicBodyProperties(Age, Weight, Build), StaticBodyProperties);`
    ///     ⇒ **`Age` / `Weight` / `Build` 或 `StaticBodyProperties` 异常，身体网格就会出问题**（脑袋通常还在，与维护者描述的形态一致）。
    ///
    /// ⚠️ 本类**只读不写**（纯量具）。打日志一律走 `MeritDebug.Log`（受调试门控），
    ///   因为它属于"排查用"而不是"功能结果"。
    /// </summary>
    internal static class MeritHeroProbe
    {
        private const string LogTag = "体检";

        /// <summary>槽位名（与 `EquipmentIndex` 的 0~11 对齐）</summary>
        private static readonly string[] SlotNames =
        {
            "武器0", "武器1", "武器2", "武器3", "头", "身", "腿", "手", "披风", "马", "马具", "备用"
        };

        /// <summary>打一行体检（`tag` 用来标明是从哪个流程调用的：身份转换 / 安置 / 分封…）</summary>
        public static void Log(string tag, Hero h)
        {
            try
            {
                if (h == null) return;
                MeritDebug.Log(LogTag, string.Format("[体检:{0}] {1}", tag, Describe(h)));
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "体检输出异常: " + ex.Message);
            }
        }

        /// <summary>把关键信息压成一行（装备逐槽 + 体型参数 + CharacterObject 模板对照）</summary>
        public static string Describe(Hero h)
        {
            if (h == null) return "（空英雄）";
            var sb = new StringBuilder();

            try { sb.Append(h.Name != null ? h.Name.ToString() : h.StringId); } catch { sb.Append(h.StringId); }
            try { sb.Append("｜id=").Append(h.StringId); } catch { }
            try { sb.Append("｜家族=").Append(h.Clan != null ? h.Clan.StringId : "null"); } catch { }

            // ── 体型（`Hero.BodyProperties` 实时合成用的三项）──
            try
            {
                sb.Append(string.Format("｜Age={0:0.##} Weight={1:0.###} Build={2:0.###}",
                    h.Age, h.Weight, h.Build));
            }
            catch (Exception ex) { sb.Append("｜体型读取异常:").Append(ex.Message); }

            // ── StaticBodyProperties 的 8 个 KeyPart ──
            try
            {
                var sbp = h.StaticBodyProperties;
                int nz = 0;
                if (sbp.KeyPart1 != 0) nz++;
                if (sbp.KeyPart2 != 0) nz++;
                if (sbp.KeyPart3 != 0) nz++;
                if (sbp.KeyPart4 != 0) nz++;
                if (sbp.KeyPart5 != 0) nz++;
                if (sbp.KeyPart6 != 0) nz++;
                if (sbp.KeyPart7 != 0) nz++;
                if (sbp.KeyPart8 != 0) nz++;
                sb.Append(string.Format("｜静态体型非零键={0}/8", nz));
            }
            catch (Exception ex) { sb.Append("｜静态体型读取异常:").Append(ex.Message); }

            // ── 装备：Hero 的两套 + CharacterObject 模板的两套 ──
            try { sb.Append("｜军用[").Append(DescribeEquipment(h.BattleEquipment)).Append("]"); }
            catch (Exception ex) { sb.Append("｜军用异常:").Append(ex.Message); }

            try { sb.Append("｜民用[").Append(DescribeEquipment(h.CivilianEquipment)).Append("]"); }
            catch (Exception ex) { sb.Append("｜民用异常:").Append(ex.Message); }

            try
            {
                CharacterObject co = h.CharacterObject;
                if (co == null) sb.Append("｜CharacterObject=null");
                else
                {
                    sb.Append("｜模板军用[").Append(DescribeEquipment(co.FirstBattleEquipment)).Append("]");
                    sb.Append("｜模板民用[").Append(DescribeEquipment(co.FirstCivilianEquipment)).Append("]");
                }
            }
            catch (Exception ex) { sb.Append("｜模板装备异常:").Append(ex.Message); }

            return sb.ToString();
        }

        /// <summary>
        /// 一套装备的摘要：**先列"有东西的槽"，再列"空的槽"** ——
        /// 排查"哪个部位透明"时，看空槽列表最快。
        /// </summary>
        public static string DescribeEquipment(Equipment eq)
        {
            if (eq == null) return "null（getter 会退回空装备 ⇒ 整身不渲染）";
            var has = new StringBuilder();
            var empty = new StringBuilder();
            int hasCount = 0;
            try
            {
                for (int i = 0; i < 12; i++)
                {
                    string name = (i < SlotNames.Length) ? SlotNames[i] : ("槽" + i);
                    try
                    {
                        EquipmentElement el = eq[i];
                        if (el.Item != null)
                        {
                            hasCount++;
                            if (has.Length > 0) has.Append('/');
                            has.Append(name);
                            try
                            {
                                if (el.ItemModifier != null) has.Append('*');
                            }
                            catch { }
                        }
                        else
                        {
                            if (empty.Length > 0) empty.Append('/');
                            empty.Append(name);
                        }
                    }
                    catch
                    {
                        if (empty.Length > 0) empty.Append('/');
                        empty.Append(name).Append("(读异常)");
                    }
                }
            }
            catch (Exception ex) { return "读取异常: " + ex.Message; }

            return string.Format("{0}件＝{1}｜空={2}", hasCount, has.Length > 0 ? has.ToString() : "无", empty.ToString());
        }

        // ══════════════════════ 装备变更审计（只读探针 · 2026-10-04 方案 B）══════════════════════

        /// <summary>
        /// 【装备变更审计】—— 维护者 2026-10-04 拍板：查「角色变成透明」这条线时，
        /// **先把"装备到底有没有被改、被谁改"钉死**，再谈修法（"没有现场数据无法凭空定位"）。
        ///
        /// ⚠️ **本方法挂的两个 Prefix 都只读**：只打日志、**绝不返回 false**、绝不改任何字段 ⇒ 原生行为一字不变。
        ///
        /// ⚠️ 为什么只盯这两个方法（2026-10-04 把"我们调用的原生路径"逐条核过之后的结论）：
        ///   · `Hero.ResetEquipments()`（`Hero.cs:2287-2292`）= **全项目唯一**会把英雄"整套装备"换成
        ///     兵种模板装备的地方：`_battleEquipment = Template.FirstBattleEquipment.Clone()`、
        ///     `_civilianEquipment = Template.FirstCivilianEquipment.Clone()`；
        ///     而 `Template => CharacterObject.OriginalCharacter`（`Hero.cs:299`）
        ///     ⇒ **兵种模板缺件 ⇒ 英雄当场缺件**。
        ///     它的调用点在**整棵反编译树里只有 1 个**：`RemoveCompanionAction.cs:49`。
        ///   · `RemoveCompanionAction.ApplyInternal`（`RemoveCompanionAction.cs:15-57`）= 上面那个调用点所在的方法；
        ///     重置**只在 `detail == Fire` 且 `companion.IsWanderer` 时发生**（`:47-50`）
        ///     ⇒ 把 detail / IsWanderer / CompanionOf 一起打出来，**一眼能判是不是它干的**。
        ///
        /// ⚠️ 顺带排除掉的方向（同样逐条核过，写在这里免得以后重查）：
        ///   · 原生「分封换装备」的真身 `CompanionRolesCampaignBehavior.AdjustCompanionsEquipment`
        ///     （`CompanionRolesCampaignBehavior.cs:291-318`）**只有一个调用点** = 原生自己那条
        ///     「同伴转领主」对话链（`:283`），而它的唯一出口 `Clan.CreateCompanionToLordClan` 也只有那一个调用者；
        ///     我们的分封走自建 `VassalClanService.CreateVassalClan`，**没走那条链**；
        ///   · 而且它的算法是**逐槽取"更好的那件"**（`:299-313`：模板那件 Tier 更高才替换，否则保留英雄身上的）
        ///     ⇒ **只会升级、永远清不空已占的槽** ⇒ **造不出"缺件/透明"**。
        /// </summary>
        public static void RegisterEquipmentAuditPatches(Harmony harmony)
        {
            int hooked = 0;
            try
            {
                // ① 唯一会"整身换装"的入口
                var resetMi = AccessTools.Method(typeof(Hero), "ResetEquipments", Type.EmptyTypes);
                if (resetMi != null)
                {
                    harmony.Patch(resetMi, prefix: new HarmonyMethod(typeof(MeritHeroProbe), nameof(ResetEquipmentsPrefix)));
                    hooked++;
                }
                else MeritDebug.Log(LogTag, "装备审计：找不到 Hero.ResetEquipments（探针未挂）");

                // ② 那个调用点所在的方法（注意是 private static ⇒ 用 AccessTools 反射拿）
                var remMi = AccessTools.Method(typeof(RemoveCompanionAction), "ApplyInternal",
                    new Type[] { typeof(Clan), typeof(Hero), typeof(RemoveCompanionAction.RemoveCompanionDetail) });
                if (remMi != null)
                {
                    harmony.Patch(remMi, prefix: new HarmonyMethod(typeof(MeritHeroProbe), nameof(RemoveCompanionPrefix)));
                    hooked++;
                }
                else MeritDebug.Log(LogTag, "装备审计：找不到 RemoveCompanionAction.ApplyInternal（探针未挂）");

                MeritDebug.Log(LogTag, string.Format("装备变更审计探针已注册（{0}/2 处）", hooked));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("装备变更审计探针注册失败", ex);
            }
        }

        /// <summary>谁在调 `Hero.ResetEquipments`（唯一会"整身换装"的入口）—— 打出人和调用来源。</summary>
        public static void ResetEquipmentsPrefix(Hero __instance)
        {
            try
            {
                string caller = "未知";
                try
                {
                    var st = new System.Diagnostics.StackTrace(1, false);
                    if (st.FrameCount > 0)
                    {
                        var fr = st.GetFrame(0);
                        var m = fr != null ? fr.GetMethod() : null;
                        if (m != null)
                            caller = (m.DeclaringType != null ? m.DeclaringType.Name : "?") + "." + m.Name;
                    }
                }
                catch { }

                MeritDebug.Log(LogTag, string.Format(
                    "[装备审计] ⚠️ 有人调用 Hero.ResetEquipments（会把整套装备换成兵种模板的）｜来源={0}｜{1}",
                    caller, Describe(__instance)));
            }
            catch { }
        }

        /// <summary>
        /// 摘除同伴身份时留痕（只在 `detail == Fire` 这条**可能重置装备**的分支打）。
        /// ⚠️ 热路径纪律：先判 detail（一次枚举比较）再拼串；非 Fire 一律直接返回，零开销。
        /// </summary>
        public static void RemoveCompanionPrefix(Clan clan, Hero companion, RemoveCompanionAction.RemoveCompanionDetail detail)
        {
            try
            {
                if (companion == null) return;
                if (detail != RemoveCompanionAction.RemoveCompanionDetail.Fire) return;

                bool wanderer = false;
                try { wanderer = companion.IsWanderer; } catch { }

                MeritDebug.Log(LogTag, string.Format(
                    "[装备审计] 摘除同伴身份(Fire)：{0}｜IsWanderer={1}｜CompanionOf={2}｜有部队={3}{4}",
                    companion.Name != null ? companion.Name.ToString() : companion.StringId,
                    wanderer,
                    companion.CompanionOf != null ? companion.CompanionOf.StringId : "null",
                    companion.PartyBelongedTo != null ? companion.PartyBelongedTo.StringId : "null",
                    wanderer ? "｜⚠️ 命中 Fire+Wanderer ⇒ 原生会紧跟着 ResetEquipments，装备将被换成兵种模板" : "｜IsWanderer=false ⇒ 原生**不会**重置装备"));
            }
            catch { }
        }
    }
}
