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
            EnemyName = "未知敌人";
            PlayerName = "玩家";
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
        }
    }
}
