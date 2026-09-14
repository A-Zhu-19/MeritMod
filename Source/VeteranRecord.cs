using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;

namespace MeritMod.Core
{
    /// <summary>
    /// 老兵档案（第三层：百战精锐）
    /// 独立个体存储，不与炮灰组合并
    /// 阵亡后档案不删除，标记DeathDay，永久保留履历
    /// </summary>
    [Serializable]
    public class VeteranRecord
    {
        /// <summary>
        /// 英灵殿召唤的档案来源文本。履历据此写成"自英灵殿召唤"而不是"晋升为侍从"——
        /// 召唤复用了同一套 PromoteVeteran 创建流程，默认会被记成晋升。
        /// </summary>
        public const string OriginValhallaSummon = "自英灵殿召唤";

        /// <summary>唯一实例ID（GUID）</summary>
        public string InstanceId { get; set; }

        /// <summary>兵种ID（CharacterObject.StringId）</summary>
        public string TroopId { get; set; }

        /// <summary>入伍时的游戏天数</summary>
        public int EnlistDay { get; set; }

        /// <summary>旧存档服役天数（backing field，新存档用差值计算）</summary>
        [JsonProperty("ServiceDays")]
        private int _serviceDays;

        /// <summary>服役天数：存活=当前天-EnlistDay，阵亡=DeathDay-EnlistDay；EnlistDay=0时回退旧值</summary>
        [JsonIgnore]
        public int ServiceDays
        {
            get
            {
                if (EnlistDay > 0)
                {
                    try
                    {
                        int endDay = DeathDay.HasValue ? DeathDay.Value
                            : (DismissDay.HasValue ? DismissDay.Value : MeritDataManager.GetCurrentDay());
                        return Math.Max(0, endDay - EnlistDay);
                    }
                    catch { return _serviceDays; }
                }
                return _serviceDays;
            }
            set { _serviceDays = value; }
        }

        /// <summary>入伍来源文本</summary>
        public string OriginText { get; set; }

        /// <summary>入伍（招募）所在定居点StringId，晋升为Hero时用作BornSettlement；无则本文化随机</summary>
        public string OriginSettlementId { get; set; }

        /// <summary>当前位置ID："player_party" 或定居点StringId</summary>
        public string LocationId { get; set; }

        /// <summary>历史总击杀数</summary>
        public int TotalKills { get; set; }

        /// <summary>巨大战功次数（阵斩敌将累计次数）</summary>
        public int TotalLordKills { get; set; }

        /// <summary>参战总次数（无论有无击杀）</summary>
        public int BattleCount { get; set; }

        /// <summary>领兵击杀：作为部队领袖时部队累计击杀数（坐镇按贡献度估算，玩家参战按精确统计）</summary>
        public int LeadKills { get; set; }

        /// <summary>领兵伤亡：作为部队领袖时部队累计伤亡数</summary>
        public int LeadDeaths { get; set; }

        /// <summary>队长带队击杀：在玩家主力中担任阵型队长时，所辖小队的累计击杀数</summary>
        public int CaptainKills { get; set; }

        /// <summary>队长带队次数：在玩家主力中担任阵型队长参战的累计场数</summary>
        public int CaptainBattleCount { get; set; }

        /// <summary>已达成侍从等阶(0未授衔/1见习/2熟练/3骑士)，用于检测跨阶并写等阶晋升履历；旧档读档时静默初始化为当前阶</summary>
        public int AchievedRank { get; set; }

        /// <summary>战斗履历列表</summary>
        public List<VeteranHistoryEntry> History { get; set; }

        /// <summary>阵亡日期（null=未阵亡，有值=阵亡于该天）</summary>
        public int? DeathDay { get; set; }

        /// <summary>遣散日期（null=未遣散，有值=于该天被玩家遣散/丢弃，与阵亡分开记录）</summary>
        public int? DismissDay { get; set; }

        /// <summary>晋升为侍从日期（null=未晋升，有值=已晋升为侍从）</summary>
        public int? PromotedDay { get; set; }

        /// <summary>绑定的侍从Hero.StringId（晋升后设置，用于双向绑定）</summary>
        public string BoundHeroStringId { get; set; }

        /// <summary>玩家自定义命名（null/空=显示兵种名）</summary>
        public string CustomName { get; set; }

        /// <summary>是否已赐名（炮灰赐名后死亡保留档案，未赐名炮灰死亡直接删除）</summary>
        public bool IsNamed { get; set; }

        /// <summary>
        /// 角色名（建档时自动生成、随档保存；文化取不到就随机挑一个文化）。
        /// ⚠️ 与 CustomName 是两回事：CustomName 是玩家赐的【称号】，本字段是角色的【名】。
        /// </summary>
        public string GivenName { get; set; }

        /// <summary>
        /// 显示用的「称号 + 角色名」，两者都为空时返回 null（由界面退回兵种名）。
        /// 有称号有名字 → "称号 名字"；只有其一时只显示其一。
        /// </summary>
        [JsonIgnore]
        public string DisplayName
        {
            get
            {
                bool hasTitle = !string.IsNullOrEmpty(CustomName);
                bool hasName = !string.IsNullOrEmpty(GivenName);
                if (hasTitle && hasName) return CustomName + " " + GivenName;
                if (hasTitle) return CustomName;
                if (hasName) return GivenName;
                return null;
            }
        }

