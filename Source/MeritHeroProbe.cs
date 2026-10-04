using System;
using System.Text;
using TaleWorlds.CampaignSystem;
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
    }
}
