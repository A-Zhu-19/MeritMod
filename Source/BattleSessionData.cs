using System.Collections.Generic;
using System.Linq;

namespace MeritMod.Core
{
    /// <summary>
    /// 战场容器（第二层）：战斗中的临时数据，不持久化，结算时用完即弃
    /// 收集玩家方各兵种的击杀数和阵亡数
    /// </summary>
    public class BattleSessionData
    {
        /// <summary>各兵种击杀数：troopId -> kills</summary>
        public Dictionary<string, int> TroopKills { get; private set; }

        /// <summary>各兵种阵亡数：troopId -> deaths</summary>
        public Dictionary<string, int> TroopDeaths { get; private set; }

        /// <summary>各兵种斩杀敌将：troopId -> List<lordName>（仅实际战斗）</summary>
        public Dictionary<string, List<string>> TroopLordKills { get; private set; }

        /// <summary>侍从（英雄）击杀数：hero.StringId -> kills（实际战斗+坐镇）</summary>
        public Dictionary<string, int> HeroKills { get; private set; }

        /// <summary>侍从（英雄）斩杀敌将：hero.StringId -> List<lordName>（仅实际战斗）</summary>
        public Dictionary<string, List<string>> HeroLordKills { get; private set; }

        /// <summary>队长带队击杀：hero.StringId -> 本场其阵型小队击杀数（仅实际战斗、玩家主力）</summary>
        public Dictionary<string, int> CaptainKills { get; private set; }

        /// <summary>本场担任过玩家方阵型队长的侍从 hero.StringId（不要求有击杀）</summary>
        public HashSet<string> CaptainBattles { get; private set; }

        // ───────── 分级击杀 / 夺旗 / 先登（2026-09-24 新增）─────────

        /// <summary>各兵种**击杀对象的等阶分布**：troopId -> int[6]（索引 0=T1 … 5=T6）</summary>
        public Dictionary<string, int[]> TroopKillsByTier { get; private set; }

        /// <summary>侍从（英雄）击杀对象的等阶分布：hero.StringId -> int[6]</summary>
        public Dictionary<string, int[]> HeroKillsByTier { get; private set; }

        /// <summary>各兵种**阵斩敌方掌旗官**次数：troopId -> count</summary>
        public Dictionary<string, int> TroopBannerKills { get; private set; }

        /// <summary>侍从（英雄）阵斩敌方掌旗官次数：hero.StringId -> count</summary>
        public Dictionary<string, int> HeroBannerKills { get; private set; }

        /// <summary>本场「先登」归属的兵种 id（我方攻方第一个进城的普通兵；null = 本场没有）</summary>
        public string FirstOverWallTroopId { get; set; }

        /// <summary>玩家方总兵力（战斗开始时）</summary>
        public int PlayerStrength { get; set; }

        /// <summary>敌方总兵力（战斗开始时）</summary>
        public int EnemyStrength { get; set; }

        /// <summary>敌方主将名字</summary>
        public string EnemyName { get; set; }

        /// <summary>玩家名字</summary>
        public string PlayerName { get; set; }

        public BattleSessionData()
        {
            TroopKills = new Dictionary<string, int>();
            TroopDeaths = new Dictionary<string, int>();
            TroopLordKills = new Dictionary<string, List<string>>();
            HeroKills = new Dictionary<string, int>();
            HeroLordKills = new Dictionary<string, List<string>>();
            CaptainKills = new Dictionary<string, int>();
            CaptainBattles = new HashSet<string>();
            TroopKillsByTier = new Dictionary<string, int[]>();
            HeroKillsByTier = new Dictionary<string, int[]>();
            TroopBannerKills = new Dictionary<string, int>();
            HeroBannerKills = new Dictionary<string, int>();
            FirstOverWallTroopId = null;
            EnemyName = "未知敌人";
            PlayerName = "玩家";
        }

