using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using Helpers;

namespace MeritMod.Core
{
    /// <summary>
    /// 荣誉MOD核心数据管理器
    /// 管理炮灰批次、老兵档案、战斗结算、每日维护
    /// </summary>
    public static class MeritDataManager
    {
        // ─── 常量 ───
        /// <summary>老兵池全局上限（兼容旧逻辑）</summary>
        public const int VeteranCap = 30;

        /// <summary>每棵兵种树的老兵上限</summary>
        public const int TreeVeteranCap = 20;

        /// <summary>玩家部队位置标识</summary>
        public const string PlayerPartyLocation = "player_party";

        /// <summary>家族带队部队（同伴/侍从）位置ID前缀，后接队长Hero.StringId，同一角色永远同一档案</summary>
        public const string ClanPartyLocPrefix = "clanparty:";

        /// <summary>
        /// 荣军院**巡逻队**位置ID前缀，后接村庄 `Settlement.StringId`（2026-09-16）。
        ///
        /// ⚠️ 为什么必须给它**独立**位置ID：巡逻队与荣军院驻军驻扎在**同一座村庄**，
        ///   若共用"村庄id"位置池，功勋面板的部队下拉框只会显示一条「XX村（驻军N）」，
        ///   玩家**根本看不出自己还有一支巡逻队**（维护者实测反馈）。
        ///   ⇒ 独立前缀后，驻军占「村庄id」、巡逻队占「meritescort:村庄id」，各占一个条目。
        ///
        /// 兵的档案在「主队 ↔ 巡逻队」之间调动时照常由面板对账
        /// （`GetPartyLocationId` / `ResolvePartyLocationId` 都认得这个前缀，不需要额外处理）。
        /// </summary>
        public const string EscortLocPrefix = "meritescort:";

        /// <summary>村庄 StringId → 巡逻队位置ID</summary>
        public static string GetEscortLocationId(string settlementId)
        {
            return string.IsNullOrEmpty(settlementId) ? null : EscortLocPrefix + settlementId;
        }

        /// <summary>该位置ID是不是荣军院巡逻队</summary>
        public static bool IsEscortLocation(string loc)
        {
            return !string.IsNullOrEmpty(loc) && loc.StartsWith(EscortLocPrefix, StringComparison.Ordinal);
        }

        /// <summary>巡逻队位置ID → 所在村庄 StringId（不是巡逻队位置则返回 null）</summary>
        public static string EscortLocationToSettlementId(string loc)
        {
            return IsEscortLocation(loc) ? loc.Substring(EscortLocPrefix.Length) : null;
        }

        // ─── 兵种树缓存 ───
        private static readonly Dictionary<string, string[]> _treeCache = new Dictionary<string, string[]>();

        /// <summary>击杀/斩将随机分配源（真实模式多项分布、斩将随机归属）</summary>
        private static readonly Random _rng = new Random();

        /// <summary>
        /// 获取兵种所属的所有兵种树ID（递归到顶级兵种，用顶级兵种StringId标识树）
        /// 分叉前的兵种返回多个TreeId，同时属于多棵树
        /// </summary>
        public static string[] GetTreeIds(string troopId)
        {
            if (string.IsNullOrEmpty(troopId)) return new string[0];
            if (_treeCache.TryGetValue(troopId, out var cached)) return cached;

            var character = TaleWorlds.ObjectSystem.MBObjectManager.Instance?.GetObject<CharacterObject>(troopId);
            if (character == null)
            {
                _treeCache[troopId] = new string[0];
                return new string[0];
            }

            var treeIds = new HashSet<string>();
            FindTopTierTrees(character, treeIds);
            var result = treeIds.Count > 0 ? treeIds.ToArray() : new[] { troopId };
            _treeCache[troopId] = result;
            return result;
        }

        private static void FindTopTierTrees(CharacterObject troop, HashSet<string> treeIds)
        {
            var upgrades = troop.UpgradeTargets;
            if (upgrades == null || upgrades.Length == 0)
            {
                treeIds.Add(troop.StringId);
                return;
            }
            foreach (var upgrade in upgrades)
            {
                if (upgrade != null)
                    FindTopTierTrees(upgrade, treeIds);
            }
        }

        /// <summary>
        /// 获取指定兵种树的存活老兵数量
        /// </summary>
        public static int GetTreeVeteranCount(string treeId)
        {
            return Veterans.Count(v => v.IsAlive && !v.IsPromoted && GetTreeIds(v.TroopId).Contains(treeId));
        }

        /// <summary>
        /// 获取指定兵种树的当前士兵总数（批次+存活老兵，仅玩家部队）
        /// 用于动态计算老兵上限：总人数×20%
        /// </summary>
        public static int GetTreeTroopCount(string treeId)
        {
            int batchCount = Batches
                .Where(b => b.Count > 0 && b.LocationId == PlayerPartyLocation && GetTreeIds(b.TroopId).Contains(treeId))
                .Sum(b => b.Count);
            int vetCount = Veterans.Count(v => v.IsAlive && !v.IsPromoted && v.LocationId == PlayerPartyLocation && GetTreeIds(v.TroopId).Contains(treeId));
            return batchCount + vetCount;
        }

        /// <summary>
        /// 计算指定兵种树的动态老兵上限：max(1, 总人数×MCM兵种树老兵上限比例%)
        /// 默认20%(五分之一)，无硬性上限，人数够多上限随之增大
        /// </summary>
        public static int GetTreeDynamicCap(string treeId)
        {
            int total = GetTreeTroopCount(treeId);
            return Math.Max(1, total * GetTreeVeteranCapPercent() / 100);
        }

        /// <summary>
        /// 检查兵种所属的任意一棵树是否已满（按动态上限）
        /// </summary>
        private static bool IsAnyTreeFull(string troopId)
        {
            foreach (var treeId in GetTreeIds(troopId))
            {
                if (GetTreeVeteranCount(treeId) >= GetTreeDynamicCap(treeId))
                    return true;
            }
            return false;
        }

        // ─── 持久化数据 ───
        /// <summary>炮灰批次列表</summary>
        public static List<TroopBatch> Batches { get; internal set; } = new List<TroopBatch>();

        /// <summary>老兵档案列表（含阵亡）</summary>
        public static List<VeteranRecord> Veterans { get; internal set; } = new List<VeteranRecord>();

        /// <summary>上次每日结算的游戏天数</summary>
        public static int LastSettlementDay { get; set; } = -1;

        // ─── 全局统计 ───
        /// <summary>玩家经历的战争次数</summary>
        public static int TotalBattles { get; set; } = 0;
        /// <summary>招募的士兵总数</summary>
        public static int TotalRecruited { get; set; } = 0;
        /// <summary>阵亡的士兵总数</summary>
        public static int TotalKilled { get; set; } = 0;
        /// <summary>遣散的士兵总数</summary>
        public static int TotalDismissed { get; set; } = 0;

        // ─── 运行时临时数据 ───
        /// <summary>当前战斗临时数据</summary>
        public static BattleSessionData CurrentBattle { get; set; }

        /// <summary>
        /// 实战（玩家亲临战场）按所属部队分桶的精确击杀/阵亡。
        /// key=位置ID（player_party 或 clanparty:队长id），由MeritMissionBehavior写入、战斗结算消费后清空。
        /// </summary>
        public class PartyBattleBucket
        {
            public Dictionary<string, int> Kills = new Dictionary<string, int>();
            public Dictionary<string, int> Deaths = new Dictionary<string, int>();
            public Dictionary<string, List<string>> LordKills = new Dictionary<string, List<string>>();
            public Dictionary<string, int> HeroKills = new Dictionary<string, int>();
            public Dictionary<string, List<string>> HeroLordKills = new Dictionary<string, List<string>>();

            public void AddKill(string id) { if (string.IsNullOrEmpty(id)) return; Kills[id] = (Kills.ContainsKey(id) ? Kills[id] : 0) + 1; }
            public void AddDeath(string id) { if (string.IsNullOrEmpty(id)) return; Deaths[id] = (Deaths.ContainsKey(id) ? Deaths[id] : 0) + 1; }
            public void AddLordKill(string id, string name) { if (string.IsNullOrEmpty(id)) return; if (!LordKills.ContainsKey(id)) LordKills[id] = new List<string>(); LordKills[id].Add(name); }
            public void AddHeroKill(string id) { if (string.IsNullOrEmpty(id)) return; HeroKills[id] = (HeroKills.ContainsKey(id) ? HeroKills[id] : 0) + 1; }
            public void AddHeroLordKill(string id, string name) { if (string.IsNullOrEmpty(id)) return; if (!HeroLordKills.ContainsKey(id)) HeroLordKills[id] = new List<string>(); HeroLordKills[id].Add(name); }
        }
        public static Dictionary<string, PartyBattleBucket> LivePartyBattleData { get; } = new Dictionary<string, PartyBattleBucket>();
        public static PartyBattleBucket GetOrCreateLiveBucket(string locKey)
        {
            if (string.IsNullOrEmpty(locKey)) return null;
            if (!LivePartyBattleData.ContainsKey(locKey)) LivePartyBattleData[locKey] = new PartyBattleBucket();
            return LivePartyBattleData[locKey];
        }
        public static void ClearLivePartyBattleData() { LivePartyBattleData.Clear(); }

        // ─── 批次管理 ───

        /// <summary>
        /// 取一个士兵角色名（文化取不到自动随机挑一个文化）；失败返回 null（界面退回兵种名）。
        /// </summary>
        public static string PickSoldierName(string troopId)
        {
            try
            {
                List<string> names = NameLibrary.PickNamesForTroop(troopId, 1);
                return (names != null && names.Count > 0) ? names[0] : null;
            }
            catch (Exception ex)
            {
                MeritDebug.Log("命名", string.Format("取角色名异常: {0}", ex.Message));
                return null;
            }
        }

        /// <summary>
        /// 添加士兵到批次系统（招募/解救/俘虏征召时调用）
        /// </summary>
        public static void AddTroops(string troopId, int count, string locationId, string originText, int? enlistDay = null, string originSettlementId = null)
        {
            if (string.IsNullOrEmpty(troopId) || count <= 0) return;

            int day = enlistDay ?? GetCurrentDay();
            // 全员档案制：每个士兵创建独立 VeteranRecord
            // 角色名：同一批内不重名（跨批允许重名），文化取不到自动随机兜底
            List<string> batchNames = NameLibrary.PickNamesForTroop(troopId, count);
            for (int i = 0; i < count; i++)
            {
                var vet = new VeteranRecord(troopId, day, locationId, 0, originText, originSettlementId);
                if (batchNames != null && i < batchNames.Count) vet.GivenName = batchNames[i];
                Veterans.Add(vet);
            }
            MeritDebug.Log("AddTroops", string.Format("新建档案 {0} x{1} (来源:{2}, 位置:{3}, 入队天:{4})",
                troopId, count, originText, locationId, day));
        }

        /// <summary>
        /// 用正确来源文本应用招募（对账后调用，修正对账创建的错误来源）
        /// 优先合并到同兵种同入队天同位置的批次（修正其来源），否则新建
        /// </summary>
        public static void ApplyRecruitmentWithOrigin(string troopId, int count, string origin, int enlistDay)
        {
            if (string.IsNullOrEmpty(troopId) || count <= 0) return;

            TotalRecruited += count;

            // 查找同兵种同入队天同位置的批次（不考虑来源，因为对账创建的来源可能不对）
            var match = Batches.FirstOrDefault(b =>
                b.TroopId == troopId &&
                b.EnlistDay == enlistDay &&
                b.LocationId == PlayerPartyLocation);

            if (match != null)
            {
                string oldOrigin = match.OriginText;
                // 修正来源并增加人数
                if (match.OriginText != origin)
                {
                    match.OriginText = origin;
                }
                match.Count += count;
                MeritDebug.Log("招募修正", string.Format(
                    "{0} x{1}: 来源「{2}」->「{3}」, 批次现有{4}人 (入队天{5})",
                    troopId, count, oldOrigin, origin, match.Count, enlistDay));
            }
            else
            {
                // 没有匹配批次，新建
                AddTroops(troopId, count, PlayerPartyLocation, origin, enlistDay);
                MeritDebug.Log("招募新建", string.Format(
                    "{0} x{1} 来源「{2}」(入队天{3})", troopId, count, origin, enlistDay));
            }

            // 合并同键批次
            ConsolidateBatches();
        }

        /// <summary>
        /// 从批次中扣除士兵（死亡/升级/丢弃时调用）
        /// <summary>未赐名炮灰的阵亡/遣散"纪念名单"最大保留条数（按战功取前N，其余销毁）；老兵 / 赐名炮灰 / **持有职位者** 不受限</summary>
        public const int CannonFodderMemorialMax = 100;

        /// <summary>
        /// 炮灰纪念裁剪：非老兵、未赐名、非晋升、**无职位**、已非存活(阵亡或遣散)的档案，按战功降序只留前 CannonFodderMemorialMax 条，其余销毁。
        /// 在每次产生阵亡/遣散后及读档时调用。
        /// ⚠️ 2026-09-27：**持有职位者（`TitleKindId` 非空）不参与裁剪** —— 战斗职位是玩家的授勋记录，
        ///    战功不够的持有职位者按面板口径已经算「老兵」（见 `MeritPanelVM.IsVeteranColumn`），
        ///    若还进这份炮灰名单，他阵亡后档案可能被销毁（"授过衔的人凭空消失"）。
        /// </summary>
        private static void TrimCannonFodderMemorial()
        {
            try
            {
                var pool = Veterans
                    .Where(v => !v.IsVeteran && !v.IsNamed && !v.IsPromoted && !v.IsAlive)
                    .Where(v => string.IsNullOrEmpty(v.TitleKindId))
                    .OrderByDescending(v => v.MeritScore)
                    .ThenByDescending(v => v.TotalKills)
                    .ToList();
                if (pool.Count <= CannonFodderMemorialMax) return;
                var toRemove = pool.Skip(CannonFodderMemorialMax).ToList();
                foreach (var v in toRemove) Veterans.Remove(v);
                MeritDebug.Log("炮灰纪念裁剪", string.Format(
                    "非存活炮灰候选{0}条, 保留战功前{1}, 销毁{2}", pool.Count, CannonFodderMemorialMax, toRemove.Count));
            }
            catch (System.Exception ex) { MeritModSubModule.LogError("TrimCannonFodderMemorial异常", ex); }
        }

        /// 返回实际扣除的数量
        /// includeVeterans=true时，批次扣完后继续扣除老兵（标记阵亡+写入遣散履历），用于丢弃/遣散场景
        /// </summary>
        public static int RemoveTroopsFromBatches(string troopId, int count, string locationId = null,
            bool includeVeterans = false, int currentDay = 0, string dismissReason = null)
        {
            if (string.IsNullOrEmpty(troopId) || count <= 0) return 0;

            int remaining = count;
            int beforeCount = GetAliveTroopCount(troopId, locationId);

            if (currentDay <= 0) currentDay = GetCurrentDay();

            // 全员档案制：同兵种按战功从低到高扣（低战功先扣）
            // includeVeterans=false时只扣未赐名炮灰；true时扣所有（遣散场景）
            var candidates = Veterans
                .Where(v => v.IsAlive && !v.IsPromoted && v.TroopId == troopId)
                .Where(v => locationId == null || v.LocationId == locationId)
                .Where(v => includeVeterans || !v.IsNamed) // 非遣散场景不扣赐名士兵
                .OrderBy(v => v.MeritScore)
                .ThenBy(v => v.TotalKills)
                .ToList();

            int dismissed = 0;
            foreach (var vet in candidates)
            {
                if (remaining <= 0) break;
                // 统一标记为"遣散"(DismissDay，与阵亡分开)；是否长期保留由纪念裁剪决定
                // dismissReason 非空时（如"任务消耗"）履历文本按原因区分
                vet.MarkDismissed(currentDay);
                vet.AddHistory(VeteranHistoryEntry.CreateDismissed(currentDay, dismissReason));
                dismissed++;
                remaining--;
            }
            // 未赐名炮灰的遣散只留战功前100，其余销毁
            TrimCannonFodderMemorial();

            int removed = count - remaining;
            if (includeVeterans && removed > 0) TotalDismissed += removed;
            MeritDebug.Log("扣除士兵", string.Format(
                "{0} x{1} @ {2}: 标记遣散{3}, 实际扣除{4}, 扣除前{5}人, 扣除后{6}人",
                troopId, count, locationId ?? "全部", dismissed, removed, beforeCount, beforeCount - removed));

            return removed;
        }

        /// <summary>
        /// 士兵升级时的身份继承（不限位置，兼容旧调用）
        /// </summary>
        public static void OnTroopsUpgraded(CharacterObject oldTroop, CharacterObject newTroop, int count)
        {
            OnTroopsUpgraded(oldTroop, newTroop, count, null);
        }

        /// <summary>
        /// 士兵升级时的身份继承（可指定位置过滤）
        /// 优先级：老兵优先升级（精锐先晋升），剩余名额再升级炮灰批次
        /// 从原兵种批次扣除，新兵种以继承的入队天数/服役天数/来源创建或合并批次
        /// </summary>
        public static void OnTroopsUpgraded(CharacterObject oldTroop, CharacterObject newTroop, int count, string locationId)
        {
            if (oldTroop == null || newTroop == null || count <= 0) return;

            string oldId = oldTroop.StringId;
            string newId = newTroop.StringId;
            string fromName = oldTroop.Name?.ToString() ?? oldId;
            string toName = newTroop.Name?.ToString() ?? newId;
            int promoDay = GetCurrentDay();

            MeritDebug.Log("士兵升级", string.Format(
                "开始升级: {0} -> {1} x{2}, 位置={3}",
                fromName, toName, count, locationId ?? "全部"));

            int remaining = count;

            // ── 第一步：老兵优先升级（精锐先晋升）──
            // 已晋升为侍从的档案绝不参与士兵兵种升级：侍从是Hero，其TroopId仅为晋升前兵种记录，
            // 若被此处改写成高阶兵种并塞入“兵种晋升”履历，会污染侍从档案
            var veteranCandidates = Veterans
                .Where(v => v.IsAlive && !v.IsPromoted && v.TroopId == oldId)
                .Where(v => locationId == null || v.LocationId == locationId)
                .OrderByDescending(v => v.MeritScore)
                .ThenByDescending(v => v.TotalKills)
                .ToList();

            int veteransToUpgrade = Math.Min(remaining, veteranCandidates.Count);
            var promotedVeterans = veteranCandidates.Take(veteransToUpgrade).ToList();

            foreach (var vet in promotedVeterans)
            {
                vet.TroopId = newId;
                vet.AddHistory(VeteranHistoryEntry.CreatePromotion(promoDay, fromName, toName));
                remaining--;
                MeritDebug.Log("士兵升级", string.Format(
                    "  老兵晋升: {0} (服役{1}天, 总击杀{2}) -> {3}",
                    fromName, vet.ServiceDays, vet.TotalKills, toName));
            }

            MeritDebug.Log("士兵升级", string.Format(
                "  老兵晋升{0}/{1}人, 剩余名额{2}",
                promotedVeterans.Count, veteranCandidates.Count, remaining));

            // ── 第二步：全员档案制，剩余名额继续升级其他档案（按服役天数最长优先）──
            if (remaining > 0)
            {
                var otherCandidates = Veterans
                    .Where(v => v.IsAlive && !v.IsPromoted && v.TroopId == oldId)
                    .Where(v => locationId == null || v.LocationId == locationId)
                    .Where(v => !promotedVeterans.Contains(v))
                    .OrderByDescending(v => v.MeritScore)
                    .ThenByDescending(v => v.TotalKills)
                    .ToList();

                int otherUpgraded = 0;
                foreach (var vet in otherCandidates)
                {
                    if (remaining <= 0) break;
                    vet.TroopId = newId;
                    vet.AddHistory(VeteranHistoryEntry.CreatePromotion(promoDay, fromName, toName));
                    remaining--;
                    otherUpgraded++;
                }

                MeritDebug.Log("士兵升级", string.Format(
                    "  其他晋升{0}人, 剩余名额{1}", otherUpgraded, remaining));
            }

            MeritDebug.Log("士兵升级", string.Format(
                "升级完成: {0}->{1}, 精锐晋升{2}人, 其他晋升{3}人, 未分配{4}人",
                fromName, toName, promotedVeterans.Count, count - remaining - promotedVeterans.Count, remaining));
        }

        // ─── 战斗结算 ───

