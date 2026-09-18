using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace MeritMod.Core
{
    /// <summary>
    /// 荣军院记录（内嵌存档，一个荣军院一条）。
    /// 参照 SquireInfo 的模式：标量 + 列表，JSON 序列化成字符串存入原生存档。
    /// 等级 / 驻留侍从为后续批次预留字段，现在先落位，避免以后再改存档结构。
    /// </summary>
    [Serializable]
    public class MeritHallRecord
    {
        /// <summary>荣军院所在村庄 Settlement.StringId</summary>
        public string SettlementId { get; set; }

        /// <summary>玩家自由命名的显示名（同时写入 Party.CustomName 用于地图/界面显示）</summary>
        public string DisplayName { get; set; }

        /// <summary>等级 1/2/3 → 容量 5/10/15（后续批次使用）</summary>
        public int Level { get; set; } = 1;

        /// <summary>驻留侍从 HeroStringId 列表（后续批次使用）</summary>
        public List<string> SquireIds { get; set; } = new List<string>();

        /// <summary>建造时的游戏天数</summary>
        public int BuiltDay { get; set; }
        /// <summary>
        /// 【模块D 升级】最近一次升级完成（或改造完成）的游戏天数 —— 等待期从这天起算。
        /// 老档没有这个字段 ⇒ 读出 0 ⇒ 视为"早就过了等待期"，不影响升级。
        /// </summary>
        public int LastUpgradeDay { get; set; }

        /// <summary>
        /// 已建造的**产业键**（见 `MeritIndustryData.All`，如 "farm"/"lumber"）。
        /// ⚠️ 存档走 JSON 自动序列化（`SaveToStrings` 用 `JsonConvert.SerializeObject`），
        ///   所以加这个字段**不需要改任何存档代码**；旧档反序列化后为 null，
        ///   由 `ProduceDaily` 按"尚无产业"回退到村庄特产口径。
        /// </summary>
        public List<string> BuiltIndustries { get; set; } = new List<string>();
    }

    /// <summary>
    /// 荣军院管理（批1 + 数据层）。
    ///
    /// 【设计依据（反编译核对，非推测）】
    /// · Settlement.Name 只读，但 getter 优先返回 Party.CustomName（Settlement.cs:295）
    ///       ⇒ 显示名 = Party.CustomName；原始 _name 原封不动 ⇒ 撤销即可还原
    /// · 村庄菜单 id = "village"（PlayerTownVisitCampaignBehavior.cs:154-162）
    /// · 弹窗：InformationManager.ShowTextInquiry + TextInquiryData（项目既有用法见 MeritPanelVM.cs:435）
    ///
    /// 【标识为什么要用独立数据，而不是靠名字】
    /// 维护者要求「玩家自由命名」⇒ 名字不再固定 ⇒ 不能再用「名字 == "荣军院"」来判定身份。
    /// 因此引入 MeritHallRecord 列表随原生存档持久化，身份一律以数据为准。
    /// </summary>
    public static class MeritHallManager
    {
        /// <summary>内嵌存档键名（MeritCampaignBehavior 读写用）</summary>
        public const string SaveKey = "Merit_Halls";

        /// <summary>全部荣军院记录</summary>
        public static List<MeritHallRecord> Halls = new List<MeritHallRecord>();

        /// <summary>
        /// 【新开战役必须清】`Halls` 是**静态**列表，而「开新档」是在**同一个游戏进程**里做的
        /// （主菜单 → 新战役），静态字段不会自动清 ⇒ 新档会**直接继承旧档的荣军院**，
        /// 于是 `MeritClanFinanceModel.CalculateClanIncome` 照旧档的荣军院算出**虚空的酒馆收入**。
        /// （读档路径没这个问题：`LoadFromStrings` 第一行就是 `Halls = new List&lt;&gt;()` 先清后填。）
        /// 由 `MeritCampaignBehavior.OnNewGame` 调用 —— 与 `SquireManager.Clear` / `ValhallaManager.Clear` 同批。
        /// </summary>
        public static void Clear()
        {
            try
            {
                int n = Halls != null ? Halls.Count : 0;
                Halls = new List<MeritHallRecord>();
                if (n > 0)
                    MeritDebug.Log("荣军院", string.Format("[新战役] 已清空残留的荣军院 {0} 座（防跨战役串档）", n));
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritHallManager.Clear异常", ex); }
        }

        // ───────────────────────── 查询 ─────────────────────────

        /// <summary>按据点查荣军院记录（身份以数据为准，不看名字）</summary>
        public static MeritHallRecord FindHall(Settlement s)
        {
            try
            {
                if (s == null || string.IsNullOrEmpty(s.StringId)) return null;
                for (int i = 0; i < Halls.Count; i++)
                {
                    MeritHallRecord r = Halls[i];
                    if (r != null && r.SettlementId == s.StringId) return r;
                }
            }
            catch { }
            return null;
        }

        /// <summary>该据点是否已是荣军院</summary>
        public static bool IsMeritHall(Settlement s) { return FindHall(s) != null; }

        /// <summary>数量上限：按玩家家族等级（1级1座 … 6级6座）</summary>
        public static int GetMaxHalls()
        {
            try
            {
                Clan c = Clan.PlayerClan;
                if (c == null) return 0;
                int tier = c.Tier;
                if (tier < 1) tier = 1;
                if (tier > 6) tier = 6;
                return tier;
            }
            catch { return 1; }
        }

        // ───────────────────────── 模块 D：升级体系 ─────────────────────────
        // 口径（维护者 2026-09-15 拍板）：改造 10天·1w ＋ 升2级 20天·5w ＋ 升3级 30天·20w。
        // ⚠️ 本批只做「升级」（1→2、2→3）；**改造当前仍免费**（1w/10天 那条暂未启用）。
        // ⚠️ 物资消耗（原木/铁矿石等，按文化特产浮动）待物品 ID 实查后再接，接口位留在 CanUpgrade 里。

        /// <summary>荣军院最高等级</summary>
        public const int MaxHallLevel = 3;

        /// <summary>各等级的侍从栏位：1/2/3 级 → 5/10/15</summary>
        public static int GetSquireSlots(int level)
        {
            if (level <= 1) return 5;
            if (level == 2) return 10;
            return 15;
        }

        /// <summary>升到目标等级所需金钱：1→2 = 10w，2→3 = 40w（2026-09-15 维护者要求翻倍）</summary>
        public static int GetUpgradeGold(int targetLevel)
        {
            return targetLevel <= 2 ? 100000 : 400000;
        }

        /// <summary>升到目标等级所需等待天数：1→2 = 20 天，2→3 = 30 天</summary>
        public static int GetUpgradeDays(int targetLevel)
        {
            return targetLevel <= 2 ? 20 : 30;
        }

        // ───────────────────────── 模块 B：生产系统 ─────────────────────────

        /// <summary>各等级的贵族栏位数：一级/二级 0 个，三级 3 个（维护者 2026-09-15 定）</summary>
        public static int GetNobleSlots(int level)
        {
            // 2026-09-16 维护者定案：贵族栏位**每级一个**（原为「三级才有 3 个」）。
            // 影响面：只有「调整头人身份」用它校验栏位是否已满，改完自动生效；
            // 老存档里 1-2 级本来就不可能有贵族头人 ⇒ 无兼容问题。
            if (level <= 0) return 0;
            if (level > 3) level = 3;
            return level;   // 1级1个 / 2级2个 / 3级3个
        }

        /// <summary>该荣军院的驻留头人（走 SquireManager，不依赖 SquireIds 是否被维护）</summary>
        public static List<SquireInfo> GetStationedHeadmen(Settlement s)
        {
            var list = new List<SquireInfo>();
            if (s == null) return list;
            try
            {
                foreach (SquireInfo info in SquireManager.Squires)
                {
                    if (info == null) continue;
                    if (!MeritHallStationService.IsStationed(info)) continue;
                    if (info.StationedHallId != s.StringId) continue;
                    list.Add(info);
                }
            }
            catch { }
            return list;
        }

        /// <summary>平民头人数（= 该荣军院的生产增益来源，每人 +10%）</summary>
        public static int CountCommonerHeadmen(Settlement s)
        {
            int n = 0;
            foreach (SquireInfo info in GetStationedHeadmen(s))
                if (!info.IsNobleHeadman) n++;
            return n;
        }

        /// <summary>贵族头人数（= 军事增益来源，每人 +10%；一级/二级应为 0）</summary>
        public static int CountNobleHeadmen(Settlement s)
        {
            int n = 0;
            foreach (SquireInfo info in GetStationedHeadmen(s))
                if (info.IsNobleHeadman) n++;
            return n;
        }

        /// <summary>每块田地的每日基础产出（模块 B 起点值，后续按实测调）</summary>
        public const int BaseYieldPerField = 4;

        /// <summary>田块数 = 等级：一级 1 块、二级 2 块、三级 3 块</summary>
        public static int GetFieldCount(int level)
        {
            if (level <= 1) return 1;
            if (level == 2) return 2;
            return 3;
        }

        /// <summary>
        /// 每日产出：遍历所有荣军院，把田地出产放进**荣军院自己的库房**（`Settlement.Stash`）。
        ///
        /// ⚠️ 刻意不碰 `Settlement.ItemRoster`（村民库房）—— 那是「查看村庄物资」的地盘，两者分开。
        /// ⚠️ 刻意不覆写 `VillageProductionCalculatorModel` —— 它只返回"村庄总产量"一个数，
        ///   没法分流成村民/荣军院两份；自己的每日 tick 直接往 Stash 加货更可控。
        ///
        /// 产出物品取村庄的原生**主特产**（`VillageType.PrimaryProduction`），
        /// 所以不同村庄的荣军院种出来的东西天然不同。
        /// TODO（模块C）：平民头人每人 +10% 产量 —— 接口位在 amount 的计算处。
        /// </summary>
        /// <summary>
        /// 投放村庄市场时最多占仓库容量的千分比（**1000 = 100%，即填到满仓**）。
        ///
        /// ⚠️⚠️ **必须是 1000，不能留余量**（2026-09-18 修正，之前写 900 是错的）：
        ///   原生的村民队**只在「村庄市场满仓」时才出发**去城里卖货 ——
        ///   `VillagerCampaignBehavior.ThinkAboutSendingItemToTown` 里先累计市场存量，
        ///   `if (num &lt; warehouseCapacity) return;` ⇒ **没满就直接不发货**。
        ///   ⇒ 卡在 90% 会让村庄**永远不发车**，整条"投货 ⇒ 村民卖 ⇒ 贸易税"链路形同虚设（实测确认）。
        ///   ⇒ 所以我们要做的恰恰是**帮村庄把市场填满**，把原生的发货条件触发出来。
        ///   ⚠️ 代价：市场满仓期间**原生村庄自己的产出会暂停**（那部分原生折算的贸易税少一点），
        ///      但换来的是"投货 ⇒ 卖货"循环真正启动 —— 满了之后原生会派村民队拉走约 59%（`0.2×4` 次循环）。
        /// </summary>
        private const int MarketFillPermille = 1000;

        /// <summary>口粮保护：贮藏处食物低于「这么多天」的驻军口粮时，本次不分流（全部进贮藏处）</summary>
        private const int FoodReserveDays = 3;

        /// <summary>
        /// 【产出分流】把一天的产出按 MCM 比例分成「投放村庄市场」与「进荣军院贮藏处」两份。
        ///
        /// 【为什么"投货"就能变成收入 —— 这条链路原生全包了，我们只负责投货】
        ///   村庄市场 = `Settlement.ItemRoster`（村民库房）：
        ///   ① 原生 `VillagerCampaignBehavior` 会让村民队从里面搬走约 20%（`RoundRandomized(amount * 0.2f)`）去城里卖；
        ///   ② 卖完执行 `HomeSettlement.Village.TradeTaxAccumulated += 钱`；
        ///   ③ `DefaultClanFinanceModel` 把 `TradeTaxAccumulated` 结算进**村庄所有者**的家族收入。
        ///   而荣军院只能建在玩家家族的村庄（`CanConvert` 强制 `s.OwnerClan == Clan.PlayerClan`）⇒ 税进玩家口袋。
        ///   ⇒ **我们自己绝不碰 `TradeTaxAccumulated`，也绝不另造收入系统。**
        ///
        /// ⚠️ **只调 `AddToCounts`，绝不派发 `OnItemProduced`**：本项目 `MeritHallVillageOutputCopy`
        ///    正在监听那个事件（收到就把货**再复制一份进 Stash**）⇒ 派发等于自我复制、总量翻倍。
        ///    （原生 `ItemRoster.AddToCounts` 本身不派发任何事件，只要我们不派就安全。）
        /// ⚠️ **容量保护**：村庄仓库上限 `Village.GetWarehouseCapacity()`（= 每日食物产出 + 各产物产出 × 5），
        ///    堆满会让**原生村庄停止产出**、连带 `TradeTaxAccumulated` 的原生折算值下降 ⇒ 收入不增反减；
        ///    所以投放后最多占容量的 `MarketFillPermille`（90%），超出部分回退进贮藏处。
        /// ⚠️ **口粮保护**：驻军口粮从贮藏处扣，贮藏处食物低于 `FoodReserveDays` 天口粮时本次不分流。
        /// </summary>
        private static void DistributeOutputs(Settlement s,
            List<KeyValuePair<TaleWorlds.Core.ItemObject, int>> items,
            out int marketTotal, out int stashTotal)
        {
            marketTotal = 0;
            stashTotal = 0;
            if (s == null || items == null || items.Count == 0) return;

            // ① 汇总这一天的产出（顺便剔掉无效项）
            int total = 0;
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].Key == null || items[i].Value <= 0) continue;
                total += items[i].Value;
            }
            if (total <= 0) return;

            // ② 读 MCM 比例
            int share = 0;
            try
            {
                MeritMod.MeritModSettings cfg = MeritMod.MeritModSettings.Instance;
                if (cfg != null) share = cfg.MeritHallMarketSharePercent;
            }
            catch { }
            if (share < 0) share = 0;
            if (share > 100) share = 100;

            // ③ 按**总量**算应投件数
            //    ⚠️ 绝不能"逐项算 amount×share/100" —— 小数量会被向下取整吃光：
            //       比例 10%、产出 hardwood×6 + jewelry×2 + wine×3 ⇒ 各项 0.6/0.2/0.3 ⇒ **全 0**，
            //       玩家会以为功能没生效（2026-09-17 实测就是这个问题）。
            int toMarket = share > 0 ? total * share / 100 : 0;
            string block = null;
            if (share > 0 && toMarket <= 0)
                block = string.Format("当天产出仅 {0} 件、按 {1}% 折算不足 1 件", total, share);

            // ④ 两道保护（口粮 → 容量）
            if (toMarket > 0)
            {
                bool foodOk = true;
                try
                {
                    int need = MeritHallGarrisonService.GetDailyFoodNeed(s) * FoodReserveDays;
                    if (need > 0)
                        foodOk = MeritHallGarrisonService.CountFoodInStash(s.Stash) >= need;
                }
                catch { }

                if (!foodOk)
                {
                    toMarket = 0;
                    block = string.Format("贮藏处食物不足驻军 {0} 天口粮，本次不分流", FoodReserveDays);
                }
                else
                {
                    int room = GetMarketRoom(s);
                    if (toMarket > room)
                    {
                        block = string.Format("村庄市场只剩 {0} 件余量（容量保护），超出部分转贮藏处", room);
                        toMarket = room;
                    }
                }
            }

            // ⑤ 按各项占比分配：**累加取整**（余数自然带到下一项），保证 Σ投放 ≈ 应投件数
            //    ⚠️ 同时记下**每项实投量** `marketOf[i]`，第 ⑥ 步靠它算"该项还剩多少进贮藏处"，
            //       否则会把已投市场的部分又写一份进贮藏处（重复计数）。
            int[] marketOf = new int[items.Count];
            if (toMarket > 0)
            {
                float per = (float)toMarket / total;   // 每 1 件产出应投的件数
                float acc = 0f;
                for (int i = 0; i < items.Count; i++)
                {
                    TaleWorlds.Core.ItemObject it = items[i].Key;
                    int amt = items[i].Value;
                    if (it == null || amt <= 0) continue;

                    acc += amt * per;
                    int take = (int)acc;
                    acc -= take;
                    if (take <= 0) continue;
                    if (take > amt) take = amt;

                    try
                    {
                        s.ItemRoster.AddToCounts(it, take);   // ⚠️ 只 AddToCounts，绝不派发 OnItemProduced
                        marketOf[i] = take;
                        marketTotal += take;
                    }
                    catch (Exception mex)
                    {
                        MeritDebug.Log("荣军院", "[产业] 投放村庄市场失败（该项改投贮藏处）: " + mex.Message);
                    }
                }
            }

            // ⑥ 其余进荣军院贮藏处（逐项减掉已投市场的部分）
            for (int i = 0; i < items.Count; i++)
            {
                TaleWorlds.Core.ItemObject it = items[i].Key;
                int amt = items[i].Value;
                if (it == null || amt <= 0) continue;

                int toStash = amt - marketOf[i];
                if (toStash <= 0) continue;
                s.Stash.AddToCounts(it, toStash);
                stashTotal += toStash;
            }

            if (block != null)
                MeritDebug.Log("荣军院", "[产业] 未投放村庄市场：" + block);

            // 诊断：把当时生效的比例也打出来（玩家改了 MCM 能立刻确认有没有生效）
            try
            {
                MeritDebug.Log("荣军院", string.Format(
                    "[产业] 投放明细：比例 {0}%｜应投 {1} 件、实投市场 {2} 件、入贮藏处 {3} 件",
                    share, toMarket, marketTotal, stashTotal));
            }
            catch { }
        }

        /// <summary>取村庄市场的可用余量（容量 × `MarketFillPermille` − 现有件数）</summary>
        private static int GetMarketRoom(Settlement s)
        {
            if (s == null) return 0;
            try
            {
                int cap = 0;
                try { if (s.Village != null) cap = s.Village.GetWarehouseCapacity(); } catch { }
                if (cap <= 0) return int.MaxValue;   // 拿不到容量就不限制（宁可投多，也不要静默不投）
                int room = cap * MarketFillPermille / 1000 - CountRosterTotal(s.ItemRoster);
                return room < 0 ? 0 : room;
            }
            catch { return int.MaxValue; }
        }

        /// <summary>数一个 roster 里的**总件数**（⚠️ `ItemRoster.Count` 是"物品种数"，不是件数）</summary>
        private static int CountRosterTotal(TaleWorlds.CampaignSystem.Roster.ItemRoster roster)
        {
            int n = 0;
            if (roster == null) return 0;
            try
            {
                int entries = roster.Count;
                for (int i = 0; i < entries; i++)
                {
                    try { n += roster[i].Amount; } catch { }
                }
            }
            catch { }
            return n;
        }

        public static void ProduceDaily()
        {
            try
            {
                if (Halls == null || Halls.Count == 0) return;

                foreach (MeritHallRecord rec in Halls)
                {
                    if (rec == null || string.IsNullOrEmpty(rec.SettlementId)) continue;

                    Settlement s = null;
                    try { s = Settlement.Find(rec.SettlementId); } catch { }
                    if (s == null || s.Village == null || s.Stash == null) continue;

                    // ══════════ 模块B 深化：改成**按已建产业**产出（产业表见 MeritIndustryData）══════════
                    // ⚠️ 旧档没有 BuiltIndustries（JSON 反序列化后为 null）⇒ 回退到老的"村庄主特产"口径，
                    //   保证老玩家不会因为这次改动而突然断产。
                    int commoners = CountCommonerHeadmen(s);          // 平民头人管生产，每人 +10%
                    float mult = commoners > 0 ? 1f + 0.10f * commoners : 1f;

                    List<string> built = rec.BuiltIndustries;
                    if (built == null || built.Count == 0)
                    {
                        TaleWorlds.Core.ItemObject fallback = null;
                        try
                        {
                            if (s.Village.VillageType != null) fallback = s.Village.VillageType.PrimaryProduction;
                        }
                        catch { }
                        if (fallback == null) continue;

                        int fields0 = GetFieldCount(rec.Level);
                        int amount0 = (int)Math.Round(BaseYieldPerField * fields0 * mult);
                        if (amount0 <= 0) continue;

                        int mkA, stA;
                        var single = new List<KeyValuePair<TaleWorlds.Core.ItemObject, int>>();
                        single.Add(new KeyValuePair<TaleWorlds.Core.ItemObject, int>(fallback, amount0));
                        DistributeOutputs(s, single, out mkA, out stA);
                        MeritDebug.Log("荣军院", string.Format(
                            "[产业] {0} 尚无产业，按村庄特产产出 {1} x{2}（田地 {3} 块，平民 {4} 人）｜投放市场 {5}、入贮藏处 {6}",
                            rec.SettlementId, fallback.StringId, amount0, fields0, commoners, mkA, stA));
                        continue;
                    }

                    List<KeyValuePair<TaleWorlds.Core.ItemObject, int>> outputs =
                        MeritIndustryData.CalcDailyOutput(s, built);
                    int mk, st;
                    DistributeOutputs(s, outputs, out mk, out st);

                    MeritDebug.Log("荣军院", string.Format(
                        "[产业] {0} 产出 {1} 项（已建产业 {2} 个，平民 {3} 人 ×{4:F2}）｜投放市场 {5}、入贮藏处 {6}",
                        rec.SettlementId, outputs.Count, built.Count, commoners, mult, mk, st));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallManager.ProduceDaily异常", ex);
            }
        }

        /// <summary>
        /// 【读档即播报】不用等到过一天，读档时立刻把产业状态与可选商品清单打一遍。
        /// ⚠️ **只打日志、不发物资** —— 真正的产出仍由每日 `ProduceDaily` 负责。
        /// 用途：核对产业管线的数值（已建产业/槽位/平民头人加成/各产业日产），以及拿到
        /// `[产业诊断]` 里那份**真实商品清单**（将来扩充产业表照它挑产物，不猜 id）。
        /// </summary>
        public static void DumpIndustryOnLoad()
        {
            try
            {
                MeritIndustryData.DumpTradeGoods();
                MeritIndustryData.DumpIndustryTable();   // 顺便把 1/2/3 级可选产业整张表列出来

                if (Halls == null || Halls.Count == 0) return;
                foreach (MeritHallRecord rec in Halls)
                {
                    if (rec == null || string.IsNullOrEmpty(rec.SettlementId)) continue;

                    Settlement s = null;
                    try { s = Settlement.Find(rec.SettlementId); } catch { }
                    if (s == null || s.Village == null) continue;

                    int commoners = CountCommonerHeadmen(s);
                    float mult = commoners > 0 ? 1f + 0.10f * commoners : 1f;
                    int slots = MeritIndustryData.GetSlotCount(rec.Level);
                    List<string> built = rec.BuiltIndustries;

                    if (built == null || built.Count == 0)
                    {
                        MeritDebug.Log("荣军院", string.Format(
                            "[产业] {0} 等级 {1}（槽位 {2}），尚无产业 ⇒ 按村庄特产产出 | 平民头人 {3} 人 ×{4:F2}",
                            rec.SettlementId, rec.Level, slots, commoners, mult));
                        continue;
                    }

                    List<KeyValuePair<TaleWorlds.Core.ItemObject, int>> outputs =
                        MeritIndustryData.CalcDailyOutput(s, built);
                    var sb = new System.Text.StringBuilder();
                    for (int i = 0; i < outputs.Count; i++)
                        sb.AppendFormat("{0}×{1} ", outputs[i].Key.StringId, outputs[i].Value);

                    MeritDebug.Log("荣军院", string.Format(
                        "[产业] {0} 等级 {1}，已建 {2}/{3}：{4}| 平民头人 {5} 人 ×{6:F2}",
                        rec.SettlementId, rec.Level, built.Count, slots,
                        sb.ToString(), commoners, mult));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallManager.DumpIndustryOnLoad异常", ex);
            }
        }

        /// <summary>
        /// 荣军院状态快照（**运行日志**，非局内消息）—— 便于排查问题与新增功能自检。
        /// 每日随产出一起打印：总数 / 每座的等级、田地数、驻留人数、栏位上限、特产、库房存量、升级等待。
        /// </summary>
        public static void DumpHallStatus()
        {
            try
            {
                var sb = new System.Text.StringBuilder();
                sb.AppendFormat("荣军院日报：共 {0} 座（家族等级 {1} → 上限 {2}）",
                    Halls.Count, Clan.PlayerClan != null ? Clan.PlayerClan.Tier : 0, GetMaxHalls());

                foreach (MeritHallRecord rec in Halls)
                {
                    if (rec == null) continue;

                    Settlement s = null;
                    try { s = Settlement.Find(rec.SettlementId); } catch { }

                    string product = "-";
                    int stashItems = 0, stationed = 0, garrison = 0;
                    if (s != null)
                    {
                        try
                        {
                            if (s.Village != null && s.Village.VillageType != null
                                && s.Village.VillageType.PrimaryProduction != null)
                                product = s.Village.VillageType.PrimaryProduction.StringId;
                        }
                        catch { }
                        try { if (s.Stash != null) stashItems = s.Stash.Count; } catch { }
                        try { stationed = MeritHallStationService.CountStationed(s); } catch { }
                        try { garrison = MeritHallGarrisonService.CountGarrison(s); } catch { }
                    }

                    int waitDays = 0;
                    if (rec.Level < MaxHallLevel)
                    {
                        int need = GetUpgradeDays(rec.Level + 1);
                        int elapsed = MeritDataManager.GetCurrentDay() - rec.LastUpgradeDay;
                        waitDays = elapsed >= need ? 0 : (need - elapsed);
                    }

                    sb.AppendFormat(
                        "\n  [{0}] 等级={1} 田地={2} 驻留={3}/{4} 驻军={8}人 特产={5} 库房={6}件 升级等待={7}天",
                        rec.DisplayName ?? rec.SettlementId,
                        rec.Level, GetFieldCount(rec.Level),
                        stationed, GetSquireSlots(rec.Level),
                        product, stashItems,
                        rec.Level >= MaxHallLevel ? -(int)1 : waitDays,
                        garrison);
                }

                MeritDebug.Log("荣军院", sb.ToString());

                // 【任务2 · 诊断】每天随日报打一次本版本**全部可交易商品**的真实 id+名字。
                // 用途：以后要往 `MeritIndustryData.All` 扩充产业时，照这份真实清单挑产物，
                //      而不是猜 id（上次升级物资就是猜 id 猜废的）。
                MeritIndustryData.DumpTradeGoods();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallManager.DumpHallStatus异常", ex);
            }
        }

        /// <summary>升级所需物资：目标等级 → (物品 ID, 数量)。ID 待实测校准；找不到的物品会被跳过。</summary>
        public static void GetUpgradeMaterials(int targetLevel, out string[] ids, out int[] amounts)
        {
            if (targetLevel <= 2)
            {
                ids = new[] { "hardwood", "iron", "tools" };
                amounts = new[] { 60, 30, 10 };
            }
            else
            {
                ids = new[] { "hardwood", "iron", "leather" };
                amounts = new[] { 60, 100, 40 };
            }
        }

        private static TaleWorlds.Core.ItemObject FindItem(string id)
        {
            try { return TaleWorlds.Core.Game.Current?.ObjectManager?.GetObject<TaleWorlds.Core.ItemObject>(id); }
            catch { return null; }
        }

        private static int CountInPlayerBag(TaleWorlds.Core.ItemObject item)
        {
            try { return MobileParty.MainParty != null ? MobileParty.MainParty.ItemRoster.GetItemNumber(item) : 0; }
            catch { return 0; }
        }

        /// <summary>查玩家物品栏是否够升级物资；物品在当前环境不存在则跳过（不阻塞升级）</summary>
        private static bool CheckMaterials(int targetLevel, out string reason)
        {
            reason = null;
            string[] ids; int[] amounts;
            GetUpgradeMaterials(targetLevel, out ids, out amounts);
            for (int i = 0; i < ids.Length; i++)
            {
                TaleWorlds.Core.ItemObject item = FindItem(ids[i]);
                if (item == null) continue;   // 环境里没有这个物品（缺 mod / 猜错 ID）→ 不拦
                int have = CountInPlayerBag(item);
                if (have < amounts[i])
                {
                    reason = string.Format("需要 {0} ×{1}（当前 {2}）", item.Name, amounts[i], have);
                    return false;
                }
            }
            return true;
        }

        /// <summary>扣除升级物资（存在的才扣）</summary>
        private static void ConsumeMaterials(int targetLevel)
        {
            try
            {
                string[] ids; int[] amounts;
                GetUpgradeMaterials(targetLevel, out ids, out amounts);
                for (int i = 0; i < ids.Length; i++)
                {
                    TaleWorlds.Core.ItemObject item = FindItem(ids[i]);
                    if (item == null) continue;
                    MobileParty.MainParty.ItemRoster.AddToCounts(item, -amounts[i]);
                    MeritDebug.Log("荣军院", string.Format("升级消耗 {0} ×{1}", ids[i], amounts[i]));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("ConsumeMaterials异常", ex);
            }
        }

        /// <summary>能否升级：是荣军院 + 未满级 + 已过等待期 + 钱够 + 物资够</summary>
        public static bool CanUpgrade(Settlement s, out string reason)
        {
            reason = null;
            MeritHallRecord rec = FindHall(s);
            if (rec == null) { reason = "这里还不是荣军院"; return false; }
            if (rec.Level >= MaxHallLevel) { reason = "已经是最高等级了"; return false; }

            int target = rec.Level + 1;
            int needDays = GetUpgradeDays(target);
            int elapsed = MeritDataManager.GetCurrentDay() - rec.LastUpgradeDay;
            if (elapsed < needDays)
            {
                reason = string.Format("还需 {0} 天才能扩建（已过 {1} / {2} 天）",
                    needDays - elapsed, elapsed, needDays);
                return false;
            }

            int needGold = GetUpgradeGold(target);
            int gold = Hero.MainHero != null ? Hero.MainHero.Gold : 0;
            if (gold < needGold)
            {
                reason = string.Format("需要 {0} 第纳尔（当前 {1}）", needGold, gold);
                return false;
            }

            // ⚠️ 物资消耗已取消（2026-09-15 维护者拍板）：扩建只看**钱 + 等待天数**。
            //    `GetUpgradeMaterials` / `CheckMaterials` / `ConsumeMaterials` 三个方法保留在文件里
            //    备将来复用，但**不再参与任何流程**。
            return true;
        }

        /// <summary>升级：扣钱 → 记等待起点 → 等级 +1（栏位随等级提升，见 GetSquireSlots）</summary>
        public static bool Upgrade(Settlement s, out string reason)
        {
            if (!CanUpgrade(s, out reason)) return false;

            MeritHallRecord rec = FindHall(s);
            if (rec == null) { reason = "找不到荣军院记录"; return false; }

            int target = rec.Level + 1;
            try
            {
                int gold = GetUpgradeGold(target);
                TaleWorlds.CampaignSystem.Actions.GiveGoldAction.ApplyBetweenCharacters(
                    Hero.MainHero, null, gold, true);

                // 物资消耗已取消（2026-09-15 维护者拍板）

                rec.Level = target;
                rec.LastUpgradeDay = MeritDataManager.GetCurrentDay();

                MeritDebug.Log("荣军院", string.Format("{0} 升级到 {1} 级（侍从栏位 {2}）",
                    s.StringId, rec.Level, GetSquireSlots(rec.Level)));

                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                    "{0} 已扩建到 {1} 级，可安置 {2} 位侍从。",
                    rec.DisplayName ?? s.Name.ToString(), rec.Level, GetSquireSlots(rec.Level))));

                NotifyMapRefresh(s);
                return true;
            }
            catch (Exception ex)
            {
                reason = "升级过程中发生异常（详见运行日志）";
                MeritModSubModule.LogError("MeritHallManager.Upgrade异常", ex);
                return false;
            }
        }

        /// <summary>能否改造：玩家家族的村庄 + 尚未改造 + 数量未超上限</summary>
        public static bool CanConvert(Settlement s, out string reason)
        {
            reason = null;
            if (s == null) { reason = "无效据点"; return false; }
            if (!s.IsVillage) { reason = "只有村庄可以改造为荣军院"; return false; }
            if (IsMeritHall(s)) { reason = "这里已经是荣军院了"; return false; }

            Clan playerClan = Clan.PlayerClan;
            if (playerClan == null) { reason = "玩家家族无效"; return false; }

            // ⚠️ 必须比较【家族】而不是【派系】：MapFaction 是王国级，同王国的友方封臣也会相等。
            if (s.OwnerClan == null || s.OwnerClan != playerClan)
            {
                reason = "只能改造自己家族拥有的村庄";
                return false;
            }

            int max = GetMaxHalls();
            if (Halls.Count >= max)
            {
                reason = string.Format("荣军院数量已达上限（家族{0}级最多{1}座）", playerClan.Tier, max);
                return false;
            }
            return true;
        }

        /// <summary>能否撤销：记录在册、【或】是早期版本遗留的固定名「荣军院」——
        /// 刻意不限归属与上限。兼容旧遗留的理由：引入数据层之前改造过的村庄没有记录，
        /// 若不兼容它们，玩家的旧档里会留下"改不回去的村庄"。</summary>
        public static bool CanRestore(Settlement s, out string reason)
        {
            reason = null;
            if (s == null) { reason = "无效据点"; return false; }
            if (IsMeritHall(s)) return true;
            if (IsLegacyHall(s)) return true;      // 旧版遗留（有固定名、无记录）
            reason = "这里不是荣军院";
            return false;
        }

        /// <summary>早期版本以固定名「荣军院」作标识、且未写入记录 —— 仅用于识别遗留数据</summary>
        private const string LegacyHallName = "荣军院";

        private static bool IsLegacyHall(Settlement s)
        {
            try
            {
                if (s == null || s.Party == null) return false;
                TextObject cn = s.Party.CustomName;
                return cn != null && cn.ToString() == LegacyHallName;
            }
            catch { return false; }
        }

        // ───────────────────────── 动作 ─────────────────────────

        /// <summary>改造为荣军院：写入记录 + 设 CustomName 为玩家取的名字</summary>
        public static bool Convert(Settlement s, string displayName)
        {
            string reason;
            if (!CanConvert(s, out reason))
            {
                if (!string.IsNullOrEmpty(reason))
                    InformationManager.DisplayMessage(new InformationMessage(reason));
                return false;
            }

            string name = string.IsNullOrEmpty(displayName) ? "荣军院" : displayName.Trim();

            if (!SetCustomName(s, new TextObject(name)))
            {
                InformationManager.DisplayMessage(new InformationMessage("改造失败：无法设置据点名称。"));
                MeritModSubModule.LogError("MeritHallManager.Convert 设置 CustomName 失败",
                    new InvalidOperationException("PartyBase.CustomName 不可写"));
                return false;
            }

            Halls.Add(new MeritHallRecord
            {
                SettlementId = s.StringId,
                DisplayName = name,
                Level = 1,
                SquireIds = new List<string>(),
                BuiltDay = MeritDataManager.GetCurrentDay(),
                // 模块D：等待期从改造完成那天起算（否则 LastUpgradeDay=0 会变成"立刻可升 2 级"）
                LastUpgradeDay = MeritDataManager.GetCurrentDay()
            });

            MeritDebug.Log("荣军院", string.Format("{0} 已改造为荣军院「{1}」（原名保留，可撤销）",
                s.StringId, name));
            InformationManager.DisplayMessage(new InformationMessage(
                string.Format("村庄已改造为荣军院：{0}", name)));
            return true;
        }

        /// <summary>撤销荣军院：删记录 + 清 CustomName（村庄恢复原名，原生逻辑从未被改动过）</summary>
        /// <summary>
        /// Rename the hall (public wrapper used by the adjust submenu).
        /// Empty input restores the settlement's original name. Also updates the saved DisplayName.
        /// </summary>
        public static bool RenameHall(Settlement s, string newName)
        {
            try
            {
                if (s == null || s.Party == null) return false;
                TaleWorlds.Localization.TextObject t = string.IsNullOrEmpty(newName)
                    ? null : new TaleWorlds.Localization.TextObject(newName);
                bool ok = SetCustomName(s, t);
                if (ok)
                {
                    MeritHallRecord rec = FindHall(s);
                    if (rec != null) rec.DisplayName = string.IsNullOrEmpty(newName) ? null : newName;
                    MeritDebug.Log("荣军院", string.Format("{0} 改名为 {1}", s.StringId,
                        string.IsNullOrEmpty(newName) ? "(恢复原名)" : newName));
                }
                return ok;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallManager.RenameHall异常", ex);
                return false;
            }
        }
        public static bool Restore(Settlement s)
        {
            if (s == null || s.Party == null) return false;

            MeritHallRecord rec = FindHall(s);
            bool legacy = IsLegacyHall(s);
            if (rec == null && !legacy)
            {
                InformationManager.DisplayMessage(new InformationMessage("这里不是荣军院，无需撤销。"));
                return false;
            }

            if (!SetCustomName(s, null))
            {
                InformationManager.DisplayMessage(new InformationMessage("撤销失败：无法清除据点名称。"));
                MeritModSubModule.LogError("MeritHallManager.Restore 清除 CustomName 失败",
                    new InvalidOperationException("PartyBase.CustomName 不可写"));
                return false;
            }

            // 模块H：荣军院没了，驻扎在村里的驻军随之解散
            //（不做"把人退回玩家队里"的处理 —— 撤销是彻底收回，避免玩家用撤销当免费兵源；
            //  搬迁也走这条路：荣军院换个村庄，旧村的驻军一并解散）
            MeritHallGarrisonService.RemoveGarrison(s, "荣军院离开该村庄");

            // 2026-09-16：巡逻队同理 —— 荣军院没了，它作为"驻扎在村里的部队"也一并解散。
            // ⚠️ 必须先拆外派登记（`MeritHallEscortDispatchBehavior`），否则村民队伍里那些兵的
            //    登记会悬空；该行为自己会在每日巡检里清理失效村庄的登记。
            MeritHallEscortService.RemoveEscort(s, "荣军院离开该村庄");

            if (rec != null) Halls.Remove(rec);
            MeritDebug.Log("荣军院", string.Format("{0} 已撤销荣军院，恢复原名{1}",
                s.StringId, legacy && rec == null ? "（旧版遗留数据，无记录可删）" : ""));
            InformationManager.DisplayMessage(new InformationMessage("已撤销荣军院，该村庄恢复原名。"));
            return true;
        }

        // ───────────────────────── 搬迁（批2 · 两段式）─────────────────────────
        //
        // 交互：① 在荣军院菜单点「搬迁荣军院（另择一地）」记下源 →
        //       ② 走到玩家自己的另一座村庄，点「迁入荣军院」完成。
        // 为什么分两段：玩家按家族等级可以有 1~6 座荣军院，"搬哪一座"必须由玩家指定，
        // 而弹列表选择需要自建面板 —— 两段式让"走位"承担选择，零新 UI。

        /// <summary>「待搬迁源」的独立存档键（与 SaveKey 同理，不动 Merit_Ver）</summary>
        public const string SaveKeyMove = "Merit_HallMove";

        /// <summary>待搬迁源据点的 StringId；null / 空 = 没有进行中的搬迁</summary>
        public static string PendingMoveSourceId = null;

        /// <summary>取待搬迁的源据点对象（已失效返回 null）</summary>
        public static Settlement GetPendingMoveSource()
        {
            try
            {
                if (string.IsNullOrEmpty(PendingMoveSourceId)) return null;
                return Settlement.All != null
                    ? Settlement.All.FirstOrDefault(x => x != null && x.StringId == PendingMoveSourceId)
                    : null;
            }
            catch { return null; }
        }

        /// <summary>第一段：记下源。源本身**不改变**，玩家随时可以取消。</summary>
        public static bool BeginMove(Settlement from)
        {
            MeritHallRecord rec = FindHall(from);
            if (rec == null)
            {
                InformationManager.DisplayMessage(new InformationMessage("当前村庄不是荣军院，无法搬迁。"));
                return false;
            }

            PendingMoveSourceId = from.StringId;
            MeritDebug.Log("荣军院", string.Format("开始搬迁：源={0}（{1}）", from.StringId, rec.DisplayName));
            InformationManager.DisplayMessage(new InformationMessage(string.Format(
                "已选择搬迁「{0}」。请前往你想设为荣军院的村庄，在其菜单里选择「迁入荣军院」。", rec.DisplayName)));
            return true;
        }

        /// <summary>取消进行中的搬迁</summary>
        public static void CancelMove()
        {
            PendingMoveSourceId = null;
            InformationManager.DisplayMessage(new InformationMessage("已取消荣军院搬迁。"));
        }

        /// <summary>第二段：完成搬迁。原村庄还原为普通村庄，目标村庄接管名称 / 等级 / 驻留侍从 / 建造日。</summary>
        public static bool MoveHall(Settlement from, Settlement to, out string reason)
        {
            reason = null;
            if (from == null || to == null) { reason = "据点无效"; return false; }
            if (from == to) { reason = "源与目标是同一座村庄"; return false; }

            MeritHallRecord old = FindHall(from);
            if (old == null) { reason = "源村庄不是荣军院"; return false; }
            if (!to.IsVillage) { reason = "只能迁入村庄"; return false; }
            if (to.OwnerClan != Clan.PlayerClan) { reason = "只能迁入你自己的村庄"; return false; }
            if (FindHall(to) != null) { reason = "目标已经是荣军院"; return false; }

            // 先把要带过去的东西备份下来：Restore / Convert 会重建记录，等级与驻留列表会丢
            string name = old.DisplayName;
            int level = old.Level;
            List<string> squires = old.SquireIds != null ? new List<string>(old.SquireIds) : new List<string>();
            int builtDay = old.BuiltDay;

            // ⚠️ 顺序不能反：先 Restore 使总数 -1，Convert 的数量上限检查才会通过（搬迁不增加总数）
            if (!Restore(from))
            {
                reason = "还原原荣军院失败";
                return false;
            }
            if (!Convert(to, name))
            {
                reason = "改造目标村庄失败（原荣军院已还原，可重新改造）";
                return false;
            }

            MeritHallRecord moved = FindHall(to);
            if (moved != null)
            {
                moved.Level = level;
                moved.SquireIds = squires;
                moved.BuiltDay = builtDay;
            }
            PendingMoveSourceId = null;

            MeritDebug.Log("荣军院", string.Format("搬迁完成：{0} → {1}（{2}，等级{3}，驻留{4}人）",
                from.StringId, to.StringId, name, level, squires.Count));
            InformationManager.DisplayMessage(new InformationMessage(string.Format("荣军院已迁至此处：{0}", name)));
            return true;
        }

        /// <summary>「待搬迁源」的存档（单元素，远小于 32KB 元素硬限）</summary>
        public static List<string> SaveMoveToStrings()
        {
            return new List<string> { PendingMoveSourceId ?? "" };
        }

        /// <summary>读档恢复「待搬迁源」（旧档无此键 → strings 为 null → 无进行中的搬迁）</summary>
        public static void LoadMoveFromStrings(List<string> strings)
        {
            try
            {
                PendingMoveSourceId =
                    (strings != null && strings.Count > 0 && !string.IsNullOrEmpty(strings[0]))
                        ? strings[0] : null;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallManager.LoadMoveFromStrings异常", ex);
            }
        }

        /// <summary>读档后把 CustomName 与记录对齐（防止存档里名字被别处改动）</summary>
        public static void SyncDisplayNames()
        {
            try
            {
                for (int i = 0; i < Halls.Count; i++)
                {
                    MeritHallRecord r = Halls[i];
                    if (r == null || string.IsNullOrEmpty(r.SettlementId)) continue;
                    Settlement s = Settlement.All != null
                        ? Settlement.All.FirstOrDefault(x => x != null && x.StringId == r.SettlementId)
                        : null;
                    if (s == null || s.Party == null) continue;

                    string want = string.IsNullOrEmpty(r.DisplayName) ? "荣军院" : r.DisplayName;
                    TextObject cur = s.Party.CustomName;
                    if (cur == null || cur.ToString() != want)
                        SetCustomName(s, new TextObject(want));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritHallManager.SyncDisplayNames异常", ex); }
        }

        // ───────────────────────── 内嵌存档（照抄 SquireManager 模式）─────────────────────────

        /// <summary>序列化成字符串列表（每条一个 JSON）</summary>
        public static List<string> SaveToStrings()
        {
            try { return Halls.Select(h => JsonConvert.SerializeObject(h, Formatting.None)).ToList(); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallManager.SaveToStrings异常", ex);
                return new List<string>();
            }
        }

        /// <summary>从字符串列表恢复（旧档无此键时 strings 为 null → 空列表，天然兼容）</summary>
        public static void LoadFromStrings(List<string> strings)
        {
            Halls = new List<MeritHallRecord>();
            try
            {
                if (strings != null)
                {
                    foreach (string s in strings)
                    {
                        try
                        {
                            MeritHallRecord r = JsonConvert.DeserializeObject<MeritHallRecord>(s);
                            if (r != null && !string.IsNullOrEmpty(r.SettlementId)) Halls.Add(r);
                        }
                        catch { }
                    }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritHallManager.LoadFromStrings异常", ex); }
        }

        // ───────────────────────── 工具 ─────────────────────────

        /// <summary>设/清 PartyBase.CustomName（属性可写性跨版本可能不同，走反射兜底）</summary>
        private static bool SetCustomName(Settlement s, TextObject name)
        {
            try
            {
                PartyBase party = s.Party;
                if (party == null) return false;

                PropertyInfo p = typeof(PartyBase).GetProperty("CustomName",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (p != null && p.CanWrite)
                {
                    p.SetValue(party, name);
                    NotifyMapRefresh(s);
                    return true;
                }
                return false;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallManager.SetCustomName异常", ex);
                return false;
            }
        }

        /// <summary>
        /// 改名后请求地图侧刷新名牌。
        ///
        /// 【为什么需要】PartyBase.CustomName 是 { get; private set; } 的纯属性、setter 内无通知逻辑，
        /// 而大地图的据点名走「Nameplate（名牌）」体系
        /// （SettlementNameplateWidget / NameplateVM.IsVisibleOnMap 等，SandBox.ViewModelCollection.Nameplate），
        /// 名牌是按需创建/销毁的 —— 只改数据不会即时反映，表现为「改名后要读档才看到新名字」。
        ///
        /// 【手段】NameplateVM.IsVisibleOnMap 是带 OnPropertyChangedWithValue 的属性，
        /// 切换一次 Settlement.IsVisible（false→true）可促使名牌实体重建；
        /// 再叠加 VisualTrackerManager.SetDirty() 让追踪器版本号变化、请求地图侧重算。
        /// </summary>
        private static void NotifyMapRefresh(Settlement s)
        {
            try
            {
                // ① 切换可见性，促使名牌实体重建
                if (s != null)
                {
                    bool vis = s.IsVisible;
                    s.IsVisible = false;
                    s.IsVisible = vis;
                }

                // ② 标记追踪器为脏
                if (Campaign.Current != null && Campaign.Current.VisualTrackerManager != null)
                    Campaign.Current.VisualTrackerManager.SetDirty();

                // ③ 刷新当前菜单：玩家正开着村庄菜单时改造/撤销，选项的 condition 不会自动重算
                //    （GameMenuOption 的条件在菜单打开时求值一次），表现为「改造后选项还亮着、撤销还灰着」。
                //    MenuContext.Refresh() 是 public（MenuContext.cs:50），可促使选项状态重算。
                //    这里用 var 承接，避免依赖 MenuContext 所在命名空间（跨版本可能不同）。
                var mc = Campaign.Current != null ? Campaign.Current.CurrentMenuContext : null;
                if (mc != null) mc.Refresh();

                // ④ 退出重进当前村庄菜单 —— 让菜单 init **完整重跑**。
                //    ⚠️ `MenuContext.Refresh()` 只重算**选项状态**，不重跑 init 里的**文案替换**
                //    （菜单标题与措辞都是 init 阶段改的）⇒ 改造/撤销后标题、措辞会停在旧状态。
                //    所以这里真的退一次菜单再激活同名菜单，等价于玩家手动「退出重进本村庄」。
                //    荣军院走的就是原生村庄菜单，id 固定为 "village"（见 MeritHallMenuBehavior.MenuId）。
                try
                {
                    TaleWorlds.CampaignSystem.GameMenus.GameMenu.ExitToLast();
                    TaleWorlds.CampaignSystem.GameMenus.GameMenu.ActivateGameMenu("village");
                }
                catch (Exception ex2)
                {
                    // 重进失败不影响数据，只是菜单文案要等玩家自己重进
                    MeritDebug.Log("荣军院", "菜单退出重进失败（已忽略，退化为仅 Refresh）: " + ex2.Message);
                }

                MeritDebug.Log("荣军院", "已请求地图名牌刷新（切换可见性 + SetDirty + 菜单 Refresh + 退出重进）");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallManager.NotifyMapRefresh异常", ex);
            }
        }
    }
}
