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
    ///   · **部队界面** = `PartyState` ⇒ 原生 `Helpers.PartyScreenHelper.CloseScreen(true)`
    ///     （public；`isForced: true` = 强制关，不弹"有未确认的操作"的询问）。
    ///     ⚠️ 它内部只走 `ClosePartyPresentation` ⇒ **管不到家族界面**；
    ///   · **家族界面 = `GameState`（`ClanState`）驱动** ⇒ 原生自己关它就是
    ///     `GauntletClanScreen.CloseClanScreen()`（`GauntletClanScreen.cs:214-218`）：
    ///     `Game.Current.GameStateManager.PopState();` ⇒ 我们走**同一条路**。
    ///
    /// ⭐⭐ 2026-10-04 深夜修正（重要）：上一版**只认类型名 `ClanState`**，结果**一次都没命中**
    ///   （实测日志里只有"已请求关闭部队界面"、从来没有家族界面那条）⇒
    ///   **改成"只要 `ActiveState` 不是 `MapState`，就把它弹掉"**（盖在地图上的都算），
    ///   并且**无条件打出当时到底是什么 GameState** —— 上一版没打这个，导致"为什么没关"只能靠猜。
    ///
    /// ⚠️ 安全闸：**遭遇中 / 定居点内一律不动**。那两条路径走的是 `PlayerEncounter` 与
    ///   `LocationEncounter`，硬动会 `0xC0000005`（本项目实测过，见 `FinishEncounterIfNeeded` 的注释）。
    /// ⚠️ 全程 try-catch 且**绝不抛**：关不掉界面属于"体验问题"，不该阻断成婚 / 分封（失败留 `LogError`）。
    /// </summary>
    internal static class MeritScreenHelper
    {
        /// <summary>把盖在大地图上的**部队界面 / 家族界面 / 其它叠加界面**都关掉（幂等）</summary>
        public static void CloseMapOverlays()
        {
            // ── ① 部队界面 ──
            // ⭐⭐ 2026-10-04 深夜（维护者报「为什么我必须亲手关掉面板」+ 点我"看晋升怎么关的"）：
            //   **照抄晋升那条已验证可用的路** —— `PartyScreenClosePatch.ForceClosePartyPresentation()`，
            //   它反射调用的是 `PartyScreenHelper.ClosePartyPresentation`（**非公开**那个，
            //   见 `GarrisonAndRescuePatches.cs:130-150`；原生 public 的 `CloseScreen` 只是它的转发，
            //   但实测**转发那条关不掉**：日志打出了"已请求关闭"、界面还在）。
            try
            {
                PartyScreenClosePatch.ForceClosePartyPresentation(true, false);
                MeritModSubModule.LogInfo("[界面] 已请求关闭部队界面（走晋升同款：ForceClosePartyPresentation）");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("界面收尾：关闭部队界面失败（可能仍停留在部队界面）", ex);
            }

            // ── ② 安全闸：遭遇中 / 定居点内一律不动（保护 PlayerEncounter / LocationEncounter）──
            try
            {
                if (PlayerEncounter.Current != null)
                {
                    MeritModSubModule.LogInfo("[界面] 收尾跳过：当前处于遭遇中（保护 PlayerEncounter）");
                    return;
                }
                if (MobileParty.MainParty != null && MobileParty.MainParty.CurrentSettlement != null)
                {
                    MeritModSubModule.LogInfo("[界面] 收尾跳过：当前在定居点内（保护 LocationEncounter）");
                    return;
                }
            }
            catch (Exception gex)
            {
                MeritModSubModule.LogError("界面收尾：安全闸判断异常（按「继续」处理）", gex);
            }

            // ── ③ 只关【家族界面】（`ClanState`）—— ⚠️⚠️ **白名单**，绝不再"只要不是地图就弹"！ ──
            //   ⚠️⚠️ 2026-10-04 深夜【崩溃复盘】：上一版写的是 `active != null && !IsMapState(active)`，
            //     于是把 **`MissionState`（对话 / 场景的 GameState）** 也当成"叠加界面"**Pop 掉了** ⇒
            //     日志实证：`[界面] 已请求关闭叠加界面（MissionState）⇒ 回到大地图`
            //     紧接着 `Voice object for text id is not found:`，**随后游戏崩溃**（维护者实测）。
            //   ⇒ 教训：**"不在黑名单就动手"在引擎状态机上等于玩火** —— 必须**只动自己明确认识的那一个**。
            try
            {
                GameStateManager gsm = (Game.Current != null) ? Game.Current.GameStateManager : null;
                GameState active = (gsm != null) ? gsm.ActiveState : null;
                string activeName = (active != null) ? active.GetType().Name : "null";

                // ⭐ 量具（**无条件**打）：出事了，这一行是唯一能还原"当时在哪个界面"的东西
                MeritModSubModule.LogInfo(string.Format("[界面] 收尾检查：当前 GameState = {0}", activeName));

                // ⚠️ 场景（对话 / 战斗）**一律不动**：`MissionState` 归引擎管，碰了就崩。
                //    这里用**类型名**判断（不引 `TaleWorlds.MountAndBlade` 的类型，保持零新依赖）。
                if (active != null && activeName.IndexOf("Mission", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    MeritModSubModule.LogInfo("[界面] 收尾跳过：当前是 Mission 相关状态（对话/战斗场景）—— **绝不 Pop**");
                    return;
                }

                // ⭐ 白名单：**只有家族界面**才弹（部队界面由上面 ① 的 `ForceClosePartyPresentation` 负责）
                if (active != null && IsClanState(active))
                {
                    gsm.PopState();
                    MeritModSubModule.LogInfo(string.Format("[界面] 已请求关闭家族界面（{0}）⇒ 回到大地图", activeName));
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
        /// ⚠️⚠️ **绝不要再改回"不是地图就弹"** —— 那会把 `MissionState`（对话/场景）一起弹掉，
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
