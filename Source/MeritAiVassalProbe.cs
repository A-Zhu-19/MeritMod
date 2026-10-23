using System;
using System.Collections.Generic;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;

namespace MeritMod.Core
{
    /// <summary>
    /// 【AI 附属家族现况探针】—— 纯量具，回答一个问题：**这些 AI 家族的人现在在干什么**。
    ///
    /// ⚠️ 为什么需要它：`MeritAiVassalService` 按规范 §七「**AI 侧零逻辑**」只负责**生成**，
    ///   生成之后不成长、不结算、决策全交原生 AI ⇒ 这批人**在我们眼里是黑的**：
    ///   他们有没有部队、在打谁、有没有被俘、家族还在不在，全都没有任何日志。
    ///   维护者 2026-10-23 原话：「得加点探针看看附属 ai 家族的人都在干什么，应该和监控侍从一样的探针就足够了」。
    ///
    /// 【形状照抄侍从那条探针，不另起炉灶】
    ///   侍从：`SquirePartyBrain.SetAiTrace`（决策出口写意图）+ `TraceIfChanged`（**签名变了才打一行**）
    ///   本类：没有决策出口可挂（决策是原生的）⇒ 改成**每天对全体拍一次快照**，
    ///   **每族一个签名，签名变了才整族重打**。同一条纪律：⛔ 不许每天无条件刷屏。
    ///
    /// 【门控】
    ///   ① `MeritDebug.MasterEnabled` 为假时**直接返回**（连字符串都不拼——本方法一天只跑一次，
    ///      但仍把判断放在最前面，与侍从热路径的写法保持一致）；
    ///   ② 它**不读任何 MCM 开关**：这是量具，不是功能。关掉「AI 领主生成附属家族」只停新建，
    ///      已经在册的家族照样要能看见（对齐 `MeritAiVassalService.DailyTick` 的口径）。
    ///
    /// 【判据】（怎么知道它在工作）
    ///   · 正常：`[AI附属现况]` 出现在 `Modules\MeritMod\logs\MeritMod.log`（调试级），
    ///   · **只在变化时出现**：同一天里状态没变就不该再出现（重复即回归到刷屏）；
    ///   · 一族一行头 + 每成员一行，成员行缩进四空格，便于 grep `[AI附属现况]` 后一眼读完。
    ///
    /// ⛔ 本类只读不写（不改 Tier / Gold / 关系 / 部队），**不许**在这里顺手修数据。
    /// </summary>
    internal static class MeritAiVassalProbe
    {
        /// <summary>日志标签（搜 `[AI附属现况]`）</summary>
        public const string LogTag = "AI附属现况";

        /// <summary>
        /// 每族上一次打印的签名。**签名一变就整族重打**（族内任何一人变了也算）。
        /// 键 = `Clan.StringId`。
        /// </summary>
        private static readonly Dictionary<string, string> _lastSig = new Dictionary<string, string>();

        /// <summary>单次巡检最多扫几族（防御：记录异常时不至于把日志刷爆）</summary>
        private const int MaxFamiliesPerTick = 60;

        /// <summary>
        /// 每天拍一次快照。由 `MeritCampaignBehavior.OnDailyTick()` 调，
        /// **紧跟 `MeritAiVassalService.DailyTick()` 之后**（先让生成/锚定/清理跑完，再拍）。
        /// </summary>
        public static void DailyTick()
        {
            // 门控在最前：调试日志关掉时这条路径上什么都不做
            if (!MeritDebug.MasterEnabled) return;

            try
            {
                if (Clan.PlayerClan == null) return;

                int scanned = 0;
                List<string> seen = new List<string>();

                foreach (Clan c in Clan.All)
                {
                    if (c == null || c.IsEliminated) continue;
                    if (!MeritAiVassalService.IsAiVassalClan(c)) continue;

                    if (scanned >= MaxFamiliesPerTick)
                    {
                        // 超上限要留证据，⛔ 不许静默截断
                        MeritDebug.Log(LogTag, string.Format(
                            "★截断★ 本日巡检已达上限 {0} 族，剩余未扫（家族数异常增长时查这条）", MaxFamiliesPerTick));
                        break;
                    }

                    scanned++;
                    seen.Add(c.StringId);
                    try { ProbeOne(c); }
                    catch (Exception ex)
                    {
                        MeritDebug.Log(LogTag, string.Format("家族「{0}」巡检异常: {1}", SafeName(c), ex.Message));
                    }
                }

                // 记录里已不存在 / 已不再算 AI 附属的族：清掉它的签名，
                // 否则该族哪天回来时会因为"签名没变"而被静默跳过。
                if (_lastSig.Count > 0)
                {
                    List<string> stale = new List<string>();
                    foreach (KeyValuePair<string, string> kv in _lastSig)
                    {
                        if (!seen.Contains(kv.Key)) stale.Add(kv.Key);
                    }
                    for (int i = 0; i < stale.Count; i++) _lastSig.Remove(stale[i]);
                    if (stale.Count > 0)
                    {
                        MeritDebug.Log(LogTag, string.Format(
                            "清理 {0} 条已不在册的家族签名（下次出现会重新打印一次）", stale.Count));
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritAiVassalProbe.DailyTick异常", ex);
            }
        }

        /// <summary>新战役 / 换档：清空签名缓存，让新档第一天的快照一定打得出来。</summary>
        public static void ClearRuntimeState()
        {
            try { _lastSig.Clear(); } catch { }
        }

        // ══════════════════════ 单族 ══════════════════════

        private static void ProbeOne(Clan c)
        {
            string block = BuildFamilyBlock(c, out string sig);

            if (_lastSig.TryGetValue(c.StringId, out string last) && last == sig) return;
            _lastSig[c.StringId] = sig;

            // 一行头 + 每成员一行，各自独立 Log（每行都带标签，grep 一次能读完）
            string[] lines = block.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].Length == 0) continue;
                MeritDebug.Log(LogTag, lines[i]);
            }
        }