        /// <summary>记录一次击杀的**对象等阶**（troopId = 击杀者兵种 id）；tier 由 `MeritTier.ToIndex` 钳制</summary>
        public void AddKillTier(string troopId, int nativeTier)
        {
            if (string.IsNullOrEmpty(troopId)) return;
            if (!TroopKillsByTier.TryGetValue(troopId, out int[] arr) || arr == null)
            {
                arr = new int[MeritTier.TierCount];
                TroopKillsByTier[troopId] = arr;
            }
            arr[MeritTier.ToIndex(nativeTier)]++;
        }

        /// <summary>取某兵种的击杀等阶分布（永不返回 null；无数据返回全 0 数组）</summary>
        public int[] GetTierKills(string troopId)
        {
            if (!string.IsNullOrEmpty(troopId) && TroopKillsByTier.TryGetValue(troopId, out int[] arr) && arr != null)
                return arr;
            return new int[MeritTier.TierCount];
        }

        /// <summary>记录一次「阵斩敌方掌旗官」（troopId = 击杀者兵种 id）</summary>
        public void AddBannerKill(string troopId)
        {
            if (string.IsNullOrEmpty(troopId)) return;
            TroopBannerKills[troopId] = GetBannerKills(troopId) + 1;
        }

        public int GetBannerKills(string troopId)
        {
            return (!string.IsNullOrEmpty(troopId) && TroopBannerKills.TryGetValue(troopId, out int n)) ? n : 0;
        }

        /// <summary>记录侍从（英雄）击杀的**对象等阶**</summary>
        public void AddHeroKillTier(string heroStringId, int nativeTier)
        {
            if (string.IsNullOrEmpty(heroStringId)) return;
            if (!HeroKillsByTier.TryGetValue(heroStringId, out int[] arr) || arr == null)
            {
                arr = new int[MeritTier.TierCount];
                HeroKillsByTier[heroStringId] = arr;
            }
            arr[MeritTier.ToIndex(nativeTier)]++;
        }

        public int[] GetHeroTierKills(string heroStringId)
        {
            if (!string.IsNullOrEmpty(heroStringId) && HeroKillsByTier.TryGetValue(heroStringId, out int[] arr) && arr != null)
                return arr;
            return new int[MeritTier.TierCount];
        }

        /// <summary>记录侍从（英雄）阵斩敌方掌旗官</summary>
        public void AddHeroBannerKill(string heroStringId)
        {
            if (string.IsNullOrEmpty(heroStringId)) return;
            HeroBannerKills[heroStringId] = GetHeroBannerKills(heroStringId) + 1;
        }

        public int GetHeroBannerKills(string heroStringId)
        {
            return (!string.IsNullOrEmpty(heroStringId) && HeroBannerKills.TryGetValue(heroStringId, out int n)) ? n : 0;
        }

        public void AddKill(string troopId)
        {
            if (string.IsNullOrEmpty(troopId)) return;
            if (!TroopKills.ContainsKey(troopId))
                TroopKills[troopId] = 0;
            TroopKills[troopId]++;
        }

        /// <summary>记录斩杀敌将（仅实际战斗调用）</summary>
        public void AddLordKill(string troopId, string lordName)
        {
            if (string.IsNullOrEmpty(troopId) || string.IsNullOrEmpty(lordName)) return;
            if (!TroopLordKills.ContainsKey(troopId))
                TroopLordKills[troopId] = new List<string>();
            TroopLordKills[troopId].Add(lordName);
        }

        /// <summary>获取某兵种本场斩杀的敌将列表</summary>
        public List<string> GetLordKills(string troopId)
        {
            return TroopLordKills.TryGetValue(troopId, out var list) ? list : new List<string>();
        }

        /// <summary>记录侍从（英雄）击杀</summary>
        public void AddHeroKill(string heroStringId, int count = 1)
        {
            if (string.IsNullOrEmpty(heroStringId) || count <= 0) return;
            if (!HeroKills.ContainsKey(heroStringId))
                HeroKills[heroStringId] = 0;
            HeroKills[heroStringId] += count;
        }

