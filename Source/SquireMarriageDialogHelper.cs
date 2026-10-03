using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace MeritMod.Core
{
    /// <summary>
    /// 【侍从婚配 · 对话注册助手】—— 让「安排亲事」在两个对话里共用**同一份实现**
    /// （侍从对话 `squire_root` + 附庸领袖对话 `merit_vassal_root`，维护者要求"所有侍从状态都要有"）。
    ///
    /// ⚠️ **为什么单独一个文件**：对话行必须在 `OnSessionLaunched` 里**静态注册**，
    ///   所以候选行只能**预先注册固定条数**（`MaxCandidates`），每次进入时再按实际候选刷新内容。
    ///   两个 behavior 各写一份会变成"同一概念两处实现"（口径分裂），所以提成这一个出口。
    ///
    /// ⚠️ **候选文本是动态的**（玩家要看到具体人名）⇒ 用原生文本变量
    ///   `GameTexts.SetVariable("MARRIAGE_CANDIDATE", 名字)` + 文案里写 `{MARRIAGE_CANDIDATE}`
    ///   （与侍从对话里 `PLAYER_TITLE` 的用法同源）。
    ///
    /// ⚠️ 失败路径绝不静默：`SquireMarriageService.Marry` 的 `detail` **一定会显示出来**。
    /// </summary>
    internal static class SquireMarriageDialogHelper
    {
        public const string LogTag = "婚配";

        /// <summary>候选行条数（对话行必须静态注册 ⇒ 固定上限）</summary>
        public const int MaxCandidates = 5;

        /// <summary>当前会话里的候选（进入亲事节点时刷新；对话是单线程的，静态缓存安全）</summary>
        private static List<Hero> _cached = new List<Hero>();

        /// <summary>
        /// 在某个父节点下注册「安排亲事」入口 + 候选清单。
        /// </summary>
        /// <param name="starter">对话注册器</param>
        /// <param name="parentNode">挂载的父节点（侍从 `squire_root` / 附庸 `merit_vassal_root`）</param>
        /// <param name="idPrefix">对话行 id 前缀（两处不能重名）</param>
        /// <param name="canOffer">入口是否显示（复用各自的"是不是我们的人"判据）</param>
        public static void Register(CampaignGameStarter starter, string parentNode, string idPrefix,
            ConversationSentence.OnConditionDelegate canOffer)
        {
            try
            {
                string root = idPrefix + "_root";

                starter.AddPlayerLine(idPrefix + "_entry", parentNode, root,
                    "{=!}我想给你安排一门亲事。", canOffer, RefreshCandidates);

                starter.AddDialogLine(idPrefix + "_prompt", root, root,
                    "{=!}……{PLAYER_TITLE}，但凭您做主。（可婚配的人选有限，只有领主身份的人才能结亲）", null, null);

                for (int i = 0; i < MaxCandidates; i++)
                {
                    int idx = i;   // ⚠️ 闭包捕获：必须用局部副本，否则 5 条行全都指向最后一条
                    starter.AddPlayerLine(idPrefix + "_cand" + i, root, "close_window",
                        "{=!}与 {MARRIAGE_CANDIDATE} 成婚。", () => PrepareCandidateText(idx), () => DoMarry(idx));
                }

                starter.AddPlayerLine(idPrefix + "_none_cancel", root, "close_window",
                    "{=!}算了，这事以后再说。", null, null);

                starter.AddPlayerLine(idPrefix + "_empty_close", root, "close_window",
                    "{=!}（没有合适的人选）那我先去物色。", () => _cached.Count == 0, null);

                MeritDebug.Log(LogTag, string.Format("[婚配] 对话入口已注册（{0} → {1}）", parentNode, root));
            }
            catch (Exception ex) { MeritModSubModule.LogError("SquireMarriageDialogHelper.Register异常", ex); }
        }

        /// <summary>进入亲事节点时刷新候选（入口 consequence）</summary>
        private static void RefreshCandidates()
        {
            try
            {
                _cached = new List<Hero>();
                Hero h = Hero.OneToOneConversationHero;
                if (h == null) return;

                string summary;
                List<Hero> list = SquireMarriageService.GetCandidates(h, MaxCandidates, out summary);
                if (list != null) _cached = list;
                MeritDebug.Log(LogTag, string.Format("[婚配] {0} 的候选人：{1} 位（{2}）",
                    h.Name, _cached.Count, summary));
            }
            catch (Exception ex) { MeritModSubModule.LogError("SquireMarriageDialogHelper.RefreshCandidates异常", ex); }
        }

        /// <summary>
        /// 第 idx 条候选行：把候选人名字写进文本变量并决定是否显示。
        /// ⚠️ 变量必须在**求值时**设置（与侍从对话设置 `PLAYER_TITLE` 同款）；
        ///   超出候选数 ⇒ 返回 false（该行不出现）。
        /// </summary>
        private static bool PrepareCandidateText(int idx)
        {
            try
            {
                if (idx < 0 || idx >= _cached.Count) return false;
                Hero c = _cached[idx];
                if (c == null) return false;

                GameTexts.SetVariable("MARRIAGE_CANDIDATE", c.Name != null ? c.Name.ToString() : "?");
                return true;
            }
            catch { return false; }
        }

        /// <summary>点第 idx 条 ⇒ 成婚（结果无论成败都弹屏幕提示：失败路径绝不静默）</summary>
        private static void DoMarry(int idx)
        {
            try
            {
                Hero h = Hero.OneToOneConversationHero;
                if (h == null) return;
                if (idx < 0 || idx >= _cached.Count) return;

                string detail;
                bool ok = SquireMarriageService.Marry(h, _cached[idx], out detail);
                if (!string.IsNullOrEmpty(detail))
                {
                    try { TaleWorlds.Library.InformationManager.DisplayMessage(new TaleWorlds.Library.InformationMessage(detail)); }
                    catch { }
                }
                MeritDebug.Log(LogTag, string.Format("[婚配] {0}：{1}", ok ? "成功" : "失败", detail));
            }
            catch (Exception ex) { MeritModSubModule.LogError("SquireMarriageDialogHelper.DoMarry异常", ex); }
        }
    }
}
