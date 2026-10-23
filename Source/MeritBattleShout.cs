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
    /// ── 喊话的三种场合（2026-10-23 重划）──
    ///   ① **指令喊话**：编队移动指令变化时，由该编队**队长**（`Formation.Captain`）喊；
    ///   ② **职位喊话**：与①**同一次指令变化顺带**喊一条 —— 该编队里**与这条指令相关**的职位老兵；
    ///      没有带衔老兵时退一级，让任意有档案的老兵用 `喊话·通用` 喊（见下方「发声源」）；
    ///   ③ **战功表彰**：**只在斩将 / 夺旗之后**让队长补一句，而且那句必须带**被夸人的名字**（`{target}`）。
    ///      ⚠️ 2026-10-23 维护者：「夸奖会话缺少对象的名字，听起来就像是自言自语一样，这能对吗。
    ///         其实夸奖对话好像也不该这么频繁，修改为接在巨大战功之后，队长多一句夸奖就好。」
    ///      ⇒ **删掉了"编队击杀每满 N 人夸一次"整条**（原 `OnKill` / `KillStep` / `MaxPraiseKills`）——
    ///        它既是刷屏主因（实测一场 5 条全是同一个骑射队长），又只有说话人没有对象。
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
    /// ── 抗刷屏（四重闸）──
    ///   · 任意两条喊话之间至少隔 `MinGapSeconds`；
    ///   · 同一条指令 `OrderCooldownSeconds` 内不重复（**按编队各记各的**，2026-10-23 改）；
    ///   · 整场 ≤ `MaxShouts`；战功表彰 ≤ `MaxPraiseExploit`；兜底喊话 ≤ `MaxPlainShouts`；
    ///   · 横幅显示端还有一道**抢占**（新消息顶掉旧消息，见 `MeritBattleNotification` 类注释）。
    ///
    /// ── 🔴 发声源（2026-10-23 维护者：「基本上全是队长在喊」，日志实证后改）──
    ///   实测 2026-10-23 15:09—15:11 那场：5 条横幅**全部**来自「可汗骑射队长 米占」，
    ///   玩家自己的步兵队队长一条都没喊成，职位喊话 0 条（日志原文：`本场没有带衔老兵，未加成任何人`）。
    ///   ⇒ 三处改动：
    ///     ① 同指令冷却从**全局**改成**按编队**（原先甲队喊过，乙队 8 秒内就被闸掉）；
    ///     ② 职位喊话在"没有带衔老兵"时**退一级**：让该编队任意一个尚有档案的老兵用 `喊话·通用` 说一句；
    ///     ③ 没有队长的编队**不再直接跳过**（以前 `Captain == null` 就 return，整队哑巴）。
    ///   ⚠️ 挑人时一律**排除队长本人**，避免同一人同一秒喊两条（队长的话由指令喊话负责）。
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

        /// <summary>
        /// 战功表彰（斩将 / 夺旗之后补的那一句）每场上限。
        /// ⚠️ 2026-10-23 维护者：「夸奖对话好像也不该这么频繁，修改为接在巨大战功之后，队长多一句夸奖就好」
        ///    ⇒ 原 5 → 3；同时**整条删掉"按人头表彰"**（原 `KillStep` / `MaxPraiseKills` / `OnKill` 已移除）。
        /// </summary>
        private const int MaxPraiseExploit = 3;

        /// <summary>
        /// 兜底喊话（没有带衔老兵时的普通老兵）每场上限（2026-10-23 新增）。
        /// ⚠️ 为什么单开一道闸：兜底是"任意老兵都能喊"，不封顶的话 12 条名额会被普通兵占满，
        ///    反而把队长/职位的正经喊话挤掉。3 条足够体现"这队还有别人在说话"。
        /// </summary>
        private const int MaxPlainShouts = 3;

        private static int _shoutCount;
        private static float _lastAnyShoutTime = -999f;

        /// <summary>
        /// 同一指令的冷却 —— **按编队**记（2026-10-23 改）。
        /// 原先是一条全局表（`Dictionary&lt;int, float&gt;`）⇒ 甲编队冲锋喊过之后，乙编队 8 秒内也冲锋就被闸掉；
        /// 实测 2026-10-23 那场 5 条横幅**全是同一个骑射队长**（玩家步兵队队长一条都没喊成）。
        /// 改成按编队后各队互不遮挡（冷却时长 `OrderCooldownSeconds` 不变）。
        /// </summary>
        private static readonly Dictionary<Formation, Dictionary<int, float>> _lastByOrderByFormation =
            new Dictionary<Formation, Dictionary<int, float>>();

        /// <summary>
        /// 兜底喊话用过的**普通老兵**（2026-10-23 新增）。同一人整场只喊一次，
        /// 与 `_roleShouted`（按职位 id）分开记 —— 一个是有衔的、一个是没衔的。
        /// ⚠️ 用 `VeteranRecord` 当键而不是 `Agent`：Agent 会随编队重组换实例，档案才是稳定身份。
        /// </summary>
        private static readonly HashSet<VeteranRecord> _plainShouted = new HashSet<VeteranRecord>();

        /// <summary>本场兜底喊话已用条数（上限 `MaxPlainShouts`）</summary>
        private static int _plainShoutCount;

        /// <summary>每条编队上一次看到的移动指令（`Formation` 作键；`BeginBattle` 清空）</summary>
        private static readonly Dictionary<Formation, MovementOrder.MovementOrderEnum> _lastOrderEnum =
            new Dictionary<Formation, MovementOrder.MovementOrderEnum>();

        /// <summary>
        /// 战功表彰已用条数（斩将/夺旗后的那句）。
        /// ⚠️ 2026-10-23 起**不再有"按编队人头"的计数**（`_formationKills`/`_praiseKills` 已随 `OnKill` 一起移除）。
        /// </summary>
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
                _lastByOrderByFormation.Clear();
                _lastOrderEnum.Clear();
                _praiseExploit = 0;
                _roleShouted.Clear();
                _plainShouted.Clear();
                _plainShoutCount = 0;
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

                // 同一指令的冷却**按编队**记（2026-10-23 改，理由见 `_lastByOrderByFormation` 注释）
                Dictionary<int, float> byOrder;
                if (!_lastByOrderByFormation.TryGetValue(f, out byOrder) || byOrder == null)
                {
                    byOrder = new Dictionary<int, float>();
                    _lastByOrderByFormation[f] = byOrder;
                }
                float lastSame;
                if (byOrder.TryGetValue((int)oe, out lastSame) && now - lastSame < OrderCooldownSeconds) return;

                if (_shoutCount >= MaxShouts) return;

                string tag = TagForOrder(oe);
                if (string.IsNullOrEmpty(tag)) return;   // 这条指令不值得喊（普通移动 / 攻击实体）

                // ① 指令喊话：队长本人喊。
                //    ⚠️ 2026-10-23：没队长**不再直接 return** —— 原生允许编队没有 Captain，
                //      直接返回会让"没有队长的编队"整场没人说话。现在照旧往下走职位/兜底喊话。
                Agent speaker = f.Captain;
                if (speaker != null)
                {
                    string label = LabelFor(speaker);
                    string body = string.IsNullOrEmpty(label)
                        ? null : MeritBannerLibrary.Build(tag, label, null, 0, null, false);
                    if (!string.IsNullOrEmpty(body))
                    {
                        byOrder[(int)oe] = now;
                        _lastAnyShoutTime = now;
                        _shoutCount++;
                        MeritBattleNotification.PushRaw(speaker, body, "喊话");
                    }
                }

                // ② 顺带一条职位喊话（同一编队、与这条指令相关、且该职位/该人本场还没喊过）
                TryRoleShout(f, oe);
            }
            catch { }
        }

        /// <summary>
        /// 职位喊话：找该编队里**与这条指令相关**的职位老兵喊一句。
        /// 优先级：① 与指令**对口**的带衔老兵 → ② 任意还没喊过的带衔老兵 →
        /// **③ 一个带衔老兵都没有时再退一级**：让该编队里任意一个尚有档案的老兵用 `喊话·通用` 说一句。
        ///
        /// ⚠️ 第 ③ 级是 2026-10-23 新加的。实测那一场日志明写
        ///    `[职位] 光环：本场没有带衔老兵，未加成任何人` ⇒ 职位喊话**整条链空转**，
        ///    全场只剩一个骑射队长在喊 —— 这正是维护者说的"基本上全是队长在喊"。
        ///
        /// ⚠️ 一律**排除队长本人**：队长的话由 `OnOrderChanged` 的指令喊话负责，
        ///    不排除就会出现"同一个队长同一秒喊两条"。
        /// ⚠️ 名额：每个职位整场一次（`_roleShouted`）、每个兜底老兵整场一次（`_plainShouted`），
        ///    另外兜底喊话另有 `MaxPlainShouts` 总量闸，防止 12 条名额全被普通老兵占满。
        /// </summary>
        private static void TryRoleShout(Formation f, MovementOrder.MovementOrderEnum oe)
        {
            try
            {
                Mission m = Mission.Current;
                if (m == null || m.PlayerTeam == null) return;
                if (_shoutCount >= MaxShouts) return;

                float now = m.CurrentTime;
                if (now - _lastAnyShoutTime < MinGapSeconds) return;   // 与队长喊话共用同一道最小间隔闸

                Agent captain = f.Captain;
                string preferred = PreferredRoleForOrder(oe);

                Agent roleAgent = null;
                string roleId = null;
                Agent plainAgent = null;
                VeteranRecord plainRec = null;

                foreach (Agent a in m.PlayerTeam.ActiveAgents)
                {
                    if (a == null || !a.IsActive() || a.Formation != f) continue;
                    if (a == captain) continue;   // 队长不重复喊

                    VeteranRecord rec;
                    if (!MeritVeteranBinder.TryGet(a, out rec) || rec == null) continue;

                    // ①/② 带衔老兵（职位本场还没喊过）
                    MeritCombatRoleKind kind = null;
                    try { kind = MeritCombatRoleService.GetKind(rec); } catch { kind = null; }
                    if (kind != null && !string.IsNullOrEmpty(kind.Id) && !_roleShouted.Contains(kind.Id))
                    {
                        if (!string.IsNullOrEmpty(preferred) && kind.Id == preferred)
                        {
                            roleAgent = a;   // 对口优先，直接定
                            roleId = kind.Id;
                            break;
                        }
                        if (roleAgent == null)
                        {
                            roleAgent = a;   // 备胎：任意未喊过的职位
                            roleId = kind.Id;
                        }
                        continue;            // 带衔的不再当兜底候选
                    }

                    // ③ 兜底候选：没职位、或该职位本场已喊过
                    if (plainAgent == null && !_plainShouted.Contains(rec))
                    {
                        plainAgent = a;
                        plainRec = rec;
                    }
                }

                bool useRole = roleAgent != null && !string.IsNullOrEmpty(roleId);
                Agent agent;
                string tag;
                if (useRole)
                {
                    agent = roleAgent;
                    tag = MeritBannerLibrary.ShoutRolePrefix + roleId;
                }
                else if (plainAgent != null && _plainShoutCount < MaxPlainShouts)
                {
                    agent = plainAgent;
                    tag = MeritBannerLibrary.ShoutGeneric;
                }
                else
                {
                    return;   // 这条编队这场已经无人可喊
                }

                string label = LabelFor(agent);
                if (string.IsNullOrEmpty(label)) return;

                string body = MeritBannerLibrary.Build(tag, label, null, 0, null, false);
                if (string.IsNullOrEmpty(body)) return;

                if (useRole)
                {
                    _roleShouted.Add(roleId);
                }
                else if (plainRec != null)
                {
                    _plainShouted.Add(plainRec);
                    _plainShoutCount++;
                }

                _shoutCount++;
                _lastAnyShoutTime = m.CurrentTime;
                MeritBattleNotification.PushRaw(agent, body, "喊话");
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

        /// <summary>
        /// 编队内有人拿到斩将 / 夺旗 ⇒ 队长（或队里老兵）补一句夸奖（每场上限 `MaxPraiseExploit`）。
        ///
        /// ⚠️ 2026-10-23 维护者：「夸奖会话缺少对象的名字，听起来就像是自言自语一样，这能对吗。
        ///    其实夸奖对话好像也不该这么频繁，修改为接在巨大战功之后，队长多一句夸奖就好。」
        ///    ⇒ 两条改动：
        ///      ① **删掉"编队每满 N 人夸一次"**（原 `OnKill` + `KillStep` + `MaxPraiseKills`）——
        ///         那是最主要的刷屏源：实测一场 5 条横幅**全是同一个骑射队长的表彰**；
        ///      ② 夸奖**必须带被夸的人**：新占位符 `{target}` = 立功者，`{name}` 仍是说话人。
        ///         改前 `{name}` 只有说话人 ⇒ 队长对着空气喊"干得漂亮"，听着像自言自语。
        ///
        /// ⚠️ **队长本人就是立功者时不能自夸**（玩家亲手斩将时最常见）⇒ 改由**队里老兵**喊，
        ///    见 `TryExploitPraiseFromCompanion`（维护者 2026-10-23 选「让队里老兵喊」）。
        /// ⚠️ 范围仍是**只有斩将 / 夺旗**（维护者 2026-10-23 选「只算斩将 + 夺旗」）：
        ///    陷阵/先登有自家横幅，不再额外加分队长夸奖。
        /// </summary>
        internal static void OnExploit(Agent achiever)
        {
            try
            {
                if (achiever == null) return;
                if (_praiseExploit >= MaxPraiseExploit) return;
                if (_shoutCount >= MaxShouts) return;

                Formation f = achiever.Formation;
                if (f == null) return;

                // 被夸的人（文案里的 {target}）—— 拿不到就整条不喊，宁可不夸也不能再"自言自语"
                string target = LabelFor(achiever);
                if (string.IsNullOrEmpty(target)) return;

                Agent captain = f.Captain;

                // 没有队长 / 队长就是立功者 ⇒ 不能自夸，交给队里老兵
                if (captain == null || captain == achiever)
                {
                    TryExploitPraiseFromCompanion(f, achiever, target);
                    return;
                }

                string label = LabelFor(captain);
                if (string.IsNullOrEmpty(label))
                {
                    TryExploitPraiseFromCompanion(f, achiever, target);
                    return;
                }

                string body = MeritBannerLibrary.Build(
                    MeritBannerLibrary.ShoutPraiseExploit, label, null, 0, null, false, target);
                if (string.IsNullOrEmpty(body)) return;

                _praiseExploit++;
                _shoutCount++;
                if (Mission.Current != null) _lastAnyShoutTime = Mission.Current.CurrentTime;
                // ⚠️ 用 `PriorityPraise` 而不是普通喊话优先级：斩将横幅此刻正在槽里显示，
                //    按普通喊话走会被"让位规则"直接丢掉 ⇒ 这句夸奖永远弹不出来（2026-10-23 踩到并修掉）。
                MeritBattleNotification.PushRaw(captain, body, "战功表彰", MeritBattleNotification.PriorityPraise);
            }
            catch { }
        }

        /// <summary>
        /// 队长自己就是立功者时的替代方案：让**同编队里另一个有档案的老兵**来夸（2026-10-23 新增）。
        /// ⚠️ 排除立功者本人（不自夸）与队长本人；仍然消耗一次 `MaxPraiseExploit` 名额。
        /// ⚠️ 玩家自己就是队长、亲手斩将时走的就是这条路 —— 否则玩家永远听不到这句夸奖。
        /// </summary>
        private static void TryExploitPraiseFromCompanion(Formation f, Agent achiever, string targetLabel)
        {
            try
            {
                if (string.IsNullOrEmpty(targetLabel)) return;
                Mission m = Mission.Current;
                if (m == null || m.PlayerTeam == null) return;

                Agent pick = null;
                foreach (Agent a in m.PlayerTeam.ActiveAgents)
                {
                    if (a == null || !a.IsActive() || a.Formation != f) continue;
                    if (a == achiever) continue;
                    if (a == f.Captain) continue;

                    VeteranRecord rec;
                    if (!MeritVeteranBinder.TryGet(a, out rec) || rec == null) continue;
                    pick = a;
                    break;
                }
                if (pick == null) return;

                string label = LabelFor(pick);
                if (string.IsNullOrEmpty(label)) return;

                string body = MeritBannerLibrary.Build(
                    MeritBannerLibrary.ShoutPraiseExploit, label, null, 0, null, false, targetLabel);
                if (string.IsNullOrEmpty(body)) return;

                _praiseExploit++;
                _shoutCount++;
                _lastAnyShoutTime = m.CurrentTime;
                MeritBattleNotification.PushRaw(pick, body, "战功表彰", MeritBattleNotification.PriorityPraise);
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
