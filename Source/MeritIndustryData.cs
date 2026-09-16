using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;

namespace MeritMod.Core
{
    /// <summary>
    /// 荣军院**产业系统**（模块 B 深化）：每个产业固定产一样货，按荣军院等级解锁槽位。
    ///
    /// ⚠️⚠️ 铁律：**产业产出的物品一律取 `DefaultItems` 的公开属性**（`DefaultItems.Grain` 等），
    ///   **绝不硬编码 id 字符串** —— 上次升级物资就是因为猜 `hardwood`/`iron`/`tools` 的 id，
    ///   最后不得不把物资消耗整个取消。`DefaultItems` 是引擎自己初始化的，跨版本稳定。
    ///   想扩充新产业？先在游戏里看 `[产业诊断]` 那条日志列出的**真实商品清单**，再往表里加。
    ///
    /// 头人增益（沿用模块 C 口径）：
    ///   · **平民头人**：每人 **+10% 全部产业产量**（他们管生产）
    ///   · **贵族头人**：不加产量，走军事线（招募档位 / 贵族兵 / 驻军上限 / 巡逻队）
    /// </summary>
    internal static class MeritIndustryData
    {
        /// <summary>一个产业：产出一种货，按等级解锁</summary>
        public sealed class Industry
        {
            public string Key;          // 存档里记的稳定键（不用物品 id，避免物品改名就丢档）
            public string DisplayName;  // 面板上的中文名
            public Func<ItemObject> GetItem;   // 取产物（用 DefaultItems 属性，绝不写 id 字符串）
            public int RequiredLevel;
            public int Cost;
            public int BaseYield;
        }

        /// <summary>
        /// 产业总表。等级 1/2/3 各解锁一批，槽位数 = 等级（1/2/3）。
        /// ⚠️ 产物全部来自 `DefaultItems` 属性 —— 见类顶说明。
        /// </summary>
        public static readonly List<Industry> All = new List<Industry>
        {
            // ── 一级：地里长的、山上砍的 ──
            new Industry { Key = "farm",    DisplayName = "麦田",   GetItem = () => DefaultItems.Grain,    RequiredLevel = 1, Cost = 0,     BaseYield = 8 },
            new Industry { Key = "lumber",  DisplayName = "林场",   GetItem = () => DefaultItems.HardWood, RequiredLevel = 1, Cost = 0,     BaseYield = 6 },
            new Industry { Key = "hunt",    DisplayName = "猎场",   GetItem = () => DefaultItems.Meat,     RequiredLevel = 1, Cost = 0,     BaseYield = 5 },

            // ── 二级：初加工 ──
            new Industry { Key = "tannery", DisplayName = "制皮坊", GetItem = () => DefaultItems.Hides,    RequiredLevel = 2, Cost = 8000,  BaseYield = 6 },
            new Industry { Key = "mine",    DisplayName = "铁矿场", GetItem = () => DefaultItems.IronOre,  RequiredLevel = 2, Cost = 8000,  BaseYield = 5 },
            new Industry { Key = "kiln",    DisplayName = "炭窑",   GetItem = () => DefaultItems.Charcoal, RequiredLevel = 2, Cost = 8000,  BaseYield = 6 },
            new Industry { Key = "sawmill", DisplayName = "木材厂", GetItem = () => DefaultItems.Planks,   RequiredLevel = 2, Cost = 8000,  BaseYield = 4 },

            // ── 三级：精工 ──
            new Industry { Key = "felt",    DisplayName = "制毡坊", GetItem = () => DefaultItems.Felt,     RequiredLevel = 3, Cost = 20000, BaseYield = 4 },
            new Industry { Key = "smithy",  DisplayName = "工具坊", GetItem = () => DefaultItems.Tools,    RequiredLevel = 3, Cost = 20000, BaseYield = 3 },
            new Industry { Key = "foundry", DisplayName = "炼铁厂", GetItem = () => DefaultItems.IronIngot1, RequiredLevel = 3, Cost = 20000, BaseYield = 6 },
        };

        /// <summary>该等级能建几个产业（= 槽位数 = 等级）</summary>
        public static int GetSlotCount(int hallLevel)
        {
            if (hallLevel <= 1) return 1;
            if (hallLevel == 2) return 2;
            return 3;
        }

        public static Industry Find(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            for (int i = 0; i < All.Count; i++)
                if (All[i].Key == key) return All[i];
            return null;
        }

        /// <summary>该等级解锁、当前**还没建**的产业（给面板"可建造"栏用）</summary>
        public static List<Industry> GetBuildable(int hallLevel, List<string> built)
        {
            var result = new List<Industry>();
            for (int i = 0; i < All.Count; i++)
            {
                Industry ind = All[i];
                if (ind.RequiredLevel > hallLevel) continue;          // 没解锁
                if (built != null && built.Contains(ind.Key)) continue; // 已建
                result.Add(ind);
            }
            return result;
        }

        /// <summary>
        /// 算出某座荣军院今天该产多少、产什么。
        /// ⚠️ **平民头人每人 +10%**（模块 C 口径），贵族头人不加产量。
        /// 返回值里 Amount 已含加成；多个产业共用同一个加成系数（各自取整）。
        /// </summary>
        public static List<KeyValuePair<ItemObject, int>> CalcDailyOutput(Settlement s, List<string> built)
        {
            var output = new List<KeyValuePair<ItemObject, int>>();
            try
            {
                if (s == null || built == null || built.Count == 0) return output;

                int commoners = MeritHallManager.CountCommonerHeadmen(s);
                float mult = commoners > 0 ? 1f + 0.10f * commoners : 1f;

                for (int i = 0; i < built.Count; i++)
                {
                    Industry ind = Find(built[i]);
                    if (ind == null) continue;

                    ItemObject item = null;
                    try { item = ind.GetItem(); } catch { }
                    if (item == null)
                    {
                        MeritDebug.Log("荣军院", string.Format("[产业] {0} 的产物取不到，本次跳过（物品可能不在该版本里）", ind.Key));
                        continue;
                    }

                    int amount = (int)Math.Round(ind.BaseYield * mult);
                    if (amount <= 0) continue;
                    output.Add(new KeyValuePair<ItemObject, int>(item, amount));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritIndustryData.CalcDailyOutput异常", ex);
            }
            return output;
        }

        /// <summary>
        /// 【诊断】把所有**可交易商品**（`IsTradeGood`）的 id 与名字打进运行日志。
        /// 用途：将来要扩充产业表时，照着这份**真实清单**挑产物，而不是猜 id。
        /// 每天最多打一次（由调用方控制调用时机）。
        /// </summary>
        public static void DumpTradeGoods()
        {
            try
            {
                var names = new List<string>();
                // ⚠️ `ItemObject.All` 不存在（只有 `CharacterObject.All` 那类特例），
                //   得走 `ObjectManager` 的类型列表接口。
                var all = TaleWorlds.Core.Game.Current?.ObjectManager?.GetObjectTypeList<ItemObject>();
                if (all == null) return;
                foreach (ItemObject item in all)
                {
                    if (item == null || !item.IsTradeGood) continue;
                    string nm = null;
                    try { nm = item.Name != null ? item.Name.ToString() : null; } catch { }
                    names.Add(string.Format("{0}({1})", item.StringId, nm ?? "?"));
                }
                MeritDebug.Log("荣军院", string.Format("[产业诊断] 本版本共有 {0} 种可交易商品：{1}",
                    names.Count, string.Join("、", names.ToArray())));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritIndustryData.DumpTradeGoods异常", ex);
            }
        }
    }
}