        /// <summary>领军战斗次数：独立带队参战场数（数领兵履历条目，实时计算不存储）</summary>
        [JsonIgnore]
        public int LeadBattleCount => History?.Count(h => h.EntryType == 0 && h.IsLeadBattle) ?? 0;

        /// <summary>
        /// 战功（实时计算，不存储）：
        /// 服役×1 + 个人击杀×2 + 巨大战功×10 + 个人参战×1 + 领军击杀×1
        /// + 领军战斗次数×3 + 队长带队次数×2 + 队长小队击杀×1
        /// </summary>
        [JsonIgnore]
        public int MeritScore
        {
            get
            {
                try
                {
                    return ServiceDays * 1 + TotalKills * 2 + TotalLordKills * 10 + BattleCount * 1 + LeadKills * 1
                        + LeadBattleCount * 3 + CaptainBattleCount * 2 + CaptainKills * 1;
                }
                catch { return 0; }
            }
        }

        /// <summary>是否为老兵（战功>=1000）</summary>
        [JsonIgnore]
        public bool IsVeteran => MeritScore >= 1000;

        /// <summary>是否存活（既未阵亡也未遣散）</summary>
        [JsonIgnore]
        public bool IsAlive => !DeathDay.HasValue && !DismissDay.HasValue;

        /// <summary>是否已阵亡</summary>
        [JsonIgnore]
        public bool IsDead => DeathDay.HasValue;

        /// <summary>是否已遣散</summary>
        [JsonIgnore]
        public bool IsDismissed => DismissDay.HasValue;

        /// <summary>是否已晋升为侍从</summary>
        [JsonIgnore]
        public bool IsPromoted => PromotedDay.HasValue;

        public VeteranRecord()
        {
            History = new List<VeteranHistoryEntry>();
        }

        public VeteranRecord(string troopId, int enlistDay, string locationId,
            int serviceDays, string originText, string originSettlementId = null)
        {
            InstanceId = Guid.NewGuid().ToString("N");
            TroopId = troopId;
            EnlistDay = enlistDay;
            ServiceDays = serviceDays;
            OriginText = originText;
            OriginSettlementId = originSettlementId;
            LocationId = locationId;
            TotalKills = 0;
            History = new List<VeteranHistoryEntry>();
            DeathDay = null;
        }

        /// <summary>追加一条战斗履历</summary>
        public void AddHistory(VeteranHistoryEntry entry)
        {
            if (entry != null)
                History.Add(entry);
        }

        /// <summary>标记阵亡</summary>
        public void MarkDead(int day)
        {
            if (!DeathDay.HasValue)
                DeathDay = day;
        }

        /// <summary>标记遣散（与阵亡分开）</summary>
        public void MarkDismissed(int day)
        {
            if (!DismissDay.HasValue && !DeathDay.HasValue)
                DismissDay = day;
        }

        /// <summary>旧存档兼容</summary>
        public void EnsureDefaults()
        {
            if (string.IsNullOrEmpty(InstanceId))
                InstanceId = Guid.NewGuid().ToString("N");
            if (string.IsNullOrEmpty(OriginText))
                OriginText = "未知来源";
            if (string.IsNullOrEmpty(LocationId))
                LocationId = "player_party";
            if (History == null)
                History = new List<VeteranHistoryEntry>();
            if (ServiceDays < 0)
                ServiceDays = 0;
            if (TotalKills < 0)
                TotalKills = 0;
            if (TotalLordKills < 0)
                TotalLordKills = 0;
            if (BattleCount < 0)
                BattleCount = 0;
            if (LeadKills < 0)
                LeadKills = 0;
            if (LeadDeaths < 0)
                LeadDeaths = 0;
            if (CaptainKills < 0)
                CaptainKills = 0;
            if (CaptainBattleCount < 0)
                CaptainBattleCount = 0;
            if (AchievedRank < 0)
                AchievedRank = 0;
            // CustomName可以为null，表示未命名
        }

        /// <summary>读档自愈：EnlistDay缺失(=0)时，先用最早履历天，再退阵亡/遣散天反推入伍天；返回是否修复</summary>
        public bool RepairEnlistDayIfMissing()
        {
            if (EnlistDay > 0) return false;
            int guess = 0;
            if (History != null)
            {
                for (int i = 0; i < History.Count; i++)
                {
                    VeteranHistoryEntry h = History[i];
                    if (h != null && h.Day > 0 && (guess == 0 || h.Day < guess)) guess = h.Day;
                }
            }
            if (guess <= 0 && DeathDay.HasValue && DeathDay.Value > 0) guess = DeathDay.Value;
            if (guess <= 0 && DismissDay.HasValue && DismissDay.Value > 0) guess = DismissDay.Value;
            if (guess <= 0) return false;
            EnlistDay = guess;
            _serviceDays = 0;
            return true;
        }

        /// <summary>保存前快照：把当前服役天数写回兜底字段，避免EnlistDay缺失时兜底值恒为0</summary>
        public void CacheServiceDays()
        {
            _serviceDays = ServiceDays;
        }
    }
}
