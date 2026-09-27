using System;
using System.Collections.Generic;
using SandBox.ViewModelCollection.Missions.NameMarker;
using TaleWorlds.MountAndBlade;

namespace MeritMod.Core
{
    /// <summary>
    /// 【老兵头顶标记的数据源】—— 由 **我们自己的层** `MeritVeteranMarkerOverlay` 驱动（**不是**原生工厂）。
    ///
    /// ⚠️⚠️ **别再往 `MissionNameMarkerFactory` 注册本类**（2026-09-25 实测踩坑）：
    ///   原生那套个体名牌层**只在城镇/村庄/酒馆/伪装等任务里被创建**，**野战与攻城里压根没有**
    ///   （`SandBoxMissionViews.cs` 的 `CreateMissionNameMarkerUIHandler` 调用点里没有 `OpenBattleMission`）
    ///   ⇒ 注册了也不会被收集，战斗里一个标记都不会有。
    ///   ⇒ 现在由 `MeritVeteranMarkerOverlay` 自己 `AddLayer` + `LoadMovie("NameMarker", vm)`，
    ///     并把本类作为**唯一 provider** 塞进 `MissionNameMarkerVM`（母本与 VM 仍然复用原生的）。
    ///
    /// 【原生侧配合（反编译实证）】
    /// · **按键**：游戏键 5 = `ShowIndicators` = **左 Alt**（`GenericGameKeyContext.cs:55`）——
    ///   原生用 `Input.IsGameKeyDown(5)`，我们的层用 `MissionScreen.SceneLayer.Input.IsGameKeyDown(5)`，同一处判据；
    /// · **创建时机**：`MissionNameMarkerVM.Tick` 只在 `IsTargetsAdded == false` 时收一遍全部 provider 的标记，
    ///   之后要重建必须有人喊脏 ⇒ 本层用**绑定表版本号**探测变化后 `SetMarkersDirty()`。
    ///
    /// ⚠️ **双加载防重**：ModuleLoader 可能把本 dll 加载两份 ⇒ 两个 provider 实例往同一个 list 里各塞一遍会**出现双标记**。
    ///   这里用"目标 VM 的类型全名是否已出现"来识别并跳过（类型全名跨程序集一致，`is` 判断则不行）。
    /// </summary>
    public class MeritVeteranMarkerProvider : MissionNameMarkerProvider
    {
        /// <summary>自己的目标 VM 类型全名（双加载防重判据；改类名要一起改）</summary>
        private const string OurTargetVMFullName = "MeritMod.Core.MeritVeteranMarkerTargetVM";

        /// <summary>变化探测节流（秒）—— 原生 marker 只在 dirty 时重建，没必要每帧比对</summary>
        private const float CheckInterval = 1f;

        private Mission _mission;
        private float _timer = CheckInterval;
        private int _lastVersion = -1;
        private int _lastCount = -1;
        private bool _loggedFirstBuild;

        protected override void OnInitialize(Mission mission)
        {
            base.OnInitialize(mission);
            _mission = mission;
            MeritDebug.Log("头衔", "[头衔] 老兵名牌数据源已就绪（标记由我们的层显示，按住 Alt 可见）");
        }

        protected override void OnDestroy(Mission mission)
        {
            base.OnDestroy(mission);
            _mission = null;
            _loggedFirstBuild = false;
        }

        protected override void OnTick(float dt)
        {
            try
            {
                _timer += dt;
                if (_timer < CheckInterval) return;
                _timer = 0f;

                bool enabled = IsMarkerVisible();   // ⭐ 也吃 MCM「显示局内标识」（关闭时看作"没标记"）
                int version = enabled ? MeritVeteranBinder.Version : -2;
                int count = enabled ? MeritVeteranBinder.Count : -2;
                if (version == _lastVersion && count == _lastCount)
                {
                    // 样式还没注入成功（例如调用时 UIContext 还没捕获到）⇒ 每秒再试一次，
                    // 一旦成功立刻重建标记（否则这批标记会一直用着退回的原生样式）
                    if (enabled && !MeritSpriteLoader.MarkerStylesReady)
                    {
                        MeritSpriteLoader.EnsureMarkerStyles();
                        if (MeritSpriteLoader.MarkerStylesReady) SetMarkersDirty();
                    }
                    return;
                }

                _lastVersion = version;
                _lastCount = count;
                SetMarkersDirty();   // 绑定表变了（有人阵亡/授衔/开关变化）⇒ 让原生重建标记列表
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("老兵名牌 provider tick 异常", ex);
            }
        }

