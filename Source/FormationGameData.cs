using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using M = MeritMod.Core.MeritDataManager;

namespace MeritMod.Core.Formations
{
    /// <summary>
    /// 游戏数据适配：兵种有效性、升级图、同阶/前置关系、贵族兵线、技能差与报价。
    /// 只读游戏对象；缓存在开档/读档时由 FormationService.Invalidate 清空。
    /// </summary>
    internal static class FormationCatalog
    {
        private static Dictionary<string, List<string>> _upgrades;
        private static Dictionary<string, int> _tiers;
        private static HashSet<string> _noble;
        private static Dictionary<string, List<string>> _reverse;
        private static readonly Dictionary<string, HashSet<string>> _reach = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        private static readonly Dictionary<string, List<string>> _sameTierPrereq = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        public static void Invalidate()
        {
            _upgrades = null; _tiers = null; _noble = null; _reverse = null; _reach.Clear();
            _sameTierPrereq.Clear();
        }

        private static void EnsureBuilt()
        {
            if (_upgrades != null) return;
            var upgrades = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var tiers = new Dictionary<string, int>(StringComparer.Ordinal);
            var noble = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                var troops = new List<CharacterObject>();
                var all = CharacterObject.All;
                if (all != null) foreach (var c in all) if (IsValid(c)) troops.Add(c);
                foreach (var c in troops) tiers[c.StringId] = SafeTier(c);
                foreach (var c in troops)
                {
                    var targets = new List<string>();
                    try
                    {
                        var ut = c.UpgradeTargets;
                        if (ut != null) foreach (var t in ut) if (t != null && IsValid(t) && t.StringId != c.StringId && !targets.Contains(t.StringId)) targets.Add(t.StringId);
                    }
                    catch { }
                    if (targets.Count > 0) upgrades[c.StringId] = targets;
                }
                // 贵族兵系：每个文化的 EliteBasicTroop 能升级到的全部兵种都视为贵族线。
                // 因共享分支无法可靠区分归属，检测到普通兵→贵族线时只在“普通来源 + 贵族去向”加价。
                foreach (var c in troops)
                {
                    if (c.Culture == null) continue;
                    CharacterObject elite = null;
                    try { elite = c.Culture.EliteBasicTroop; } catch { }
                    if (elite == null || !IsValid(elite)) continue;
                    foreach (var id in Reachable(elite.StringId, upgrades)) noble.Add(id);
                }
            }
            catch (Exception ex)
            {
                try { MeritModSubModule.LogError("FormationCatalog.EnsureBuilt异常", ex); } catch { }
            }
            _upgrades = upgrades; _tiers = tiers; _noble = noble;
            var reverse = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var kv in upgrades)
            {
                if (kv.Key == null || kv.Value == null) continue;
                foreach (var to in kv.Value)
                {
                    if (string.IsNullOrEmpty(to)) continue;
                    List<string> rev;
                    if (!reverse.TryGetValue(to, out rev)) reverse[to] = rev = new List<string>();
                    rev.Add(kv.Key);
                }
            }
            _reverse = reverse;
        }

        public static Dictionary<string, List<string>> Upgrades { get { EnsureBuilt(); return _upgrades; } }
        public static Dictionary<string, int> Tiers { get { EnsureBuilt(); return _tiers; } }

        private static int SafeTier(CharacterObject c)
        {
            try { return c.Tier; } catch { return 0; }
        }

        public static bool IsNobleTroop(string troopId)
        {
            EnsureBuilt();
            return !string.IsNullOrEmpty(troopId) && _noble.Contains(troopId);
        }

        public static bool IsNoblePremium(string fromTroopId, string toTroopId)
        {
            return !IsNobleTroop(fromTroopId) && IsNobleTroop(toTroopId);
        }

        /// <summary>
        /// 「同阶前置」：升级树里能（经任意多跳）升到目标、且与目标同阶的正规兵种。
        /// 口径与 FormationEngine 的「前置兵」统计一致：同阶不满足时不会自动转训，只会把同阶前置兵纳入该兵系。
        /// 按目标 ID 缓存；FormationCatalog.Invalidate() 时清空，避免大地图/面板反复遍历升级图。
        /// </summary>
        public static List<string> SameTierPrerequisites(string targetId)
        {
            EnsureBuilt();
            List<string> cached;
            if (!string.IsNullOrEmpty(targetId) && _sameTierPrereq.TryGetValue(targetId, out cached)) return cached;
            var result = new List<string>();
            try
            {
                int targetTier;
                if (!string.IsNullOrEmpty(targetId) && _tiers != null && _tiers.TryGetValue(targetId, out targetTier) && _upgrades != null)
                {
                    var visited = new HashSet<string>(StringComparer.Ordinal);
                    var queue = new Queue<string>();
                    visited.Add(targetId);
                    queue.Enqueue(targetId);
                    while (queue.Count > 0)
                    {
                        List<string> preds;
                        if (_reverse == null || !_reverse.TryGetValue(queue.Dequeue(), out preds)) continue;
                        foreach (var p in preds)
                        {
                            if (string.IsNullOrEmpty(p) || !visited.Add(p)) continue;
                            int pt;
                            if (_tiers.TryGetValue(p, out pt) && pt == targetTier) result.Add(p);
                            queue.Enqueue(p);
                        }
                    }
                    result.Sort(StringComparer.Ordinal);
                }
            }
            catch { result.Clear(); }
            if (!string.IsNullOrEmpty(targetId)) _sameTierPrereq[targetId] = result;
            return result;
        }

        private static HashSet<string> Reachable(string start, Dictionary<string, List<string>> upgrades)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(start)) return seen;
            seen.Add(start);
            var q = new Queue<string>(); q.Enqueue(start);
            while (q.Count > 0)
            {
                string cur = q.Dequeue();
                List<string> next;
                if (!upgrades.TryGetValue(cur, out next) || next == null) continue;
                for (int i = 0; i < next.Count; i++) if (seen.Add(next[i])) q.Enqueue(next[i]);
            }
            return seen;
        }

        public static bool Reachable(string from, string to)
        {
            EnsureBuilt();
            HashSet<string> set;
            if (!_reach.TryGetValue(from, out set)) { set = Reachable(from, _upgrades); _reach[from] = set; }
            return set.Contains(to);
        }

        /// <summary>
        /// 部队编制只认「王国 / 家族的正规兵种」= Occupation.Soldier。
        /// 山贼/强盗、雇佣兵、商队护卫、帮派成员均不进入编制目标、候选池、报价与升级图，
        /// 避免正规军被自动转训成山贼；口径与 SquireRecruitSourcePool 的正规军募兵门槛一致。
        /// </summary>
        public static bool IsValid(CharacterObject c)
        {
            if (c == null || c.IsHero || c.IsTemplate || c.IsChildTemplate || !c.IsRegular) return false;
            if (c.Level < 1 || c.Culture == null) return false;
            if (c.Occupation != Occupation.Soldier) return false;
            string id = c.StringId ?? "";
            if (id.StartsWith("tournament_template_", StringComparison.Ordinal)
                || id.StartsWith("practice_", StringComparison.Ordinal)
                || id.StartsWith("tutorial_", StringComparison.Ordinal)) return false;
            try { if (!M.IsTrackableTroop(c)) return false; } catch { return false; }
            return true;
        }

        /// <summary>可被部队编制系统报价/执行的兵种 ID：必须是已知且为正规军。</summary>
        public static bool IsValidId(string troopId)
        {
            if (string.IsNullOrEmpty(troopId)) return false;
            return IsValid(Find(troopId));
        }

        /// <summary>读档迁移前的就绪检查：对象未装好时绝不执行清理，避免把有效槽位/任务误判为不存在。</summary>
        public static bool IsReady()
        {
            try { return Game.Current != null && Game.Current.ObjectManager != null && CharacterObject.All != null && CharacterObject.All.Count > 0; }
            catch { return false; }
        }

        /// <summary>
        /// 从草稿槽位去掉「已知但不是正规军」的兵种（旧档里的山贼/雇佣兵等）；
        /// 完全找不到的旧 ID 继续保留，供界面显示“无来源”并由玩家手动移除，不静默删除。
        /// </summary>
        public static List<FormationSlot> FilterNonRegularSlots(IEnumerable<FormationSlot> slots, List<string> dropped)
        {
            var result = new List<FormationSlot>();
            foreach (var s in FormationEngine.NormalizeSlots(slots))
            {
                var c = Find(s.TroopId);
                if (c != null && !IsValid(c))
                {
                    if (dropped != null) dropped.Add(s.TroopId);
                    continue;
                }
                result.Add(s);
            }
            return result;
        }

        public static CharacterObject Find(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            try { return Game.Current != null ? Game.Current.ObjectManager.GetObject<CharacterObject>(id) : null; }
            catch { return null; }
        }

        public static int RecruitPrice(CharacterObject troop)
        {
            try
            {
                if (troop == null || Campaign.Current == null || Campaign.Current.Models == null) return -1;
                int p = Campaign.Current.Models.PartyWageModel.GetTroopRecruitmentCost(troop, null).RoundedResultNumber;
                return p > 0 ? p : -1;
            }
            catch { return -1; }
        }

        private static List<Equipment> BattleSets(CharacterObject c)
        {
            var result = new List<Equipment>();
            if (c == null) return result;
            try
            {
                var list = c.BattleEquipments;
                if (list != null) foreach (var e in list) if (e != null) result.Add(e);
            }
            catch { }
            if (result.Count == 0)
            {
                try { if (c.Equipment != null) result.Add(c.Equipment); } catch { }
            }
            return result;
        }

        private sealed class SkillProfile
        {
            public SkillObject Main, Move, Secondary;
            public bool HasSecondary;
        }

        /// <summary>从一套目标战斗装备读技能类型：主武器、骑术/跑动、副武器（需要时）。</summary>
        private static SkillProfile Profile(Equipment eq)
        {
            if (eq == null) return null;
            SkillObject main = null;
            for (int i = 0; i < 5; i++)
            {
                try
                {
                    var item = eq[i].Item;
                    if (item == null || item.RelevantSkill == null) continue;
                    main = item.RelevantSkill;
                    break;
                }
                catch { }
            }
            if (main == null) return null;
            SkillObject secondary = null;
            for (int i = 0; i < 5; i++)
            {
                try
                {
                    var item = eq[i].Item;
                    if (item == null || item.RelevantSkill == null || ReferenceEquals(item.RelevantSkill, main)) continue;
                    secondary = item.RelevantSkill;
                    break;
                }
                catch { }
            }
            SkillObject move;
            try { move = eq.Horse.Item != null ? DefaultSkills.Riding : DefaultSkills.Athletics; }
            catch { move = DefaultSkills.Athletics; }
            return new SkillProfile { Main = main, Move = move, Secondary = secondary, HasSecondary = secondary != null };
        }

        private static double TryGap(CharacterObject source, CharacterObject target, out string reason)
        {
            reason = null;
            var sets = BattleSets(target);
            if (sets.Count == 0) { reason = "目标兵种没有可识别的战斗装备"; return double.NaN; }
            var gaps = new List<double>();
            foreach (var eq in sets)
            {
                var p = Profile(eq);
                if (p == null) continue;
                try
                {
                    int mg = Math.Max(0, target.GetSkillValue(p.Main) - source.GetSkillValue(p.Main));
                    int vg = Math.Max(0, target.GetSkillValue(p.Move) - source.GetSkillValue(p.Move));
                    int sg = p.HasSecondary ? Math.Max(0, target.GetSkillValue(p.Secondary) - source.GetSkillValue(p.Secondary)) : 0;
                    gaps.Add(FormationRules.WeightedSkillGap(mg, vg, sg, 0.5, 0.3, 0.2, p.HasSecondary));
                }
                catch { }
            }
            if (gaps.Count == 0) { reason = "兵种技能无法读取"; return double.NaN; }
            gaps.Sort();
            int mid = gaps.Count / 2;
            return gaps.Count % 2 == 1 ? gaps[mid] : (gaps[mid - 1] + gaps[mid]) / 2.0;
        }

        private static double TrySpecialty(CharacterObject target, CharacterObject captain, out string reason)
        {
            reason = null;
            var sets = BattleSets(target);
            if (sets.Count == 0) { reason = "目标装备无法识别队长专项"; return double.NaN; }
            var scores = new List<double>();
            foreach (var eq in sets)
            {
                var p = Profile(eq);
                if (p == null) continue;
                try
                {
                    int main = captain.GetSkillValue(p.Main);
                    int move = captain.GetSkillValue(p.Move);
                    int sec = p.HasSecondary ? captain.GetSkillValue(p.Secondary) : 0;
                    scores.Add(FormationRules.SpecialtyScore(main, move, sec, 0.5, 0.3, 0.2, p.HasSecondary));
                }
                catch { }
            }
            if (scores.Count == 0) { reason = "队长技能无法读取"; return double.NaN; }
            scores.Sort();
            int mid = scores.Count / 2;
            return scores.Count % 2 == 1 ? scores[mid] : (scores[mid - 1] + scores[mid]) / 2.0;
        }

        /// <summary>
        /// 同阶转训报价：技能差→天数，加入贵族额外天数→队长统御/专项缩短；换装费另计。
        /// 技能缺失/装备无法识别/价格异常时返回 false，调用方禁止自动报价。
        /// </summary>
        public static bool TryQuote(CharacterObject source, CharacterObject target, CharacterObject captain,
            FormationTuning tuning, out int hours, out int cost, out string reason)
        {
            hours = 0; cost = 0; reason = null;
            tuning = tuning ?? new FormationTuning();
            if (source == null || target == null) { reason = "兵种缺失"; return false; }
            if (!IsValid(source) || !IsValid(target)) { reason = "仅支持王国/家族正规兵种（不含山贼、雇佣兵、商队护卫等）"; return false; }
            int st = SafeTier(source), tt = SafeTier(target);
            if (st <= 0 || tt <= 0 || st != tt) { reason = "仅同阶可自动转训"; return false; }
            if (!Reachable(target.StringId, source.StringId) && source.StringId != target.StringId)
            {
                // 同阶转训不要求来源沿升级树能到目标；这里仅拦截明显到不了目标阶的异常（阶级初检已足够）。
            }
            double gap = TryGap(source, target, out reason);
            if (double.IsNaN(gap)) return false;
            double spec = TrySpecialty(target, captain, out reason);
            if (double.IsNaN(spec)) return false;
            int daily = Math.Max(1, tuning.DailySkillGap);
            bool noble = IsNoblePremium(source.StringId, target.StringId);
            int days = FormationRules.TrainingDays((int)Math.Ceiling(gap - 1e-9), daily,
                noble ? Math.Max(0, tuning.NobleExtraDays) : 0, Math.Max(0, tuning.BaseAdaptationDays));
            int lead = 0, manage = 0;
            try { if (captain != null) { lead = captain.GetSkillValue(DefaultSkills.Leadership); manage = captain.GetSkillValue(DefaultSkills.Steward); } } catch { }
            hours = FormationRules.TrainingHours(days * 24, lead, spec, Math.Max(0, tuning.LeadershipTimeCapPercent));
            int price = RecruitPrice(target);
            if (price <= 0) { reason = "目标兵种原生招募价异常"; return false; }
            cost = FormationRules.ExchangeRate(price, tuning.BaseExchangeRatePercent, noble, tuning.NobleExtraCostPercent,
                manage, tuning.ManagementDiscountCapPercent);
            if (cost <= 0) { reason = "换装费报价异常"; return false; }
            return true;
        }
    }
}
