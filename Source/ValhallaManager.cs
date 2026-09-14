using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;

namespace MeritMod.Core
{
    /// <summary>
    /// 英灵殿数据管理：英灵名录的增删查 + 存档读写。
    ///
    /// 【存档方式】与 `SquireManager` 完全一致：**每条英灵一个 JSON 字符串**，
    ///   交由 `MeritCampaignBehavior` 走内嵌存档（`Merit_Ver=3` 整条流分片，
    ///   单元素远小于 32KB —— 一条快照约 2KB，安全）。
    ///
    /// 【语义】录入英灵 = **复制快照**，**不消耗原侍从**（维护者 2026-09-14 明确）；
    ///   取出英灵 = **新建英雄 + 新档案**，不夺舍、不替换任何现有 NPC。
    /// </summary>
    public static class ValhallaManager
    {
        /// <summary>内嵌存档键名。照抄荣军院的接法：用**独立键**而不塞进既有 payload
        /// —— 改动最小、不触碰既有格式校验，旧档读不到该键会回填 null，天然向后兼容（无需升 Merit_Ver）。</summary>
        public const string SaveKey = "Merit_Valhallas";

        /// <summary>英灵名录</summary>
        public static List<ValhallaHero> Heroes { get; private set; } = new List<ValhallaHero>();

        // ───────────────────────── 存档 ─────────────────────────

        /// <summary>导出为字符串列表（内嵌存档用）</summary>
        public static List<string> SaveToStrings()
        {
            try
            {
                return Heroes.Select(h => JsonConvert.SerializeObject(h, Formatting.None)).ToList();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("ValhallaManager.SaveToStrings异常", ex);
                return new List<string>();
            }
        }

        /// <summary>从字符串列表恢复</summary>
        public static void LoadFromStrings(List<string> strings)
        {
            Heroes = new List<ValhallaHero>();
            try
            {
                if (strings != null)
                {
                    foreach (string s in strings)
                    {
                        if (string.IsNullOrEmpty(s)) continue;
                        try
                        {
                            ValhallaHero h = JsonConvert.DeserializeObject<ValhallaHero>(s);
                            if (h != null && !string.IsNullOrEmpty(h.SnapshotId))
                            {
                                Heroes.Add(h);
                            }
                        }
                        catch { /* 单条坏了就跳过，不影响其余 */ }
                    }
                }
                MeritModSubModule.LogInfo(string.Format("英灵殿载入：{0} 位英灵", Heroes.Count));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("ValhallaManager.LoadFromStrings异常", ex);
            }
        }

        /// <summary>新开战役时必须显式清空（静态列表不会自动重置）</summary>
        public static void Clear()
        {
            Heroes = new List<ValhallaHero>();
        }

        // ───────────────────────── 名录操作 ─────────────────────────

        /// <summary>录入一位英灵（同 SnapshotId 视为重复，返回 false）</summary>
        public static bool Add(ValhallaHero hero)
        {
            if (hero == null || string.IsNullOrEmpty(hero.SnapshotId)) return false;
            if (Heroes.Any(h => h.SnapshotId == hero.SnapshotId)) return false;

            Heroes.Add(hero);
            MeritDebug.Log("英灵", string.Format("录入英灵：{0}（名录共 {1} 位）", hero.DisplayName, Heroes.Count));
            return true;
        }

        /// <summary>按快照 id 取英灵</summary>
        public static ValhallaHero Get(string snapshotId)
        {
            if (string.IsNullOrEmpty(snapshotId)) return null;
            return Heroes.FirstOrDefault(h => h.SnapshotId == snapshotId);
        }

        /// <summary>移除英灵（返回是否找到并移除）</summary>
        public static bool Remove(string snapshotId)
        {
            if (string.IsNullOrEmpty(snapshotId)) return false;

            int n = Heroes.RemoveAll(h => h.SnapshotId == snapshotId);
            if (n > 0)
            {
                MeritDebug.Log("英灵", string.Format("移除英灵 {0}（名录余 {1} 位）", snapshotId, Heroes.Count));
                return true;
            }
            return false;
        }

        /// <summary>名录是否为空</summary>
        public static bool IsEmpty
        {
            get { return Heroes == null || Heroes.Count == 0; }
        }
    }
}
