using System;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;

namespace MeritMod.Core
{
    /// <summary>
    /// 【界面收尾工具】—— 把"盖在大地图上的界面"关掉，让玩家真的回到大地图。
    ///
    /// ⚠️ 为什么需要它（维护者 2026-10-04 实测报的：「结婚和分封都关闭了对话，但没有回到大地图，
    ///   而是留在部队或者家族界面」）：
    ///   侍从对话可以从**部队界面**（部队页点侍从）或**家族界面**（家族页点成员）里发起；
    ///   对话关掉之后**底下那个界面还在** ⇒ 玩家看到的是"部队 / 家族界面"（婚礼过场也会被压在它底下）。
    ///
    /// ⚠️ 两类界面**走的是两套体系**，必须分别处理（都有反编译实证）：
    ///   · **部队界面** = `PartyState` ⇒ 走**晋升验证过的那条路**：
    ///     `PartyScreenClosePatch.ForceClosePartyPresentation()`（反射调用**非公开**的
    ///     `PartyScreenHelper.ClosePartyPresentation`，见 `GarrisonAndRescuePatches.cs:130-150`）。
    ///     ⚠️ 原生 public 的 `Helpers.PartyScreenHelper.CloseScreen(true)` **关不掉**（实测）；
    ///   · **家族界面 = `GameState`（`ClanState`）驱动** ⇒ 原生自己关它就是
    ///     `GauntletClanScreen.CloseClanScreen()` ⇒ `Game.Current.GameStateManager.PopState()`
    ///     （`GauntletClanScreen.cs:214-218`）。
    ///
    /// ⭐⭐ 2026-10-04 深夜【时序复盘后的正解】：**改成"等场景退干净再关"的延迟重试** ——
    ///   实测时序（`rgl_log_4712.txt`）：`ConversationEnded` 触发的那一刻，`ActiveState` **仍然是 `MissionState`**
    ///   （对话场景还没退出）⇒ 若此时直接跳过，等家族 / 部队界面被原生恢复出来时就**没人再管了**
    ///   （实测那 1.1 秒里玩家只能自己关）。
    ///   ⇒ 现在：发现"Mission 还在" ⇒ **排到下一帧再试**（最多 `MaxRetry` 次，**含"放弃"终态**）；
    ///     等场景退掉、界面刚恢复 ⇒ 白名单命中 ⇒ 关掉它。
    ///
    /// ⚠️⚠️ **崩溃教训（务必记牢）**：曾经把判据写成"**不是 `MapState` 就弹**"，结果把
    ///   `MissionState`（对话 / 场景）也弹掉了 ⇒ 日志 `已请求关闭叠加界面（MissionState）` 之后紧跟
    ///   `Voice object for text id is not found:` ⇒ **游戏崩溃**。
    ///   ⇒ **在引擎状态机上，"不在黑名单就动手"等于玩火**：只能**动自己明确认识的那一个**（白名单）。
    ///
    /// ⚠️ 日志纪律：**只在"首次尝试"与"状态变化"时打** —— 重试是每帧级的，逐帧打会刷屏（踩过的坑）。
    /// ⚠️ 全程 try-catch 且**绝不抛**：关不掉界面属于"体验问题"，不该阻断成婚 / 分封（失败留 `LogError`）。
    /// </summary>
    internal static class MeritScreenHelper
    {
        /// <summary>延迟重试上限（帧）。30 帧 ≈ 半秒；到点仍未退干净 ⇒ 放弃并留一行日志。</summary>
        private const int MaxRetry = 30;

        public static void CloseMapOverlays()
        {
            Run(firstAttempt: true, attempt: 0);
        }