        public override void CreateMarkers(List<MissionNameMarkerTargetBaseVM> markers)
        {
            try
            {
                if (markers == null) return;
                if (!IsMarkerVisible()) return;   // ⭐ 关掉「显示局内标识」时一个 target 都不产出

                // 双加载防重：另一个程序集实例已经把目标塞进来了
                for (int i = 0; i < markers.Count; i++)
                {
                    MissionNameMarkerTargetBaseVM m = markers[i];
                    if (m != null && m.GetType().FullName == OurTargetVMFullName) return;
                }

                // 身份层可能还没建（provider 的 CreateMarkers 常常是本场最早的一次调用）
                if (!MeritVeteranBinder.EnsureBuilt()) return;

                // 金色圆环（外框）样式：注入到原生 brush（幂等；名字用原生颜色，不注入）
                // ⚠️ 注入失败 ⇒ **退回原生已有的样式名**（图标 `character`、文字 `Friendly`），
                //    绝不传一个不存在的样式名（那会落到隐藏默认层 ⇒ 图标/文字看不见，且零报错）
                MeritSpriteLoader.EnsureMarkerStyles();
                bool stylesReady = MeritSpriteLoader.MarkerStylesReady;
                // ⚠️ 名字用**原生颜色**（维护者 2026-09-26 明确："不要金色名字，名字要正常的"）⇒ 我方绿字 `Friendly`
                const string nameType = "Friendly";

                int added = 0;
                int greenDots = 0;
                int goldDots = 0;
                List<string> sample = new List<string>();
                foreach (KeyValuePair<Agent, VeteranRecord> kv in MeritVeteranBinder.Pairs)
                {
                    Agent agent = kv.Key;
                    if (agent == null || !agent.IsActive()) continue;

                    // ⭐ 点点颜色：**有头衔＝金点**、**无头衔＝绿点**（维护者 2026-09-26 拍板）
                    bool titled = !string.IsNullOrEmpty(kv.Value.TitleKindId);
                    string iconType = stylesReady
                        ? (titled ? MeritTitleData.IconTypeVeteranTitled : MeritTitleData.IconTypeVeteran)
                        : "character";   // 样式没注入成功 ⇒ 退回原生图标（绝不传不存在的样式名）
                    if (stylesReady) { if (titled) goldDots++; else greenDots++; }

                    markers.Add(new MeritVeteranMarkerTargetVM(agent, kv.Value, iconType, nameType));
                    added++;
                    if (sample.Count < 10) sample.Add(MeritTitleService.DescribeVeteran(kv.Value));
                }

                if (!_loggedFirstBuild && added > 0)
                {
                    _loggedFirstBuild = true;
                    MeritDebug.Log("头衔", string.Format(
                        "[头衔] 已给 {0} 位老兵挂上头顶标记（绿点 {1}／金点 {2}；按住 Alt 可见）：{3}{4}",
                        added, greenDots, goldDots, string.Join("、", sample.ToArray()), sample.Count < added ? "…" : ""));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("老兵名牌 provider 建标记异常", ex);
            }
        }

        /// <summary>MCM 总开关（读不到设置时按"开"处理，行为与以往一致）</summary>
        private static bool IsSystemEnabled()
        {
            MeritMod.MeritModSettings cfg = MeritMod.MeritModSettings.Instance;
            return cfg == null || cfg.MeritTitleSystemEnabled;
        }

        /// <summary>
        /// 【是否显示局内标识】= 头衔系统总开关 **且** MCM「头衔功能 → 显示局内标识」。
        /// ⚠️ 关闭时这里直接不产出任何标记 target ⇒ 我们的层里也就没有节点可画（层本身也会被 Overlay 收起）。
        /// </summary>
        private static bool IsMarkerVisible()
        {
            MeritMod.MeritModSettings cfg = MeritMod.MeritModSettings.Instance;
            if (cfg == null) return true;
            return cfg.MeritTitleSystemEnabled && cfg.MeritTitleMarkerEnabled;
        }
    }
}
