using System;
using System.Collections.Generic;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace MeritMod.Core
{
    /// <summary>
    /// 一名友军身上**最终生效**的光环加成（由 `MeritTitleAuraBehavior` 每秒重算，由 `MeritAgentStatPatches` 读取后叠加）。
    ///
    /// 【占位规则（等维护者定）】同一属性**只取最强的那一个老兵**，不叠加多名老兵 ⇒ 免得十个老兵把一队人变成超人；
    ///   数值本身在 `MergeKind` 里，全部乘 MCM 的「头衔强度倍率」。
    /// </summary>
    public sealed class MeritTitleBuff
    {
        /// <summary>移速乘算（1 = 无加成）</summary>
        public float SpeedMult = 1f;
        /// <summary>近战伤害加算</summary>
        public float MeleeDamageAdd;
        /// <summary>四部位护甲加算</summary>
        public float ArmorAdd;
        /// <summary>命中散布乘算（**小于 1 = 更准**）</summary>
        public float AccuracyMult = 1f;
        /// <summary>装填速度乘算</summary>
        public float ReloadMult = 1f;
        /// <summary>勇气加算</summary>
        public float CourageAdd;
        /// <summary>提供这条加成的老兵显示名（日志用）</summary>
        public string Source;

        /// <summary>是否等于"没有加成"（全默认值）</summary>
        public bool IsEmpty
        {
            get
            {
                return SpeedMult == 1f && MeleeDamageAdd == 0f && ArmorAdd == 0f
                       && AccuracyMult == 1f && ReloadMult == 1f && CourageAdd == 0f;
            }
        }

        /// <summary>数值是否与另一条相同（判断要不要立刻刷新该单位的属性）</summary>
        public bool SameAs(MeritTitleBuff other)
        {
            if (other == null) return false;
            return SpeedMult == other.SpeedMult
                   && MeleeDamageAdd == other.MeleeDamageAdd
                   && ArmorAdd == other.ArmorAdd
                   && AccuracyMult == other.AccuracyMult
                   && ReloadMult == other.ReloadMult
                   && CourageAdd == other.CourageAdd;
        }
    }

    /// <summary>
    /// 光环状态的**唯一容器**：行为负责算，属性补丁负责读。两边都只碰这里，避免互相持有引用。
    /// ⚠️ 每个 Mission 一份（`Clear()` 在战后/卸载时调）；键是 Agent 实例 —— 由于战斗内 Agent 不会被回收复用，
    ///   配合 `OnAgentRemoved` 摘除即可，不需要实体指针。
    /// </summary>
    public static class MeritTitleAuraState
    {
        private static Dictionary<Agent, MeritTitleBuff> _buffs = new Dictionary<Agent, MeritTitleBuff>();

        public static int Count
        {
            get { return _buffs.Count; }
        }

        public static bool HasAny
        {
            get { return _buffs.Count > 0; }
        }

        public static bool TryGet(Agent agent, out MeritTitleBuff buff)
        {
            buff = null;
            if (agent == null) return false;
            return _buffs.TryGetValue(agent, out buff);
        }

        public static void Replace(Dictionary<Agent, MeritTitleBuff> next)
        {
            _buffs = next ?? new Dictionary<Agent, MeritTitleBuff>();
        }

        public static void Remove(Agent agent)
        {
            if (agent == null) return;
            _buffs.Remove(agent);
        }

        public static void Clear()
        {
            if (_buffs.Count > 0)
            {
                MeritDebug.Log("头衔", string.Format("[头衔] 光环状态已清空（覆盖过 {0} 名友军）", _buffs.Count));
            }
            _buffs = new Dictionary<Agent, MeritTitleBuff>();
        }
    }

    /// <summary>
    /// 【头衔光环】老兵按头衔给**半径内的友军**加成。
    ///
    /// ⚠️⚠️ **两条硬约束（都是反编译实证，违反就会"buff 时有时无"或卡帧）**：
    /// 1. **绝不能每帧硬写属性**：`AgentDrivenProperties` 会在出生/上马/换装/换武器/队长变更等时机被
    ///    `SandboxAgentStatCalculateModel.UpdateAgentStats` **整体重算覆盖**（它最后是 `= bonuses.ResultNumber`），
    ///    全树**没有**周期性全量重算 ⇒ 每帧硬写的值迟早被打回。**正解**：本类只维护"谁吃到什么加成"，
    ///    真正的属性写入放在 `MeritAgentStatPatches`（Postfix `Agent.UpdateAgentStats`），每次重算后**重新叠加**。
    /// 2. **范围检索不能每帧跑**：`Mission.GetNearbyAllyAgents` 内部走 native 且**持全局锁**
    ///    （`Mission.cs:912/2332`、一次 40 个 id 循环）⇒ 这里按 **1 秒**节流，且只对"有头衔的老兵"（有上限）发起。
    ///    返回的 `MBList` 是**复用容器**（原生会 `Clear()` 它）⇒ 只在本方法内用，绝不存引用。
    ///
    /// 【成员变化要立刻生效】进入/离开光环、或加成数值变了 ⇒ 对该 Agent 调一次 `UpdateAgentStats()`
    ///   （重新跑模型 ⇒ 覆盖旧值 ⇒ 我们的 Postfix 再按新表叠加），这样撤销加成也是"重算 + 不叠加"，
    ///   **不需要我们手动回滚任何数值**。
    /// </summary>
    public sealed class MeritTitleAuraBehavior : MissionBehavior
    {
        public override MissionBehaviorType BehaviorType
        {
            get { return MissionBehaviorType.Other; }
        }

        private const float RecalcInterval = 1f;

        /// <summary>范围检索的复用容器（原生约定：调用方提供、被调方 Clear 后填充，**不要存引用**）</summary>
        private readonly MBList<Agent> _allyCache = new MBList<Agent>();

        /// <summary>上一轮"谁吃到了加成"，用于检测进入/离开</summary>
        private readonly Dictionary<Agent, MeritTitleBuff> _previous = new Dictionary<Agent, MeritTitleBuff>();

        private float _timer = RecalcInterval;   // 进场立刻算一次（省得等 1 秒）
        private int _lastLoggedAllies = -1;
        private int _lastLoggedTitled = -1;
        /// <summary>上次打光环日志的时刻（毫秒，Environment.TickCount）—— 用于降噪：最快 10 秒一行</summary>
        private int _lastAuraLogTick;

        public override void OnBehaviorInitialize()
        {
            base.OnBehaviorInitialize();
            try
            {
                // ⚠️ 属性补丁的挂载点：**绝不在模块加载期挂引擎热方法**（本项目踩过崩溃）
                // ⚠️ 光环开关关闭时就**完全不挂**这个补丁 —— 既是省开销，也是给维护者一个"分诊开关"：
                //    万一怀疑属性叠加那条路有问题，把 MCM 的「头衔光环加成」关掉再进一场战斗即可隔离
                //    （标记功能不受影响）。
                MeritMod.MeritModSettings cfg = MeritMod.MeritModSettings.Instance;
                if (cfg == null || cfg.MeritTitleAuraEnabled)
                {
                    MeritAgentStatPatches.Attach();
                }
                else
                {
                    MeritDebug.Log("头衔", "[头衔] 光环加成已关闭 ⇒ 本场不挂 Agent.UpdateAgentStats 补丁（标记照常显示）");
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("头衔光环：补丁挂载异常", ex);
            }
        }

        public override void OnMissionTick(float dt)
        {
            try
            {
                // ① 老兵头顶标记层：**每帧**驱动（Alt 判据、屏幕坐标都要跟手，不能按秒节流）
                //    ⚠️ 战斗里原生没有名牌层（`SandBoxMissionViews` 只在城镇/村庄等任务里创建它），
                //       所以这一层是我们自己建的 —— 见 `MeritVeteranMarkerOverlay` 的头注。
                try
                {
                    TaleWorlds.MountAndBlade.View.Screens.MissionScreen screen =
                        TaleWorlds.ScreenSystem.ScreenManager.TopScreen
                        as TaleWorlds.MountAndBlade.View.Screens.MissionScreen;
                    if (screen != null) MeritVeteranMarkerOverlay.Tick(screen, dt);
                    else MeritVeteranMarkerOverlay.Destroy("已不在战斗屏幕");
                }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("头衔标记层：驱动异常", ex);
                }

                // ② 老兵头顶"旗帜牌"的金边：**这才是维护者说的那个圆圈**
                //    （原生 `MissionAgentLabelView` 给每个友军造的牌子，我们只把它的边框贴图换成金框；
                //      尺寸/位置/按住 Alt 的时机全部保持原生）—— 内部按秒节流
                try
                {
                    MeritVeteranLabelPlate.Tick();
                }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("老兵金框：驱动异常", ex);
                }

                // ③ 光环：按秒重算（范围检索内部有全局锁，绝不能每帧跑）
                _timer += dt;
                if (_timer < RecalcInterval) return;
                _timer = 0f;
                Recalculate();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("头衔光环：tick 异常", ex);
            }
        }

        /// <summary>
        /// 有 Agent 被生成（含我方增援）⇒ 唤醒身份层再扫一轮。
        /// ⚠️ 必须在这里唤醒：身份层为了不每帧扫全场，连续几次没认出就会停下；
        ///   而战场上 Agent 是在 `Mission.AfterStart` **之后**才逐个生成的（实测晚约 100ms~数秒）。
        /// </summary>
        public override void OnAgentBuild(Agent agent, Banner banner)
        {
            base.OnAgentBuild(agent, banner);
            try
            {
                MeritVeteranBinder.NotifyAgentSpawned();
            }
            catch { }
            try
            {
                // 原生 `MissionAgentLabelView` 也在 OnAgentBuild 里给这个兵造牌子；
                // 两个行为的回调先后不保证 ⇒ 这里立刻试一次，没赶上就交给每秒扫描兜底
                MeritVeteranLabelPlate.TryGildOnSpawn(agent);
            }
            catch { }
        }

        public override void OnAgentRemoved(Agent affectedAgent, Agent affectorAgent, AgentState agentState, KillingBlow blow)
        {
            base.OnAgentRemoved(affectedAgent, affectorAgent, agentState, blow);
            try
            {
                MeritVeteranBinder.RemoveAgent(affectedAgent);   // 老兵阵亡 ⇒ 摘下标记
                MeritTitleAuraState.Remove(affectedAgent);
                _previous.Remove(affectedAgent);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("头衔光环：摘除阵亡单位异常", ex);
            }
        }

        public override void OnRemoveBehavior()
        {
            Cleanup("OnRemoveBehavior");
            base.OnRemoveBehavior();
        }

        public override void OnEndMissionInternal()
        {
            Cleanup("OnEndMissionInternal");
            base.OnEndMissionInternal();
        }

        /// <summary>卸补丁 + 拆标记层 + 清状态（幂等：两个生命周期回调都会调）</summary>
        private void Cleanup(string source)
        {
            try
            {
                MeritAgentStatPatches.Detach(source);
                MeritVeteranMarkerOverlay.Destroy(source);
                MeritVeteranLabelPlate.Reset(source);
                MeritTitleAuraState.Clear();
                _previous.Clear();
                MeritVeteranBinder.Clear();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("头衔光环：清理异常", ex);
            }
        }

        /// <summary>每秒重算一次"谁吃到什么加成"；成员或数值变化时立刻刷新受影响单位的属性</summary>
        private void Recalculate()
        {
            Dictionary<Agent, MeritTitleBuff> next = new Dictionary<Agent, MeritTitleBuff>();
            List<string> detailLines = new List<string>();   // 日志用：每位带衔老兵一句人话
            int titled = 0;
            float radius = 5f;                               // 方法级：日志段也要用（try 里赋值）

            try
            {
                // 身份层可能还没建（首个 tick 常常早于任何标记请求）
                MeritVeteranBinder.EnsureBuilt();

                MeritMod.MeritModSettings cfg = MeritMod.MeritModSettings.Instance;
                bool auraOn = cfg == null || cfg.MeritTitleAuraEnabled;
                float scale = cfg != null ? cfg.MeritTitlePowerScale / 100f : 1f;
                if (cfg != null && cfg.MeritTitleAuraRadius > 0f) radius = cfg.MeritTitleAuraRadius;

                Mission mission = Mission.Current;
                if (auraOn && scale > 0f && mission != null)
                {
                    foreach (KeyValuePair<Agent, VeteranRecord> kv in MeritVeteranBinder.Pairs)
                    {
                        Agent veteran = kv.Key;
                        VeteranRecord rec = kv.Value;
                        if (veteran == null || !veteran.IsActive() || rec == null) continue;

                        MeritTitleKind kind = MeritTitleData.Find(rec.TitleKindId);
                        if (kind == null) continue;      // 未授衔的老兵只挂标记、不给光环
                        titled++;

                        Team team = veteran.Team;
                        if (team == null) continue;

                        MBList<Agent> allies;
                        try
                        {
                            allies = mission.GetNearbyAllyAgents(veteran.Position.AsVec2, radius, team, _allyCache);
                        }
                        catch (Exception ex)
                        {
                            MeritModSubModule.LogError("头衔光环：范围检索异常", ex);
                            continue;
                        }
                        if (allies == null) continue;

                        int covered = 0;
                        for (int i = 0; i < allies.Count; i++)
                        {
                            Agent ally = allies[i];
                            if (ally == null || !ally.IsActive() || !ally.IsHuman) continue;

                            MeritTitleBuff buff;
                            if (!next.TryGetValue(ally, out buff))
                            {
                                buff = new MeritTitleBuff();
                                next[ally] = buff;
                            }
                            MergeKind(buff, kind, scale, rec);
                            covered++;
                        }

                        if (covered > 0 && detailLines.Count < 12)
                        {
                            detailLines.Add(string.Format("{0} 笼罩 {1} 人（{2}）",
                                MeritTitleService.DescribeVeteran(rec), covered, DescribeEffect(kind, scale)));
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("头衔光环：重算异常", ex);
            }

            // ① 先换表（补丁读的就是它），② 再挑出"进入 / 离开 / 数值变了"的单位强制刷新属性
            MeritTitleAuraState.Replace(next);
            try
            {
                foreach (KeyValuePair<Agent, MeritTitleBuff> kv in _previous)
                {
                    Agent a = kv.Key;
                    if (a == null || !a.IsActive()) continue;
                    MeritTitleBuff now;
                    bool stillIn = next.TryGetValue(a, out now);
                    if (!stillIn || !now.SameAs(kv.Value)) Refresh(a);
                }
                foreach (KeyValuePair<Agent, MeritTitleBuff> kv in next)
                {
                    Agent a = kv.Key;
                    if (a == null || !a.IsActive()) continue;
                    if (!_previous.ContainsKey(a)) Refresh(a);
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("头衔光环：刷新属性异常", ex);
            }

            _previous.Clear();
            foreach (KeyValuePair<Agent, MeritTitleBuff> kv in next) _previous[kv.Key] = kv.Value;

            // ⚠️ 日志降噪（2026-09-26 维护者反馈"每秒刷一行太吵"）：覆盖人数每帧都在抖（20→21→20…），
            //    所以**只在"带衔老兵数变化"或"距上次 ≥10 秒"时**打一行，其余静默
            bool titledChanged = titled != _lastLoggedTitled;
            int nowTick = Environment.TickCount;
            if (titledChanged || (nowTick - _lastAuraLogTick) >= 10000)
            {
                _lastLoggedTitled = titled;
                _lastLoggedAllies = next.Count;
                _lastAuraLogTick = nowTick;

                if (titled <= 0)
                {
                    MeritDebug.Log("头衔", "[头衔] 光环：本场没有带衔老兵，未加成任何人");
                }
                else if (next.Count <= 0)
                {
                    MeritDebug.Log("头衔", string.Format("[头衔] 光环：带衔老兵 {0} 位，但身边（半径 {1:F1}）暂时没有友军", titled, radius));
                }
                else
                {
                    MeritDebug.Log("头衔", string.Format("[头衔] 光环生效：带衔老兵 {0} 位 ⇒ 覆盖友军 {1} 人（半径 {2:F1}、强度 {3}%）｜{4}",
                        titled, next.Count, radius,
                        MeritMod.MeritModSettings.Instance != null ? MeritMod.MeritModSettings.Instance.MeritTitlePowerScale : 100,
                        string.Join("；", detailLines.ToArray())));
                }
            }
        }

        /// <summary>把该头衔的效果拼成人话（与 `MergeKind` 的数值一一对应，改数值记得一起改）</summary>
        private static string DescribeEffect(MeritTitleKind kind, float scale)
        {
            if (kind == MeritTitleData.Command) return string.Format("移速 +{0:F0}%", 5f * scale);
            if (kind == MeritTitleData.Vanguard) return string.Format("近战伤害 +{0:F2}", 0.10f * scale);
            if (kind == MeritTitleData.Bulwark) return string.Format("护甲 +{0:F0}", 5f * scale);
            if (kind == MeritTitleData.Marksman) return string.Format("散布 -{0:F0}%、装填 +{1:F0}%", 10f * scale, 10f * scale);
            if (kind == MeritTitleData.Inspire) return string.Format("勇气 +{0:F0}", 5f * scale);
            return "效果未知";
        }

        /// <summary>
        /// 【占位数值，等维护者定】把某个种类的加成并进目标单位的 buff（同一属性只取最强的一个老兵）。
        /// 改数值只需要改这里；`scale` = MCM「头衔强度倍率」。
        /// </summary>
        private static void MergeKind(MeritTitleBuff buff, MeritTitleKind kind, float scale, VeteranRecord source)
        {
            string who = source != null ? (!string.IsNullOrEmpty(source.DisplayName) ? source.DisplayName : source.TroopId) : "?";

            if (kind == MeritTitleData.Command)              // 统帅：移速 +5%
            {
                float v = 1f + 0.05f * scale;
                if (v > buff.SpeedMult) { buff.SpeedMult = v; buff.Source = who; }
            }
            else if (kind == MeritTitleData.Vanguard)        // 先锋：近战伤害 +0.10
            {
                float v = 0.10f * scale;
                if (v > buff.MeleeDamageAdd) { buff.MeleeDamageAdd = v; buff.Source = who; }
            }
            else if (kind == MeritTitleData.Bulwark)         // 铁壁：四部位护甲 +5
            {
                float v = 5f * scale;
                if (v > buff.ArmorAdd) { buff.ArmorAdd = v; buff.Source = who; }
            }
            else if (kind == MeritTitleData.Marksman)        // 神射：散布 ×0.9、装填 ×1.1
            {
                float acc = 1f - 0.10f * scale;
                if (acc < 0.10f) acc = 0.10f;
                if (acc < buff.AccuracyMult) { buff.AccuracyMult = acc; buff.Source = who; }
                float rel = 1f + 0.10f * scale;
                if (rel > buff.ReloadMult) { buff.ReloadMult = rel; buff.Source = who; }
            }
            else if (kind == MeritTitleData.Inspire)         // 鼓舞：勇气 +5
            {
                float v = 5f * scale;
                if (v > buff.CourageAdd) { buff.CourageAdd = v; buff.Source = who; }
            }
        }

        /// <summary>
        /// 让一个单位立刻按当前表重算属性：`UpdateAgentStats()` 会重跑 stat 模型（把原生值算回原样），
        /// 我们的 Postfix 再按新表叠加 ⇒ **加成与撤销走同一条路**，不需要手动回滚。
        /// </summary>
        private static void Refresh(Agent agent)
        {
            try
            {
                if (agent == null || !agent.IsActive()) return;
                agent.UpdateAgentStats();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("头衔光环：单兵属性刷新异常", ex);
            }
        }
    }
}
