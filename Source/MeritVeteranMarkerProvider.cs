using System;
using System.Collections.Generic;
using SandBox.ViewModelCollection.Missions.NameMarker;
using TaleWorlds.MountAndBlade;

namespace MeritMod.Core
{
    /// <summary>
    /// 【老兵头顶标记的 provider】原生扩展点：`MissionNameMarkerFactory.DefaultContext.AddProvider&lt;T&gt;()`
    ///   （由 `MeritModSubModule.OnSubModuleLoad` 注册；原生自己也这么注册 —— `SandBoxViewSubModule.cs:94`）。
    ///
    /// 【原生侧如何配合（反编译实证，勿凭猜）】
    /// · `MissionGauntletNameMarkerView.OnMissionScreenInitialize` 调 `CollectProviders()` 收集全部 provider 并 `Initialize(mission, SetMarkersDirty)`；
    /// · **按键**：同文件 `OnMissionScreenTick` 里 `Input.IsGameKeyDown(5) ? IsEnabled = true : false`
    ///   —— 游戏键 5 = `ShowIndicators` = **左 Alt**（`GenericGameKeyContext.cs:55`）⇒ 与维护者"按住 Alt 才看到"的预期天然一致；
    /// · **创建时机**：`MissionNameMarkerVM.Tick` 只在 `IsTargetsAdded == false` 时把所有 provider 的标记收进列表（合并去重），
    ///   之后要重建必须由我们调 `SetMarkersDirty()` ⇒ 本类用**版本号 + 1 秒节流**探测绑定表变化。
    ///
    /// ⚠️ **双加载防重**：ModuleLoader 可能把本 dll 加载两份（两份静态数据、两个 provider 实例）⇒ 第二个实例
    ///   往同一个 list 里再塞一遍会**出现双标记**。这里用"目标 VM 的类型全名是否已出现"来识别并跳过
    ///   （类型全名跨程序集一致，`is` 判断则不行）。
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
            MeritDebug.Log("头衔", "[头衔] 老兵名牌 provider 已初始化（按 Alt 显示）");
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

                bool enabled = IsSystemEnabled();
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
                if (!IsSystemEnabled()) return;

                // 双加载防重：另一个程序集实例已经把目标塞进来了
                for (int i = 0; i < markers.Count; i++)
                {
                    MissionNameMarkerTargetBaseVM m = markers[i];
                    if (m != null && m.GetType().FullName == OurTargetVMFullName) return;
                }

                // 身份层可能还没建（provider 的 CreateMarkers 常常是本场最早的一次调用）
                if (!MeritVeteranBinder.EnsureBuilt()) return;

                // 金色轮廓图标 / 金色名字样式：注入到原生 brush（幂等）
                // ⚠️ 注入失败 ⇒ **退回原生已有的样式名**（图标 noble、文字 Friendly），
                //    绝不传一个不存在的样式名（那会落到隐藏默认层 ⇒ 图标/文字看不见，且零报错）
                MeritSpriteLoader.EnsureMarkerStyles();
                string iconType = MeritSpriteLoader.MarkerStylesReady ? MeritTitleData.IconTypeVeteran : "noble";
                string nameType = MeritSpriteLoader.MarkerStylesReady ? MeritTitleData.NameTypeVeteran : "Friendly";

                int added = 0;
                List<string> sample = new List<string>();
                foreach (KeyValuePair<Agent, VeteranRecord> kv in MeritVeteranBinder.Pairs)
                {
                    Agent agent = kv.Key;
                    if (agent == null || !agent.IsActive()) continue;
                    markers.Add(new MeritVeteranMarkerTargetVM(agent, kv.Value, iconType, nameType));
                    added++;
                    if (sample.Count < 10) sample.Add(MeritTitleService.DescribeVeteran(kv.Value));
                }

                if (!_loggedFirstBuild && added > 0)
                {
                    _loggedFirstBuild = true;
                    MeritDebug.Log("头衔", string.Format(
                        "[头衔] 已给 {0} 位老兵挂上头顶标记（按住 Alt 查看）：{1}{2}",
                        added, string.Join("、", sample.ToArray()), sample.Count < added ? "…" : ""));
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
    }
}
