using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace MeritMod.Core
{
    /// <summary>
    /// 英灵殿数据管理：英灵名录的增删查 + 存储。
    ///
    /// 【存储两处】
    ///   ① 游戏存档内嵌（独立键 `Merit_Valhallas`，每条一个紧凑 JSON）—— 跟档，含**召唤状态**
    ///   ② 外部档案 `Configs\MeritMod\valhalla\英灵名录.json`（每行一条）—— **跨存档收藏**，兼作内嵌的备份
    ///
    /// 【合并语义】（2026-09-14 外部化）
    ///   · 读档 = 内嵌 ∪ 外部，按 `SnapshotId` 去重，**同 id 以内嵌为准**（它带当前档的召唤状态）
    ///   · 保存 = 两处都写全量
    ///   · ⚠️ **外部档案不存召唤状态**：英灵在档1 被召唤出去了，切到档2 必须仍可召唤
    ///     ⇒ 写外部时把 `SummonedHeroStringId` 清空；从外部补进来的也一律置空
    ///
    /// 【语义】录入英灵 = **复制快照**、**不消耗原侍从**；
    ///   取出英灵 = **新建英雄 + 新档案**，不夺舍、不替换任何现有 NPC（维护者 2026-09-14 拍板）。
    /// </summary>
    public static class ValhallaManager
    {
        /// <summary>内嵌存档键名。照抄荣军院的接法：用**独立键**而不塞进既有 payload
        /// —— 改动最小、不触碰既有格式校验，旧档读不到该键会回填 null，天然向后兼容（无需升 Merit_Ver）。</summary>
        public const string SaveKey = "Merit_Valhallas";

        /// <summary>英灵名录</summary>
        public static List<ValhallaHero> Heroes { get; private set; } = new List<ValhallaHero>();

        /// <summary>⚠️ 读档/迁移期间挂起外部档案写入：避免"先清空再逐条补"的中间态被写进文件</summary>
        private static bool _suspendArchiveWrite;

        // ───────────────────────── 存档（内嵌）─────────────────────────

        /// <summary>单条快照的字节预算。原生存档器单字符串上限 32767（`WriteShort`），留约 2700 余量。</summary>
        private const int SnapshotByteBudget = 30000;

        private static int ByteLen(string s)
        {
            return string.IsNullOrEmpty(s) ? 0 : System.Text.Encoding.UTF8.GetByteCount(s);
        }

        /// <summary>
        /// 带预算的序列化：超限时**按影响从轻到重**逐级降级，保证第三方 mod 的超长装备 ID
        /// 也不可能把存档写坏。降级**只作用于写出去的 JSON**，内存里的快照 finally 全部还原。
        /// 顺序：丢便装 → 丢装备外观覆盖项 → 丢装备前缀 → 截断百科 → 保底丢战装。
        /// </summary>
        private static string SerializeWithBudget(ValhallaHero h, out string degradeNote)
        {
            degradeNote = null;
            string json = JsonConvert.SerializeObject(h, Formatting.None);
            if (ByteLen(json) <= SnapshotByteBudget) return json;

            var civilBackup = h.CivilianEquipment;
            var battleBackup = h.BattleEquipment;
            string encBackup = h.EncyclopediaText;
            var cosmeticBackup = new List<string>();
            var modBackup = new List<string>();
            try
            {
                // ① 丢便装（英灵该看的是战装）
                h.CivilianEquipment = new List<EquipSlotSnapshot>();
                json = JsonConvert.SerializeObject(h, Formatting.None);
                if (ByteLen(json) <= SnapshotByteBudget) { degradeNote = "丢弃便装"; return json; }

                // ② 丢装备外观覆盖项（CosmeticItemId）
                cosmeticBackup.Clear();
                if (battleBackup != null)
                    foreach (EquipSlotSnapshot s in battleBackup)
                    {
                        if (s == null) { cosmeticBackup.Add(null); continue; }
                        cosmeticBackup.Add(s.CosmeticItemId);
                        s.CosmeticItemId = null;
                    }
                json = JsonConvert.SerializeObject(h, Formatting.None);
                if (ByteLen(json) <= SnapshotByteBudget) { degradeNote = "丢弃便装与装备外观覆盖"; return json; }

                // ③ 丢装备前缀（ModifierId）—— 属性会退化，但名字与外观还在
                modBackup.Clear();
                if (battleBackup != null)
                    foreach (EquipSlotSnapshot s in battleBackup)
                    {
                        if (s == null) { modBackup.Add(null); continue; }
                        modBackup.Add(s.ModifierId);
                        s.ModifierId = null;
                    }
                json = JsonConvert.SerializeObject(h, Formatting.None);
                if (ByteLen(json) <= SnapshotByteBudget) { degradeNote = "丢弃便装、外观覆盖与装备前缀"; return json; }

                // ④ 截断百科（唯一不可控字段）
                if (!string.IsNullOrEmpty(encBackup) && encBackup.Length > 300)
                    h.EncyclopediaText = encBackup.Substring(0, 300);
                json = JsonConvert.SerializeObject(h, Formatting.None);
                if (ByteLen(json) <= SnapshotByteBudget) { degradeNote = "另截断百科至 300 字"; return json; }

                // ⑤ 保底：连战装也丢，只留身份与功勋 —— 宁可少记录，绝不坏档
                h.BattleEquipment = new List<EquipSlotSnapshot>();
                json = JsonConvert.SerializeObject(h, Formatting.None);
                degradeNote = "已降到最低限度（只留身份与功勋）";
                return json;
            }
            finally
            {
                h.CivilianEquipment = civilBackup;
                h.BattleEquipment = battleBackup;
                h.EncyclopediaText = encBackup;
                if (battleBackup != null)
                {
                    for (int i = 0; i < battleBackup.Count; i++)
                    {
                        if (battleBackup[i] == null) continue;
                        if (i < cosmeticBackup.Count) battleBackup[i].CosmeticItemId = cosmeticBackup[i];
                        if (i < modBackup.Count) battleBackup[i].ModifierId = modBackup[i];
                    }
                }
            }
        }

        /// <summary>导出为字符串列表（内嵌存档用）。顺带体检单条长度 —— 原生存档器对单个字符串用
        /// `WriteShort((short)len)` 写入，**硬上限 32767**，超了就是保存即坏档（内部资料 铁律 9）。</summary>
        public static List<string> SaveToStrings()
        {
            try
            {
                var list = new List<string>(Heroes.Count);
                int maxBytes = 0, maxChars = 0;
                string maxName = "";
                foreach (ValhallaHero h in Heroes)
                {
                    string note;
                    string json = SerializeWithBudget(h, out note);
                    list.Add(json);
                    int chars = json.Length;
                    int bytes = System.Text.Encoding.UTF8.GetByteCount(json);
                    if (bytes > maxBytes)
                    {
                        maxBytes = bytes; maxChars = chars;
                        maxName = h != null ? h.DisplayName : "?";
                    }
                    if (!string.IsNullOrEmpty(note))
                    {
                        MeritModSubModule.LogError("英灵快照超限降级", new Exception(string.Format(
                            "{0} 的快照超出 {1} 字节预算，已降级：{2}（该英灵本次写入会丢失部分数据）",
                            h != null ? h.DisplayName : "?", SnapshotByteBudget, note)));
                    }
                }

                MeritDebug.Log("英灵", string.Format(
                    "英灵快照长度：共 {0} 位，最长 {1} 字节/{2} 字符（{3}）／单元素上限 32767",
                    list.Count, maxBytes, maxChars, maxName));

                if (maxBytes > SnapshotByteBudget)
                {
                    MeritModSubModule.LogError("英灵快照长度告警", new Exception(string.Format(
                        "降级后最长一条仍有 {0} 字节/{1} 字符（{2}），已达 32767 硬限边缘",
                        maxBytes, maxChars, maxName)));
                }
                return list;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("ValhallaManager.SaveToStrings异常", ex);
                return new List<string>();
            }
        }

        /// <summary>从内嵌字符串列表恢复（**不碰外部档案**）</summary>
        public static void LoadFromStrings(List<string> strings)
        {
            _suspendArchiveWrite = true;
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
                MeritModSubModule.LogInfo(string.Format("英灵殿载入（存档内嵌）：{0} 位英灵", Heroes.Count));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("ValhallaManager.LoadFromStrings异常", ex);
            }
            finally { _suspendArchiveWrite = false; }
        }

        // ───────────────────────── 外部档案（跨存档收藏 / 备份）─────────────────────────

        /// <summary>
        /// 把当前名录**全量**写入外部档案（每行一条紧凑 JSON）。
        /// ⚠️ 写出去的是"纯净版"：临时清掉 `SummonedHeroStringId` / `SummonedDay` ——
        ///   召唤状态是**跟档**的，带到别的存档会让那位英灵在新档里召唤不出来。
        /// </summary>
        public static void SaveArchive()
        {
            if (_suspendArchiveWrite) return;
            try
            {
                MeritPaths.EnsureValhallaDir();
                var sb = new System.Text.StringBuilder();
                int n = 0;
                foreach (ValhallaHero h in Heroes)
                {
                    if (h == null || string.IsNullOrEmpty(h.SnapshotId)) continue;

                    string oldSummon = h.SummonedHeroStringId;
                    int oldDay = h.SummonedDay;
                    try
                    {
                        h.SummonedHeroStringId = null;
                        h.SummonedDay = 0;
                        sb.AppendLine(JsonConvert.SerializeObject(h, Formatting.None));
                        n++;
                    }
                    finally
                    {
                        h.SummonedHeroStringId = oldSummon;
                        h.SummonedDay = oldDay;
                    }
                }
                File.WriteAllText(MeritPaths.ValhallaArchivePath, sb.ToString());
                MeritDebug.Log("英灵", string.Format("外部英灵档案已写入：{0} 位 → {1}",
                    n, MeritPaths.ValhallaArchivePath));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("ValhallaManager.SaveArchive异常", ex);
            }
        }

        /// <summary>
        /// 读外部档案并合并进当前名录（跨存档恢复 + 旧档迁移）。
        /// 规则：按 `SnapshotId` 去重，**同 id 保留当前内存那份**（带当前档的召唤状态）；
        ///       从外部补进来的视为"未召唤"。返回补入位数。
        /// </summary>
        public static int MergeArchive()
        {
            int added = 0;
            _suspendArchiveWrite = true;
            try
            {
                string path = MeritPaths.ValhallaArchivePath;
                if (!File.Exists(path))
                {
                    // 首次跑（旧档升级 / 全新环境）：名录里已有的英灵直接迁移到外部档案
                    MeritModSubModule.LogInfo("英灵殿外部档案不存在，将按当前名录初始化");
                    return 0;
                }

                var known = new HashSet<string>(Heroes.Where(h => h != null).Select(h => h.SnapshotId));
                foreach (string line in File.ReadAllLines(path))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        ValhallaHero h = JsonConvert.DeserializeObject<ValhallaHero>(line.Trim());
                        if (h == null || string.IsNullOrEmpty(h.SnapshotId)) continue;
                        if (known.Contains(h.SnapshotId)) continue;
                        h.SummonedHeroStringId = null;   // 召唤状态跟档，一律不跨档
                        h.SummonedDay = 0;
                        Heroes.Add(h);
                        known.Add(h.SnapshotId);
                        added++;
                    }
                    catch { /* 单行坏了跳过 */ }
                }

                if (added > 0)
                {
                    MeritModSubModule.LogInfo(string.Format(
                        "英灵殿外部档案合并：从跨存档收藏补入 {0} 位英灵", added));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("ValhallaManager.MergeArchive异常", ex);
            }
            finally
            {
                _suspendArchiveWrite = false;
                // 合并完成后立刻把全量对齐回外部档案：既落定"内嵌独有的迁移"，也保证收藏始终完整
                SaveArchive();
            }
            return added;
        }

        /// <summary>只清内存，**不动外部档案** —— 跨存档收藏正是靠它活下来</summary>
        public static void Clear()
        {
            _suspendArchiveWrite = true;
            Heroes = new List<ValhallaHero>();
            _suspendArchiveWrite = false;
        }

        // ───────────────────────── 名录操作 ─────────────────────────

        /// <summary>录入一位英灵（同 SnapshotId 视为重复，返回 false）</summary>
        public static bool Add(ValhallaHero hero)
        {
            if (hero == null || string.IsNullOrEmpty(hero.SnapshotId)) return false;
            if (Heroes.Any(h => h.SnapshotId == hero.SnapshotId)) return false;

            Heroes.Add(hero);
            MeritDebug.Log("英灵", string.Format("录入英灵：{0}（名录共 {1} 位）", hero.DisplayName, Heroes.Count));
            SaveArchive();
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
                // ⚠️ 必须同步删掉外部档案里的那一份，否则下次读档它又回来了
                SaveArchive();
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
