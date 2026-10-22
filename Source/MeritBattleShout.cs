using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace MeritMod.Core
{
    /// <summary>
    /// 【战场喊话 / 队长鼓舞】2026-10-22（维护者：「加入一个喊话播报，队长和带职位的士兵可以进行战场喊话，
    /// 使用横幅鼓舞士兵，队长在自由指挥指令时可以按指令进行对应喊话，然后职位老兵则是按职位喊话」
    /// +「每次指令变化时顺带喊一个，然后编队每多杀几人，或者编队内有人进行了巨大战功，队长可以进行表彰式鼓励喊话」）
    ///
    /// ── 三类喊话 ──
    ///   ① **指令喊话**：编队移动指令变化时，由该编队**队长**（`Formation.Captain`）喊；
    ///   ② **职位喊话**：与上面**同一次指令变化顺带**喊一条，喊的人是该编队里**与这条指令相关**的职位老兵；
    ///   ③ **表彰喊话**：编队击杀每满 `KillStep` 人，或编队内有人拿到斩将/夺旗 ⇒ 队长夸一句。
    ///
    /// ── 🔴 崩溃教训（2026-10-22，必须遵守）──
    ///   本类第一版走 Harmony patch `OrderController.SetOrder(OrderType)`，结果**一进战斗就崩**：
    ///   `TypeInitializationException: The type initializer for 'TaleWorlds.MountAndBlade.MovementOrder' threw an exception.`
    ///   根因：`MovementOrder` 有 6 个**静态只读字段**（`MovementOrderCharge` 等，在**类型初始化**时构造），
    ///   而 Harmony 在 patch 期解析 `SetOrder` 方法体会引用到这些字段 ⇒ **提前触发该类型的静态构造**，
    ///   那时 Native 还没就绪 ⇒ 类型初始化失败（此后任何访问都抛）。历史崩溃日志 .1/.2 里零命中，确认本版引入。
    ///   ⇒ ⛔ **禁止在加载期 patch 任何会触碰 `MovementOrder` 静态字段的方法**（`OrderController` 首当其冲）。
    ///
    /// ── 现行读法（安全）──
    ///   `Formation.GetReadonlyMovementOrderReference().OrderEnum`
    ///   （`OrderController` 自己第 260 行就这么用；第一版搜 "GetMovementOrder" 漏了它，误判为"没有 getter"）。
    ///   ⚠️ 它只覆盖**移动类**指令：冲锋/跟随/撤退/前进/后退/站住；
    ///   **停射 / 自由射击 / 上马 / 下马** 读不到 —— 只能靠 patch，而 patch 会崩 ⇒ **本版放弃**
    ///   （文案池 `[喊话·停射]` 等仍保留在 `banners.txt` 里，将来有安全入口可直接启用）。
    ///
    /// ── 抗刷屏（三重闸）──
    ///   · 任意两条喊话之间至少隔 `MinGapSeconds`；
    ///   · 同一条指令 `OrderCooldownSeconds` 内不重复；
    ///   · 整场 ≤ `MaxShouts`；表彰两类各自 ≤ `MaxPraise*`。
    ///
    /// ── 纪律 ──
    ///   · 全部异常兜住（战斗热路径，喊话绝不能把战斗搞崩）；
    ///   · 文案全走 `MeritBannerLibrary`（玩家可在 `banners.txt` 的"喊话"分类里改）；
    ///   · 队长是玩家本人 ⇒ 前缀走 `LabelForPlayer`（`你「名字」`），与战功横幅同口径。
    /// </summary>
    internal static class MeritBattleShout
    {
        /// <summary>整场喊话条数上限（三类合计）</summary>
        private const int MaxShouts = 12;

        /// <summary>任意两条喊话之间的最小间隔（秒）</summary>
        private const float MinGapSeconds = 1.5f;

        /// <summary>同一条指令的冷却（秒）</summary>
        private const float OrderCooldownSeconds = 8f;

        /// <summary>编队击杀里程碑步长（每满这么多人，队长表彰一次）</summary>
        private const int KillStep = 5;

        /// <summary>表彰·击杀 每场上限</summary>
        private const int MaxPraiseKills = 5;

        /// <summary>表彰·大功 每场上限</summary>
        private const int MaxPraiseExploit = 5;

        private static int _shoutCount;
        private static float _lastAnyShoutTime = -999f;
        private static readonly Dictionary<int, float> _lastByOrder = new Dictionary<int, float>();

        /// <summary>每条编队上一次看到的移动指令（`Formation` 作键；`BeginBattle` 清空）</summary>
        private static readonly Dictionary<Formation, MovementOrder.MovementOrderEnum> _lastOrderEnum =
            new Dictionary<Formation, MovementOrder.MovementOrderEnum>();

        private static readonly Dictionary<Formation, int> _formationKills = new Dictionary<Formation, int>();
        private static int _praiseKills;
        private static int _praiseExploit;

        /// <summary>本场已喊过的职位 id（每职位只喊一次，防同一职位刷屏）</summary>
        private static readonly HashSet<string> _roleShouted = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>开一场新的：清所有计数与记录。由 `MeritMissionBehavior.OnBehaviorInitialize` 调。</summary>
        internal static void BeginBattle()
        {
            try
            {
                _shoutCount = 0;
                _lastAnyShoutTime = -999f;
                _lastByOrder.Clear();
                _lastOrderEnum.Clear();
                _formationKills.Clear();
                _praiseKills = 0;
                _praiseExploit = 0;
                _roleShouted.Clear();
            }
            catch { }
        }

        /// <summary>
        /// 每帧驱动：比对每条编队的移动指令，变化即喊话。
        /// ⚠️ 首次见到某编队时**只登记不喊**（否则一开场所有编队都会来一发）。
        /// ⚠️ `GetReadonlyMovementOrderReference()` 可能因引擎类型初始化失败而抛 ⇒ 单条编队内 try 兜住、这一帧跳过。
        /// </summary>
        internal static void Tick()
        {
            try
            {
                Mission m = Mission.Current;
                if (m == null) return;
                Team team = m.PlayerTeam;
                if (team == null) return;

                foreach (Formation f in team.FormationsIncludingEmpty)
                {
                    if (f == null || f.CountOfUnits <= 0) continue;

                    MovementOrder.MovementOrderEnum oe;
                    try
                    {
                        MovementOrder mo = f.GetReadonlyMovementOrderReference();
                        if (mo == null) continue;
                        oe = mo.OrderEnum;
                    }
                    catch { continue; }

                    MovementOrder.MovementOrderEnum prev;
                    if (!_lastOrderEnum.TryGetValue(f, out prev))
                    {
                        _lastOrderEnum[f] = oe;   // 首次只登记
                        continue;
                    }
                    if (oe == prev) continue;

                    _lastOrderEnum[f] = oe;
                    OnOrderChanged(f, oe);
                }
            }
            catch { }
        }

        private static void OnOrderChanged(Formation f, MovementOrder.MovementOrderEnum oe)
        {
            try
            {
                Mission m = Mission.Current;
                if (m == null) return;

                float now = m.CurrentTime;
                if (now - _lastAnyShoutTime < MinGapSeconds) return;

                float lastSame;
                if (_lastByOrder.TryGetValue((int)oe, out lastSame) && now - lastSame < OrderCooldownSeconds) return;

                if (_shoutCount >= MaxShouts) return;

                string tag = TagForOrder(oe);
                if (string.IsNullOrEmpty(tag)) return;

                Agent speaker = f.Captain;
                if (speaker == null) return;   // 没队长就不喊（不硬编一个人出来）

                string label = LabelFor(speaker);
                if (string.IsNullOrEmpty(label)) return;

                string body = MeritBannerLibrary.Build(tag, label, null, 0, null, false);
                if (string.IsNullOrEmpty(body)) return;

                _lastByOrder[(int)oe] = now;
                _lastAnyShoutTime = now;
                _shoutCount++;
                MeritBattleNotification.PushRaw(speaker, body, "喊话");

                // ② 顺带一条职位喊话（同一编队、与这条指令相关、且该职位本场还没喊过）
                TryRoleShout(f, oe);
            }
            catch { }
        }

        /// <summary>
        /// 职位喊话：找该编队里**与这条指令相关**的职位老兵喊一句。
        /// 优先级：先找"与指令对口"的职位；找不到对口的就退而找**任意还没喊过**的职位。
        /// 一个职位整场只喊一次（`_roleShouted`）。
        /// </summary>
        private static void TryRoleShout(Formation f, MovementOrder.MovementOrderEnum oe)
        {
            try
            {
                Mission m = Mission.Current;
                if (m == null || m.PlayerTeam == null) return;

                string preferred = PreferredRoleForOrder(oe);

                Agent fallbackAgent = null;
                string fallbackRoleId = null;

                foreach (Agent a in m.PlayerTeam.ActiveAgents)
                {
                    if (a == null || !a.IsActive() || a.Formation != f) continue;

                    VeteranRecord rec;
                    if (!MeritVeteranBinder.TryGet(a, out rec) || rec == null) continue;

                    MeritCombatRoleKind kind = MeritCombatRoleService.GetKind(rec);
                    if (kind == null || string.IsNullOrEmpty(kind.Id)) continue;
                    if (_roleShouted.Contains(kind.Id)) continue;

                    if (!string.IsNullOrEmpty(preferred) && kind.Id == preferred)
                    {
                        fallbackAgent = a;   // 对口优先，直接用
                        fallbackRoleId = kind.Id;
                        break;
                    }
                    if (fallbackAgent == null)
                    {
                        fallbackAgent = a;   // 备胎：任意未喊过的职位
                        fallbackRoleId = kind.Id;
                    }
                }

                if (fallbackAgent == null || string.IsNullOrEmpty(fallbackRoleId)) return;

                string label = LabelFor(fallbackAgent);
                if (string.IsNullOrEmpty(label)) return;

                string body = MeritBannerLibrary.Build(
                    MeritBannerLibrary.ShoutRolePrefix + fallbackRoleId, label, null, 0, null, false);
                if (string.IsNullOrEmpty(body)) return;

                _roleShouted.Add(fallbackRoleId);
                _shoutCount++;
                _lastAnyShoutTime = m.CurrentTime;
                MeritBattleNotification.PushRaw(fallbackAgent, body, "喊话");
            }
            catch { }
        }

        /// <summary>这条指令最该喊话的职位 id（没对应就返回 null ⇒ 任意未喊过的职位都可以）</summary>
        private static string PreferredRoleForOrder(MovementOrder.MovementOrderEnum oe)
        {
            switch (oe)
            {
                case MovementOrder.MovementOrderEnum.Charge:
                case MovementOrder.MovementOrderEnum.ChargeToTarget:
                case MovementOrder.MovementOrderEnum.Advance:
                    return "command";
                case MovementOrder.MovementOrderEnum.Stop:
                    return "bulwark";
                case MovementOrder.MovementOrderEnum.Follow:
                case MovementOrder.MovementOrderEnum.FollowEntity:
                    return "inspire";
                default:
                    return null;
            }
        }

        /// <summary>
        /// 移动指令 → 横幅库分类。返回 null = 这条指令不值得喊（普通移动 / 攻击实体）。
        /// ⚠️ 受限于 `MovementOrderEnum` 只覆盖移动类，**射击 / 上下马**暂不支持（见类注释的崩溃教训）。
        /// </summary>
        private static string TagForOrder(MovementOrder.MovementOrderEnum oe)
        {
            switch (oe)
            {
                case MovementOrder.MovementOrderEnum.Charge:
                case MovementOrder.MovementOrderEnum.ChargeToTarget:
                    return MeritBannerLibrary.ShoutCharge;
                case MovementOrder.MovementOrderEnum.Stop:
                    return MeritBannerLibrary.ShoutStandGround;
                case MovementOrder.MovementOrderEnum.Follow:
                case MovementOrder.MovementOrderEnum.FollowEntity:
                    return MeritBannerLibrary.ShoutFollow;
                case MovementOrder.MovementOrderEnum.Retreat:
                    return MeritBannerLibrary.ShoutRetreat;
                case MovementOrder.MovementOrderEnum.Advance:
                    return MeritBannerLibrary.ShoutAdvance;
                case MovementOrder.MovementOrderEnum.FallBack:
                    return MeritBannerLibrary.ShoutFallBack;
                default:
                    return null;
            }
        }

        /// <summary>编队击杀 +1；每满 `KillStep` 人让队长表彰一次。</summary>
        internal static void OnKill(Agent killer)
        {
            try
            {
                if (killer == null) return;
                Formation f = killer.Formation;
                if (f == null) return;

                int n;
                _formationKills.TryGetValue(f, out n);
                n++;
                _formationKills[f] = n;

                if (n % KillStep != 0) return;
                if (_praiseKills >= MaxPraiseKills) return;
                if (_shoutCount >= MaxShouts) return;

                Agent captain = f.Captain;
                if (captain == null) return;

                string label = LabelFor(captain);
                if (string.IsNullOrEmpty(label)) return;

                string body = MeritBannerLibrary.Build(
                    MeritBannerLibrary.ShoutPraiseKills, label, null, n, null, false);
                if (string.IsNullOrEmpty(body)) return;

                _praiseKills++;
                _shoutCount++;
                if (Mission.Current != null) _lastAnyShoutTime = Mission.Current.CurrentTime;
                MeritBattleNotification.PushRaw(captain, body, "喊话");
            }
            catch { }
        }

        /// <summary>编队内有人拿到斩将/夺旗 ⇒ 队长表彰一次（每场有上限）。</summary>
        internal static void OnExploit(Agent achiever)
        {
            try
            {
                if (achiever == null) return;
                if (_praiseExploit >= MaxPraiseExploit) return;
                if (_shoutCount >= MaxShouts) return;

                Formation f = achiever.Formation;
                if (f == null) return;

                Agent captain = f.Captain;
                if (captain == null) return;
                if (captain == achiever) return;   // 队长自己拿的功就别自夸了

                string label = LabelFor(captain);
                if (string.IsNullOrEmpty(label)) return;

                string body = MeritBannerLibrary.Build(
                    MeritBannerLibrary.ShoutPraiseExploit, label, null, 0, null, false);
                if (string.IsNullOrEmpty(body)) return;

                _praiseExploit++;
                _shoutCount++;
                if (Mission.Current != null) _lastAnyShoutTime = Mission.Current.CurrentTime;
                MeritBattleNotification.PushRaw(captain, body, "喊话");
            }
            catch { }
        }

        /// <summary>喊话的人话前缀：玩家本人走 `你「名字」`，其余走士兵/侍从口径。</summary>
        private static string LabelFor(Agent agent)
        {
            try
            {
                if (agent == null) return null;

                Mission m = Mission.Current;
                if (m != null && agent == m.MainAgent)
                {
                    string pname = null;
                    try
                    {
                        pname = Hero.MainHero != null && Hero.MainHero.Name != null
                            ? Hero.MainHero.Name.ToString() : null;
                    }
                    catch { }
                    return MeritBattleNotification.LabelForPlayer(pname);
                }

                if (agent.IsHero)
                {
                    string hname = null;
                    try
                    {
                        hname = agent.Character != null && agent.Character.Name != null
                            ? agent.Character.Name.ToString() : null;
                    }
                    catch { }
                    return MeritBattleNotification.LabelForHero(hname);
                }

                VeteranRecord rec = null;
                try { MeritVeteranBinder.TryGet(agent, out rec); } catch { }
                return MeritBattleNotification.LabelForSoldier(rec, agent);
            }
            catch { return null; }
        }
    }
}
