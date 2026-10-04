using System;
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
}