        /// <summary>记录侍从（英雄）斩杀敌将（仅实际战斗）</summary>
        public void AddHeroLordKill(string heroStringId, string lordName)
        {
            if (string.IsNullOrEmpty(heroStringId) || string.IsNullOrEmpty(lordName)) return;
            if (!HeroLordKills.ContainsKey(heroStringId))
                HeroLordKills[heroStringId] = new List<string>();
            HeroLordKills[heroStringId].Add(lordName);
        }

        /// <summary>获取某侍从本场击杀数</summary>
        public int GetHeroKills(string heroStringId)
        {
            return HeroKills.TryGetValue(heroStringId, out int k) ? k : 0;
        }

        /// <summary>获取某侍从本场斩将列表</summary>
        public List<string> GetHeroLordKills(string heroStringId)
        {
            return HeroLordKills.TryGetValue(heroStringId, out var list) ? list : new List<string>();
        }

        /// <summary>记录队长（阵型队长）所辖小队的一个击杀</summary>
        public void AddCaptainKill(string heroStringId, int count = 1)
        {
            if (string.IsNullOrEmpty(heroStringId) || count <= 0) return;
            if (!CaptainKills.ContainsKey(heroStringId))
                CaptainKills[heroStringId] = 0;
            CaptainKills[heroStringId] += count;
        }

        /// <summary>标记某侍从本场担任过阵型队长（带队次数+1依据）</summary>
        public void MarkCaptainBattle(string heroStringId)
        {
            if (!string.IsNullOrEmpty(heroStringId)) CaptainBattles.Add(heroStringId);
        }

        public int GetCaptainKills(string heroStringId)
        {
            return CaptainKills.TryGetValue(heroStringId, out int k) ? k : 0;
        }

        public void AddDeath(string troopId)
        {
            if (string.IsNullOrEmpty(troopId)) return;
            if (!TroopDeaths.ContainsKey(troopId))
                TroopDeaths[troopId] = 0;
            TroopDeaths[troopId]++;
        }

        public void AddDeaths(string troopId, int count)
        {
            if (string.IsNullOrEmpty(troopId) || count <= 0) return;
            if (!TroopDeaths.ContainsKey(troopId))
                TroopDeaths[troopId] = 0;
            TroopDeaths[troopId] += count;
        }

        public void AddKills(string troopId, int count)
        {
            if (string.IsNullOrEmpty(troopId) || count <= 0) return;
            if (!TroopKills.ContainsKey(troopId))
                TroopKills[troopId] = 0;
            TroopKills[troopId] += count;
        }

        public int GetKills(string troopId)
        {
            return TroopKills.TryGetValue(troopId, out int k) ? k : 0;
        }

        public int GetDeaths(string troopId)
        {
            return TroopDeaths.TryGetValue(troopId, out int d) ? d : 0;
        }

        public void Clear()
        {
            TroopKills.Clear();
            TroopDeaths.Clear();
            TroopLordKills.Clear();
            HeroKills.Clear();
            HeroLordKills.Clear();
            CaptainKills.Clear();
            CaptainBattles.Clear();
            TroopKillsByTier.Clear();
            HeroKillsByTier.Clear();
            TroopBannerKills.Clear();
            HeroBannerKills.Clear();
            FirstOverWallTroopId = null;
            PlayerStrength = 0;
            EnemyStrength = 0;
        }

        /// <summary>仅重置击杀/阵亡计数，保留兵力和名字（坐镇多次调用时用）</summary>
        public void ResetCounts()
        {
            TroopKills.Clear();
            TroopDeaths.Clear();
            TroopLordKills.Clear();
            HeroKills.Clear();
            HeroLordKills.Clear();
            CaptainKills.Clear();
            CaptainBattles.Clear();
            TroopKillsByTier.Clear();
            HeroKillsByTier.Clear();
            TroopBannerKills.Clear();
            HeroBannerKills.Clear();
            FirstOverWallTroopId = null;
        }
    }
}
