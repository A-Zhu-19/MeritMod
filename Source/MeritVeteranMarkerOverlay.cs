using System;
using System.Collections.Generic;
using SandBox.ViewModelCollection.Missions.NameMarker;
using TaleWorlds.Engine.GauntletUI;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.View.Screens;

namespace MeritMod.Core
{
    /// <summary>
    /// 【老兵头顶标记层】—— **我们自己建的 Gauntlet 层**，复用原生名牌的 VM 与 prefab。
    ///
    /// ⚠️⚠️ **为什么必须自建层（2026-09-25 实测，勿回退）**：
    ///   原生的"个体名牌"系统（`MissionGauntletNameMarkerView`）**只在特定场景被创建** ——
    ///   `SandBoxMissionViews.cs` 里 `CreateMissionNameMarkerUIHandler` 只出现在
    ///   **城镇中心 / 酒馆 / 劫狱 / 村庄 / 退隐 / 城镇商人 / 藏身处伏击 / 跟踪 / 伪装** 这几种任务里，
    ///   而 **`OpenBattleMission`、攻城系、藏身处战斗全都没有它** ⇒ **野战中那一层压根不存在**，
    ///   往 `MissionNameMarkerFactory` 注册 provider 也不会被收集（实测日志里连 provider 的初始化都没有）。
    ///   ⇒ 战斗里要显示"某个兵头顶的东西"，**只能自己造一层**。
    ///
    /// 【复用而非重写】虽然层是自己的，但**原生名牌的那套仍然照用**：
    ///   · 母本 `NameMarker`（Native 模块，`GUI\Prefabs\Mission\NameMarker.xml`）直接 `LoadMovie("NameMarker", vm)`；
    ///   · VM 用原生 `MissionNameMarkerVM`（我们塞进**唯一一个** provider —— 就是本项目的 `MeritVeteranMarkerProvider`）；
    ///   · 图标/名字颜色走我们在 `MeritSpriteLoader` 里注入到 `NameMarker.VisualBrush` / `TextBrush` 的金色样式。
    ///   ⇒ 定位（`GetEyeGlobalPosition + 0.35`）、远近淡出、距离数字这些都不用我们操心。
    ///
    /// 【显示时机】与原生死死对齐：**按住 Alt**（游戏键 5 = `ShowIndicators`）才显示 —— 判据取
    ///   `MissionScreen.SceneLayer.Input.IsGameKeyDown(5)`（原生 `MissionGauntletNameMarkerView` 用的就是它）。
    ///   ⚠️ 中间试过"常显"，维护者否掉了（"为什么现在变成头顶一个常显示的金色圆？"）⇒ **不要再改成常显**。
    ///
    /// 【预算】层只在"本场认出过至少一位老兵"时才创建；没老兵 ⇒ 一层都不建，零开销。
    /// </summary>
    public static class MeritVeteranMarkerOverlay
    {
        private const string LayerName = "MeritVeteranMarkerLayer";

        /// <summary>原生名牌母本名（`Native\GUI\Prefabs\Mission\NameMarker.xml`）</summary>
        private const string MovieName = "NameMarker";

        private static GauntletLayer _layer;
        private static MissionNameMarkerVM _vm;
        private static readonly List<MissionNameMarkerProvider> _providers = new List<MissionNameMarkerProvider>();
        private static Mission _mission;
        private static MissionScreen _screen;
        private static int _lastVersion = -1;
        private static int _lastCount = -1;
        private static bool _loggedCreate;

        public static bool IsActive
        {
            get { return _layer != null; }
        }

