using System;
using System.Collections.Generic;

namespace MeritMod.Core
{
    /// <summary>装备槽快照（逐槽存物品 id + 修饰符 id，还原时可精确复原）</summary>
    public class EquipSlotSnapshot
    {
        /// <summary>EquipmentIndex 的整数值</summary>
        public int Slot { get; set; }
        public string ItemId { get; set; }
        public string ModifierId { get; set; }
        /// <summary>外观覆盖物品（`EquipmentElement.CosmeticItem`）。
        /// ⚠️ 漏掉它会导致头盔等装备**丢外观**（2026-09-14 踩过：召唤出的英灵光着头）。</summary>
        public string CosmeticItemId { get; set; }
    }

    /// <summary>
    /// 英灵快照：一个英雄的**完整可重建状态**。
    /// 由 `ValhallaSnapshotService` 从 Hero 读取（Capture），再还原回新 Hero（Restore）。
    /// ⚠️ 与 `SquireInfo`（运行时状态：带队/巡逻/俘虏）是两回事，本类只保存"这个人是谁"。
    /// </summary>
    public class ValhallaHero
    {
        // ───────── 标识 ─────────

        public string SnapshotId { get; set; }
        /// <summary>安放日期（游戏天）</summary>
        public int SavedDay { get; set; }
        /// <summary>原英雄的 StringId（历史溯源用，不参与还原）</summary>
        public string SourceHeroStringId { get; set; }

        /// <summary>
        /// 【一次一召唤】当前召唤在外的那位英雄的 StringId（空 = 可召唤）。
        /// 英灵同时只能有一位在外；玩家「收回」或那位英灵阵亡/被遣散后清空，才能再次召唤。
        /// </summary>
        public string SummonedHeroStringId { get; set; }

        /// <summary>【一次一召唤】本次召唤发生的游戏天数（展示/排查用）</summary>
        public int SummonedDay { get; set; }
        /// <summary>原兵种 id（建 Hero 骨架时要用）</summary>
        public string TroopId { get; set; }

        /// <summary>
        /// 原英雄的文化 id。
        /// ⚠️ 存在的意义（2026-09-17 健壮化）：Hero 的**文化只从兵种模板带出来**
        /// （`Hero.SetInitialValuesFromCharacter` 里 `Culture = characterObject.Culture`），
        /// 而文化决定名字库 / 外貌 / 兵种树归属 / 默认装备池。
        /// 一旦 `TroopId` 失效（DLC 卸载、别的 mod 删掉该兵种），没有它就只能连文化一起丢掉；
        /// 有它就能退到**同文化的基础兵种**当骨架。旧档此字段为 null ⇒ 自动走老路径。
        /// </summary>
        public string CultureId { get; set; }
        /// <summary>身份：Squire / Knight / Companion（SquireManager.PromoteIdentity 的整数值）</summary>
        public int IdentityRaw { get; set; }

        // ───────── 名字 ─────────
        // 侍从的名字 = 称号 + 角色名（角色名即维护者说的"后缀名"位置的显示名）

        /// <summary>称号（= SquireInfo.CustomPrefix）</summary>
        public string Title { get; set; }
        /// <summary>角色名（= 晋升时的 suffix；档案里就是 VeteranRecord.GivenName）</summary>
        public string RoleName { get; set; }
        /// <summary>士兵档案里的原名（留档/溯源，还原时作为 RoleName 的兜底）</summary>
        public string SourceGivenName { get; set; }

        // ───────── 外观（4 个值即可完整重建） ─────────

        public float Age { get; set; }
        public float Weight { get; set; }
        public float Build { get; set; }
        /// <summary>StaticBodyProperties 的 8 个 ulong KeyPart，逗号分隔</summary>
        public string StaticBodyKeys { get; set; }

        // ───────── 成长 ─────────

        /// <summary>等级（Hero.Level 是 public 字段）</summary>
        public int Level { get; set; }
        /// <summary>6 个属性：Vigor/Control/Endurance/Cunning/Social/Intelligence（key = StringId）</summary>
        public Dictionary<string, int> Attributes { get; set; }
        /// <summary>18 个技能（key = DefaultSkills 的 StringId）</summary>
        public Dictionary<string, int> Skills { get; set; }
        /// <summary>5 个人格特质：Mercy/Valor/Honor/Generosity/Calculating（key = StringId）</summary>
        public Dictionary<string, int> Traits { get; set; }

        // ───────── 装备（两套） ─────────

        public List<EquipSlotSnapshot> BattleEquipment { get; set; }
        public List<EquipSlotSnapshot> CivilianEquipment { get; set; }

        // ───────── 背景 ─────────

        /// <summary>百科文本（内含自动生成的背景故事 + 军事履历）</summary>
        public string EncyclopediaText { get; set; }

        // ───────── 功勋留档（不参与 Hero 还原，仅作英灵名录展示） ─────────

        public int ServiceDays { get; set; }
        public int TotalKills { get; set; }
        public int TotalLordKills { get; set; }

        public ValhallaHero()
        {
            Attributes = new Dictionary<string, int>();
            Skills = new Dictionary<string, int>();
            Traits = new Dictionary<string, int>();
            BattleEquipment = new List<EquipSlotSnapshot>();
            CivilianEquipment = new List<EquipSlotSnapshot>();
        }

        /// <summary>英灵名录上显示的名字（称号 + 角色名）</summary>
        public string DisplayName
        {
            get
            {
                string title = Title;
                string role = RoleName;

                // 防御：角色名里若已经含了称号（历史污染数据会这样），先剥掉，
                // 免得拼成「方骑队长 阿托巴德 方骑队长 阿托巴德」这种双份。
                if (!string.IsNullOrEmpty(title) && !string.IsNullOrEmpty(role)
                    && role.StartsWith(title, StringComparison.Ordinal))
                {
                    role = role.Substring(title.Length).Trim();
                }

                bool hasTitle = !string.IsNullOrEmpty(title);
                bool hasRole = !string.IsNullOrEmpty(role);
                if (hasTitle && hasRole) return title + " " + role;
                if (hasTitle) return title;
                if (hasRole) return role;
                return !string.IsNullOrEmpty(SourceGivenName) ? SourceGivenName : "无名英灵";
            }
        }
    }
}
