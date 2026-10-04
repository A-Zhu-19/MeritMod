using System;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Engine.GauntletUI;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;
using TaleWorlds.ScreenSystem;

namespace MeritMod.UI
{
    /// <summary>
    /// 「安排亲事 · 人选」面板的 Layer 管理器（2026-10-04）。
    ///
    /// ⚠️⚠️ **必须用【全局层】（`ScreenManager.AddGlobalLayer`），不能用 Screen 层** ——
    ///   本面板是**在对话进行中**打开的（维护者明确要求"对话内、可关闭的面板"），
    ///   写法与教训照抄 `SquireTitleInputManager`（改称呼那个输入面板）与 `SquireRecruitPrefPanelManager`：
    ///   · 全局层挂在 ScreenManager 上、**不属于任何 Screen**，Screen 切换带不走它；
    ///   · order 取极大值，保证不被对话层遮挡、优先吃输入；
    ///   · `GlobalLayer.Layer` 是 protected set ⇒ 必须用子类在构造里装入 `GauntletLayer`。
    ///
    /// ⚠️ **对话不需要退出**：入口对话行的 consequence 里直接调 `Open`，面板浮在对话之上；
    ///   玩家点「关闭」或右上 X ⇒ 只移除本层，对话**原样停在那里**（这正是与
    ///   `SquireRecruitPrefPanelManager` 的区别 —— 那个是先干净退对话再弹面板）。
    ///
    /// ⚠️ **成婚不走这里**：成婚由 `MarriageCandidatePanelVM.ExecuteConfirm` 调
    ///   `SquireMarriageService.Marry` 负责，且**先关面板再成婚**（过场动画要独占）。
    ///
    /// ⚠️ movie 名 = 部署副本 `MeritMod\GUI\Prefabs\` 里的面板 XML 文件名（**不带**版本后缀）。
    /// </summary>
    public static class MarriageCandidatePanelManager
    {
        /// <summary>远高于原生对话/面板层（通常几十~几百），保证面板恒在最顶</summary>
        private const int TopLayerOrder = 1_000_000;

        private static GauntletLayer _layer;
        private static MarriageGlobalLayer _global;
        private static MeritMod.Core.MarriageCandidatePanelVM _vm;

        public static bool IsOpen { get { return _layer != null; } }

        /// <summary>
        /// 打开人选面板。`targetHero` = 要被安排亲事的那个人（侍从 / 附庸领袖）；
        /// `onBeforeMarriage` = **成婚前的遭遇收尾回调**（由各 behavior 提供，详见 `SquireMarriageDialogHelper.Register`）。
        /// 面板点「完成」时的完整时序：**关面板 → 该回调 → 结束对话 → 播过场 + 成婚**。
        /// </summary>
        public static void Open(Hero targetHero, Action onBeforeMarriage)
        {
            if (IsOpen) Close();   // 反复触发时先收旧的，避免层泄漏（照抄 SquireTitleInputManager）
            try
            {
                if (targetHero == null)
                {
                    MeritModSubModule.LogError("MarriageCandidatePanelManager.Open: 目标英雄为 null", null);
                    return;
                }

                _vm = new MeritMod.Core.MarriageCandidatePanelVM(targetHero, onBeforeMarriage);

                _layer = new GauntletLayer("MarriageCandidatePanelLayer", TopLayerOrder, false);
                // ⚠️⚠️ `LoadMovie` 返回的是 **`GauntletMovieIdentifier`，不是 bool**（已反编译核实：
                //    `GauntletLayer.cs:119-124` 新建 identifier 后 `identifier.Movie = LoadMovieAux(...)` 再返回）；
                //    movie 加载失败时 `identifier.Movie` 为 null ⇒ 判它才有意义。
                //    留这行痕的理由：movie 名与部署副本的文件名对不上时，表现是"点了没反应 + 日志全空"
                //    （本项目最忌讳的静默失败）。
                GauntletMovieIdentifier movieId = _layer.LoadMovie("MarriageCandidatePanel", _vm);
                if (movieId == null || movieId.Movie == null)
                {
                    MeritModSubModule.LogError(
                        "MarriageCandidatePanelManager.Open: movie 加载失败（检查部署副本 MeritMod\\GUI\\Prefabs\\MarriageCandidatePanel.xml 是否存在）", null);
                    Cleanup();
                    return;
                }
                _layer.IsFocusLayer = true;
                _layer.InputRestrictions.SetInputRestrictions(true, InputUsageMask.All);

                _global = new MarriageGlobalLayer(_layer);
                ScreenManager.AddGlobalLayer(_global, true);
                ScreenManager.TrySetFocus(_layer);

                string heroName = "?";
                try { if (targetHero.Name != null) heroName = targetHero.Name.ToString(); }
                catch { }
                MeritDebug.Log(MeritMod.Core.SquireMarriageService.LogTag,
                    string.Format("[婚配] 人选面板已打开（全局层）：{0}，候选 {1} 位",
                        heroName, _vm.CandidateRows != null ? _vm.CandidateRows.Count : 0));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MarriageCandidatePanelManager.Open异常", ex);
                Cleanup();
            }
        }

        public static void Close()
        {
            if (!IsOpen) return;
            try
            {
                if (_global != null) ScreenManager.RemoveGlobalLayer(_global);
                if (_layer != null) ScreenManager.TryLoseFocus(_layer);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MarriageCandidatePanelManager.Close异常", ex);
            }
            finally
            {
                Cleanup();
            }
        }

        private static void Cleanup()
        {
            _layer = null;
            _global = null;
            _vm = null;
        }

        /// <summary>GlobalLayer.Layer 为 protected set，须用子类在构造时装入 GauntletLayer</summary>
        private sealed class MarriageGlobalLayer : GlobalLayer
        {
            public MarriageGlobalLayer(GauntletLayer layer)
            {
                Layer = layer;
            }
        }
    }
}
