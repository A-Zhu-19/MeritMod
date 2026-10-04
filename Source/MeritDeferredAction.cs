using System;
using System.Collections.Generic;

namespace MeritMod.Core
{
    /// <summary>
    /// 【下一帧待办】—— 把"不能在 UI 回调栈里做"的事推迟到下一帧执行。
    ///
    /// ⚠️⚠️ **为什么必须有这个**（2026-10-04 维护者实测卡死换来的）：
    ///   婚配面板点「完成」后**游戏卡死**，日志停在
    ///   `[婚配] 已结束对话（婚礼过场改在对话之外播放）` 与 `[婚配] 面板完成：成功` 之间，
    ///   **之后 1 分 45 秒零日志**（主线程卡住，不是崩溃）⇒ 随后才是引擎的卸载流程。
    ///
    ///   那两条日志都发生在 **Gauntlet 的 `Command.Click` 回调栈**里 —— 而我在那个栈里干了三件重活：
    ///     ① `ScreenManager.RemoveGlobalLayer`（拆自己的层）
    ///     ② `ConversationManager.EndConversation()`（拆对话 UI）
    ///     ③ `MarriageAction.Apply` + `ShowSceneNotification`（改英雄归属 + 切场景通知）
    ///   ⇒ **在 UI 事件回调里拆 UI / 播过场**，原生从来没有这条路
    ///     （原生结束对话只有两条：走 `close_window` 行、或按 ESC，都由引擎自己收尾）⇒ 卡死。
    ///
    ///   **先例**：`MeritHideoutHotkeyBehavior._pendingOpen`（同样是"等下一帧界面真关了再开"）。
    ///   **驱动**：`MeritDeferredActionPatch`（Postfix `Campaign.Tick()`，该方法是**每帧无条件**被调的，
    ///   与 `SquireFollowTickPatch` / `MeritHideoutHotkeyPatch` 同一套已验证范式）。
    ///
    /// ⚠️ 本类**不做任何业务判断**，只负责"排队 + 下一帧执行 + 异常不扩散"。
    /// ⚠️ 执行异常**绝不静默**（`LogError`），但也不会让整个队列停摆（逐条 try）。
    /// </summary>
    public static class MeritDeferredAction
    {
        private static readonly List<Action> _pending = new List<Action>();

        /// <summary>排队一个"下一帧做"的动作。⚠️ 绝不在 UI 回调里直接执行重活。</summary>
        public static void Enqueue(Action action)
        {
            try
            {
                if (action == null) return;
                _pending.Add(action);
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritDeferredAction.Enqueue异常", ex); }
        }

        /// <summary>每帧由 `MeritDeferredActionPatch` 调用（`Campaign.Tick` 的 Postfix）。</summary>
        public static void RunPending()
        {
            if (_pending.Count == 0) return;   // ⚠️ 热路径：先判空再 try（每帧都会走到这里）
            try
            {
                // ⚠️ **先整批取出再执行**：执行过程中若又入队，留给**下一帧**，
                //    否则"入队 + 本帧又执行"可能在本帧形成长链（极端情况下等价于死循环）。
                Action[] batch = _pending.ToArray();
                _pending.Clear();
                for (int i = 0; i < batch.Length; i++)
                {
                    try { batch[i](); }
                    catch (Exception ex) { MeritModSubModule.LogError("下一帧待办执行异常（该条已丢弃）", ex); }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritDeferredAction.RunPending异常", ex); }
        }
    }
}