        /// <summary>
        /// 拼出一族的多行快照，同时产出**不含时间戳的签名**（时间戳进签名会导致天天都"变了"）。
        /// 格式：
        ///   `家族「X」宗主=Y 等级=N 财富=G 成员=4(活3/死1 率队2 被俘0)`
        ///       `米占 活·率队[兵42] 行为=GoToSettlement`
        ///       `某某 活·在XX村`
        /// </summary>
        private static string BuildFamilyBlock(Clan c, out string sig)
        {
            StringBuilder sb = new StringBuilder(512);

            int total = 0, alive = 0, dead = 0, leading = 0, prisoner = 0;

            List<Hero> heroes = new List<Hero>();
            try { if (c.Heroes != null) heroes.AddRange(c.Heroes); }
            catch { }

            StringBuilder members = new StringBuilder(384);
            for (int i = 0; i < heroes.Count; i++)
            {
                Hero h = heroes[i];
                if (h == null) continue;
                total++;

                bool isDead = false;
                bool isPrisoner = false;
                try
                {
                    isDead = h.IsDead;
                    isPrisoner = h.IsPrisoner;
                }
                catch { }

                if (isDead) dead++;
                else
                {
                    alive++;
                    if (isPrisoner) prisoner++;
                    try
                    {
                        MobileParty p = h.PartyBelongedTo;
                        if (p != null && p.LeaderHero == h) leading++;
                    }
                    catch { }
                }

                members.Append('\n').Append("    ").Append(DescribeHero(h));
            }

            // 宗主名：记录里只有 SuzerainClanId，必须用 VassalClanManager.ResolveClan 换回原生 Clan
            // （⚠️ FindByClanId 收的是**家族自己的** clanId 并返回 Record，不是 Clan —— 两者别混）
            string suzerain = "?";
            try
            {
                VassalClanRecord rec = VassalClanManager.FindByClanId(c.StringId);
                if (rec != null && !string.IsNullOrEmpty(rec.SuzerainClanId))
                {
                    Clan sz = VassalClanManager.ResolveClan(rec.SuzerainClanId);
                    if (sz != null) suzerain = SafeName(sz);
                }
            }
            catch { }

            int tier = -1, gold = -1;
            try { tier = c.Tier; } catch { }
            try { gold = c.Gold; } catch { }

            sb.Append(string.Format(
                "家族「{0}」宗主={1} 等级={2} 财富={3} 成员={4}(活{5}/死{6} 率队{7} 被俘{8})",
                SafeName(c), suzerain, tier < 0 ? "?" : tier.ToString(), gold < 0 ? "?" : gold.ToString(),
                total, alive, dead, leading, prisoner));
            sb.Append(members);

            sig = sb.ToString();
            return sig;
        }

        /// <summary>一个成员压成一行：名字 + 状态 + 在哪 + 在干什么</summary>
        private static string DescribeHero(Hero h)
        {
            StringBuilder sb = new StringBuilder(96);
            sb.Append(SafeName(h));

            bool isDead = false, isPrisoner = false, isFugitive = false;
            try
            {
                isDead = h.IsDead;
                isPrisoner = h.IsPrisoner;
                isFugitive = h.IsFugitive;
            }
            catch { }

            if (isDead) sb.Append(" 死");
            else if (isPrisoner) sb.Append(" 被俘");
            else if (isFugitive) sb.Append(" 失踪");
            else sb.Append(" 活");

            MobileParty p = null;
            try { p = h.PartyBelongedTo; } catch { }

            if (p == null)
            {
                Settlement st = null;
                try { st = h.CurrentSettlement; } catch { }
                sb.Append(st != null ? "·在" + SafeName(st) : "·无队伍");
                return sb.ToString();
            }

            try
            {
                sb.Append(p.LeaderHero == h ? "·率队" : "·随队");

                int men = 0;
                try { if (p.MemberRoster != null) men = p.MemberRoster.TotalManCount; } catch { }
                sb.Append("[兵").Append(men).Append(']');

                bool inMap = false, inSiege = false;
                try { inMap = p.MapEvent != null; inSiege = p.SiegeEvent != null; } catch { }

                if (inMap) sb.Append(" 交战中");
                else if (inSiege) sb.Append(" 围城中");
                else
                {
                    string def = null;
                    try { def = p.DefaultBehavior.ToString(); } catch { }
                    if (!string.IsNullOrEmpty(def)) sb.Append(" 行为=").Append(def);

                    try
                    {
                        string shortBeh = p.ShortTermBehavior.ToString();
                        if (!string.IsNullOrEmpty(shortBeh) && shortBeh != def) sb.Append('/').Append(shortBeh);
                    }
                    catch { }
                }

                bool active = true;
                try { active = p.IsActive; } catch { }
                if (!active) sb.Append(" ★未激活★");
            }
            catch
            {
                sb.Append("·部队异常");
            }

            return sb.ToString();
        }

        // ══════════════════════ 工具 ══════════════════════

        private static string SafeName(Clan c)
        {
            try { return c != null && c.Name != null ? c.Name.ToString() : "?"; }
            catch { return "?"; }
        }

        private static string SafeName(Hero h)
        {
            try { return h != null && h.Name != null ? h.Name.ToString() : "?"; }
            catch { return "?"; }
        }

        private static string SafeName(Settlement s)
        {
            try { return s != null && s.Name != null ? s.Name.ToString() : "?"; }
            catch { return "?"; }
        }
    }
}
