using System;
using System.Collections.Generic;
using System.Linq;

namespace MeritMod.Core
{
    /// <summary>
    /// 老兵履历条目（战斗记录、晋升记录、赐名记录、遣散记录）
    /// 战斗格式："在第[X]天，跟随[玩家名]（总兵力[X]）与[敌将名]（总兵力[X]）交战，击杀[X]人，此役我方阵亡[X]人。"
    /// 晋升格式："在第[X]天，从[旧兵种名]晋升为[新兵种名]。"
    /// 赐名格式："在第[X]天，被[玩家名]赐名[名字]。"
    /// 遣散格式："在第[X]天被遣散。"
    /// </summary>
    [Serializable]
    public class VeteranHistoryEntry
    {
        /// <summary>履历类型：0=战斗, 1=晋升, 2=赐名, 3=遣散, 4=侍从阵亡, 5=英灵殿召唤</summary>
        public int EntryType { get; set; }

        /// <summary>发生的游戏天数</summary>
        public int Day { get; set; }

        // ── 战斗记录字段 ──
        public string PlayerName { get; set; }
        public int PlayerStrength { get; set; }
        public string EnemyName { get; set; }
        public int EnemyStrength { get; set; }
        public int Kills { get; set; }
        public int FriendlyDeaths { get; set; }

        /// <summary>本场斩杀的敌将名字列表（仅实际战斗记录，坐镇为空）</summary>
        public List<string> KilledLords { get; set; }

        /// <summary>是否为领兵战斗记录（侍从带队时的部队总击杀/伤亡，区别于个人击杀）</summary>
        public bool IsLeadBattle { get; set; }

        // ── 晋升记录字段 ──
        public string PromotionFromTroop { get; set; }
        public string PromotionToTroop { get; set; }

        // ── 赐名记录字段 ──
        public string NamingPlayerName { get; set; }
        public string CustomName { get; set; }

        // ── 遣散记录字段 ──
        /// <summary>遣散原因：null/空=普通遣散；"任务消耗"=定居点事件/任务交兵/暗巷驻守等消耗离队</summary>
        public string DismissReason { get; set; }

        public VeteranHistoryEntry()
        {
            KilledLords = new List<string>();
        }

        /// <summary>创建战斗记录</summary>
        public VeteranHistoryEntry(int day, string playerName, int playerStrength,
            string enemyName, int enemyStrength, int kills, int friendlyDeaths,
            List<string> killedLords = null)
        {
            EntryType = 0;
            Day = day;
            PlayerName = playerName;
            PlayerStrength = playerStrength;
            EnemyName = enemyName;
            EnemyStrength = enemyStrength;
            Kills = kills;
            FriendlyDeaths = friendlyDeaths;
            KilledLords = killedLords ?? new List<string>();
        }

        /// <summary>创建晋升记录</summary>
        public static VeteranHistoryEntry CreatePromotion(int day, string fromTroop, string toTroop)
        {
            return new VeteranHistoryEntry
            {
                EntryType = 1,
                Day = day,
                PromotionFromTroop = fromTroop,
                PromotionToTroop = toTroop
            };
        }

        /// <summary>创建赐名记录</summary>
        public static VeteranHistoryEntry CreateNaming(int day, string playerName, string customName)
        {
            return new VeteranHistoryEntry
            {
                EntryType = 2,
                Day = day,
                NamingPlayerName = playerName,
                CustomName = customName
            };
        }

        /// <summary>创建遣散记录</summary>
        public static VeteranHistoryEntry CreateDismissed(int day, string reason = null)
        {
            return new VeteranHistoryEntry
            {
                EntryType = 3,
                Day = day,
                DismissReason = reason
            };
        }

        /// <summary>创建侍从阵亡记录（绑定Hero死亡时由档案同步生成）</summary>
        public static VeteranHistoryEntry CreateSquireDeath(int day)
        {
            return new VeteranHistoryEntry
            {
                EntryType = 4,
                Day = day
            };
        }

        /// <summary>创建英灵殿召唤记录（与"晋升"分开，避免召唤被记成晋升为侍从）</summary>
        public static VeteranHistoryEntry CreateValhallaSummon(int day)
        {
            return new VeteranHistoryEntry
            {
                EntryType = 5,
                Day = day
            };
        }

        /// <summary>格式化为履历文本</summary>
        public string ToHistoryText()
        {
            if (EntryType == 1)
            {
                return string.Format("在{0}，由{1}晋升为{2}。",
                    MeritDataManager.FormatDay(Day),
                    PromotionFromTroop ?? "未知兵种",
                    PromotionToTroop ?? "未知兵种");
            }

            if (EntryType == 2)
            {
                return string.Format("在{0}，被{1}授予头衔「{2}」。",
                    MeritDataManager.FormatDay(Day),
                    NamingPlayerName ?? "玩家",
                    CustomName ?? "");
            }

            if (EntryType == 3)
            {
                if (!string.IsNullOrEmpty(DismissReason))
                    return string.Format("在{0}因{1}离队。", MeritDataManager.FormatDay(Day), DismissReason);
                return string.Format("在{0}被遣散。", MeritDataManager.FormatDay(Day));
            }

            if (EntryType == 4)
            {
                return string.Format("在{0}阵亡。", MeritDataManager.FormatDay(Day));
            }

            if (EntryType == 5)
            {
                return string.Format("在{0}，自英灵殿召唤而来。", MeritDataManager.FormatDay(Day));
            }

            // 斩将挪到句末，作为独立短句（TextWidget不支持行内颜色标签，故不再着色）
            string lordKillText = (KilledLords != null && KilledLords.Count > 0)
                ? string.Format("此次战役阵斩敌将{0}。", string.Join("、", KilledLords))
                : "";

            if (IsLeadBattle)
            {
                return string.Format(
                    "在{0}，{1}带领部队与{2}（总兵力{3}）交战，领兵击杀{4}人，领兵伤亡{5}人。{6}",
                    MeritDataManager.FormatDay(Day), PlayerName,
                    EnemyName, EnemyStrength, Kills, FriendlyDeaths, lordKillText);
            }

            return string.Format(
                "在{0}，跟随{1}（总兵力{2}）与{3}（总兵力{4}）交战，击杀{5}人，我方阵亡{6}人。{7}",
                MeritDataManager.FormatDay(Day), PlayerName, PlayerStrength,
                EnemyName, EnemyStrength, Kills, FriendlyDeaths, lordKillText);
        }
    }
}