        /// <summary>
        /// 开始战斗时初始化战场数据
        /// </summary>
        public static void BeginBattle(MapEvent mapEvent)
        {
            CurrentBattle = new BattleSessionData();

            try
            {
                CurrentBattle.PlayerName = Hero.MainHero?.Name?.ToString() ?? "玩家";

                // 判断玩家在哪一方
                BattleSideEnum playerSide = mapEvent.PlayerSide;
                MapEventSide playerSideData = playerSide == BattleSideEnum.Attacker
                    ? mapEvent.AttackerSide : mapEvent.DefenderSide;
                MapEventSide enemySideData = playerSide == BattleSideEnum.Attacker
                    ? mapEvent.DefenderSide : mapEvent.AttackerSide;

                // 兵力：使用开战前快照（战斗中TroopCount会变化，此值不变）
                CurrentBattle.PlayerStrength = playerSideData.HealthyTroopCountAtMapEventStart;
                CurrentBattle.EnemyStrength = enemySideData.HealthyTroopCountAtMapEventStart;

                // 若开战前快照为0（异常），回退到当前TroopCount
                if (CurrentBattle.PlayerStrength <= 0)
                    CurrentBattle.PlayerStrength = playerSideData.TroopCount;
                if (CurrentBattle.EnemyStrength <= 0)
                    CurrentBattle.EnemyStrength = enemySideData.TroopCount;

                // 敌方名称：三级优先级
                // 1. LeaderHero.Name（领主部队）
                // 2. LeaderParty.Name（劫匪/乱军等无领主部队，部队名如"海寇"）
                // 3. "未知敌军"（兜底）
                var enemyLeaderParty = enemySideData.LeaderParty;
                string enemyNameSource = "兜底";
                if (enemyLeaderParty != null)
                {
                    if (enemyLeaderParty.LeaderHero != null)
                    {
                        CurrentBattle.EnemyName = enemyLeaderParty.LeaderHero.Name.ToString();
                        enemyNameSource = "LeaderHero";
                    }
                    else
                    {
                        CurrentBattle.EnemyName = enemyLeaderParty.Name?.ToString() ?? "未知敌军";
                        enemyNameSource = "PartyName(劫匪类)";
                    }
                }
                else if (mapEvent.MapEventSettlement != null)
                {
                    CurrentBattle.EnemyName = mapEvent.MapEventSettlement.Name.ToString();
                    enemyNameSource = "Settlement(攻城)";
                }
                else
                {
                    CurrentBattle.EnemyName = "未知敌军";
                }

                MeritDebug.Log("战斗开始", string.Format(
                    "{0}({1}人,开战前快照) vs {2}({3}人,开战前快照), 玩家方={4}, 敌名来源={5}",
                    CurrentBattle.PlayerName, CurrentBattle.PlayerStrength,
                    CurrentBattle.EnemyName, CurrentBattle.EnemyStrength,
                    mapEvent.PlayerSide, enemyNameSource));

                // 缓存敌方名称，用于战后解救俘虏来源
                try
                {
                    int battleDay = (int)CampaignTime.Now.ToDays;
                    SoldierChangeTracker.SetBattleEnemy(CurrentBattle.EnemyName, battleDay);
                }
                catch { }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("BeginBattle初始化战场数据失败", ex);
            }
        }

        /// <summary>
        /// 从MapEvent的FlattenedTroopRoster读取玩家方精确阵亡数（按兵种）
        /// 这是结算面板显示的死亡数，不受战后俘虏征召等影响
        /// </summary>
        /// <summary>定位某部队在本场MapEvent中所属的一方（攻/守）；不在场返回null</summary>
        private static MapEventSide FindSideOfParty(MapEvent mapEvent, MobileParty target)
        {
            if (mapEvent == null || target == null) return null;
            if (mapEvent.AttackerSide?.Parties != null)
                foreach (var mep in mapEvent.AttackerSide.Parties)
                    if (mep?.Party?.MobileParty == target) return mapEvent.AttackerSide;
            if (mapEvent.DefenderSide?.Parties != null)
                foreach (var mep in mapEvent.DefenderSide.Parties)
                    if (mep?.Party?.MobileParty == target) return mapEvent.DefenderSide;
            return null;
        }

        /// <summary>找到某部队在本场MapEvent中对应的MapEventParty；不在场返回null</summary>
        private static MapEventParty FindMapEventParty(MapEvent mapEvent, MobileParty target)
        {
            var side = FindSideOfParty(mapEvent, target);
            if (side?.Parties == null) return null;
            foreach (var mep in side.Parties)
                if (mep?.Party?.MobileParty == target) return mep;
            return null;
        }

        /// <summary>从MapEvent读取指定部队的精确阵亡数（按兵种），target为玩家主部队时即原玩家逻辑</summary>
        /// <summary>
        /// 家族带队部队被销毁（被歼/解散/队长战死导致瓦解）时调用：
        /// 触发MobilePartyDestroyed时该部队roster已清空（TotalManCount==0是销毁前提），
        /// 此时仍残留在其clanparty位置下的存活档案即无主兵——就地按阵亡封存（复用ProcessDeaths：先删批次、再把老兵MarkDead），
        /// 不转移、不删除，老兵保留在原位置作纪念，面板落为“（已覆灭）”。
        /// </summary>
        public static void SealDestroyedClanParty(MobileParty mp)
        {
            try
            {
                if (mp == null) return;
                // 销毁瞬间LeaderHero/IsLordParty可能已脱钩，用StringId兜底（CreateLordParty时部队StringId==队长HeroId）
                string leaderId = mp.LeaderHero?.StringId ?? mp.StringId;
                if (string.IsNullOrEmpty(leaderId)) return;
                string loc = ClanPartyLocPrefix + leaderId;

                int day = GetCurrentDay();
                var troopCounts = new Dictionary<string, int>();
                foreach (var b in Batches)
                    if (b != null && b.LocationId == loc && b.Count > 0 && !string.IsNullOrEmpty(b.TroopId))
                        troopCounts[b.TroopId] = (troopCounts.ContainsKey(b.TroopId) ? troopCounts[b.TroopId] : 0) + b.Count;
                foreach (var v in Veterans)
                    if (v != null && v.IsAlive && !v.IsPromoted && v.LocationId == loc && !string.IsNullOrEmpty(v.TroopId))
                        troopCounts[v.TroopId] = (troopCounts.ContainsKey(v.TroopId) ? troopCounts[v.TroopId] : 0) + 1;

                if (troopCounts.Count == 0)
                {
                    // ⚠️ 2026-10-19：这一支是**空转**（没有任何档案要封存），而敌方队伍互相打生打死时
                    //   每分钟都会来好几次（玩家真机日志 7 分钟 85 次）⇒ 留在调试级，**不进 rgl**（否则就是刷屏）。
                    //   但有一类例外必须留痕：**玩家自己家族的队伍**被覆灭是罕见事件，一旦发生就要进 rgl。
                    bool ours = false;
                    try
                    {
                        Clan mine = (Hero.MainHero != null) ? Hero.MainHero.Clan : null;
                        ours = (mine != null) && (mp.LeaderHero != null) && (mp.LeaderHero.Clan == mine);
                    }
                    catch { }

                    if (ours)
                        MeritModSubModule.LogInfo(string.Format(
                            "[部队覆灭] ★自己家族的队被打散★ {0}（队长 {1}；无残留档案需封存）",
                            loc, mp.LeaderHero != null ? mp.LeaderHero.Name.ToString() : leaderId));
                    else
                        MeritDebug.Log("部队覆灭", string.Format("{0} 无残留档案需封存", loc));
                    return;
                }

                foreach (var kv in troopCounts)
                    ProcessDeaths(kv.Key, kv.Value, day, loc);

                string leader = mp.LeaderHero?.Name?.ToString() ?? leaderId;
                MeritModSubModule.LogInfo(string.Format(
                    "[部队覆灭封存] {0}({1}) 残留{2}种兵种已就地标记阵亡", leader, loc, troopCounts.Count));
            }
            catch (Exception ex) { MeritModSubModule.LogError("SealDestroyedClanParty异常", ex); }
        }
        private static Dictionary<string, int> ReadExactDeathsFromMapEvent(MapEvent mapEvent, MobileParty target,
            out Dictionary<string, int> woundedMap, out int activeCount, out bool rosterReliable)
        {
            var deaths = new Dictionary<string, int>();
            woundedMap = new Dictionary<string, int>();
            activeCount = 0;
            rosterReliable = false;
            try
            {
                if (mapEvent == null || target == null) return deaths;

                var targetSide = FindSideOfParty(mapEvent, target);
                if (targetSide?.Parties == null) return deaths;

                foreach (var mep in targetSide.Parties)
                {
                    // 只统计目标部队本身的阵亡，排除同方其他盟军
                    if (mep?.Party?.MobileParty != target) continue;
                    if (mep.Troops == null) continue;
                    rosterReliable = true; // 成功读到目标部队的权威Roster，阵亡以它为准
                    foreach (var troopEl in mep.Troops)
                    {
                        if (troopEl.Troop == null || troopEl.Troop.IsHero) continue;
                        string id = troopEl.Troop.StringId;
                        if (troopEl.State == RosterTroopState.Killed)
                        {
                            deaths[id] = deaths.ContainsKey(id) ? deaths[id] + 1 : 1;
                        }
                        else if (troopEl.State == RosterTroopState.Wounded)
                        {
                            // 伤员：战胜/撤退时会康复归队；仅当玩家全灭被俘时才由调用方并入损失
                            woundedMap[id] = woundedMap.ContainsKey(id) ? woundedMap[id] + 1 : 1;
                        }
                        else if (troopEl.State == RosterTroopState.Active)
                        {
                            // 战后仍健康的兵：>0 说明未全灭、伤员可带回；==0 即全灭被俘
                            activeCount++;
                        }
                    }
                }

                int total = 0;
                foreach (var kv in deaths) total += kv.Value;
                int woundedTotal = 0;
                foreach (var kv in woundedMap) woundedTotal += kv.Value;
                string tag = target == MobileParty.MainParty ? "玩家主部队" : (target.LeaderHero?.Name?.ToString() ?? target.StringId ?? "部队");
                MeritDebug.Log("精确阵亡", string.Format(
                    "[{0}] 从MapEvent读取：阵亡{1}人, 伤员{2}人, 战后健康{3}人 (全灭={4})",
                    tag, total, woundedTotal, activeCount, activeCount == 0));
            }
            catch (Exception ex)
            {
                woundedMap = new Dictionary<string, int>();
                activeCount = -1; // 异常时未知，不触发全灭合并（保守保留伤员档案）
                rosterReliable = false;
                MeritModSubModule.LogError("ReadExactDeathsFromMapEvent异常", ex);
            }
            return deaths;
        }