        /// <summary>每帧调用（由 `MeritTitleAuraBehavior.OnMissionTick` 驱动）</summary>
        public static void Tick(MissionScreen screen, float dt)
        {
            try
            {
                if (screen == null) return;

                if (!IsMarkerVisible())
                {
                    // ⚠️ 两个开关用不同的收起原因，日志里才分得清是关的哪一个
                    Destroy(IsSystemEnabled() ? "局内标识开关关闭" : "头衔系统开关关闭");
                    return;
                }

                // 屏幕换了（比如从战斗退回大地图）⇒ 拆掉重建
                if (_layer != null && _screen != screen)
                {
                    Destroy("战斗屏幕已切换");
                }

                if (_layer == null)
                {
                    if (!MeritVeteranBinder.EnsureBuilt()) return;   // 还没认出老兵 ⇒ 这一帧不建层
                    Create(screen);
                    if (_layer == null) return;
                }

                // ① **显示时机 = 按住 Alt**（维护者 2026-09-26 第三轮拍板："按 alt 就显示"）
                //    —— 判据与原生 `MissionGauntletNameMarkerView` 完全一致：
                //    `MissionScreen.SceneLayer.Input.IsGameKeyDown(5)`（游戏键 5 = `ShowIndicators` = 左 Alt）。
                //    ⚠️ 中间试过两版都被维护者否掉：① 只在 Alt 时显示（第一版，维护者以为"什么都没显示"）
                //    ② 常显（第二版，维护者否："为什么现在变成头顶一个常显示的金色圆？"）。
                //    **结论就是原生那套**：默认看不见，按住 Alt 才出现，松开消失。
                bool alt = screen.SceneLayer != null && screen.SceneLayer.Input != null
                           && screen.SceneLayer.Input.IsGameKeyDown(5);
                _vm.IsEnabled = alt;

                // ② 绑定表变了（认出新老兵 / 有人阵亡 / 授衔改过）⇒ 让原生的 VM 重建标记列表
                int version = MeritVeteranBinder.Version;
                int count = MeritVeteranBinder.Count;
                if (version != _lastVersion || count != _lastCount)
                {
                    _lastVersion = version;
                    _lastCount = count;
                    _vm.SetTargetsDirty();
                }

                // ③ 金色样式：还没注入就再试一次（幂等、命中即返回）；**刚注入成功时重建标记**，
                //    否则这一批标记会一直用着退回的原生样式（图标不是金边）
                if (!MeritSpriteLoader.MarkerStylesReady)
                {
                    MeritSpriteLoader.EnsureMarkerStyles();
                    if (MeritSpriteLoader.MarkerStylesReady) _vm.SetTargetsDirty();
                }

                // ④ 原生 VM 自己的每帧逻辑（更新屏幕坐标 / 淡出）
                _vm.Tick(dt);

                // ⑤ ⚠️ 补一个原生 VM 的坑：重建后新加入的 target 默认 `IsEnabled == false`，
                //    而 `IsEnabled` 只在**状态发生变化**时才向下传播（`UpdateTargetStates`）
                //    ⇒ 如果不补这一步，"标记刚重建完、Alt 一直按着"时新标记是不显示的
                //      （要松开再按一次才出来）。所以这里按当前 Alt 状态把没启用的补齐。
                if (alt && _vm.Targets != null)
                {
                    for (int i = 0; i < _vm.Targets.Count; i++)
                    {
                        MissionNameMarkerTargetBaseVM t = _vm.Targets[i];
                        if (t != null && !t.IsEnabled) t.SetEnabledState(true);
                    }
                }
            }
            catch (Exception ex)
            {
                // ⚠️⚠️ **自愈保险（2026-09-25 崩溃后加）**：标记层的异常大多来自"我们往原生 brush 里注入的样式"
                //    （原生名牌面板每次设 `NameType` 都会 `Brush.Clone()` → 逐样式读写属性）。
                //    一旦这里出错，就**立刻撤回注入的样式并收起这一层**，下一帧会用原生样式重建 ——
                //    宁可"没有金边"，也绝不带着半坏的 UI 状态继续跑（实测那条路会 0xC0000005 崩游戏）。
                MeritModSubModule.LogError("老兵标记层：tick 异常（已自愈：撤回样式并收起本层）", ex);
                try { MeritSpriteLoader.InvalidateMarkerStyles("标记层 tick 异常"); } catch { }
                Destroy("tick 异常自愈");
            }
        }

        /// <summary>拆层（幂等；战斗结束 / 开关关闭 / 换屏幕时调）</summary>
        public static void Destroy(string reason)
        {
            try
            {
                if (_layer == null) return;

                try
                {
                    if (_screen != null) _screen.RemoveLayer(_layer);
                }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("老兵标记层：移除失败", ex);
                }

                try { if (_vm != null) _vm.OnFinalize(); }
                catch { }

                _layer = null;
                _vm = null;
                _providers.Clear();
                _mission = null;
                _screen = null;
                _lastVersion = -1;
                _lastCount = -1;
                _loggedCreate = false;

                MeritDebug.Log("头衔", "[头衔] 老兵标记层已收起（" + reason + "）");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("老兵标记层：销毁异常", ex);
            }
        }

        private static void Create(MissionScreen screen)
        {
            try
            {
                Mission mission = Mission.Current;
                if (mission == null || screen.CombatCamera == null) return;

                // 我们自己的 provider 实例（不走 `MissionNameMarkerFactory` —— 战斗里那条路没有消费者）
                var provider = new MeritVeteranMarkerProvider();

                _providers.Clear();
                _providers.Add(provider);

                _vm = new MissionNameMarkerVM(_providers, screen.CombatCamera);
                provider.Initialize(mission, OnMarkersDirty);

                _layer = new GauntletLayer(LayerName, 1, false);
                _layer.LoadMovie(MovieName, _vm);
                screen.AddLayer(_layer);

                _mission = mission;
                _screen = screen;
                _lastVersion = -1;
                _lastCount = -1;

                if (!_loggedCreate)
                {
                    _loggedCreate = true;
                    MeritModSubModule.LogInfo("[头衔] 老兵标记层已建立（复用原生名牌母本；**按住 Alt 显示**，同原生）");
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("老兵标记层：创建失败（标记不可用，其余功能不受影响）", ex);
                Destroy("创建失败回滚");
            }
        }

        /// <summary>原生 VM 会在 provider 喊脏时重建标记列表</summary>
        private static void OnMarkersDirty()
        {
            try
            {
                if (_vm != null) _vm.SetTargetsDirty();
            }
            catch { }
        }

        /// <summary>头衔系统总开关（读不到设置时按"开"）</summary>
        private static bool IsSystemEnabled()
        {
            MeritMod.MeritModSettings cfg = MeritMod.MeritModSettings.Instance;
            return cfg == null || cfg.MeritTitleSystemEnabled;
        }

        /// <summary>
        /// 【是否还要这一层】= 头衔系统总开关 且 **两个标识开关至少开一个**
        /// （2026-09-27 维护者：拆成「显示老兵标识」/「显示头衔标识」两个；两个都关才收层，单关一种时层要留着）。
        /// </summary>
        private static bool IsMarkerVisible()
        {
            MeritMod.MeritModSettings cfg = MeritMod.MeritModSettings.Instance;
            if (cfg == null) return true;
            return cfg.MeritTitleSystemEnabled
                   && (cfg.MeritVeteranMarkerEnabled || cfg.MeritTitledMarkerEnabled);
        }
    }
}