        /// <summary>
        /// 收尾主体。`attempt` 是"已经重试了几帧"（0 = 首次）。
        /// ⚠️ 重试用 `MeritDeferredAction`（由 `Campaign.Tick` 的 Postfix 每帧驱动，**含暂停**）。
        /// </summary>
        private static void Run(bool firstAttempt, int attempt)
        {
            // ── ① 部队界面（每次尝试都调，幂等；只有首次打日志）──
            try
            {
                PartyScreenClosePatch.ForceClosePartyPresentation(true, false);
                if (firstAttempt)
                    MeritModSubModule.LogInfo("[界面] 已请求关闭部队界面（走晋升同款：ForceClosePartyPresentation）");
            }
            catch (Exception ex)
            {
                if (firstAttempt)
                    MeritModSubModule.LogError("界面收尾：关闭部队界面失败（可能仍停留在部队界面）", ex);
            }

            // ── ② 安全闸：遭遇中 / 定居点内一律不动（保护 PlayerEncounter / LocationEncounter）──
            try
            {
                if (PlayerEncounter.Current != null)
                {
                    if (firstAttempt) MeritModSubModule.LogInfo("[界面] 收尾跳过：当前处于遭遇中（保护 PlayerEncounter）");
                    return;
                }
                if (MobileParty.MainParty != null && MobileParty.MainParty.CurrentSettlement != null)
                {
                    if (firstAttempt) MeritModSubModule.LogInfo("[界面] 收尾跳过：当前在定居点内（保护 LocationEncounter）");
                    return;
                }
            }
            catch (Exception gex)
            {
                if (firstAttempt)
                    MeritModSubModule.LogError("界面收尾：安全闸判断异常（按「继续」处理）", gex);
            }

            // ── ③ GameState：场景未退 ⇒ 下一帧再试；白名单命中 ⇒ 关 ──
            try
            {
                GameStateManager gsm = (Game.Current != null) ? Game.Current.GameStateManager : null;
                GameState active = (gsm != null) ? gsm.ActiveState : null;
                string activeName = (active != null) ? active.GetType().Name : "null";

                if (firstAttempt)
                    MeritModSubModule.LogInfo(string.Format("[界面] 收尾检查：当前 GameState = {0}", activeName));

                // ⚠️ 场景（对话 / 战斗）还在 ⇒ **绝不碰**（碰了就崩），排下一帧再试（有上限、有放弃终态）
                bool missionBusy = (active != null)
                    && activeName.IndexOf("Mission", StringComparison.OrdinalIgnoreCase) >= 0;
                if (missionBusy)
                {
                    if (attempt < MaxRetry)
                    {
                        MeritDeferredAction.Enqueue(() => Run(false, attempt + 1));
                    }
                    else
                    {
                        MeritModSubModule.LogInfo(string.Format(
                            "[界面] 收尾放弃：场景仍未退出（已重试 {0} 帧）—— 本次不再管，交给原生", MaxRetry));
                    }
                    return;
                }

                // ⭐ 白名单：**只有家族界面**才弹（部队界面已由 ① 负责；别的一律不动）
                if (active != null && IsClanState(active))
                {
                    gsm.PopState();
                    MeritModSubModule.LogInfo(string.Format(
                        "[界面] 已请求关闭家族界面（{0}）⇒ 回到大地图", activeName));
                }
                else if (!firstAttempt)
                {
                    // ⭐ 量具：重试等到了场景退出，但当前不是家族界面 ⇒ 说明原生自己收拾干净了
                    MeritModSubModule.LogInfo(string.Format(
                        "[界面] 收尾重试生效（第 {0} 帧）：GameState = {1}（无需再动）", attempt, activeName));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("界面收尾：关闭叠加界面失败（可能仍停留在家族/其它界面）", ex);
            }
        }

        // ══════════════════════ 「拦界面激活」= 封锁"界面被自动恢复"这个渠道 ══════════════════════

        /// <summary>
        /// 待拦标志：**我方对话结束后，下一次被激活的家族 / 部队界面要拦掉**（拦一次即清）。
        /// ⭐⭐ 2026-10-04 深夜第二版（维护者实测"窗太短"）：
        ///   第一版是"对话结束后 1.5 秒的窗"，**不成立** —— 实测日志（`rgl_log_25668.txt`）里
        ///   `已标记/打封锁窗`（`18:35:42.327`）与界面被激活（`18:36:31.491`）**隔了 48 秒**
        ///   （对话结束后玩家还会停留 / 过场 / 连续对话）⇒ 窗早就过期 ⇒ **一次都没拦住**。
        ///   ⇒ 改成**标志式**：**只认"下一次"激活**，与时间无关。
        /// ⚠️ 只拦**一次**（拦住后立刻清标志）⇒ 玩家之后自己开界面**不受影响**。
        /// </summary>
        private static bool _suppressNextOverlay = false;

        /// <summary>兜底时限（秒）：标志最多存活这么久，防止"很久之后的那次激活"被误拦。</summary>
        private const double SuppressDeadlineSeconds = 60;

        /// <summary>兜底时限的截止时刻（⚠️ **真实时间** —— 游戏时间在场景里可能停）。</summary>
        private static DateTime _suppressDeadlineUtc = DateTime.MinValue;

        /// <summary>
        /// 我方对话结束时**标记"下一次家族 / 部队界面激活要拦掉"**（见 `OnGameStateActivated`）。
        ///
        /// ⚠️ 为什么必须这么干（时序实证：`rgl_log_4712` / `8156` / `25668.txt`）：
        ///   界面（`PartyState` / `ClanState`）**一直躺在 GameState 栈里**，对话只是盖在它上面的
        ///   `MissionState`；对话一结束，引擎 Pop 掉 `MissionState` ⇒ **栈顶自然又轮到那个界面** ⇒
        ///   它被重新激活（日志里 `PopScreen - MissionScreen` 与 `GauntletPartyScreen::HandleActivate`
        ///   是**同一毫秒**，如 `18:36:31.491`）。
        ///   ⇒ "事后关"永远慢一拍（玩家已经看到界面、只能自己关）；
        ///     而"在对话结束时 Pop"**又不能做** —— 那时栈顶是 `MissionState`，弹它 = **崩溃**（已实测）。
        ///   ⇒ 唯一来得及的时机 = **界面被激活的那一帧**，当场把它弹掉（玩家看不到）。
        /// </summary>
        public static void MarkOurConversationEnded()
        {
            try
            {
                _suppressNextOverlay = true;
                _suppressDeadlineUtc = DateTime.UtcNow.AddSeconds(SuppressDeadlineSeconds);
                MeritModSubModule.LogInfo(string.Format(
                    "[界面] 已标记：我方对话结束 ⇒ 下一次「家族/部队界面」被激活时当场拦掉（兜底 {0} 秒）",
                    SuppressDeadlineSeconds));
            }
            catch (Exception ex) { MeritModSubModule.LogError("界面：标记待拦异常", ex); }
        }

        /// <summary>待拦标志是否有效（⚠️ 热路径第一道判据：先看 bool，再看一次时间比较）</summary>
        private static bool IsSuppressArmed()
        {
            return _suppressNextOverlay && _suppressDeadlineUtc > DateTime.UtcNow;
        }

        /// <summary>
        /// ⭐ 由 `MeritGameStateActivatePatch`（Postfix `GameState.OnActivate`）调用：
        /// **待拦标志有效** + 是**我们认识的那两个界面** ⇒ **当场 `PopState` 掉**（随后清标志 ⇒ **只拦一次**）。
        ///
        /// ⚠️ **判据必须严格**：这个 Postfix 会经过**每一个** GameState 的激活
        ///   （`ClanState` / `PartyState` 都没重写 `OnActivate` ⇒ 只能挂基类）⇒
        ///   先看 bool 标志、再看一次时间比较、最后查类型名；任一不过就直接返回。
        /// ⚠️ **只认"家族界面 / 部队界面"两个名字**（白名单）—— 绝不要"不是地图就弹"
        ///   （那会把 `MissionState` 弹掉并**崩溃**，这是已经付过代价的教训）。
        /// ⚠️ `PopState()` 会引发新一轮激活 ⇒ 本方法被再调一次；那时**标志已清**、且被激活的是 `MapState`，
        ///   类型名也不匹配 ⇒ **自然终止**（不会递归）。
        /// </summary>
        public static void OnGameStateActivated(GameState activated)
        {
            try
            {
                if (activated == null) return;
                if (!IsSuppressArmed()) return;

                string n = activated.GetType().Name;
                bool isClan = n.IndexOf("ClanState", StringComparison.OrdinalIgnoreCase) >= 0;
                bool isParty = n.IndexOf("PartyState", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!isClan && !isParty) return;

                GameStateManager gsm = (Game.Current != null) ? Game.Current.GameStateManager : null;
                if (gsm == null || gsm.ActiveState != activated) return;

                // ⚠️ **只拦一次**：拦住就清标志 ⇒ 玩家之后自己开界面完全不受影响
                _suppressNextOverlay = false;
                gsm.PopState();
                MeritModSubModule.LogInfo(string.Format(
                    "[界面] ⭐ 拦下界面恢复：{0} 在我方对话结束后被激活 ⇒ 当场关闭（回到大地图）", n));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("界面：拦界面激活异常（已放行，界面可能仍会显示）", ex);
            }
        }

        /// <summary>
        /// 这个 GameState 是不是"**家族界面**"（`ClanState`）—— ⚠️ **白名单：只认它**。
        /// ⚠️ 按**类型名**匹配而不是直接引类型：家族界面在 NavalDLC 下有派生类（`NavalClanState`），
        ///   直接引类型会把某个 DLC 变成编译期依赖。
        /// ⚠️⚠️ **绝不要再改回"不是地图就弹"** —— 那会把 `MissionState`（对话 / 场景）一起弹掉，
        ///   实测直接**游戏崩溃**（2026-10-04：日志 `已请求关闭叠加界面（MissionState）` 之后紧跟
        ///   `Voice object for text id is not found:` 然后崩）。
        /// </summary>
        private static bool IsClanState(GameState state)
        {
            try
            {
                if (state == null) return false;
                string n = state.GetType().Name;
                return n.IndexOf("ClanState", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch { return false; }
        }
    }

    /// <summary>
    /// 【补丁】`GameState.OnActivate`（`protected virtual`，反编译 `GameState.cs:127`）——
    /// 拦"**家族 / 部队界面被我方对话的收尾重新激活**"。
    ///
    /// ⚠️ 为什么挂**基类**：`ClanState` / `PartyState` **都没有重写 `OnActivate`**
    ///   （反编译核实：它们只 override 了 `IsMenuState`）⇒ 只能挂基类这一个。
    ///   代价 = **每个** GameState 的激活都会经过本 Postfix ⇒ 判据必须**极便宜且严格**
    ///   （先是时间窗的一个时间比较、再是类型名白名单；都不过就直接返回）。
    /// ⚠️ 本补丁走 `PatchAll`（模块启动时统一挂）—— 挂没挂上可在启动日志的
    ///   `补丁调试：共补丁N个方法`（`GetPatchedMethods()`）里核对。
    /// </summary>
    [HarmonyPatch(typeof(GameState), "OnActivate")]
    internal static class MeritGameStateActivatePatch
    {
        static void Postfix(GameState __instance)
        {
            MeritScreenHelper.OnGameStateActivated(__instance);
        }
    }
}