        /// <summary>
        /// 调试：输出MapEvent中玩家方和敌方所有兵种的完整状态数据
        /// 包括开战前、存活、受伤、阵亡、击杀，用于与结算面板对比
        /// </summary>
        private static void DumpMapEventTroopData(MapEvent mapEvent)
        {
            try
            {
                if (mapEvent == null) return;

                var playerSide = mapEvent.PlayerSide == BattleSideEnum.Attacker
                    ? mapEvent.AttackerSide : mapEvent.DefenderSide;
                var enemySide = playerSide?.OtherSide;

                MeritDebug.Log("结算面板数据", "=== 玩家方 ===");
                if (playerSide != null)
                {
                    MeritDebug.Log("结算面板数据", string.Format(
                        "  开战前健康兵力={0}, 当前TroopCount={1}, CasualtyStrength={2}",
                        playerSide.HealthyTroopCountAtMapEventStart,
                        playerSide.TroopCount, playerSide.CasualtyStrength));

                    var playerStats = new Dictionary<string, Tuple<int, int, int, int>>(); // 存活,受伤,阵亡,逃跑
                    foreach (var mep in playerSide.Parties)
                    {
                        // 只统计玩家主部队，排除友方盟军
                        if (mep?.Party?.MobileParty != MobileParty.MainParty) continue;
                        if (mep.Troops == null) continue;
                        foreach (var el in mep.Troops)
                        {
                            if (el.Troop == null || el.Troop.IsHero) continue;
                            string id = el.Troop.StringId;
                            if (!playerStats.ContainsKey(id))
                                playerStats[id] = Tuple.Create(0, 0, 0, 0);
                            var s = playerStats[id];
                            switch (el.State)
                            {
                                case RosterTroopState.Active:
                                    playerStats[id] = Tuple.Create(s.Item1 + 1, s.Item2, s.Item3, s.Item4); break;
                                case RosterTroopState.Wounded:
                                    playerStats[id] = Tuple.Create(s.Item1, s.Item2 + 1, s.Item3, s.Item4); break;
                                case RosterTroopState.Killed:
                                    playerStats[id] = Tuple.Create(s.Item1, s.Item2, s.Item3 + 1, s.Item4); break;
                                case RosterTroopState.Routed:
                                    playerStats[id] = Tuple.Create(s.Item1, s.Item2, s.Item3, s.Item4 + 1); break;
                            }
                        }
                    }
                    foreach (var kv in playerStats)
                    {
                        int kills = CurrentBattle != null ? CurrentBattle.GetKills(kv.Key) : 0;
                        MeritDebug.Log("结算面板数据", string.Format(
                            "  {0}: 存活{1} 受伤{2} 阵亡{3} 逃跑{4} 击杀{5}(CurrentBattle)",
                            kv.Key, kv.Value.Item1, kv.Value.Item2, kv.Value.Item3, kv.Value.Item4, kills));
                    }
                }

                MeritDebug.Log("结算面板数据", "=== 敌方 ===");
                if (enemySide != null)
                {
                    MeritDebug.Log("结算面板数据", string.Format(
                        "  开战前健康兵力={0}, 当前TroopCount={1}",
                        enemySide.HealthyTroopCountAtMapEventStart, enemySide.TroopCount));
                    int enemyKilled = 0;
                    foreach (var mep in enemySide.Parties)
                    {
                        if (mep?.Troops == null) continue;
                        foreach (var el in mep.Troops)
                        {
                            if (el.Troop == null || el.Troop.IsHero) continue;
                            if (el.State == RosterTroopState.Killed) enemyKilled++;
                        }
                    }
                    MeritDebug.Log("结算面板数据", string.Format("  敌方总阵亡={0}", enemyKilled));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("DumpMapEventTroopData异常", ex);
            }
        }

        /// <summary>
        /// 战斗结束结算：处理死亡分配、击杀分配、晋升
        /// </summary>
        // ─── 家族带队部队（同伴/侍从）独立战斗结算 ───

        /// <summary>为单支参战部队建立独立战场会话（家族带队部队复用）</summary>
        private static void BeginBattleForParty(MapEvent mapEvent, MapEventParty targetMep, MobileParty target)
        {
            CurrentBattle = new BattleSessionData();
            try
            {
                bool isMain = target == MobileParty.MainParty;
                CurrentBattle.PlayerName = isMain
                    ? (Hero.MainHero?.Name?.ToString() ?? "玩家")
                    : (target.LeaderHero?.Name?.ToString() ?? "带队部队");

                CurrentBattle.PlayerStrength = targetMep.HealthyManCountAtStart;
                if (CurrentBattle.PlayerStrength <= 0)
                    CurrentBattle.PlayerStrength = targetMep.Party?.MemberRoster?.TotalManCount ?? 0;

                MapEventSide mySide = FindSideOfParty(mapEvent, target);
                MapEventSide enemySide = mySide?.OtherSide;
                CurrentBattle.EnemyStrength = enemySide?.HealthyTroopCountAtMapEventStart ?? 0;
                if (CurrentBattle.EnemyStrength <= 0) CurrentBattle.EnemyStrength = enemySide?.TroopCount ?? 0;

                var enemyLeader = enemySide?.LeaderParty?.LeaderHero;
                if (enemyLeader != null)
                    CurrentBattle.EnemyName = enemyLeader.Name?.ToString() ?? "未知敌军";
                else if (enemySide?.LeaderParty != null && !string.IsNullOrEmpty(enemySide.LeaderParty.Name?.ToString()))
                    CurrentBattle.EnemyName = enemySide.LeaderParty.Name.ToString();  // 劫匪/乱军等非领主部队用部队名
                else if (mapEvent.MapEventSettlement != null)
                    CurrentBattle.EnemyName = mapEvent.MapEventSettlement.Name?.ToString() ?? "未知敌军";
                else
                    CurrentBattle.EnemyName = "未知敌军";
            }
            catch (Exception ex) { MeritModSubModule.LogError("BeginBattleForParty失败", ex); }
        }

        /// <summary>坐镇/AI独立战斗：用原生贡献度把敌方损失切给本部队，再按本部队各兵种参战人数细分</summary>
        private static void BuildSimulatedKillsForParty(MapEvent mapEvent, MapEventParty targetMep, MobileParty target, Dictionary<string, int> kills, out int partyTotalKills)
        {
            try
            {
                partyTotalKills = 0;
                MapEventSide mySide = FindSideOfParty(mapEvent, target);
                MapEventSide enemySide = mySide?.OtherSide;
                if (enemySide?.Parties == null) return;

                int enemyLosses = 0, enemyKilled = 0, enemyWounded = 0, enemyRouted = 0;
                foreach (var emep in enemySide.Parties)
                {
                    if (emep?.Troops == null) continue;
                    foreach (var el in emep.Troops)
                    {
                        if (el.Troop == null || el.Troop.IsHero) continue;
                        if (el.State == RosterTroopState.Killed) { enemyKilled++; enemyLosses++; }
                        else if (el.State == RosterTroopState.Wounded) { enemyWounded++; enemyLosses++; }
                        else if (el.State == RosterTroopState.Routed) { enemyRouted++; }
                    }
                }
                MeritDebug.Log("坐镇模拟", string.Format(
                    "敌方损失统计: 总损失={0}(死亡{1}+受伤{2}), 逃跑={3}",
                    enemyLosses, enemyKilled, enemyWounded, enemyRouted));
                if (enemyLosses <= 0) return;

                int sideContrib = 0, allyCount = 0;
                if (mySide?.Parties != null)
                    foreach (var amep in mySide.Parties) { sideContrib += amep.ContributionToBattle; allyCount++; }

                int myKillsTotal;
                if (sideContrib > 0)
                    myKillsTotal = enemyLosses * targetMep.ContributionToBattle / sideContrib;
                else
                    myKillsTotal = allyCount > 0 ? enemyLosses / allyCount : enemyLosses;
                if (myKillsTotal <= 0) return;
                // 剥离英雄(主角+侍从/同伴)贡献：坐镇模拟时 ContributionToBattle 含英雄强度与命中，
                // 若直接按非英雄人数摊分会把英雄战果虚增给普通兵。按等级强度占比切走英雄份额；
                // 侍从个人击杀另由 MeritBattleObserver→HeroKills 精确统计，主角击杀丢弃，均不摊给兵种。
                int nonHeroPower = 0, heroPower = 0;
                if (targetMep.Troops != null)
                    foreach (var el in targetMep.Troops)
                    {
                        if (el.Troop == null) continue;
                        int lv = el.Troop.Level > 0 ? el.Troop.Level : 1;
                        if (el.Troop.IsHero) heroPower += lv; else nonHeroPower += lv;
                    }
                int totalPower = nonHeroPower + heroPower;
                int partyGrossKills = myKillsTotal; // 剥离英雄前的部队总击杀=领兵击杀
                if (totalPower > 0 && heroPower > 0)
                {
                    int beforeStrip = myKillsTotal;
                    myKillsTotal = myKillsTotal * nonHeroPower / totalPower;
                    MeritDebug.Log("坐镇模拟", string.Format(
                        "剥离英雄贡献: 非英雄强度{0}/总{1}, 兵种击杀{2}->{3}, 领兵总击杀{4}",
                        nonHeroPower, totalPower, beforeStrip, myKillsTotal, partyGrossKills));
                }
                partyTotalKills = partyGrossKills;
                if (myKillsTotal <= 0) return;

                var part = new Dictionary<string, int>();
                int partTotal = 0;
                if (targetMep.Troops != null)
                    foreach (var el in targetMep.Troops)
                    {
                        if (el.Troop == null || el.Troop.IsHero) continue;
                        if (el.State == RosterTroopState.Active || el.State == RosterTroopState.Killed || el.State == RosterTroopState.Wounded)
                        {
                            string id = el.Troop.StringId;
                            part[id] = (part.ContainsKey(id) ? part[id] : 0) + 1; partTotal++;
                        }
                    }
                if (partTotal <= 0) { partyTotalKills = myKillsTotal; return; }
                if (partyTotalKills <= 0) partyTotalKills = myKillsTotal;

                int assigned = 0;
                foreach (var kv in part)
                {
                    int k = myKillsTotal * kv.Value / partTotal;
                    if (k > 0) { kills[kv.Key] = (kills.ContainsKey(kv.Key) ? kills[kv.Key] : 0) + k; assigned += k; }
                }
                int rest = myKillsTotal - assigned;
                if (rest > 0)
                {
                    string top = part.OrderByDescending(x => x.Value).First().Key;
                    kills[top] = (kills.ContainsKey(top) ? kills[top] : 0) + rest;
                }
            }
            catch (Exception ex) { partyTotalKills = 0; MeritModSubModule.LogError("BuildSimulatedKillsForParty失败", ex); }
        }

        /// <summary>结算单支部队的一场战斗（家族带队部队）。liveBucket非空=实战精确分桶；为空=坐镇贡献度模拟</summary>
        private static void ProcessOnePartyBattleEnd(MapEvent mapEvent, MobileParty target, string locationId, PartyBattleBucket liveBucket)
        {
            if (target == null || string.IsNullOrEmpty(locationId)) return;
            MapEventParty targetMep = FindMapEventParty(mapEvent, target);
            if (targetMep == null) return;

            try
            {
                int currentDay = GetCurrentDay();
                BeginBattleForParty(mapEvent, targetMep, target);
                if (CurrentBattle == null) return;

                var deaths = new Dictionary<string, int>();
                var kills = new Dictionary<string, int>();

                int simPartyTotal = 0;
                if (liveBucket != null)
                {
                    foreach (var kv in liveBucket.Deaths) deaths[kv.Key] = kv.Value;
                    foreach (var kv in liveBucket.Kills) kills[kv.Key] = kv.Value;
                    foreach (var kv in liveBucket.LordKills) foreach (var n in kv.Value) CurrentBattle.AddLordKill(kv.Key, n);
                    foreach (var kv in liveBucket.HeroKills) CurrentBattle.AddHeroKill(kv.Key, kv.Value);
                    foreach (var kv in liveBucket.HeroLordKills) foreach (var n in kv.Value) CurrentBattle.AddHeroLordKill(kv.Key, n);
                }
                else
                {
                    if (targetMep.Troops != null)
                        foreach (var el in targetMep.Troops)
                        {
                            if (el.Troop == null || el.Troop.IsHero) continue;
                            if (el.State == RosterTroopState.Killed)
                            {
                                string id = el.Troop.StringId;
                                deaths[id] = (deaths.ContainsKey(id) ? deaths[id] : 0) + 1;
                            }
                        }
                    BuildSimulatedKillsForParty(mapEvent, targetMep, target, kills, out simPartyTotal);
                }

                foreach (var kv in deaths) CurrentBattle.AddDeaths(kv.Key, kv.Value);
                foreach (var kv in kills) CurrentBattle.AddKills(kv.Key, kv.Value);

                int deathsTotal = deaths.Values.Sum();

                int bc = 0;
                foreach (var vet in Veterans)
                    // 已晋升侍从由ProcessHeroKills统一计参战，排除避免双算
                    if (vet != null && vet.IsAlive && !vet.IsPromoted && vet.LocationId == locationId) { vet.BattleCount++; bc++; }

                var allIds = new HashSet<string>();
                foreach (var id in deaths.Keys) allIds.Add(id);
                foreach (var id in kills.Keys) allIds.Add(id);
                foreach (string id in allIds)
                {
                    int d = deaths.ContainsKey(id) ? deaths[id] : 0;
                    int k = kills.ContainsKey(id) ? kills[id] : 0;
                    if (d > 0) ProcessDeaths(id, d, currentDay, locationId);
                    if (k > 0) ProcessKills(id, k, currentDay, deathsTotal, locationId);
                }

                ProcessHeroKills(currentDay, deathsTotal);

                // 领兵结算：领兵击杀=部队总击杀（坐镇用剥离英雄前的贡献度估算；实战=兵种击杀+领队英雄个人击杀）
                int leadKillsTotal;
                if (liveBucket != null)
                {
                    int leaderHeroKill = 0;
                    string ldrId = target.LeaderHero?.StringId;
                    if (!string.IsNullOrEmpty(ldrId)) liveBucket.HeroKills.TryGetValue(ldrId, out leaderHeroKill);
                    leadKillsTotal = kills.Values.Sum() + leaderHeroKill;
                }
                else
                {
                    leadKillsTotal = simPartyTotal;
                }
                ProcessLeaderBattleStats(target, currentDay, leadKillsTotal, deathsTotal);

                string leader = target.LeaderHero?.Name?.ToString() ?? "带队部队";
                MeritModSubModule.LogInfo(string.Format(
                    "[家族部队战斗] {0} 位置={1}: 阵亡{2}人, 击杀{3}人, 参战老兵{4}人 ({5})",
                    leader, locationId, deathsTotal, kills.Values.Sum(), bc,
                    liveBucket != null ? "实战精确" : "坐镇贡献度"));
            }
            catch (Exception ex) { MeritModSubModule.LogError("ProcessOnePartyBattleEnd异常", ex); }
            finally { CurrentBattle = null; }
        }

        /// <summary>遍历本场MapEvent中所有玩家家族带队部队并逐支结算。useLiveBuckets=true时优先用实战分桶</summary>
        public static void ProcessAllClanPartyBattles(MapEvent mapEvent, bool useLiveBuckets)
        {
            if (mapEvent == null) return;
            try
            {
                var done = new HashSet<MobileParty>();
                var sides = new List<MapEventSide> { mapEvent.AttackerSide, mapEvent.DefenderSide };
                foreach (var side in sides)
                {
                    if (side?.Parties == null) continue;
                    foreach (var mep in side.Parties)
                    {
                        MobileParty mp = mep?.Party?.MobileParty;
                        if (mp == null || done.Contains(mp)) continue;
                        if (!IsPlayerClanLedParty(mp)) continue;
                        done.Add(mp);
                        string loc = GetClanPartyLocationId(mp.LeaderHero);
                        PartyBattleBucket bucket = null;
                        if (useLiveBuckets) LivePartyBattleData.TryGetValue(loc, out bucket);
                        ProcessOnePartyBattleEnd(mapEvent, mp, loc, bucket);
                    }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("ProcessAllClanPartyBattles异常", ex); }
        }
        // 已结算过的MapEvent实例（OnPlayerBattleEnd 与 MapEventEnded 兜底去重，防止双算）
        private static readonly HashSet<MapEvent> _settledMapEvents = new HashSet<MapEvent>();

        public static void ProcessBattleEnd(MapEvent mapEvent)
        {
            try
            {
                // 同一场MapEvent只结算一次：正常由OnPlayerBattleEnd结算，MapEventEnded仅在其被延迟/绕过时兜底
                if (mapEvent != null)
                {
                    if (_settledMapEvents.Contains(mapEvent))
                    {
                        MeritDebug.Log("战斗结算", "该MapEvent已结算过，跳过重复结算");
                        return;
                    }
                    _settledMapEvents.Add(mapEvent);
                    if (_settledMapEvents.Count > 16) _settledMapEvents.Clear();
                }

                int currentDay = GetCurrentDay();

                // 兜底：如果CurrentBattle为null（实战MissionBehavior或模拟战斗补丁未捕获），从MapEvent重建
                if (CurrentBattle == null)
                {
                    MeritModSubModule.LogInfo("战斗结算：CurrentBattle为null，尝试从MapEvent重建");
                    RebuildBattleFromMapEvent(mapEvent);
                }

                if (CurrentBattle == null)
                {
                    MeritModSubModule.LogInfo("战斗结算：无法重建战场数据，跳过");
                    return;
                }

                TotalBattles++;
                // 战斗开始时统计参战次数：仅当时存活且在玩家部队的老兵，阵亡者不再累计
                int battleCountUpdated = 0;
                foreach (var vet in Veterans)
                {
                    // 已晋升侍从的参战次数统一在ProcessHeroKills统计，此处排除避免双算
                    if (vet != null && vet.IsAlive && !vet.IsPromoted && vet.LocationId == PlayerPartyLocation)
                    {
                        vet.BattleCount++;
                        battleCountUpdated++;
                    }
                }
                MeritDebug.Log("参战统计", string.Format("本场{0}名存活老兵参战次数+1", battleCountUpdated));

                // 【英雄功勋】本场参战 +1：① 玩家主力里的英雄；② **MapEvent 双方每支部队的领队英雄**（2026-10-17 需求 1）
                try
                {
                    int heroAttendance = ProcessHeroBattleAttendance(mapEvent, currentDay);
                    if (heroAttendance > 0)
                        MeritDebug.Log("英雄功勋", string.Format("本场{0}名英雄参战次数+1（主队英雄 + 双方领队）", heroAttendance));
                }
                catch (System.Exception hex)
                {
                    MeritModSubModule.LogError("英雄参战统计异常", hex);
                }

                MeritModSubModule.LogInfo("开始战斗结算，天数=" + currentDay);
                MeritDebug.Log("战斗结算", string.Format("玩家={0}({1}人,开战前) vs 敌方={2}({3}人,开战前)",
                    CurrentBattle.PlayerName, CurrentBattle.PlayerStrength,
                    CurrentBattle.EnemyName, CurrentBattle.EnemyStrength));

                // 输出结算面板完整数据供对比
                DumpMapEventTroopData(mapEvent);

                // 从MapEvent读取精确阵亡数（结算面板数据，不受战后俘虏征召影响），同时取伤员/战后健康数
                var exactDeaths = ReadExactDeathsFromMapEvent(mapEvent, MobileParty.MainParty,
                    out var woundedAfter, out int activeAfter, out bool rosterReliable);

                // 区分"全灭被俘"与"主动撤退/带残兵撤离"：
                // 只有【非撤退结束】且【战败方是玩家】且【战后无健康兵(Active==0)】才是真·全灭被俘，
                // 此时原生清空部队、伤员随俘虏损失，需一并计为阵亡；
                // 玩家主动撤退(EndedByRetreat)即使没有健康兵也会带走伤员，战败但仍有健康兵撤离同理，都必须保留伤员档案。
                bool endedByRetreat = false, playerDefeated = false;
                try
                {
                    endedByRetreat = mapEvent.EndedByRetreat;
                    playerDefeated = mapEvent.DefeatedSide == mapEvent.PlayerSide;
                }
                catch { }
                bool playerWipedOut = !endedByRetreat && playerDefeated && activeAfter == 0;
                if (playerWipedOut)
                {
                    int woundedLost = 0;
                    foreach (var kv in woundedAfter)
                    {
                        exactDeaths[kv.Key] = (exactDeaths.ContainsKey(kv.Key) ? exactDeaths[kv.Key] : 0) + kv.Value;
                        woundedLost += kv.Value;
                    }
                    if (woundedLost > 0)
                        MeritModSubModule.LogInfo(string.Format(
                            "[全灭被俘] 非撤退、玩家战败且无健康兵，{0}名伤员无法归队，一并计为阵亡", woundedLost));
                }
                else
                {
                    int woundedKept = 0;
                    foreach (var kv in woundedAfter) woundedKept += kv.Value;
                    if (woundedKept > 0)
                        MeritDebug.Log("战斗结算", string.Format(
                            "伤员保留{0}人（主动撤退={1}, 玩家战败={2}, 战后健康兵={3}）",
                            woundedKept, endedByRetreat, playerDefeated, activeAfter));
                }

                // 涉及兵种：阵亡维度——MapEvent权威可靠时只认exactDeaths；不可靠(读不到Roster)才回退CurrentBattle。
                // 击杀维度始终并入CurrentBattle.TroopKills（局内击杀统计有效，用于战功）。
                var allTroopIds = new HashSet<string>();
                foreach (var kvp in exactDeaths) allTroopIds.Add(kvp.Key);
                if (!rosterReliable)
                    foreach (var kvp in CurrentBattle.TroopDeaths) allTroopIds.Add(kvp.Key);
                foreach (var kvp in CurrentBattle.TroopKills) allTroopIds.Add(kvp.Key);

                MeritDebug.Log("战斗结算", string.Format("涉及兵种{0}种(MapEvent权威={1}): {2}",
                    allTroopIds.Count, rosterReliable, string.Join(", ", allTroopIds)));

                // 玩家主部队本场总阵亡数（exactDeaths已过滤友军，用于履历文本）
                int exactDeathsTotal = exactDeaths.Values.Sum();

                foreach (string troopId in allTroopIds)
                {
                    // 阵亡数：MapEvent可靠时只认精确值(缺失即0，不回退，避免把昏迷兵当阵亡错扣兵种)；不可靠才回退CurrentBattle
                    int deaths = rosterReliable
                        ? (exactDeaths.ContainsKey(troopId) ? exactDeaths[troopId] : 0)
                        : (exactDeaths.ContainsKey(troopId) ? exactDeaths[troopId] : CurrentBattle.GetDeaths(troopId));
                    int kills = CurrentBattle.GetKills(troopId);

                    MeritDebug.Log("战斗结算", string.Format("  {0}: 阵亡{1}, 击杀{2}", troopId, deaths, kills));

                    if (deaths > 0)
                        ProcessDeaths(troopId, deaths, currentDay, PlayerPartyLocation);

                    if (kills > 0)
                        ProcessKills(troopId, kills, currentDay, exactDeathsTotal, PlayerPartyLocation);
                }

                // 处理侍从（英雄）击杀（实际战斗+坐镇）
                ProcessHeroKills(currentDay, exactDeathsTotal);

                // 【领军结算·玩家本人】玩家亲率主队 ⇒ 领军击杀 = 主队全体战果
                //   （兵种击杀与英雄击杀在采集侧互斥：士兵那一支有 `!IsHero` 判据 ⇒ 相加不重叠）
                // ⚠️ 玩家走不了 `IsPlayerClanLedParty`（那里显式排除 `Hero.MainHero`）⇒ 必须在这条主队路径上单独记，
                //    否则玩家的领军击杀/领军战斗永远是 0（2026-09-24 维护者报的问题）。口径与侍从领军一致。
                try
                {
                    int playerLeadKills = 0;
                    foreach (var kv in CurrentBattle.TroopKills) playerLeadKills += kv.Value;
                    foreach (var kv in CurrentBattle.HeroKills) playerLeadKills += kv.Value;
                    ProcessLeaderBattleStats(Hero.MainHero, currentDay, playerLeadKills, exactDeathsTotal);
                }
                catch (System.Exception lex)
                {
                    MeritModSubModule.LogError("玩家领军结算异常", lex);
                }

                // 玩家亲临战场时，同场的家族带队部队各自独立结算（互不吃战果）
                ProcessAllClanPartyBattles(mapEvent, true);

                // 队长（玩家主力阵型队长）带队击杀/次数结算
                ProcessCaptainStats(currentDay);
                // 战功结算后检测侍从等阶晋升并写履历
                CheckAllSquireRankUp(currentDay);


                MeritModSubModule.LogInfo(string.Format(
                    "战斗结算完成：批次{0}个，老兵{1}人（存活{2}人）",
                    Batches.Count, Veterans.Count, Veterans.Count(v => v.IsAlive)));
                MeritDebug.DumpState("战斗结算后");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("ProcessBattleEnd异常", ex);
            }
            finally
            {
                CurrentBattle = null;
                ClearLivePartyBattleData();
            }
        }

        /// <summary>
        /// 从MapEvent重建战场数据（兜底方案，当CurrentBattle为null时调用）
        /// 从玩家方MapEventSide的Parties中统计阵亡，从敌方统计总击杀并按比例分配
        /// </summary>
        private static void RebuildBattleFromMapEvent(MapEvent mapEvent)
        {
            try
            {
                if (mapEvent == null) return;

                var playerSide = mapEvent.PlayerSide == BattleSideEnum.Attacker
                    ? mapEvent.AttackerSide : mapEvent.DefenderSide;
                var enemySide = playerSide.OtherSide;

                if (playerSide == null || playerSide.Parties == null) return;

                BeginBattle(mapEvent);

                // 统计玩家方阵亡、存活、受伤（按兵种）
                var deathCounts = new Dictionary<string, int>();
                var survivorCounts = new Dictionary<string, int>();
                var woundedCounts = new Dictionary<string, int>();
                int playerSurvivorCount = 0;
                int playerWoundedCount = 0;
                int playerDeathCount = 0;

                foreach (var mep in playerSide.Parties)
                {
                    // 只统计玩家主部队，排除友方盟军
                    if (mep == null || mep.Party?.MobileParty != MobileParty.MainParty) continue;
                    if (mep.Troops == null) continue;
                    foreach (var troopEl in mep.Troops)
                    {
                        if (troopEl.Troop == null || troopEl.Troop.IsHero) continue;
                        string troopId = troopEl.Troop.StringId;
                        if (troopEl.State == RosterTroopState.Killed)
                        {
                            playerDeathCount++;
                            if (!deathCounts.ContainsKey(troopId)) deathCounts[troopId] = 0;
                            deathCounts[troopId]++;
                        }
                        else if (troopEl.State == RosterTroopState.Active)
                        {
                            playerSurvivorCount++;
                            if (!survivorCounts.ContainsKey(troopId)) survivorCounts[troopId] = 0;
                            survivorCounts[troopId]++;
                        }
                        else if (troopEl.State == RosterTroopState.Wounded)
                        {
                            playerWoundedCount++;
                            if (!woundedCounts.ContainsKey(troopId)) woundedCounts[troopId] = 0;
                            woundedCounts[troopId]++;
                        }
                    }
                }

                foreach (var kv in deathCounts)
                {
                    CurrentBattle.AddDeaths(kv.Key, kv.Value);
                }

                // 统计敌方总损失（阵亡+受伤，都算"击倒"；逃跑不算）
                int enemyTotalLosses = 0;
                if (enemySide != null && enemySide.Parties != null)
                {
                    foreach (var mep in enemySide.Parties)
                    {
                        if (mep == null || mep.Troops == null) continue;
                        foreach (var troopEl in mep.Troops)
                        {
                            if (troopEl.Troop == null || troopEl.Troop.IsHero) continue;
                            if (troopEl.State == RosterTroopState.Killed ||
                                troopEl.State == RosterTroopState.Wounded)
                                enemyTotalLosses++;
                        }
                    }
                }

                // 按玩家方各兵种参战总人数比例分配击杀（存活+阵亡+受伤）
                // 阵亡士兵在阵亡前也有击杀贡献，不能只按存活分配
                int playerTotalParticipants = playerSurvivorCount + playerDeathCount + playerWoundedCount;
                if (enemyTotalLosses > 0 && playerTotalParticipants > 0)
                {
                    // 合并各兵种参战人数
                    var participantCounts = new Dictionary<string, int>();
                    foreach (var kv in survivorCounts)
                        participantCounts[kv.Key] = (participantCounts.ContainsKey(kv.Key) ? participantCounts[kv.Key] : 0) + kv.Value;
                    foreach (var kv in deathCounts)
                        participantCounts[kv.Key] = (participantCounts.ContainsKey(kv.Key) ? participantCounts[kv.Key] : 0) + kv.Value;
                    foreach (var kv in woundedCounts)
                        participantCounts[kv.Key] = (participantCounts.ContainsKey(kv.Key) ? participantCounts[kv.Key] : 0) + kv.Value;

                    foreach (var kv in participantCounts)
                    {
                        int killsForTroop = (int)Math.Round((double)enemyTotalLosses * kv.Value / playerTotalParticipants);
                        if (killsForTroop > 0)
                            CurrentBattle.AddKills(kv.Key, killsForTroop);
                    }

                    MeritDebug.Log("击杀分配(兜底)", string.Format(
                        "敌方总损失{0}(阵亡+受伤), 玩家参战{1}(存活{2}+阵亡{3}+受伤{4}), 按参战比例分配",
                        enemyTotalLosses, playerTotalParticipants, playerSurvivorCount, playerDeathCount, playerWoundedCount));
                }

                MeritModSubModule.LogInfo(string.Format(
                    "MapEvent重建战场数据：阵亡{0}种兵，敌方总损失{1}，玩家存活{2}，受伤{3}，阵亡{4}",
                    deathCounts.Count, enemyTotalLosses, playerSurvivorCount, playerWoundedCount, playerDeathCount));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("RebuildBattleFromMapEvent异常", ex);
                CurrentBattle = null;
            }
        }

        /// <summary>
        /// 死亡分配：先扣炮灰（服役短→长），再扣老兵（服役短→长）
        /// 仅处理玩家部队位置的士兵（驻军不参战，通过定居点事件单独处理）
        /// </summary>
        private static void ProcessDeaths(string troopId, int totalDeaths, int currentDay, string locationId)
        {
            TotalKilled += totalDeaths;
            int remaining = totalDeaths;

            // 全员档案制：按服役天数从短到长扣（新兵先死）
            // 未赐名炮灰死亡直接删除档案；赐名炮灰/老兵/侍从死亡标记DeathDay保留档案
            var candidates = Veterans
                .Where(v => v.IsAlive && !v.IsPromoted && v.TroopId == troopId && v.LocationId == locationId)
                .OrderBy(v => v.MeritScore).ThenBy(v => v.TotalKills)
                .ThenBy(v => v.TotalKills)
                .ToList();

            int killed = 0;
            foreach (var vet in candidates)
            {
                if (remaining <= 0) break;
                // 统一标记阵亡；未赐名炮灰是否长期保留由纪念裁剪(战功前100)决定
                vet.MarkDead(currentDay);
                killed++;
                remaining--;
            }
            // 未赐名炮灰的阵亡只留战功前100，其余销毁
            TrimCannonFodderMemorial();
            MeritDebug.Log("死亡分配", string.Format("{0}: 总阵亡{1}, 标记{2}, 未找到{3}",
                troopId, totalDeaths, killed, remaining));
        }

        /// <summary>
        /// 击杀分配入口：按MCM“击杀分配模式”分发。
        /// Realistic=同兵种老兵等权期望+随机分配、不跨树；Classic=旧抢功逻辑。
        /// </summary>
        private static void ProcessKills(string troopId, int totalKills, int currentDay, int totalFriendlyDeaths, string locationId)
        {
            bool useClassic = false;
            try
            {
                var s = MeritModSettings.Instance;
                if (s != null) useClassic = s.UseClassicDistribution && !s.UseRealisticDistribution;
            }
            catch { useClassic = false; }

            if (useClassic)
                ProcessKillsClassic(troopId, totalKills, currentDay, totalFriendlyDeaths, locationId);
            else
                ProcessKillsRealistic(troopId, totalKills, currentDay, totalFriendlyDeaths, locationId);
        }

        /// <summary>MCM兵种树老兵上限比例(1..100)，异常/未就绪回退20</summary>
        private static int GetTreeVeteranCapPercent()
        {
            // 全员档案制：旧的树上限比例机制已作废，返回固定值20供死代码兼容
            return 20;
        }

        /// <summary>
        /// 把某兵种本场的击杀**按"击杀对象的等阶"展开**成一个数组（长度 = totalKills），
        /// 供分配时"连 tier 一起掷"用（先撒击杀、再单独撒 tier 会让"击杀总数"与"分级之和"对不上，且不报错）。
        ///
        /// ⚠️ 坐镇指挥 / 家族带队等**没有 tier 数据**的路径 ⇒ 缺的按 **T1** 补（保守，与旧档迁移同口径），
        ///   保证 `Σ KillsByTier == TotalKills` 恒成立。
        /// </summary>
        private static int[] BuildTierSequence(string troopId, int totalKills)
        {
            if (totalKills <= 0) return new int[0];
            int[] seq = new int[totalKills];
            int idx = 0;
            try
            {
                int[] counts = CurrentBattle != null ? CurrentBattle.GetTierKills(troopId) : null;
                if (counts != null)
                {
                    int n = counts.Length < MeritTier.TierCount ? counts.Length : MeritTier.TierCount;
                    for (int t = 0; t < n; t++)
                    {
                        for (int c = 0; c < counts[t] && idx < totalKills; c++)
                            seq[idx++] = MeritTier.ToTier(t);
                    }
                }
            }
            catch (System.Exception ex)
            {
                MeritModSubModule.LogError("展开分级击杀序列失败（缺的按 T1 补）", ex);
            }
            while (idx < totalKills) seq[idx++] = 1;
            return seq;
        }

        /// <summary>
        /// 【真实模式】击杀只在“同StringId兵种、同位置、存活未晋升”的老兵之间分配：
        /// 该兵种现有老兵全部进池 + 本场按比例从批次提拔的新老兵(同池)；
        /// totalKills个击杀逐个随机扔给池中某人(多项分布，期望等权、总和严格守恒)；
        /// 每个被斩敌将独立随机给池中一人(可重复)；无同兵种老兵则击杀/斩将全部浪费，不跨兵种树。
        /// </summary>
        private static void ProcessKillsRealistic(string troopId, int totalKills, int currentDay, int totalFriendlyDeaths, string locationId)
        {
            if (CurrentBattle == null) { MeritDebug.Log("真实击杀", troopId + ": CurrentBattle为null，丢弃"); return; }

            // 全员档案制：所有存活未晋升的同兵种同位置士兵都进池（不再区分老兵/炮灰）
            var pool = Veterans
                .Where(v => v.IsAlive && !v.IsPromoted && v.TroopId == troopId && v.LocationId == locationId)
                .OrderByDescending(v => v.MeritScore).ThenByDescending(v => v.TotalKills)
                .ToList();

            if (pool.Count == 0)
            {
                MeritDebug.Log("真实击杀", string.Format("{0}: 无同兵种士兵档案，本场{1}击杀/斩将浪费", troopId, totalKills));
                return;
            }

            // 多项分布：逐个随机分配击杀，期望每人等权，总和严格=totalKills
            // ⭐ 2026-09-24：**tier 与击杀在同一次随机里一起掷**（击杀对象的等阶由 `BuildTierSequence` 展开）
            var killOf = new int[pool.Count];
            var tierOf = new int[pool.Count][];
            for (int i = 0; i < pool.Count; i++) tierOf[i] = new int[MeritTier.TierCount];
            int[] tierSeq = BuildTierSequence(troopId, totalKills);
            for (int i = 0; i < totalKills; i++)
            {
                int who = _rng.Next(pool.Count);
                killOf[who]++;
                tierOf[who][MeritTier.ToIndex(tierSeq[i])]++;
            }

            // 斩将：每个敌将独立随机一人（可重复落同一人）
            var lordOf = new List<string>[pool.Count];
            for (int i = 0; i < pool.Count; i++) lordOf[i] = new List<string>();
            var lordKills = CurrentBattle.GetLordKills(troopId);
            foreach (string lord in lordKills)
                lordOf[_rng.Next(pool.Count)].Add(lord);

            // 夺旗：每次阵斩敌方掌旗官也独立随机一人
            int bannerKills = CurrentBattle.GetBannerKills(troopId);
            var bannerOf = new int[pool.Count];
            for (int i = 0; i < bannerKills; i++)
                bannerOf[_rng.Next(pool.Count)]++;

            // 先登：本场我方第一个进城的兵种就是本兵种 ⇒ 随机落一人（一场最多 1 人）
            bool firstWallHere = !string.IsNullOrEmpty(CurrentBattle.FirstOverWallTroopId)
                && CurrentBattle.FirstOverWallTroopId == troopId;
            int firstWallOf = firstWallHere ? _rng.Next(pool.Count) : -1;

            int bfThreshold = MeritWeights.BreakFormationThreshold;

            MeritDebug.Log("真实击杀", string.Format(
                "{0}: 总击杀{1}, 池{2}人, 斩将{3}, 夺旗{4}, 先登{5}, 随机等权分配",
                troopId, totalKills, pool.Count, lordKills.Count, bannerKills, firstWallHere ? "是" : "否"));

            for (int i = 0; i < pool.Count; i++)
            {
                var vet = pool[i];
                int k = killOf[i];
                var lords = lordOf[i];
                int banners = bannerOf[i];
                bool firstWall = (i == firstWallOf);
                bool breakFormation = k >= bfThreshold;
                if (k <= 0 && lords.Count == 0 && banners == 0 && !firstWall) continue;

                // 分级击杀：逐档写（total 与明细同步更新，恒等）
                for (int t = 0; t < MeritTier.TierCount; t++)
                    if (tierOf[i][t] > 0) vet.AddKills(MeritTier.ToTier(t), tierOf[i][t]);

                vet.TotalLordKills += lords.Count;
                if (banners > 0) vet.CaptureBannerCount += banners;
                if (firstWall) vet.FirstOverWallCount++;
                if (breakFormation) vet.BreakFormationCount++;

                vet.AddHistory(new VeteranHistoryEntry(
                    currentDay, CurrentBattle.PlayerName, CurrentBattle.PlayerStrength,
                    CurrentBattle.EnemyName, CurrentBattle.EnemyStrength, k, totalFriendlyDeaths, lords)
                {
                    TierKills = tierOf[i],
                    FirstOverWall = firstWall,
                    BreakFormation = breakFormation,
                    CaptureBanner = banners > 0
                });
            }
        }

        /// <summary>
        /// 从批次中提拔新兵为老兵个体，返回新老兵列表；受每棵兵种树动态上限约束，服役最长批次优先。两种模式共用。
        /// </summary>
        private static List<VeteranRecord> PromoteBatchVeterans(string troopId, string locationId, int want)
        {
            // 全员档案制：旧的批次提拔机制已作废，所有士兵都是独立档案
            return new List<VeteranRecord>();
        }

        private static List<VeteranRecord> PromoteBatchVeterans_OLD(string troopId, string locationId, int want)
        {
            var result = new List<VeteranRecord>();
            if (want <= 0) return result;

            var treeIds = GetTreeIds(troopId);
            int minTreeSlots = int.MaxValue;
            foreach (var treeId in treeIds)
            {
                int slots = GetTreeDynamicCap(treeId) - GetTreeVeteranCount(treeId);
                if (slots < minTreeSlots) minTreeSlots = slots;
            }
            if (minTreeSlots < 0) minTreeSlots = 0;
            want = Math.Min(want, minTreeSlots);
            if (want <= 0) { MeritDebug.Log("老兵提拔", string.Format("{0}: 树动态名额已满，不提拔", troopId)); return result; }

            var candidates = Batches
                .Where(b => b.TroopId == troopId && b.Count > 0 && b.LocationId == locationId)
                .OrderByDescending(b => b.ServiceDays).ThenByDescending(b => b.EnlistDay)
                .ToList();

            foreach (var batch in candidates)
            {
                if (want <= 0) break;
                if (IsAnyTreeFull(troopId)) { MeritDebug.Log("老兵提拔", "  某棵树已满，停止提拔"); break; }
                var nv = new VeteranRecord(troopId, batch.EnlistDay, batch.LocationId,
                    batch.ServiceDays, batch.OriginText, batch.OriginSettlementId);
                nv.GivenName = PickSoldierName(troopId);
                Veterans.Add(nv);
                result.Add(nv);
                batch.Count--;
                want--;
                MeritDebug.Log("老兵提拔", string.Format("  新老兵 {0} 服役{1}天 来源「{2}」(批次余{3})",
                    troopId, batch.ServiceDays, batch.OriginText, batch.Count));
            }
            Batches.RemoveAll(b => b.Count <= 0);
            return result;
        }

        /// <summary>
        /// 【经典抢功模式】旧逻辑：按比例选拔幸存者，优先已有老兵，缺额从批次提拔，
        /// 击杀均分给入选者、余数归首位、斩将固定归首位；无入选者则击杀/10分给同升级树。
        /// </summary>
        private static void ProcessKillsClassic(string troopId, int totalKills, int currentDay, int totalFriendlyDeaths, string locationId)
        {
            int batchSurvivors = Batches
                .Where(b => b.TroopId == troopId && b.Count > 0 && b.LocationId == locationId)
                .Sum(b => b.Count);

            var aliveVeterans = Veterans
                .Where(v => v.IsAlive && !v.IsPromoted && v.TroopId == troopId && v.LocationId == locationId)
                .OrderByDescending(v => v.MeritScore)
                .ThenByDescending(v => v.TotalKills)
                .ToList();

            int totalSurvivors = batchSurvivors + aliveVeterans.Count;
            if (totalSurvivors <= 0)
            {
                MeritDebug.Log("击杀分配", string.Format("{0}: 无幸存者，尝试同树分配 (总击杀{1})", troopId, totalKills));
                DistributeKillsToSameTree(troopId, totalKills, currentDay, locationId);
                return;
            }

            int selectCount = Math.Max(1, totalSurvivors / 5);
            MeritDebug.Log("击杀分配", string.Format(
                "{0}: 总击杀{1}, 炮灰存活{2}, 老兵存活{3}, 总存活{4}, 每场选拔{5}人(树动态上限另算)",
                troopId, totalKills, batchSurvivors, aliveVeterans.Count, totalSurvivors, selectCount));

            var selectedVeterans = new List<VeteranRecord>();
            foreach (var vet in aliveVeterans)
            {
                if (selectedVeterans.Count >= selectCount) break;
                selectedVeterans.Add(vet);
            }
            MeritDebug.Log("击杀分配", string.Format("  已有老兵入选{0}人", selectedVeterans.Count));

            int needPromotions = selectCount - selectedVeterans.Count;
            if (needPromotions > 0)
            {
                var born = PromoteBatchVeterans(troopId, locationId, needPromotions);
                selectedVeterans.AddRange(born);
            }

            if (selectedVeterans.Count == 0)
            {
                MeritDebug.Log("击杀分配", string.Format("{0}: 无入选老兵(树满)，击杀/10同树分配 (总击杀{1})", troopId, totalKills));
                DistributeKillsToSameTree(troopId, totalKills, currentDay, locationId);
                return;
            }

            int killsPerVet = totalKills / selectedVeterans.Count;
            int remainder = totalKills % selectedVeterans.Count;

            List<string> lordKills = new List<string>();
            if (CurrentBattle != null) lordKills = CurrentBattle.GetLordKills(troopId);

            // 【分级击杀 / 夺旗 / 先登】经典模式是"均分 + 首位吃余数"，tier 按顺序摊（总和仍严格守恒）
            int[] tierSeq = BuildTierSequence(troopId, totalKills);
            int tierCursor = 0;
            int bannerKills = CurrentBattle != null ? CurrentBattle.GetBannerKills(troopId) : 0;
            bool firstWallHere = CurrentBattle != null && !string.IsNullOrEmpty(CurrentBattle.FirstOverWallTroopId)
                && CurrentBattle.FirstOverWallTroopId == troopId;
            int firstWallIndexOf = firstWallHere ? _rng.Next(selectedVeterans.Count) : -1;
            int bfThreshold = MeritWeights.BreakFormationThreshold;

            MeritDebug.Log("击杀分配", string.Format("  击杀分配: 每人{0}, 余数{1}归首位, 我方总阵亡{2}",
                killsPerVet, remainder, totalFriendlyDeaths));

            for (int i = 0; i < selectedVeterans.Count; i++)
            {
                var vet = selectedVeterans[i];
                int kills = killsPerVet + (i == 0 ? remainder : 0);

                // 分级明细：从序列里取本档击杀（数组与总数同步，恒等）
                int[] mine = new int[MeritTier.TierCount];
                for (int c = 0; c < kills && tierCursor < tierSeq.Length; c++)
                    mine[MeritTier.ToIndex(tierSeq[tierCursor++])]++;
                for (int t = 0; t < MeritTier.TierCount; t++)
                    if (mine[t] > 0) vet.AddKills(MeritTier.ToTier(t), mine[t]);

                List<string> vetLordKills = (i == 0) ? lordKills : new List<string>();
                if (vetLordKills.Count > 0) vet.TotalLordKills += vetLordKills.Count;

                // 夺旗：整场归首位（经典模式本来就是"首位吃余数"的抢功语义）；先登随机一人；陷阵按个人达标
                bool banner = (i == 0 && bannerKills > 0);
                if (banner) vet.CaptureBannerCount += bannerKills;
                bool firstWall = (i == firstWallIndexOf);
                if (firstWall) vet.FirstOverWallCount++;
                bool breakFormation = kills >= bfThreshold;
                if (breakFormation) vet.BreakFormationCount++;

                vet.AddHistory(new VeteranHistoryEntry(
                    currentDay, CurrentBattle.PlayerName, CurrentBattle.PlayerStrength,
                    CurrentBattle.EnemyName, CurrentBattle.EnemyStrength,
                    kills, totalFriendlyDeaths, vetLordKills)
                {
                    TierKills = mine,
                    FirstOverWall = firstWall,
                    BreakFormation = breakFormation,
                    CaptureBanner = banner
                });

                MeritDebug.Log("击杀分配", string.Format("  老兵#{0}: +{1}击杀 (总{2}), 服役{3}天",
                    i, kills, vet.TotalKills, vet.ServiceDays));
            }
        }

        /// <summary>
        /// 同兵种树击杀回退分配：当某兵种无入选老兵时，击杀数除以10分给同树老兵
        /// 用于：兵种全灭、或树满无法晋升新老兵的情况
        /// </summary>
        private static void DistributeKillsToSameTree(string troopId, int totalKills, int currentDay, string locationId)
        {
            if (totalKills <= 0 || CurrentBattle == null) return;

            // 查找同兵种树的存活老兵（排除已晋升侍从）
            var treeIds = GetTreeIds(troopId);
            var sameTreeVeterans = Veterans
                .Where(v => v.IsAlive && !v.IsPromoted && v.LocationId == locationId
                    && GetTreeIds(v.TroopId).Any(t => treeIds.Contains(t)))
                .OrderByDescending(v => v.MeritScore)
                .ThenByDescending(v => v.TotalKills)
                .ToList();

            if (sameTreeVeterans.Count == 0)
            {
                MeritDebug.Log("击杀分配", string.Format("  同树无存活老兵，击杀{0}丢弃", totalKills));
                return;
            }

            // 击杀数除以10（向下取整，至少1）
            int sharedKills = Math.Max(1, totalKills / 10);
            int killsPerVet = sharedKills / sameTreeVeterans.Count;
            int remainder = sharedKills % sameTreeVeterans.Count;

            // 我方总阵亡
            int totalFriendlyDeaths = 0;
            foreach (var kv in CurrentBattle.TroopDeaths)
                totalFriendlyDeaths += kv.Value;

            MeritDebug.Log("击杀分配", string.Format(
                "  同树分配: {0}人, 原击杀{1}/10={2}, 每人{3}, 余数{4}归首位",
                sameTreeVeterans.Count, totalKills, sharedKills, killsPerVet, remainder));

            // 【分级击杀】同树兜底也带上 tier（只取前 sharedKills 个；这条路径本就是"击杀/10"的近似兜底）
            int[] tierSeq = BuildTierSequence(troopId, sharedKills);
            int tierCursor = 0;
            int bfThreshold = MeritWeights.BreakFormationThreshold;

            for (int i = 0; i < sameTreeVeterans.Count; i++)
            {
                var vet = sameTreeVeterans[i];
                int kills = killsPerVet + (i == 0 ? remainder : 0);

                int[] mine = new int[MeritTier.TierCount];
                for (int c = 0; c < kills && tierCursor < tierSeq.Length; c++)
                    mine[MeritTier.ToIndex(tierSeq[tierCursor++])]++;
                for (int t = 0; t < MeritTier.TierCount; t++)
                    if (mine[t] > 0) vet.AddKills(MeritTier.ToTier(t), mine[t]);

                bool breakFormation = kills >= bfThreshold;
                if (breakFormation) vet.BreakFormationCount++;

                // 同树分配不记录斩将（斩将归原兵种首位，原兵种无老兵时斩将丢弃）
                vet.AddHistory(new VeteranHistoryEntry(
                    currentDay,
                    CurrentBattle.PlayerName,
                    CurrentBattle.PlayerStrength,
                    CurrentBattle.EnemyName,
                    CurrentBattle.EnemyStrength,
                    kills,
                    totalFriendlyDeaths)
                {
                    TierKills = mine,
                    BreakFormation = breakFormation
                });

                MeritDebug.Log("击杀分配", string.Format(
                    "  同树老兵[{0}] {1}: +{2}击杀 (总{3})",
                    i, vet.TroopId, kills, vet.TotalKills));
            }
        }

        /// <summary>
        /// 【英雄功勋·参战统计】战斗结算时给"参与本场战斗的英雄"各记一次参战。
        /// ⚠️ 只处理 `IsHeroMeritArchive` 的档案：**侍从的参战次数由 `ProcessHeroKills` / `ProcessLeaderBattleStats` 计**，
        ///   在这里再计一次会双算（侍从档案没有本标记，天然被排除）。
        ///
        /// ⭐ 2026-10-17 需求 1 扩展两条来源（`mapEvent` 参数就是为此加的）：
        ///   ① 玩家主力里的玩家/家族/同伴（旧口径，逐人判断 `PartyBelongedTo == MainParty`）；
        ///   ② **本场 MapEvent 双方每支部队的领队英雄**（世界领主 / 附庸领主 / 敌国领主 / 我方盟军领主）
        ///      —— 没有这一条，非主队的领主永远攒不到参战战功，世界战功榜就是空壳。
        /// ⚠️ 两来源用**同一个 `seen` 集合**去重：同一个英雄本场只 +1。
        /// </summary>
        private static int ProcessHeroBattleAttendance(MapEvent mapEvent, int currentDay)
        {
            int n = 0;
            try
            {
                // 顺手补齐档案：新招进队/新加入家族的英雄，这一场就能被记上
                HeroMeritArchiveService.EnsureAll();

                MobileParty main = MobileParty.MainParty;
                var seen = new HashSet<string>();

                // ① 玩家主力里的英雄（含玩家本人）
                if (main != null)
                {
                    foreach (Hero h in HeroMeritArchiveService.CollectHeroes())
                    {
                        if (h == null || string.IsNullOrEmpty(h.StringId)) continue;
                        // 只算"正在玩家主力的"（含玩家本人；家族成员在外带队的走领兵维度，不算这里）
                        bool inMain = h == Hero.MainHero;
                        if (!inMain)
                        {
                            MobileParty p = null;
                            try { p = h.PartyBelongedTo; } catch { }
                            inMain = p != null && p == main;
                        }
                        if (!inMain) continue;
                        if (!seen.Add(h.StringId)) continue;

                        VeteranRecord rec = HeroMeritArchiveService.FindRecord(h);
                        if (rec == null || !rec.IsHeroMeritArchive || !rec.IsAlive) continue;
                        rec.BattleCount++;
                        n++;
                    }
                }

                // ② 本场双方部队的领队英雄（世界领主/附庸/盟军）—— 必须有 MapEvent 才拿得到
                if (mapEvent != null)
                {
                    int leaderCount = 0;
                    var sides = new List<MapEventSide> { mapEvent.AttackerSide, mapEvent.DefenderSide };
                    foreach (MapEventSide side in sides)
                    {
                        if (side?.Parties == null) continue;
                        foreach (var mep in side.Parties)
                        {
                            Hero leader = null;
                            try { leader = mep?.Party?.MobileParty?.LeaderHero; } catch { }
                            if (leader == null || string.IsNullOrEmpty(leader.StringId)) continue;
                            if (!seen.Add(leader.StringId)) continue;   // ① 已记过的跳过（防双算）
                            VeteranRecord rec = HeroMeritArchiveService.FindRecord(leader);
                            if (rec == null || !rec.IsHeroMeritArchive || !rec.IsAlive) continue;
                            rec.BattleCount++;
                            leaderCount++;
                            n++;
                        }
                    }
                    // ⭐ 正面到达日志（需求 1 的验收判据）：证明"非主队领队"确实被记了参战
                    MeritDebug.Log("英雄功勋", string.Format(
                        "本场 MapEvent 领队参战 +{0}（世界领主/附庸/盟军；已排除主队与无档案者）", leaderCount));
                }
            }
            catch (System.Exception ex)
            {
                MeritModSubModule.LogError("ProcessHeroBattleAttendance异常", ex);
            }
            return n;
        }

        /// <summary>
        /// 处理侍从（英雄）击杀：实际战斗+坐镇指挥
        /// 通过BoundHeroStringId匹配VeteranRecord，累加击杀+创建战斗履历
        /// </summary>
        private static void ProcessHeroKills(int currentDay, int totalFriendlyDeaths)
        {
            if (CurrentBattle == null || CurrentBattle.HeroKills.Count == 0) return;

            // totalFriendlyDeaths由调用方传入（使用exactDeaths，仅玩家主部队阵亡）

            MeritDebug.Log("侍从击杀结算", string.Format(
                "本场{0}个侍从有击杀，我方总阵亡{1}人", CurrentBattle.HeroKills.Count, totalFriendlyDeaths));

            foreach (var kv in CurrentBattle.HeroKills)
            {
                string heroStringId = kv.Key;
                int kills = kv.Value;
                if (kills <= 0) continue;

                // 通过BoundHeroStringId匹配VeteranRecord
                var vet = Veterans.FirstOrDefault(v =>
                    !string.IsNullOrEmpty(v.BoundHeroStringId) &&
                    v.BoundHeroStringId == heroStringId);

                if (vet == null)
                {
                    MeritDebug.Log("侍从击杀结算", string.Format("  {0}: 未找到匹配的VeteranRecord，跳过", heroStringId));
                    continue;
                }

                // 获取本场斩将列表
                var lordKills = CurrentBattle.GetHeroLordKills(heroStringId);

                // 【分级击杀 / 夺旗 / 陷阵】侍从本人的击杀明细（先登只给普通兵，英雄不参与）
                int[] heroTiers = CurrentBattle.GetHeroTierKills(heroStringId);
                int heroBanners = CurrentBattle.GetHeroBannerKills(heroStringId);
                bool breakFormation = kills >= MeritWeights.BreakFormationThreshold;

                // 累加击杀和斩将
                for (int t = 0; t < MeritTier.TierCount; t++)
                    if (heroTiers[t] > 0) vet.AddKills(MeritTier.ToTier(t), heroTiers[t]);
                if (lordKills.Count > 0)
                    vet.TotalLordKills += lordKills.Count;
                if (heroBanners > 0) vet.CaptureBannerCount += heroBanners;
                if (breakFormation) vet.BreakFormationCount++;
                // 该侍从本场参战一次（一场战斗每个hero在HeroKills中仅一条记录）
                // ⚠️ 2026-09-24：**英雄档案**（玩家/家族/同伴）的参战次数已由 ProcessHeroBattleAttendance 统一计过一轮，
                //    有击杀的英雄在这里再 +1 就是**双算** ⇒ 只给侍从档案补这一笔。
                if (!vet.IsHeroMeritArchive)
                    vet.BattleCount++;

                // 创建战斗履历（文本格式和现有完全一致）
                vet.AddHistory(new VeteranHistoryEntry(
                    currentDay,
                    CurrentBattle.PlayerName,
                    CurrentBattle.PlayerStrength,
                    CurrentBattle.EnemyName,
                    CurrentBattle.EnemyStrength,
                    kills,
                    totalFriendlyDeaths,
                    lordKills)
                {
                    TierKills = heroTiers,
                    BreakFormation = breakFormation,
                    CaptureBanner = heroBanners > 0
                });

                MeritDebug.Log("侍从击杀结算", string.Format(
                    "  {0}: +{1}击杀 (总{2}), 斩将{3} (总{4})",
                    vet.TroopId, kills, vet.TotalKills, lordKills.Count, vet.TotalLordKills));
            }
        }

        /// <summary>
        /// 队长带队统计：玩家主力中担任阵型队长的侍从，累加带队次数与所辖小队击杀。
        /// 次数以 CurrentBattle.CaptainBattles 为准（0击杀当队长也计1次）；
        /// 若只抓到小队击杀、没抓到队长身份，则只加击杀不补次数。
        /// </summary>
        private static void ProcessCaptainStats(int currentDay)
        {
            if (CurrentBattle == null) return;
            var handled = new HashSet<string>();
            foreach (string hid in CurrentBattle.CaptainBattles)
            {
                if (string.IsNullOrEmpty(hid) || handled.Contains(hid)) continue;
                handled.Add(hid);
                var vet = Veterans.FirstOrDefault(v => !string.IsNullOrEmpty(v.BoundHeroStringId) && v.BoundHeroStringId == hid);
                if (vet == null) continue;
                vet.CaptainBattleCount++;
                int ck = CurrentBattle.GetCaptainKills(hid);
                if (ck > 0) vet.CaptainKills += ck;
                MeritDebug.Log("队长结算", string.Format("  {0}: 带队+1(总{1}), 小队击杀+{2}(总{3})",
                    vet.TroopId, vet.CaptainBattleCount, ck, vet.CaptainKills));
            }
            foreach (var kv in CurrentBattle.CaptainKills)
            {
                if (handled.Contains(kv.Key) || kv.Value <= 0) continue;
                var vet = Veterans.FirstOrDefault(v => !string.IsNullOrEmpty(v.BoundHeroStringId) && v.BoundHeroStringId == kv.Key);
                if (vet == null) continue;
                vet.CaptainKills += kv.Value;
                MeritDebug.Log("队长结算", string.Format("  {0}: 小队击杀+{1}(总{2})[未抓到队长身份，不计次数]",
                    vet.TroopId, kv.Value, vet.CaptainKills));
            }
        }

        /// <summary>检测单个侍从是否跨等阶，逐级写晋升履历（复用EntryType=1，自动计入晋升次数）</summary>
        public static void CheckSquireRankUp(VeteranRecord vet, int currentDay)
        {
            if (vet == null || string.IsNullOrEmpty(vet.BoundHeroStringId)) return;
            int target = SquireRank.GetRankByMerit(vet.MeritScore);
            while (target > vet.AchievedRank)
            {
                int oldRank = vet.AchievedRank;
                int newRank = oldRank + 1;
                vet.AchievedRank = newRank;
                vet.AddHistory(VeteranHistoryEntry.CreatePromotion(currentDay,
                    SquireRank.GetRankName(oldRank), SquireRank.GetRankName(newRank)));
                MeritDebug.Log("等阶晋升", string.Format("  {0}: {1} -> {2} (战功{3})",
                    vet.TroopId, SquireRank.GetRankName(oldRank), SquireRank.GetRankName(newRank), vet.MeritScore));
            }
        }

        /// <summary>对所有已晋升侍从检测等阶晋升（战斗结算后、每日tick调用）
        /// ⚠️ 跳过 `IsHeroMeritArchive`（玩家/家族/同伴的英雄档案）—— 等阶是侍从体系的东西。</summary>
        public static void CheckAllSquireRankUp(int currentDay)
        {
            foreach (var vet in Veterans)
            {
                if (vet == null || vet.IsHeroMeritArchive) continue;
                if (!string.IsNullOrEmpty(vet.BoundHeroStringId))
                    CheckSquireRankUp(vet, currentDay);
            }
        }

        /// <summary>旧档兼容：读档时把侍从已达成等阶静默初始化为当前阶，不补历史履历
        /// ⚠️ 同样跳过英雄功勋档案（它们没有"侍从等阶"）</summary>
        public static void InitializeAchievedRanksSilently()
        {
            foreach (var vet in Veterans)
            {
                if (vet == null || vet.IsHeroMeritArchive) continue;
                if (!string.IsNullOrEmpty(vet.BoundHeroStringId))
                    vet.AchievedRank = SquireRank.GetRankByMerit(vet.MeritScore);
            }
        }

        /// <summary>
        /// 领兵结算：领队英雄记录领兵击杀/伤亡/参战次数/战斗履历（带队侍从与**玩家本人**都走这里）。
        /// 个人击杀由ProcessHeroKills处理（有击杀才加BattleCount+履历），
        /// 领兵记录独立累加：无论有无个人击杀，领队都加领兵数据和领兵履历。
        /// </summary>
        private static void ProcessLeaderBattleStats(MobileParty target, int currentDay, int partyKills, int partyDeaths)
        {
            Hero leader = null;
            try { leader = target?.LeaderHero; } catch { }
            ProcessLeaderBattleStats(leader, currentDay, partyKills, partyDeaths);
        }

        /// <summary>
        /// 领兵结算·英雄重载（2026-09-24 新增）：不依赖 MobileParty，直接按领队英雄记账。
        /// ⚠️ 玩家本人**永远走不到** `IsPlayerClanLedParty`（那里显式排除 `Hero.MainHero`）⇒ 主队战果从来不进
        ///    领军维度，玩家的"领军击杀 / 领军战斗 / 领军伤亡"就一直是 0。这个重载专给"玩家亲率主队"用，
        ///    字段与履历格式跟侍从领军完全同一套（也是 `IsLeadBattle = true`）。
        /// </summary>
        private static void ProcessLeaderBattleStats(Hero leader, int currentDay, int partyKills, int partyDeaths)
        {
            try
            {
                if (leader == null || CurrentBattle == null) return;
                // 按 BoundHeroStringId 匹配档案（侍从档案与英雄档案都吃这一套）
                var vet = Veterans.FirstOrDefault(v =>
                    !string.IsNullOrEmpty(v.BoundHeroStringId) &&
                    v.BoundHeroStringId == leader.StringId);
                if (vet == null) return;

                // 领兵击杀/伤亡累加
                vet.LeadKills += partyKills;
                vet.LeadDeaths += partyDeaths;

                // 参战次数兜底。两条路的口径不同，别互相踩：
                //   · 侍从档案：ProcessHeroKills 只给"有击杀的"加过 ⇒ 这里给没击杀的补一次（原逻辑）；
                //   · 英雄档案（玩家/家族/同伴）：**在玩家主力里的**由 ProcessHeroBattleAttendance 统一计过
                //     （它每场都跑、无击杀也计）⇒ 这里不能补；**独立带队的家族部队**走不到 attendance
                //     （那条路是 ProcessOnePartyBattleEnd）⇒ 在这里补一次，否则独立带队的家族成员整场不加参战。
                bool hasPersonalKill = CurrentBattle.HeroKills.ContainsKey(leader.StringId);
                if (vet.IsHeroMeritArchive)
                {
                    bool inMainParty;
                    try
                    {
                        MobileParty main = MobileParty.MainParty;
                        inMainParty = leader == Hero.MainHero
                            || (main != null && leader.PartyBelongedTo == main);
                    }
                    catch { inMainParty = false; }
                    if (!inMainParty)
                        vet.BattleCount++;
                }
                else if (!hasPersonalKill)
                {
                    vet.BattleCount++;
                }

                // 领兵战斗履历：
                //   · **英雄档案（玩家/家族/同伴）** ⇒ 尽量**并进本人这一场的战斗履历**，合成一条
                //     （2026-09-24 维护者要求：同一场战斗出「个人战绩」+「带队战绩」两行读起来太绕）。
                //     并入成功照样算一次领军（`IsLeadBattle` 置位 ⇒ `LeadBattleCount` 与 `MeritScore` 的 ×3 权重不变）。
                //   · **侍从档案** ⇒ 保持原样，独立一条领兵履历。
                string leaderName = leader.Name?.ToString() ?? "侍从";
                var lordKills = CurrentBattle.GetHeroLordKills(leader.StringId);
                bool merged = false;
                if (vet.IsHeroMeritArchive)
                    merged = TryMergeLeadIntoLastBattleEntry(vet, currentDay, partyKills, partyDeaths);
                if (!merged)
                {
                    vet.AddHistory(new VeteranHistoryEntry(
                        currentDay,
                        leaderName,  // PlayerName字段存领队名，ToHistoryText中IsLeadBattle时显示"XXX带领部队"
                        0,           // 领兵记录不需要玩家兵力
                        CurrentBattle.EnemyName,
                        CurrentBattle.EnemyStrength,
                        partyKills,
                        partyDeaths,
                        lordKills)
                    { IsLeadBattle = true });
                }

                MeritDebug.Log("领兵结算", string.Format(
                    "  {0}: 领兵击杀+{1}(总{2}), 领兵伤亡+{3}(总{4}), 参战{5}, 履历{6}",
                    leaderName, partyKills, vet.LeadKills, partyDeaths, vet.LeadDeaths,
                    hasPersonalKill ? "已由个人击杀统计" : "+1",
                    merged ? "并入本人这一场的战斗记录" : "另起一条领兵记录"));
            }
            catch (System.Exception ex)
            {
                MeritModSubModule.LogError("ProcessLeaderBattleStats异常", ex);
            }
        }

        // ─── 已晋升侍从档案：Hero维度同步（不参与士兵roster对账） ───

        /// <summary>
        /// 【履历融合】把"本场领军战绩"并进**本人这一场的战斗履历**（英雄档案专用，2026-09-24 新增）。
        /// 判据 = 该档案的**最后一条**是"本场（`Day == 今天`）的非领兵战斗记录" ——
        ///   也就是 `ProcessHeroKills` 刚为本场写的那条（同一结算栈里紧接着调用的）。
        /// 不满足（例如本人本场一个都没杀、压根没那条记录）⇒ 返回 false，调用方退回"另起一条领兵履历"。
        /// ⚠️ 必须同时置位 `IsLeadBattle`：界面上的"领军战斗次数"与 `MeritScore` 的 `LeadBattle × 3` 全靠它数，
        ///   融合成一条也得照数（不要因为"这条已经算战斗了"就省掉）。
        /// </summary>
        private static bool TryMergeLeadIntoLastBattleEntry(VeteranRecord vet, int currentDay, int leadKills, int leadDeaths)
        {
            var h = vet != null ? vet.History : null;
            if (h == null || h.Count == 0) return false;
            VeteranHistoryEntry last = h[h.Count - 1];
            if (last == null || last.EntryType != 0 || last.IsLeadBattle || last.Day != currentDay) return false;
            last.LeadKills = leadKills;
            last.LeadDeaths = leadDeaths;
            last.IsLeadBattle = true;
            return true;
        }

        /// <summary>
        /// 按BoundHeroStringId查找Hero：Hero.Find可能不含死亡英雄，存活+阵亡/失能集合双兜底
        /// </summary>
        public static Hero FindBoundHero(string heroStringId)
        {
            if (string.IsNullOrEmpty(heroStringId) || Campaign.Current == null) return null;
            Hero h = Hero.Find(heroStringId);
            if (h != null) return h;
            h = Campaign.Current.AliveHeroes?.FirstOrDefault(x => x != null && x.StringId == heroStringId);
            if (h != null) return h;
            return Campaign.Current.DeadOrDisabledHeroes?.FirstOrDefault(x => x != null && x.StringId == heroStringId);
        }

        /// <summary>解析侍从Hero当前应归属的档案位置id；无法确定返回null（保持原值，不乱改）</summary>
        public static string ResolveHeroLocationId(Hero hero)
        {
            if (hero == null) return null;
            // 随队：玩家主力 或 自己带队的家族部队
            if (hero.PartyBelongedTo != null)
            {
                string loc = GetPartyLocationId(hero.PartyBelongedTo.Party);
                if (!string.IsNullOrEmpty(loc) && loc != "other_party") return loc;
            }
            // 驻留定居点（城镇/城堡驻军、村庄停留等）
            if (hero.StayingInSettlement != null) return hero.StayingInSettlement.StringId;
            if (hero.CurrentSettlement != null) return hero.CurrentSettlement.StringId;
            return null;
        }

        /// <summary>
        /// 同步所有已晋升侍从档案（开放改动）：
        /// 1) 生死：绑定Hero已死而档案仍存活 → MarkDead并补履历；
        /// 2) 位置：按Hero当前归属回写LocationId（玩家主力/自己带队家族部队/驻留定居点）。
        /// 只改档案Hero维度字段，绝不触碰批次与roster数量对账（红线）。
        /// </summary>
        public static void SyncPromotedSquires(int currentDay)
        {
            try
            {
                foreach (var vet in Veterans.Where(v => v.IsPromoted).ToList())
                {
                    Hero hero = FindBoundHero(vet.BoundHeroStringId);
                    if (hero == null) continue; // 英雄尚未加载/找不到则保持，避免误判

                    if (!hero.IsAlive && vet.IsAlive)
                    {
                        vet.MarkDead(currentDay);
                        vet.AddHistory(VeteranHistoryEntry.CreateSquireDeath(currentDay));
                        // 【一次一召唤】英灵在外战死 = 魂归英灵殿 → 解锁该英灵，可再次召唤
                        try { ValhallaReturnService.UnlockBySummonedHero(vet.BoundHeroStringId); } catch { }
                        MeritDebug.Log("侍从档案", string.Format(
                            "{0} 绑定Hero已死亡，档案标记阵亡于第{1}天", vet.BoundHeroStringId, currentDay));
                        continue;
                    }
                    if (!vet.IsAlive) continue;

                    string newLoc = ResolveHeroLocationId(hero);
                    if (!string.IsNullOrEmpty(newLoc) && newLoc != vet.LocationId)
                    {
                        MeritDebug.Log("侍从档案", string.Format(
                            "{0} 位置同步: {1} -> {2}", vet.BoundHeroStringId, vet.LocationId, newLoc));
                        vet.LocationId = newLoc;
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SyncPromotedSquires异常", ex);
            }
        }

        // ─── 每日维护 ───

        /// <summary>
        /// 每日结算：所有批次和存活老兵服役天数+1
        /// </summary>
        public static void OnDailyTick()
        {
            int currentDay = GetCurrentDay();

            // 【英雄功勋】每天补齐一次档案（新加入家族的成员 / 新招的同伴不会等战斗才建档）
            try { HeroMeritArchiveService.EnsureAll(); }
            catch (System.Exception hex) { MeritModSubModule.LogError("每日补齐英雄功勋档案异常", hex); }

            // 【世界领主】2026-10-17 需求 1：每天给"还没有档案的全世界领主"补档（幂等；新生成/成年的领主也会被补上）。
            //   ⚠️ 不要挪进战斗路径：全量遍历 `Hero.AllAliveHeroes` 是每日级的活。
            try { HeroMeritArchiveService.EnsureWorldLords(); }
            catch (System.Exception wex) { MeritModSubModule.LogError("每日补齐世界领主档案异常", wex); }

            // 异常值检测：上次结算天数不可能超过当前天数+365（防旧存档损坏值）
            if (LastSettlementDay > currentDay + 365)
            {
                MeritModSubModule.LogInfo(string.Format(
                    "检测到异常LastSettlementDay={0}，重置为-1（currentDay={1}）",
                    LastSettlementDay, currentDay));
                LastSettlementDay = -1;
            }

            // 防刷：如果当前天数 <= 上次结算天数，不执行
            if (LastSettlementDay >= 0 && currentDay <= LastSettlementDay)
                return;

            // 首次加载时不补天数，只记录锚点
            if (LastSettlementDay < 0)
            {
                LastSettlementDay = currentDay;
                return;
            }

            // 计算天数差（通常为1，读档后可能补多天）
            int dayDiff = currentDay - LastSettlementDay;
            if (dayDiff <= 0) return;

            int batchCount = Batches.Count;
            int vetCount = Veterans.Count(v => v.IsAlive);

            // 服役天数已改为差值计算（当前天-EnlistDay），不再每日累加
            // 已晋升侍从：按Hero实时状态同步位置/生死（只动档案Hero维度字段，绝不参与roster对账）
            SyncPromotedSquires(currentDay);
            // 服役天数增长也可能跨等阶，每日检测侍从等阶晋升
            CheckAllSquireRankUp(currentDay);

            LastSettlementDay = currentDay;
            MeritDebug.Log("每日结算", string.Format("天数差={0}, 批次{1}个, 存活老兵{2}人 (上次结算天={3})",
                dayDiff, batchCount, vetCount, currentDay - dayDiff));
            MeritModSubModule.LogInfo("每日结算完成，天数差=" + dayDiff + "，批次=" + Batches.Count + "，老兵=" + Veterans.Count);
        }

        // ─── 驻军清理 ───

        /// <summary>
        /// 定居点易主时，清理该定居点的玩家驻军批次和老兵
        /// </summary>
        public static void OnSettlementLost(Settlement settlement)
        {
            if (settlement == null || string.IsNullOrEmpty(settlement.StringId)) return;

            string locId = settlement.StringId;
            int currentDay = GetCurrentDay();

            // 移除该定居点的所有炮灰批次
            int removedBatches = Batches.RemoveAll(b => b.LocationId == locId);

            // 该定居点的所有存活老兵标记为阵亡（作为纪念，保留档案）
            int martyredVets = 0;
            foreach (var vet in Veterans.Where(v => v.IsAlive && v.LocationId == locId).ToList())
            {
                vet.MarkDead(currentDay);
                vet.AddHistory(VeteranHistoryEntry.CreateDismissed(currentDay));
                martyredVets++;
            }
            // 批量产生非存活档案后裁剪炮灰纪念名单
            TrimCannonFodderMemorial();

            if (removedBatches > 0 || martyredVets > 0)
            {
                MeritModSubModule.LogInfo(string.Format(
                    "定居点{0}易主，驻军数据处理：{1}个批次移除，{2}名老兵阵亡（保留档案纪念）",
                    settlement.Name, removedBatches, martyredVets));
            }
        }

        // ─── 对账刷新（部队界面完成后/读档后调用） ───

        /// <summary>
        /// 部队界面完成后的对账刷新
        /// 根据初始快照和当前实际roster，统一处理升级/转移/招募/丢弃
        /// </summary>
        /// <param name="leftParty">左侧部队（通常是玩家部队）</param>
        /// <param name="rightParty">右侧部队（驻军或其他）</param>
        /// <param name="initialLeftRoster">面板打开时左侧快照</param>
        /// <param name="initialRightRoster">面板打开时右侧快照</param>
        /// <param name="upgrades">升级历史 (from, to, count)</param>
        /// <param name="prisonerRecruits">俘虏征召历史 (troop, count)</param>
        // ============================================================
        // 【事件驱动·精确面板转移】右=玩家主力，左=交互对象（驻军/家族部队/拯救堆/俘虏堆）
        // 用"初始快照(经升级/俘虏征召正向推演) vs 完成时最终roster"算每个兵种的净变化，
        // 让档案跟随士兵做定向转移；不再做全地图数量推断与来源猜测。对账仅作读档/每日保底。
        // ============================================================
        /// 面板内"晋升腾位"消耗登记：本次部队面板内，因晋升英雄(侍从/同伴/领主)而从玩家主力
        /// 提前移除腾位的普通兵数量(troopId->n)。精确转移时把右侧基线同步扣减，
        /// 避免这笔减员被当成"玩家净减"而对另一份同兵种档案再标一次遣散（与升级基线推演同理）。
        internal static readonly Dictionary<string, int> PendingPromotionConsume = new Dictionary<string, int>();
        public static void RecordPromotionConsume(string troopId, int n)
        {
            if (string.IsNullOrEmpty(troopId) || n == 0) return;
            PendingPromotionConsume.TryGetValue(troopId, out int v);
            PendingPromotionConsume[troopId] = v + n;
        }
        public static void ClearPromotionConsume() { PendingPromotionConsume.Clear(); }

        public static void ApplyPartyScreenPreciseTransfer(
            PartyScreenData currentData, SessionSnapshot snap,
            List<Tuple<CharacterObject, CharacterObject, int>> upgrades,
            List<Tuple<CharacterObject, int>> prisonerRecruits)
        {
            if (currentData == null || snap == null) return;
            int day = GetCurrentDay();
            var mode = snap.SceneMode;
            bool isLoot = mode == PartyScreenHelper.PartyScreenMode.Loot;
            bool isPrisonerOnly = mode == PartyScreenHelper.PartyScreenMode.PrisonerManage
                               || mode == PartyScreenHelper.PartyScreenMode.Ransom;

            // 最终数量（完成时）
            var leftFinal = BuildRosterCountDict(currentData.LeftMemberRoster);
            var rightFinal = BuildRosterCountDict(currentData.RightMemberRoster);
            // 基准数量（打开时快照，随后按升级/俘虏征召正向推演，使其与最终只相差"纯转移"）
            var leftBase = snap.LeftInitial != null ? new Dictionary<string, int>(snap.LeftInitial) : new Dictionary<string, int>();
            var rightBase = snap.RightInitial != null ? new Dictionary<string, int>(snap.RightInitial) : new Dictionary<string, int>();

            // 左容器（交互对象）位置；右固定为玩家主力
            string leftLoc = ResolveLeftContainerLoc(snap, isLoot);
            const string rightLoc = PlayerPartyLocation;
            bool leftIsTracked = IsTrackedContainer(leftLoc);

            MeritDebug.Log("精确转移", string.Format(
                "模式={0}, 左loc={1}(跟踪={2}), 左{3}种/右{4}种最终",
                mode, leftLoc ?? "null", leftIsTracked, leftFinal.Count, rightFinal.Count));

            // ── 1) 升级：先改档案兵种，再把基准快照同向推演，避免升级被当成转移 ──
            if (upgrades != null)
            {
                foreach (var up in upgrades)
                {
                    if (up == null || up.Item1 == null || up.Item2 == null || up.Item3 <= 0) continue;
                    string fromId = up.Item1.StringId, toId = up.Item2.StringId; int n = up.Item3;
                    // 面板内升级恒发生在玩家主力侧（右侧）：此处统一改档案兵种并推演右侧基准
                    OnTroopsUpgraded(up.Item1, up.Item2, n, rightLoc);
                    DictAdd(rightBase, fromId, -n); DictAdd(rightBase, toId, n);
                    MeritDebug.Log("精确转移", string.Format("升级 {0}->{1} x{2} @{3}", fromId, toId, n, rightLoc));
                }
            }

            // ── 2) 俘虏征召：建档到玩家，右侧基准同步+n（它们是面板内新增，不算转移）──
            if (prisonerRecruits != null)
            {
                foreach (var pr in prisonerRecruits)
                {
                    if (pr == null || pr.Item1 == null || pr.Item2 <= 0) continue;
                    AddTroops(pr.Item1.StringId, pr.Item2, rightLoc, "从俘虏中招募", day);
                    TotalRecruited += pr.Item2;
                    DictAdd(rightBase, pr.Item1.StringId, pr.Item2);
                }
            }

            // ── 2.5) 晋升腾位冲抵：本次面板内因晋升英雄腾位移除的兵，把右侧基线同步扣减，
            // 使基线与最终roster在该兵种上净差为0，不再误判为"玩家净减"而多标一份遣散 ──
            if (PendingPromotionConsume.Count > 0)
            {
                foreach (var pc in PendingPromotionConsume)
                {
                    DictAdd(rightBase, pc.Key, -pc.Value);
                    MeritDebug.Log("精确转移", string.Format("晋升腾位冲抵基线 {0} -{1} @{2}", pc.Key, pc.Value, rightLoc));
                }
                PendingPromotionConsume.Clear();
            }

            // 纯俘虏/赎金面板：没有士兵在左右间转移，到此为止
            if (isPrisonerOnly) { ConsolidateBatches(); return; }

            // ── 3) 逐兵种净转移（以右侧玩家净变化为准，左侧净变化做守恒钳制）──
            var ids = new HashSet<string>();
            foreach (var k in leftFinal.Keys) ids.Add(k);
            foreach (var k in rightFinal.Keys) ids.Add(k);
            foreach (var k in leftBase.Keys) ids.Add(k);
            foreach (var k in rightBase.Keys) ids.Add(k);

            foreach (string id in ids)
            {
                int rDelta = DictGet(rightFinal, id) - DictGet(rightBase, id);
                int lDelta = DictGet(leftFinal, id) - DictGet(leftBase, id);
                if (rDelta == 0 && lDelta == 0) continue;

                if (rDelta > 0)
                {
                    // 玩家净增
                    int gain = rDelta;
                    if (leftIsTracked)
                    {
                        // 左是驻军/家族部队：档案定向转移，守恒部分绝不新建、更不会标"拯救"
                        int canFromLeft = Math.Max(0, -lDelta);
                        int transfer = Math.Min(gain, canFromLeft);
                        if (transfer > 0)
                        {
                            TransferBatchesBetweenLocations(id, transfer, leftLoc, rightLoc);
                            gain -= transfer;
                        }
                        // 仅当左右守恒对不上的异常余量才补建，来源绑定该容器，与战后拯救严格区分
                        if (gain > 0)
                            AddTroops(id, gain, rightLoc, TrackedContainerGainOrigin(leftLoc), day);
                    }
                    else if (gain > 0)
                    {
                        // 左是无Owner临时堆：才是战后拯救/拾取
                        AddTroops(id, gain, rightLoc, OriginForPanelGain(snap, mode, isLoot, day), day);
                    }
                }
                else if (rDelta < 0)
                {
                    // 玩家净减
                    int loss = -rDelta;
                    if (leftIsTracked)
                    {
                        int canToLeft = Math.Max(0, lDelta);
                        int transfer = Math.Min(loss, canToLeft);
                        if (transfer > 0)
                        {
                            TransferBatchesBetweenLocations(id, transfer, rightLoc, leftLoc);
                            loss -= transfer;
                        }
                    }
                    if (loss > 0)
                        RemoveTroopsFromBatches(id, loss, rightLoc, includeVeterans: true, currentDay: day);
                }
                // rDelta==0 而 lDelta!=0：发生在玩家不关心的左侧内部，不动玩家档案
            }

            // ── 3.5) 左侧被跟踪容器的「位置自愈同步」──
            // （2026-09-16 修「护民队里明明有兵，功勋面板那个条目却一条档案都没有」）
            //
            // ⚠️ 上面整个第 3 步都以**玩家侧净变化 rDelta** 为准。一旦玩家侧本来就没有该兵种的可追踪兵
            //   （典型：兵早就放进左侧容器了），rDelta 恒为 0 ⇒ 全部 continue，档案永远留在旧位置。
            //   实况日志：`左loc=meritescort:village_V3_4(跟踪=True), 左7种/右0种最终`
            //   —— 右侧 0 种兵，rDelta 全为 0，护民队里 33 个兵一条档案都搬不过去。
            //
            // 更早的成因：护民队的位置ID从「村庄id」改成「meritescort:村庄id」（为了让面板能单列一支）之后，
            //   老档里的档案停在「村庄id」⇒ 取出时去 meritescort: 找不到、放回时去 player_party 也找不到，
            //   永久卡死。这里按「左侧容器**实际有多少兵**」补差额，来源优先级：
            //     ① 玩家部队（正常转移路径）
            //     ② 同一座村庄的定居点位置（老口径遗留）—— 仅当左侧确实是护民队位置时才启用
            //   两个来源都**绝不新建档案**（宁可归类不准，也不制造幽灵档案）。
            if (leftIsTracked)
            {
                string legacyVillageLoc = EscortLocationToSettlementId(leftLoc);   // 非护民队位置时为 null

                // ① 先配平**玩家部队**：兵可能刚从左侧容器放回来，而档案还停在老口径的村庄位置
                //   （护民队位置ID从"村庄id"改成"meritescort:村庄id"之前放进去的那批）。
                //   ⚠️ 顺序不能反：若先配平左侧，会把 legacy 位置里本该回玩家队的档案先抢走。
                if (legacyVillageLoc != null && rightFinal.Count > 0)
                {
                    foreach (var kvR in rightFinal)
                    {
                        int needR = kvR.Value - GetAliveTroopCount(kvR.Key, rightLoc);
                        if (needR <= 0) continue;

                        int fromLegacy = Math.Min(needR, GetAliveTroopCount(kvR.Key, legacyVillageLoc));
                        if (fromLegacy > 0)
                        {
                            TransferBatchesBetweenLocations(kvR.Key, fromLegacy, legacyVillageLoc, rightLoc);
                            MeritDebug.Log("精确转移", string.Format(
                                "位置自愈：{0} x{1} 由老口径位置 {2} 补回玩家部队", kvR.Key, fromLegacy, legacyVillageLoc));
                        }
                    }
                }

                // ② 再配平**左侧容器**：来源 ①玩家部队 ②老口径村庄位置
                foreach (var kvLeft in leftFinal)
                {
                    string tid = kvLeft.Key;
                    int need = kvLeft.Value - GetAliveTroopCount(tid, leftLoc);
                    if (need <= 0) continue;   // 该位置档案已齐（第 3 步搬过的也算），不动

                    int moved = 0;

                    int fromPlayer = Math.Min(need, GetAliveTroopCount(tid, rightLoc));
                    if (fromPlayer > 0)
                    {
                        TransferBatchesBetweenLocations(tid, fromPlayer, rightLoc, leftLoc);
                        moved += fromPlayer;
                    }

                    if (moved < need && legacyVillageLoc != null)
                    {
                        int fromVillage = Math.Min(need - moved, GetAliveTroopCount(tid, legacyVillageLoc));
                        if (fromVillage > 0)
                        {
                            TransferBatchesBetweenLocations(tid, fromVillage, legacyVillageLoc, leftLoc);
                            moved += fromVillage;
                        }
                    }

                    if (moved > 0)
                        MeritDebug.Log("精确转移", string.Format(
                            "位置自愈：{0} x{1} 补入 {2}（该容器实际 {3} 人）", tid, moved, leftLoc, kvLeft.Value));
                }
            }

            ConsolidateBatches();
            MeritDebug.Log("精确转移", string.Format(
                "完成：批次{0}个，老兵{1}人（存活{2}人）", Batches.Count, Veterans.Count, Veterans.Count(v => v.IsAlive)));
        }

        /// <summary>字典取值（缺省0）/增量（减到<=0会保留键，不影响净差计算）</summary>
        private static int DictGet(Dictionary<string, int> d, string k) => d != null && d.TryGetValue(k, out int v) ? v : 0;
        private static void DictAdd(Dictionary<string, int> d, string k, int delta)
        {
            d.TryGetValue(k, out int v); d[k] = v + delta;
        }

        /// <summary>位置是否为我们跟踪的有效容器（玩家主力之外：驻军/家族带队部队）</summary>
        private static bool IsTrackedContainer(string loc)
            => !string.IsNullOrEmpty(loc) && loc != "other_party" && loc != PlayerPartyLocation;

        /// <summary>
        /// 解析面板左侧(交互对象)对应的档案位置。
        /// 有Owner部队→按其解析（家族部队/驻军）；无Owner时：Loot=临时拯救堆(other_party)；
        /// TroopsManage下玩家在城镇/城堡=当前定居点驻军(DonateGarrison左是空dummy)；其余other_party。
        /// </summary>
        private static string ResolveLeftContainerLoc(SessionSnapshot snap, bool isLoot)
        {
            // 【藏兵洞】左侧是**纯数据 roster**（原生 `OpenScreenWithDummyRosterWithMainParty` 把
            // `LeftOwnerParty` 设成 null），位置解析不出来、默认会落到 `other_party`
            // ⇒ 兵被拖进藏兵洞时会被当成"玩家净减"，档案被误标成遣散。
            // 所以这里在界面打开期间直接定向到藏兵洞专用位置（与护民队同一条已跑通的转移路径）。
            // ⚠️ 标志由 `MeritHideoutManager.Tick()` 每帧巡检，界面一关就清零，不会污染其它界面。
            if (MeritHideoutManager.IsOpening) return MeritHideoutManager.HideoutLocation;

            // 侍从建队分兵：左dummy新队无Owner，直接定向到未来队长的clanparty位置
            if (!string.IsNullOrEmpty(PartyScreenSession.PendingCreatePartyLeaderId))
                return ClanPartyLocPrefix + PartyScreenSession.PendingCreatePartyLeaderId;
            if (snap.LeftParty != null)
            {
                string loc = GetPartyLocationId(snap.LeftParty);
                if (loc != null && loc != "other_party") return loc;
            }
            if (isLoot) return "other_party";
            var s = MobileParty.MainParty?.CurrentSettlement;
            if (s != null && (s.IsTown || s.IsCastle)
                && snap.SceneMode == PartyScreenHelper.PartyScreenMode.TroopsManage)
                return s.StringId;
            return "other_party";
        }

        /// <summary>玩家从"非跟踪左容器"净得兵时的来源文本（拯救/接收/兜底招募）</summary>
        /// <summary>从驻军/家族部队取出时，守恒对不上的异常余量来源（绑定容器，绝不标拯救）</summary>
        private static string TrackedContainerGainOrigin(string leftLoc)
        {
            if (IsClanPartyLocation(leftLoc))
            {
                var cp = FindClanPartyByLocation(leftLoc);
                string leaderName = cp?.LeaderHero?.Name?.ToString() ?? "带队成员";
                return string.Format("由{0}部队接收", leaderName);
            }
            if (IsGarrisonLocation(leftLoc))
                return string.Format("{0}（驻军接收）", GetSettlementDisplayName(leftLoc));
            return "途中收编";
        }

        private static string OriginForPanelGain(SessionSnapshot snap, PartyScreenHelper.PartyScreenMode mode, bool isLoot, int day)
        {
            // 面板打开时已一次性确定的来源，优先级最高（强征/赠予），不再靠“最近打过仗”事后误判
            if (snap != null)
            {
                if (snap.GainKind == PartyScreenSession.PanelGainKind.ForceConscript)
                    return string.IsNullOrEmpty(snap.OpenSettlementName)
                        ? "强征入伍" : string.Format("在{0}强征入伍", snap.OpenSettlementName);
                if (snap.GainKind == PartyScreenSession.PanelGainKind.ReceiveGift)
                    return string.IsNullOrEmpty(snap.GiftHeroName)
                        ? "领主赠兵" : string.Format("由{0}赠予", snap.GiftHeroName);
            }
            // 玩家从"无Owner临时堆(左other_party)"净得兵 = 战后拯救/拾取。
            // 注意：战后拯救面板的SceneMode不一定是Loot（玩家主动歼敌时多为Normal），
            // 因此不能只看isLoot；敌将名优先取Loot白名单，其次取最近1场战斗的敌人（面板内是确定净增，非数量猜测）。
            string enemy = LootPrisonersPatch.CurrentRescuerEnemyName;
            if (string.IsNullOrEmpty(enemy)
                && SoldierChangeTracker.LastBattleDay >= 0
                && day - SoldierChangeTracker.LastBattleDay <= 1)
            {
                enemy = SoldierChangeTracker.LastBattleEnemyName;
            }
            if (!string.IsNullOrEmpty(enemy))
                return string.Format("于{0}从{1}手中拯救", FormatDay(day), enemy);
            if (isLoot)
                return string.Format("于{0}战斗中拯救", FormatDay(day));
            // 非战后上下文：定居点招募，野外则标来源补录（不再笼统写"招募"）
            var s = MobileParty.MainParty?.CurrentSettlement;
            if (s != null) return string.Format("在{0}招募", s.Name?.ToString() ?? s.StringId);
            return isLoot ? "战斗中拯救" : "途中收编";
        }

        public static void ReconcileAfterPartyScreen(
            PartyBase leftParty, PartyBase rightParty,
            TroopRoster initialLeftRoster, TroopRoster initialRightRoster,
            List<Tuple<CharacterObject, CharacterObject, int>> upgrades,
            List<Tuple<CharacterObject, int>> prisonerRecruits)
        {
            if (leftParty == null) return;

            string leftLoc = GetPartyLocationId(leftParty);
            string rightLoc = GetPartyLocationId(rightParty);
            // 只有右侧确为定居点驻军时才算garrison；家族带队部队(clanparty:)不是驻军
            bool rightIsGarrison = IsGarrisonLocation(rightLoc) && rightParty != leftParty;
            // 左右解析到同一位置（交换界面拖动中间态，左右临时都=玩家主力）：只处理显式升级/俘虏征召，
            // 跳过一切按"当前roster数量"推断增减/幽灵清理/位置同步的逻辑，避免误删老兵档案
            bool sameLocation = !string.IsNullOrEmpty(leftLoc) && leftLoc == rightLoc;
            if (sameLocation)
                MeritDebug.Log("对账", string.Format(
                    "左右同属位置 {0}（界面中间态/双视图），禁用数量推断类对账以防误删档案", leftLoc));

            int currentDay = GetCurrentDay();

            MeritModSubModule.LogInfo(string.Format(
                "ReconcileAfterPartyScreen开始: leftLoc={0}, rightLoc={1}, rightIsGarrison={2}",
                leftLoc, rightLoc ?? "null", rightIsGarrison));

            // ── 第1步：构建实际数量字典（当前roster，含升级后状态）──
            var leftActual = BuildRosterCountDict(leftParty.MemberRoster);
            var rightActual = rightParty != null ? BuildRosterCountDict(rightParty.MemberRoster) : new Dictionary<string, int>();

            MeritModSubModule.LogInfo(string.Format(
                "  实际数量: left={0}种, right={1}种", leftActual.Count, rightActual.Count));

            // ── 第1.5步：重建升级前actual，清理幽灵老兵 ──
            // 用升级记录反向推导升级前的兵种数量，在此基础上清理LocationId=player_party但实际为0的幽灵老兵
            var preUpgradeActual = new Dictionary<string, int>(leftActual);
            if (upgrades != null)
            {
                foreach (var up in upgrades)
                {
                    if (up == null || up.Item1 == null || up.Item2 == null || up.Item3 <= 0) continue;
                    string fromId = up.Item1.StringId;
                    string toId = up.Item2.StringId;
                    if (preUpgradeActual.ContainsKey(fromId)) preUpgradeActual[fromId] += up.Item3; else preUpgradeActual[fromId] = up.Item3;
                    if (preUpgradeActual.ContainsKey(toId)) preUpgradeActual[toId] -= up.Item3;
                }
            }
            int ghostCleaned = 0;
            // 同位置中间态roster不可信，不做幽灵老兵清理（兵只是被临时拖到另一侧视图）
            foreach (var vet in Veterans.Where(v => !sameLocation && v.IsAlive && !v.IsPromoted && v.LocationId == leftLoc).ToList())
            {
                int actualCount = preUpgradeActual.ContainsKey(vet.TroopId) ? preUpgradeActual[vet.TroopId] : 0;
                if (actualCount <= 0)
                {
                    // 冻结窗口内不清理玩家部队“幽灵老兵”（兵被剧情临时移走、稍后归还）
                    if (TroopFreezeGuard.ShouldSuppressRemoval(leftLoc)) continue;
                    // 对账判定丢失并非战死，归入"遣散"状态
                    vet.MarkDismissed(currentDay);
                    vet.AddHistory(VeteranHistoryEntry.CreateDismissed(currentDay));
                    ghostCleaned++;
                }
            }
            TrimCannonFodderMemorial();
            if (ghostCleaned > 0)
                MeritModSubModule.LogInfo("清理幽灵老兵: " + ghostCleaned + "人");

            // ── 第2步：处理升级（保留服役天数和来源）──
            if (upgrades != null)
            {
                foreach (var up in upgrades)
                {
                    if (up == null || up.Item1 == null || up.Item2 == null || up.Item3 <= 0) continue;

                    // 判断升级发生在哪一侧：优先左侧（玩家操作侧），其次右侧
                    string loc = null;
                    if (GetAliveTroopCount(up.Item1.StringId, leftLoc) > 0)
                        loc = leftLoc;
                    else if (rightLoc != null && rightLoc != "other_party" &&
                             GetAliveTroopCount(up.Item1.StringId, rightLoc) > 0)
                        loc = rightLoc;
                    else
                        loc = leftLoc; // 默认左侧

                    OnTroopsUpgraded(up.Item1, up.Item2, up.Item3, loc);
                    MeritModSubModule.LogInfo(string.Format(
                        "  升级: {0} -> {1} x{2} @ {3}", up.Item1.Name, up.Item2.Name, up.Item3, loc));
                }
            }

            // ── 第3步：处理俘虏征召（直接添加到玩家部队）──
            if (prisonerRecruits != null)
            {
                string prisonerOrigin = "从俘虏中招募";
                foreach (var pr in prisonerRecruits)
                {
                    if (pr == null || pr.Item1 == null || pr.Item2 <= 0) continue;
                    AddTroops(pr.Item1.StringId, pr.Item2, leftLoc, prisonerOrigin, currentDay);
                    TotalRecruited += pr.Item2;
                    MeritModSubModule.LogInfo(string.Format(
                        "  俘虏征召: {0} x{1}", pr.Item1.Name, pr.Item2));
                }
            }

            // ── 第4步：对账每个位置的每个兵种 ──
            // 只对账我们关心的位置（玩家部队和驻军），跳过other_party
            // 关键防护：左右解析到“同一个位置”（如与侍从交换的拖动中间态，左右都临时=玩家主力）时，
            // 两侧roster只是同一部队的不同视图，任何 tracked vs actual 差异都是中间态假象，
            // 绝不能据此删老兵/补招募——否则兵被临时拖走的瞬间老兵档案会被误删，拖回后只能以“招募”重建、丢失来源。
            if (!sameLocation && rightLoc != null && rightLoc != "other_party")
                ReconcileLocation(rightLoc, rightActual, currentDay, leftLoc, leftActual, rightIsGarrison);
            if (leftLoc != rightLoc)  // 同一位置不重复对账
                ReconcileLocation(leftLoc, leftActual, currentDay,
                    rightLoc != "other_party" ? rightLoc : null, rightActual, false);

            // ── 第5步：同步老兵位置（同位置中间态跳过）──
            if (!sameLocation)
                ReconcileVeteranLocations(leftActual, rightActual, leftLoc, rightLoc);

            // ── 第6步：统一合并所有数据完全一致的批次 ──
            ConsolidateBatches();

            MeritModSubModule.LogInfo(string.Format(
                "对账完成：批次{0}个，老兵{1}人（存活{2}人）",
                Batches.Count, Veterans.Count, Veterans.Count(v => v.IsAlive)));
        }

        /// <summary>
        /// 对单个位置进行对账
        /// </summary>
        private static void ReconcileLocation(
            string locationId, Dictionary<string, int> actualCounts, int currentDay,
            string otherLocId, Dictionary<string, int> otherActualCounts, bool isGarrison)
        {
            if (locationId == null || locationId == "other_party") return;

            // 获取我们跟踪的所有兵种
            var trackedTroopIds = new HashSet<string>(
                Batches.Where(b => b.LocationId == locationId).Select(b => b.TroopId));
            foreach (var v in Veterans.Where(v => v.IsAlive && !v.IsPromoted && v.LocationId == locationId))
                trackedTroopIds.Add(v.TroopId);

            // 加上实际存在的兵种
            foreach (var k in actualCounts.Keys) trackedTroopIds.Add(k);

            foreach (string troopId in trackedTroopIds)
            {
                int actual = actualCounts.ContainsKey(troopId) ? actualCounts[troopId] : 0;
                int tracked = GetAliveTroopCount(troopId, locationId);

                if (actual == tracked) continue;

                MeritDebug.LogPermanent("对账", string.Format("[{0}] {1}: 跟踪{2} vs 实际{3} (差{4})",
                    locationId, troopId, tracked, actual, actual - tracked));

                if (actual > tracked)
                {
                    // 数量增加：新士兵出现
                    int increase = actual - tracked;

                    // 尝试从另一侧匹配转移
                    int otherTracked = GetAliveTroopCount(troopId, otherLocId);
                    int otherActual = otherActualCounts.ContainsKey(troopId) ? otherActualCounts[troopId] : 0;
                    int otherDecrease = otherTracked - otherActual;

                    if (otherDecrease > 0 && otherLocId != null)
                    {
                        int transferCount = Math.Min(increase, otherDecrease);
                        // 从另一侧转移批次（保留服役天数和来源）
                        TransferBatchesBetweenLocations(troopId, transferCount, otherLocId, locationId);
                        increase -= transferCount;
                    }

                    // 剩余增加 = 新招募
                    if (increase > 0)
                    {
                        // 【保底口径】此分支只在读档/每日/非面板路径补精确通道漏掉的兵，
                        // 只采信"确定信息"，不再用招募弹窗缓存/战后1天窗口猜测（拯救已走面板精确通道）。
                        string origin;
                        bool isMercenaryTroop = troopId != null && troopId.IndexOf("mercenary", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (SoldierChangeTracker.IsMercenaryRecruitment || isMercenaryTroop)
                        {
                            var mercSettlement = MobileParty.MainParty?.CurrentSettlement;
                            origin = string.Format("在{0}酒馆招募", mercSettlement != null
                                ? (mercSettlement.Name?.ToString() ?? mercSettlement.StringId) : "未知");
                        }
                        else if (IsClanPartyLocation(locationId))
                        {
                            var cp = FindClanPartyByLocation(locationId);
                            string leaderName = cp?.LeaderHero?.Name?.ToString() ?? "带队成员";
                            var cpSet = cp?.CurrentSettlement;
                            origin = cpSet != null
                                ? string.Format("由{0}在{1}招募", leaderName, cpSet.Name?.ToString() ?? cpSet.StringId)
                                : string.Format("由{0}沿途招募", leaderName);
                        }
                        else if (isGarrison)
                        {
                            origin = string.Format("{0}（驻军产出）", GetSettlementDisplayName(locationId));
                        }
                        else
                        {
                            // 玩家主力保底：只认当前定居点这一确定信息，否则标"途中收编"，不瞎猜
                            var settlement = MobileParty.MainParty?.CurrentSettlement;
                            origin = settlement != null
                                ? string.Format("在{0}招募", settlement.Name?.ToString() ?? settlement.StringId)
                                : "途中收编";
                        }
                        AddTroops(troopId, increase, locationId, origin, currentDay);
                        TotalRecruited += increase;
                        MeritModSubModule.LogInfo(string.Format(
                            "  对账+ {0} x{1} @ {2} ({3})", troopId, increase, locationId, origin));
                    }
                }
                else
                {
                    // 数量减少：士兵消失
                    int decrease = tracked - actual;
                    if (decrease <= 0) continue;

                    // 冻结窗口（外部剧情/DLC整队临时移走、稍后归还）：玩家部队减员不判阵亡/遣散，保留档案
                    if (TroopFreezeGuard.ShouldSuppressRemoval(locationId))
                    {
                        MeritDebug.LogPermanent("对账", string.Format("[{0}] {1}: 冻结期抑制减员{2}（保留老兵档案）",
                            locationId, troopId, decrease));
                        continue;
                    }

                    // 尝试匹配转移到另一侧
                    int otherTracked = GetAliveTroopCount(troopId, otherLocId);
                    int otherActual = otherActualCounts.ContainsKey(troopId) ? otherActualCounts[troopId] : 0;
                    int otherIncrease = otherActual - otherTracked;

                    if (otherIncrease > 0 && otherLocId != null)
                    {
                        int transferCount = Math.Min(decrease, otherIncrease);
                        TransferBatchesBetweenLocations(troopId, transferCount, locationId, otherLocId);
                        decrease -= transferCount;
                    }

                    // 剩余减少 = 丢弃/遣散（批次先扣，扣完再遣散老兵）
                    if (decrease > 0)
                    {
                        RemoveTroopsFromBatches(troopId, decrease, locationId,
                            includeVeterans: true, currentDay: currentDay);
                        MeritModSubModule.LogInfo(string.Format(
                            "  对账- {0} x{1} @ {2}", troopId, decrease, locationId));
                    }
                }
            }
        }

        /// <summary>
        /// 在两个位置之间转移批次（保留服役天数和来源）
        /// </summary>
        private static void TransferBatchesBetweenLocations(string troopId, int count, string fromLoc, string toLoc)
        {
            int remaining = count;

            // 方向化优先级：取回玩家部队=老兵优先(服役长先回)；放出到带队部队/驻军=新兵优先(服役短先出，老兵尽量留在玩家)
            // 高战功优先取回，低战功优先放出
            bool highMeritFirst = toLoc == PlayerPartyLocation;

            int vetsMoved = 0;
            var vetsQuery = Veterans
                .Where(v => v.IsAlive && !v.IsPromoted && v.TroopId == troopId && v.LocationId == fromLoc);
            var vetsAtFrom = (highMeritFirst
                ? vetsQuery.OrderByDescending(v => v.MeritScore).ThenByDescending(v => v.TotalKills)
                : vetsQuery.OrderBy(v => v.MeritScore).ThenBy(v => v.TotalKills)).ToList();

            int batchesAtFrom = Batches
                .Where(b => b.TroopId == troopId && b.LocationId == fromLoc && b.Count > 0)
                .Sum(b => b.Count);

            MeritDebug.Log("转移批次", string.Format(
                "{0} x{1}: {2}->{3}, 来源有老兵{4}人/批次{5}人",
                troopId, count, fromLoc, toLoc, vetsAtFrom.Count, batchesAtFrom));

            int vetsToMoveCount = Math.Min(remaining, vetsAtFrom.Count);
            foreach (var vet in vetsAtFrom.Take(vetsToMoveCount))
            {
                vet.LocationId = toLoc;
                vetsMoved++;
                remaining--;
            }

            // ── 老兵不够再转移批次（炮灰），排序方向与老兵一致 ──
            var batchQuery = Batches
                .Where(b => b.TroopId == troopId && b.LocationId == fromLoc && b.Count > 0);
            var candidates = (highMeritFirst
                ? batchQuery.OrderByDescending(b => b.ServiceDays).ThenByDescending(b => b.EnlistDay)
                : batchQuery.OrderBy(b => b.ServiceDays).ThenBy(b => b.EnlistDay)).ToList();

            foreach (var batch in candidates)
            {
                if (remaining <= 0) break;

                int moveCount = Math.Min(batch.Count, remaining);
                batch.Count -= moveCount;
                remaining -= moveCount;

                var targetBatch = Batches.FirstOrDefault(b =>
                    b.TroopId == troopId &&
                    b.EnlistDay == batch.EnlistDay &&
                    b.LocationId == toLoc &&
                    b.OriginText == batch.OriginText);

                if (targetBatch != null)
                {
                    targetBatch.Count += moveCount;
                    if (batch.ServiceDays > targetBatch.ServiceDays)
                        targetBatch.ServiceDays = batch.ServiceDays;
                    // 合并时若目标批次缺招募定居点id，用源批次补上（供晋升出生地）
                    if (string.IsNullOrEmpty(targetBatch.OriginSettlementId) && !string.IsNullOrEmpty(batch.OriginSettlementId))
                        targetBatch.OriginSettlementId = batch.OriginSettlementId;
                }
                else
                {
                    // 转移新建批次：完整携带入伍地/招募定居点id，不得丢出生地信息
                    Batches.Add(new TroopBatch(troopId, batch.EnlistDay, toLoc,
                        batch.ServiceDays, batch.OriginText, moveCount, batch.OriginSettlementId));
                }
            }

            Batches.RemoveAll(b => b.Count <= 0);

            int movedBatches = count - remaining - vetsMoved;
            MeritDebug.Log("转移批次", string.Format(
                "{0} x{1}: {2} -> {3}, 老兵优先转移{4}人, 批次转移{5}人, 剩余未转移{6}人",
                troopId, count, fromLoc, toLoc, vetsMoved, movedBatches, remaining));
        }

        /// <summary>
        /// 公开的批次转移接口（供事件回调使用）
        /// </summary>
        public static void TransferBatchesBetweenLocationsPublic(string troopId, int count, string fromLoc, string toLoc)
        {
            TransferBatchesBetweenLocations(troopId, count, fromLoc, toLoc);
        }

        /// <summary>
        /// 对账老兵位置：确保老兵在实际有该兵种的位置
        /// </summary>
        private static void ReconcileVeteranLocations(
            Dictionary<string, int> leftActual, Dictionary<string, int> rightActual,
            string leftLoc, string rightLoc)
        {
            int moved = 0;
            foreach (var vet in Veterans.Where(v => v.IsAlive && !v.IsPromoted).ToList())
            {
                int actualAtLoc = 0;
                if (vet.LocationId == leftLoc)
                    actualAtLoc = leftActual.ContainsKey(vet.TroopId) ? leftActual[vet.TroopId] : 0;
                else if (vet.LocationId == rightLoc)
                    actualAtLoc = rightActual.ContainsKey(vet.TroopId) ? rightActual[vet.TroopId] : 0;
                else
                    continue;

                if (actualAtLoc == 0)
                {
                    string otherLoc = vet.LocationId == leftLoc ? rightLoc : leftLoc;
                    var otherActual = vet.LocationId == leftLoc ? rightActual : leftActual;
                    int otherCount = otherActual.ContainsKey(vet.TroopId) ? otherActual[vet.TroopId] : 0;

                    if (otherCount > 0 && otherLoc != null)
                    {
                        MeritDebug.Log("老兵位置修正", string.Format(
                            "{0}(服役{1}天): {2} -> {3} (原位置已无该兵种)",
                            vet.TroopId, vet.ServiceDays, vet.LocationId, otherLoc));
                        vet.LocationId = otherLoc;
                        moved++;
                    }
                }
            }
            if (moved > 0)
                MeritDebug.Log("老兵位置修正", string.Format("共修正{0}名老兵位置", moved));
        }

        /// <summary>
        /// 读档后全量对账：扫描玩家部队和所有封地驻军，修正数据
        /// </summary>
        /// <summary>
        /// 有序全量收敛：按「家族带队部队 → 封地驻军 → 玩家主力(最后)」对账。
        /// 顺序至关重要：玩家与家族部队/驻军之间转移士兵时，必须先让“对方位置”按实际roster从玩家吸走/还回档案，
        /// 最后再对账玩家主力，否则玩家先被对账会把“刚给出去的兵”误判为减员删除、或把取回应转移的兵误判为新招募。
        /// 不依赖部队交换界面的左右Party识别（某些入口LeftOwnerParty/CurrentData.LeftParty均为null），只看最终实际兵力。
        /// </summary>
        private static void ReconcileAllLocationsOrderly(int currentDay)
        {
            var mainParty = MobileParty.MainParty;
            if (mainParty == null) return;

            // 玩家实际兵力快照（家族/驻军对账时作为“另一侧”参照，转移只动档案、不改此快照）
            var playerActual = BuildRosterCountDict(mainParty.MemberRoster);

            // 1) 家族同伴/侍从带队部队（other=玩家主力）：最先，完成 player_party ↔ clanparty:xxx 的档案转移
            foreach (var cp in MobileParty.All)
            {
                if (cp == null || !IsPlayerClanLedParty(cp) || cp.MemberRoster == null) continue;
                Hero cpLeader = ResolveClanPartyLeader(cp);
                if (cpLeader == null) continue;
                string cpLoc = ClanPartyLocPrefix + cpLeader.StringId;
                var cpActual = BuildRosterCountDict(cp.MemberRoster);
                ReconcileLocation(cpLoc, cpActual, currentDay,
                    PlayerPartyLocation, playerActual, false);
            }

            // 2) 封地驻军（other=玩家主力）—— 含模块H 的荣军院驻军（挂在**村庄**上，没有 Town）
            if (Clan.PlayerClan?.Settlements != null)
            {
                foreach (var settlement in Clan.PlayerClan.Settlements)
                {
                    if (settlement == null) continue;

                    MobileParty garrisonMobile;
                    if (settlement.IsTown || settlement.IsCastle)
                        garrisonMobile = settlement.Town?.GarrisonParty;
                    else
                        garrisonMobile = MeritHallGarrisonService.GetGarrison(settlement);

                    var garrisonParty = garrisonMobile?.Party;
                    if (garrisonParty?.MemberRoster == null) continue;
                    var garrisonActual = BuildRosterCountDict(garrisonParty.MemberRoster);
                    ReconcileLocation(settlement.StringId, garrisonActual, currentDay,
                        PlayerPartyLocation, playerActual, true);
                }
            }

            // 3) 玩家主力最后（other=null）：跨部队转移已完成，剩余差异才是真正的招募/逃亡/阵亡
            TroopFreezeGuard.EvaluateBeforeReconcile(playerActual, currentDay);
            ReconcileLocation(PlayerPartyLocation, playerActual, currentDay,
                null, new Dictionary<string, int>(), false);
        }

        /// <summary>读档/每日tick全量对账入口</summary>

        /// <summary>
        /// 旧档迁移：把 TroopBatch 批次展开为独立 VeteranRecord（全员档案制）。
        /// 批次没有击杀/斩将数据，迁移后这些字段为0，战功从服役天数开始累积。
        /// </summary>
        private static void MigrateBatchesToVeterans(int currentDay)
        {
            if (Batches == null || Batches.Count == 0) return;

            int migrated = 0;
            foreach (var batch in Batches)
            {
                if (batch.Count <= 0) continue;
                List<string> migrateNames = NameLibrary.PickNamesForTroop(batch.TroopId, batch.Count);
                for (int i = 0; i < batch.Count; i++)
                {
                    var record = new VeteranRecord
                    {
                        TroopId = batch.TroopId,
                        EnlistDay = batch.EnlistDay,
                        LocationId = batch.LocationId,
                        OriginText = batch.OriginText,
                        IsNamed = false,
                        CustomName = null,
                        TotalKills = 0,
                        TotalLordKills = 0,
                        BattleCount = 0,
                        BoundHeroStringId = null,
                        DeathDay = null,
                        PromotedDay = null,
                        History = new System.Collections.Generic.List<VeteranHistoryEntry>()
                    };
                    if (migrateNames != null && i < migrateNames.Count) record.GivenName = migrateNames[i];
                    Veterans.Add(record);
                    migrated++;
                }
            }

            Batches.Clear();
            MeritModSubModule.LogInfo(string.Format(
                "旧档迁移完成：{0}个批次展开为{1}条独立档案", Batches.Count, migrated));
        }

        public static void ReconcileOnLoad()
        {
            try
            {
                int currentDay = GetCurrentDay();

                // ── 旧档迁移：TroopBatch 展开为独立 VeteranRecord（全员档案制）──
                MigrateBatchesToVeterans(currentDay);

                // ── 未赐名炮灰的阵亡/遣散纪念只保留战功前100，其余销毁（旧档遣散混在DeathDay按阵亡保留）──
                TrimCannonFodderMemorial();

                // 先按Hero实时状态同步已晋升侍从档案的位置/生死，再做全量收敛
                SyncPromotedSquires(currentDay);
                ReconcileAllLocationsOrderly(currentDay);

                // 统一合并所有数据完全一致的批次
                ConsolidateBatches();
                // 清理空批次
                Batches.RemoveAll(b => b.Count <= 0);

                MeritModSubModule.LogInfo(string.Format(
                    "读档对账完成：批次{0}个，老兵{1}人（存活{2}人）",
                    Batches.Count, Veterans.Count, Veterans.Count(v => v.IsAlive)));
                MeritDebug.DumpState("读档对账后");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("ReconcileOnLoad异常", ex);
            }
        }

        /// <summary>
        /// 部队交换界面最终关闭时调用：按最终实际兵力做一次有序全量收敛，
        /// 保证玩家↔家族部队/驻军之间的档案随士兵实际位置转移（不依赖界面左右Party是否可识别）。
        /// </summary>
        public static void ReconcilePartyTransferFinal()
        {
            try
            {
                int currentDay = GetCurrentDay();
                MeritDebug.LogPermanent("对账", "面板最终关闭：执行有序全量收敛（家族→驻军→玩家）");
                ReconcileAllLocationsOrderly(currentDay);
                ConsolidateBatches();
                Batches.RemoveAll(b => b.Count <= 0);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("ReconcilePartyTransferFinal异常", ex);
            }
        }

        /// <summary>
        /// 招募完成后即时对账（仅玩家部队）
        /// 由RecruitmentVM.ExecuteDone.Postfix调用，此时缓存的定居点名仍可用
        /// </summary>
        public static void ReconcileAfterRecruitment()
        {
            try
            {
                int currentDay = GetCurrentDay();
                var mainParty = MobileParty.MainParty;
                if (mainParty == null)
                {
                    MeritDebug.Log("招募对账", "MainParty为null，跳过");
                    return;
                }

                string settlementName = SoldierChangeTracker.RecruitmentSettlementName ?? "未知";
                MeritDebug.Log("招募对账", string.Format(
                    "开始对账玩家部队，缓存定居点「{0}」，当前天{1}",
                    settlementName, currentDay));

                var playerActual = BuildRosterCountDict(mainParty.MemberRoster);
                // 通用冻结兜底评估（非面板对账）：识别外部整队清空/归还
                TroopFreezeGuard.EvaluateBeforeReconcile(playerActual, currentDay);
                MeritDebug.Log("招募对账", string.Format(
                    "玩家部队实际：{0}种兵种", playerActual.Count));

                ReconcileLocation(PlayerPartyLocation, playerActual, currentDay,
                    null, new Dictionary<string, int>(), false);

                ConsolidateBatches();
                Batches.RemoveAll(b => b.Count <= 0);

                MeritModSubModule.LogInfo(string.Format(
                    "招募对账完成：批次{0}个，老兵{1}人（存活{2}人），来源定居点「{3}」",
                    Batches.Count, Veterans.Count, Veterans.Count(v => v.IsAlive),
                    settlementName));
                MeritDebug.DumpState("招募对账后");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("ReconcileAfterRecruitment异常", ex);
            }
        }

        // ── 对账工具方法 ──

        public static string GetPartyLocationId(PartyBase party)
        {
            if (party == null) return null;
            if (party == MobileParty.MainParty?.Party) return PlayerPartyLocation;

            var mp = party.MobileParty;
            // 玩家家族中由同伴/侍从带领的独立部队（最高优先，稳健识别，避免组建/交换瞬间
            // LeaderHero或IsLordParty脱钩时被误判为other_party，导致档案无法转入、面板空白）
            if (mp != null && IsPlayerClanLedParty(mp))
            {
                Hero cpLeader = ResolveClanPartyLeader(mp);
                if (cpLeader != null)
                {
                    string cpLoc = ClanPartyLocPrefix + cpLeader.StringId;
                    MeritDebug.Log("位置识别", string.Format(
                        "Party={0} 判定为家族带队部队 → {1} (LeaderHero={2}, IsLordParty={3}, PartyStringId={4})",
                        mp.Name?.ToString() ?? "null", cpLoc,
                        mp.LeaderHero != null ? mp.LeaderHero.StringId : "null(脱钩)",
                        mp.IsLordParty, mp.StringId));
                    return cpLoc;
                }
            }
            // 【荣军院自建部队】驻军 / 巡逻队都是 CustomPartyComponent（`IsGarrison` 恒为 false），
            // 下面那条原生 `mp.IsGarrison` 分支接不住它们 ⇒ 必须在这里单独归位到**所在村庄**。
            // ⚠️ 巡逻队走**独立**前缀（见 EscortLocPrefix 注释）：否则功勋面板下拉框里
            //    它会被驻军那条「XX村」吃掉，玩家看不到自己还有一支巡逻队。
            if (mp != null && MeritHallGarrisonService.IsHallParty(mp))
            {
                // ⚠️ 【专属募兵队】必须先排除：它建队时若玩家恰好在荣军院村庄，`HomeSettlement` 就是那座
                //    荣军院，而 `IsHallParty` 的判据（自建队 + HomeSettlement 是荣军院）会**误命中**它，
                //    于是它被归位到那个村、变成**被追踪的容器** ⇒ 名下一旦对不上就被判遣散。
                //    募兵队本来就该落到底部的 other_party（不参与对账），这里显式放行。
                if (!SquireRecruitPartyService.HasRecruitPartyMark(mp))
                {
                    Settlement hallHome = mp.CurrentSettlement ?? mp.HomeSettlement;
                    if (hallHome != null)
                    {
                        if (MeritHallEscortService.HasEscortMark(mp)) return GetEscortLocationId(hallHome.StringId);
                        return hallHome.StringId;
                    }
                }
            }

            if (mp != null && mp.IsGarrison && mp.CurrentSettlement != null)
                return mp.CurrentSettlement.StringId;
            if (party.Settlement != null && party.IsSettlement)
                return party.Settlement.StringId;

            return "other_party";
        }

        /// <summary>
        /// 稳健获取家族带队部队的队长英雄：优先LeaderHero；
        /// 当其脱钩为null时，用"原生CreateLordParty时 MobileParty.StringId==队长Hero.StringId"兜底反查。
        /// </summary>
        public static Hero ResolveClanPartyLeader(MobileParty mp)
        {
            if (mp == null) return null;
            Hero leader = mp.LeaderHero;
            if (leader != null) return leader;
            try
            {
                string pid = mp.StringId;
                if (!string.IsNullOrEmpty(pid))
                {
                    var fallback = Hero.FindFirst(x => x != null && x.StringId == pid);
                    if (fallback != null)
                    {
                        MeritDebug.Log("位置识别", string.Format(
                            "LeaderHero脱钩，用部队StringId={0}兜底匹配到队长 {1}", pid, fallback.StringId));
                        return fallback;
                    }
                }
            }
            catch (Exception ex) { MeritDebug.Log("位置识别", "ResolveClanPartyLeader兜底异常: " + ex.Message); }
            return null;
        }

        /// <summary>
        /// 是否为玩家家族中由同伴/侍从带领的部队。
        /// 不硬依赖IsLordParty（建队标志位，组建/销毁/交换瞬间可能未置位或脱钩）；
        /// 改为按组件类型排除驻军/商队/村民/民兵，再以"队长属玩家家族且非玩家本人"判定，
        /// 队长取稳健的ResolveClanPartyLeader（含StringId兜底）。
        /// </summary>
        public static bool IsPlayerClanLedParty(MobileParty mp)
        {
            if (mp == null) return false;
            // 这些组件类型的部队绝不是家族带队部队
            if (mp.IsGarrison || mp.IsCaravan || mp.IsVillager || mp.IsMilitia || mp.IsPatrolParty) return false;
            Hero leader = ResolveClanPartyLeader(mp);
            if (leader == null || leader == Hero.MainHero) return false;
            return leader.Clan == Clan.PlayerClan;
        }

        /// <summary>locationId是否为定居点驻军位置（排除玩家主力/家族带队部队/other_party）</summary>
        public static bool IsGarrisonLocation(string loc)
        {
            if (string.IsNullOrEmpty(loc)) return false;
            if (loc == PlayerPartyLocation || loc == "other_party") return false;
            if (IsClanPartyLocation(loc)) return false;
            return true; // 剩余即定居点StringId
        }

        /// <summary>按定居点StringId取显示名，取不到回退id</summary>
        public static string GetSettlementDisplayName(string locId)
        {
            // 【荣军院巡逻队】位置ID不是定居点id，直接照常规去 Settlement 里找会找不到、
            // 显示成原始串 `meritescort:village_V3_4`。这里单独给个体面的名字。
            if (IsEscortLocation(locId))
            {
                string vid = EscortLocationToSettlementId(locId);
                string vname = null;
                try
                {
                    var v = Settlement.FindAll(x => x != null && x.StringId == vid).FirstOrDefault();
                    if (v != null) vname = v.Name?.ToString();
                }
                catch { }
                return string.IsNullOrEmpty(vname) ? "荣军院押运队" : (vname + "（荣军院押运队）");
            }

            // 【藏兵洞】不分位置，固定显示名
            if (MeritHideoutManager.IsHideoutLocation(locId)) return "藏兵洞";

            try
            {
                var s = Settlement.FindAll(x => x != null && x.StringId == locId).FirstOrDefault();
                if (s != null) return s.Name?.ToString() ?? locId;
            }
            catch { }
            return locId;
        }

        /// <summary>英雄是否为玩家家族带队成员（原生同伴或侍从，排除玩家本人）</summary>
        public static bool IsClanLeaderHero(Hero hero)
        {
            return hero != null && hero != Hero.MainHero && hero.Clan == Clan.PlayerClan;
        }

        /// <summary>队长英雄 → 其带队部队的稳定位置ID</summary>
        public static string GetClanPartyLocationId(Hero leader)
        {
            return leader != null ? ClanPartyLocPrefix + leader.StringId : null;
        }

        /// <summary>
        /// 统一把一支部队(PartyBase)解析成本mod档案位置ID，供自动升级等事件复用：
        /// 玩家主力到player_party；玩家家族带队(同伴/侍从/封臣)到clanparty:领队Id；
        /// 玩家城/堡驻军到定居点StringId；其余(敌国/匪徒/商队等与本mod无关)返回null不建档。
        /// </summary>
        public static string ResolvePartyLocationId(PartyBase party)
        {
            if (party == null) return null;
            if (party == PartyBase.MainParty) return PlayerPartyLocation;
            MobileParty mp = party.MobileParty;
            if (mp == null) return null;

            // 家族带队部队（同伴/侍从/封臣），同一角色永远同一档案
            if (IsPlayerClanLedParty(mp))
            {
                Hero clanLeader = ResolveClanPartyLeader(mp);
                string clanLoc = GetClanPartyLocationId(clanLeader);
                if (!string.IsNullOrEmpty(clanLoc)) return clanLoc;
            }

            // 【荣军院自建部队】驻军 / 巡逻队 = CustomPartyComponent（`IsGarrison` 恒为 false）。
            // ⚠️ 下面那段"模块H：荣军院驻军挂在村庄上"的代码写在 `if (mp.IsGarrison)` **里面**，
            //    而我们的队伍永远进不去那个分支 ⇒ 实际会一路掉到末尾 `return null`，
            //    表现为"兵进了荣军院，档案却留在玩家队里、面板上看不到"。所以这里必须先单独认一次。
            if (MeritHallGarrisonService.IsHallParty(mp))
            {
                // ⚠️ 【专属募兵队】同样必须先排除（理由见 `GetPartyLocationId`）：它若被归位到荣军院村庄，
                //    就会变成**被追踪的容器**，名下那批兵一有出入就被判遣散。
                //    募兵队不在家族带队部队口径里（无队长），落到末尾的兜底返回即可。
                if (!SquireRecruitPartyService.HasRecruitPartyMark(mp))
                {
                    Settlement hallHome = mp.CurrentSettlement ?? mp.HomeSettlement;
                    if (hallHome != null)
                    {
                        // 巡逻队用独立位置ID，让功勋面板能把它单列成一支部队（见 EscortLocPrefix 注释）
                        if (MeritHallEscortService.HasEscortMark(mp)) return GetEscortLocationId(hallHome.StringId);
                        return hallHome.StringId;
                    }
                }
            }

            // 玩家封地驻军：优先CurrentSettlement，兜底遍历玩家城/堡/村庄比对驻军部队
            // ⚠️ 模块H：荣军院驻军挂在**村庄**上（村庄没有 Town）⇒ 不能只认 IsTown/IsCastle，
            //    否则士兵从玩家队转进荣军院时档案位置解析成 null，档案留在玩家队里、面板看不到。
            if (mp.IsGarrison)
            {
                Settlement gs = mp.CurrentSettlement;
                if (gs != null && gs.OwnerClan == Clan.PlayerClan
                    && (gs.IsTown || gs.IsCastle || gs.Village != null))
                    return gs.StringId;
                if (Clan.PlayerClan != null && Clan.PlayerClan.Settlements != null)
                {
                    foreach (var settlement in Clan.PlayerClan.Settlements)
                    {
                        if (settlement == null) continue;

                        MobileParty g;
                        if (settlement.IsTown || settlement.IsCastle)
                            g = settlement.Town?.GarrisonParty;
                        else
                            g = MeritHallGarrisonService.GetGarrison(settlement);

                        if (g != null && g == mp) return settlement.StringId;
                    }
                }
            }
            return null;
        }

        /// <summary>位置ID是否为家族带队部队</summary>
        public static bool IsClanPartyLocation(string loc)
        {
            return !string.IsNullOrEmpty(loc) && loc.StartsWith(ClanPartyLocPrefix, StringComparison.Ordinal);
        }

        /// <summary>按位置ID反查当前仍存在的家族带队部队；部队已覆灭/不存在返回null</summary>
        public static MobileParty FindClanPartyByLocation(string locId)
        {
            if (!IsClanPartyLocation(locId)) return null;
            string leaderId = locId.Substring(ClanPartyLocPrefix.Length);
            // 用全局 MobileParty.All 遍历，兼容1.2-1.5（旧版本Clan无Parties集合）
            foreach (var mp in MobileParty.All)
            {
                if (mp == null || !IsPlayerClanLedParty(mp)) continue;
                Hero l = ResolveClanPartyLeader(mp);
                if (l != null && l.StringId == leaderId) return mp;
            }
            return null;
        }
        /// <summary>枚举档案（批次+老兵）中出现过的全部家族带队部队位置ID（含已覆灭、仅剩阵亡档案者）</summary>
        public static List<string> GetAllClanPartyLocationIds()
        {
            var set = new HashSet<string>();
            foreach (var b in Batches) if (IsClanPartyLocation(b.LocationId)) set.Add(b.LocationId);
            foreach (var v in Veterans) if (IsClanPartyLocation(v.LocationId)) set.Add(v.LocationId);
            return set.ToList();
        }

        // ── 可追踪单位判定（统一入口，禁止各处自行手写 IsHero/Race 判断） ──

        /// <summary>
        /// 原生“任务临时/剧情单位”专门豁免名单（精确ID）。
        /// 这些单位是人形、可在部队面板转移、通用判据挡不住，但确属临时/剧情单位，不应被追踪。
        /// 来源均经反编译核实，新增同类单位时按ID补充即可（非数量硬编码）。
        /// </summary>
        private static readonly HashSet<string> NonTrackableTroopExactIds = new HashSet<string>(StringComparer.Ordinal)
        {
            "borrowed_troop",               // 借兵训练任务临时兵（虽带不可转移标志，双保险）
            "veteran_borrowed_troop",       // 借兵训练任务-老兵
            "company_of_trouble_character", // 地主“公司的麻烦”剿匪任务临时兵
            "captivity_troops",             // 海战DLC夺船后剧情兵(Rescued Crewman, occupation=Gangster)
            "sea_hound_captivity",          // 海战DLC囚禁剧情单位
        };

        /// <summary>剧情单位ID前缀（海战DLC等）：宁可漏追踪剧情兵，也不可错误建档</summary>
        private static readonly string[] NonTrackableTroopPrefixes =
        {
            "sea_hound_",
            "gangradirs_kin_",
            "naval_storyline_",
        };

        /// <summary>
        /// 判断一个兵种单位是否应被 MeritMod 当作“玩家正规士兵”追踪。统一入口。
        /// 规则：
        ///  1) 非英雄；
        ///  2) 不再限制Race：怪物/动物兵种（含怪物mod单位）也纳入统计；
        ///     —— 不能用 IsSoldier：土匪 occupation=Bandit、雇佣兵=Mercenary 的 IsSoldier 也是 false，会误伤玩家主力；
        ///  3) 非“部队面板不可转移”（原生任务临时借兵都带 IsNotTransferableInPartyScreen 标志）；
        ///  4) 不在原生剧情/临时单位专门豁免名单。
        /// </summary>
        public static bool IsTrackableTroop(CharacterObject c)
        {
            if (c == null || c.IsHero) return false;
            // 已放开非人型限制：怪物/动物兵种也正常建档统计（战功/击杀/赐名/阵亡）；不再以Race一刀切
            if (c.IsNotTransferableInPartyScreen) return false;

            string id = c.StringId;
            if (string.IsNullOrEmpty(id)) return false;
            if (NonTrackableTroopExactIds.Contains(id)) return false;
            for (int i = 0; i < NonTrackableTroopPrefixes.Length; i++)
            {
                if (id.StartsWith(NonTrackableTroopPrefixes[i], StringComparison.Ordinal)) return false;
            }
            return true;
        }
        internal static Dictionary<string, int> BuildRosterCountDict(TroopRoster roster)
        {
            var dict = new Dictionary<string, int>();
            if (roster == null) return dict;
            for (int i = 0; i < roster.Count; i++)
            {
                var el = roster.GetElementCopyAtIndex(i);
                if (el.Character != null && IsTrackableTroop(el.Character) && el.Number > 0)
                {
                    string id = el.Character.StringId;
                    if (!dict.ContainsKey(id)) dict[id] = 0;
                    dict[id] += el.Number;
                }
            }
            return dict;
        }

        private static int CountTroopInRoster(TroopRoster roster, string troopId)
        {
            if (roster == null) return 0;
            int count = 0;
            for (int i = 0; i < roster.Count; i++)
            {
                var el = roster.GetElementCopyAtIndex(i);
                if (el.Character != null && el.Character.StringId == troopId)
                    count += el.Number;
            }
            return count;
        }

        // ─── 初始扫描 ───

        /// <summary>
        /// 首次加载时扫描玩家部队，为已有士兵创建初始批次
        /// </summary>
        public static void ScanPlayerPartyOnFirstLoad()
        {
            if (Batches.Count > 0 || Veterans.Count > 0) return;

            try
            {
                var party = MobileParty.MainParty;
                if (party == null || party.MemberRoster == null) return;

                int currentDay = GetCurrentDay();
                var roster = party.MemberRoster;

                for (int i = 0; i < roster.Count; i++)
                {
                    var element = roster.GetElementCopyAtIndex(i);
                    if (element.Character != null && IsTrackableTroop(element.Character) && element.Number > 0)
                    {
                        string origin = "初始部队";
                        // 初始部队以开局当天为入伍天（首次扫描时档案为空，不存在与当天招募合并的问题）
                        AddTroops(element.Character.StringId, element.Number,
                            PlayerPartyLocation, origin, currentDay);
                    }
                }

                LastSettlementDay = currentDay;
                MeritModSubModule.LogInfo("首次扫描玩家部队完成，创建" + Batches.Count + "个初始批次");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("ScanPlayerPartyOnFirstLoad异常", ex);
            }
        }

        // ─── 工具方法 ───

        public static int GetCurrentDay()
        {
            return (int)CampaignTime.Now.ToDays;
        }

        /// <summary>
        /// 将天数转换为游戏内日期字符串（如 "春 5, 1234"）
        /// </summary>
        public static string FormatDay(int day)
        {
            if (day <= 0) return "开局";
            try
            {
                var ct = CampaignTime.Days(day);
                return ct.ToString();
            }
            catch
            {
                return "第" + day + "天";
            }
        }

        /// <summary>
        /// 获取指定兵种的存活总人数（批次+老兵）
        /// </summary>
        public static int GetAliveTroopCount(string troopId, string locationId = null)
        {
            int batchCount = Batches
                .Where(b => b.TroopId == troopId && b.Count > 0)
                .Where(b => locationId == null || b.LocationId == locationId)
                .Sum(b => b.Count);

            int vetCount = Veterans
                .Count(v => v.IsAlive && !v.IsPromoted && v.TroopId == troopId &&
                       (locationId == null || v.LocationId == locationId));

            return batchCount + vetCount;
        }

        /// <summary>
        /// 旧存档兼容：补填缺失字段
        /// </summary>
        public static void EnsureDefaults()
        {
            int beforeBatches = Batches != null ? Batches.Count : -1;
            int beforeVets = Veterans != null ? Veterans.Count : -1;

            if (Batches == null) Batches = new List<TroopBatch>();
            if (Veterans == null) Veterans = new List<VeteranRecord>();

            foreach (var b in Batches) b.EnsureDefaults();
            int repairedEnlist = 0;
            int namedBackfill = 0;
            int tierMigrated = 0;      // 分级击杀迁移（旧档：击杀全计 T1）
            long tierMigratedKills = 0;
            foreach (var v in Veterans)
            {
                // 【分级击杀迁移】先按"读档时的明细之和"记基线，`EnsureDefaults` 内部会按差值补齐（幂等）
                int tierSumBefore = 0;
                if (v.KillsByTier != null)
                    for (int i = 0; i < v.KillsByTier.Length; i++)
                        tierSumBefore += v.KillsByTier[i] < 0 ? 0 : v.KillsByTier[i];

                v.EnsureDefaults();
                if (v.RepairEnlistDayIfMissing()) repairedEnlist++;

                if (v.KillsByTier != null)
                {
                    int tierSumAfter = 0;
                    for (int i = 0; i < v.KillsByTier.Length; i++) tierSumAfter += v.KillsByTier[i];
                    if (tierSumAfter > tierSumBefore)
                    {
                        tierMigrated++;
                        tierMigratedKills += (tierSumAfter - tierSumBefore);
                    }
                }

                // 老档补角色名（新增字段在旧存档里为 null）
                // ⚠️ **已晋升的侍从不补**：他的名字来自晋升时定下的「称号 + 角色名」，
                //    补一个随机士兵名会跟英雄实际名字对不上（档案列表会显示成"假名（真名）"）
                if (string.IsNullOrEmpty(v.GivenName) && !v.IsPromoted)
                {
                    v.GivenName = PickSoldierName(v.TroopId);
                    if (!string.IsNullOrEmpty(v.GivenName)) namedBackfill++;
                }
            }

            int removed = Batches.RemoveAll(b => b.Count <= 0);

            MeritDebug.Log("EnsureDefaults", string.Format(
                "批次{0}->移除空{1}, 老兵{2}, 自愈入伍天{3}, 补角色名{4}",
                beforeBatches, removed, beforeVets, repairedEnlist, namedBackfill));

            if (tierMigrated > 0)
            {
                MeritDebug.Log("EnsureDefaults", string.Format(
                    "分级击杀迁移：{0} 条旧档案共 {1} 次击杀并入 T1（保守口径，旧档没有分级数据）",
                    tierMigrated, tierMigratedKills));
            }
        }

        /// <summary>
        /// 合并所有MergeKey完全相同的批次（先生成数据，再统一合并）
        /// 所有记录数据（兵种/入队天数/位置/来源）一致才合并
        /// </summary>
        public static void ConsolidateBatches()
        {
            int before = Batches.Count;
            var merged = new Dictionary<string, TroopBatch>();
            foreach (var batch in Batches)
            {
                if (batch.Count <= 0) continue;
                if (merged.TryGetValue(batch.MergeKey, out var existing))
                {
                    existing.Count += batch.Count;
                    if (batch.ServiceDays > existing.ServiceDays)
                        existing.ServiceDays = batch.ServiceDays;
                }
                else
                {
                    merged[batch.MergeKey] = batch;
                }
            }
            Batches = merged.Values.ToList();
            int after = Batches.Count;
            if (before != after)
            {
                MeritDebug.Log("合并批次", string.Format("{0} -> {1} (合并{2}个)", before, after, before - after));
            }
        }

        /// <summary>
        /// 清空所有数据（新游戏时调用）
        /// </summary>
        public static void ClearAll()
        {
            int batchCount = Batches != null ? Batches.Count : 0;
            int vetCount = Veterans != null ? Veterans.Count : 0;
            Batches.Clear();
            Veterans.Clear();
            LastSettlementDay = -1;
            TotalBattles = 0;
            TotalRecruited = 0;
            TotalKilled = 0;
            TotalDismissed = 0;
            CurrentBattle = null;
            SoldierChangeTracker.Clear();
            TroopFreezeGuard.Clear();
            MeritDebug.Log("ClearAll", string.Format("清空所有数据: 批次{0}个, 老兵{1}人", batchCount, vetCount));
        }
    }
}
