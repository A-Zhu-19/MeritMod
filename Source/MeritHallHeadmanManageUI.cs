using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 【荣军院 · 头人管理】村庄菜单「头人管理」的实现（2026-10-09 新增）。
    ///
    /// 【为什么有它】改之前这套操作**散在两处、而且都要绕对话**：
    ///   · 让侍从进院 = 与**侍从对话**（`squire_root` →「去荣军院当个头人吧」→ 再问身份）；
    ///   · 让他离开   = 同一棵树里的「召回」；
    ///   · 换头人身份 = 回村庄菜单另找一项「调整头人身份」。
    ///   维护者原话：「依靠对话太繁琐了」⇒ 现在**在荣军院里一个入口做完全部三件事**。
    ///
    /// 【形式】原生 `MBInformationManager.ShowMultiSelectionInquiry` 的**多层弹窗**
    ///   （与 `MeritHallMenuBehavior` 原来的「调整头人身份」、`VassalEnfeoffDialogBehavior` 的分封选村
    ///   是**同款范式**）⇒ **零 prefab / 零母本改动**；嵌套弹窗在本项目已有既成事实
    ///   （分封：选村 → 二次确认两层）。
    ///
    /// 【口径纪律（本次改造的重点）】
    ///   ⚠️⚠️ 本文件**不做任何状态写入**：
    ///     · 进驻 → `MeritHallStationService.Station(hero, hall, asNoble, …)`
    ///     · 离开 → `MeritHallStationService.Recall(…)`
    ///     · 换身份 → `MeritHallStationService.SetHeadmanIdentity(…)`
    ///   —— 三个**唯一出口**，与侍从对话那条老路**完全同源** ⇒ 两条路不会出现状态分叉。
    ///   ⚠️ "谁能进 / 谁在院里"一律调 `MeritHallStationService.CanStation` / `IsStationed`、
    ///     `MeritHallManager.GetStationedHeadmen`，**不自己重写判据**。
    ///   ⚠️ 侍女（`MeritHallMaidService.IsActiveMaid`）是**职位不是头人** ⇒
    ///     **换身份列表里排除她**、**离开列表里保留她**（维护者 2026-09-27：「玩家也可以把她带在身边」）。
    /// </summary>
    internal static class MeritHallHeadmanManageUI
    {
        public const string LogTag = "荣军院";

        // ══════════════════════ 第 1 层：主菜单（三个动作）══════════════════════

        /// <summary>入口：村庄菜单「头人管理」点进来（`hall` = 当前村，调用方保证是荣军院）</summary>
        public static void Open(Settlement hall)
        {
            try
            {
                if (hall == null || !MeritHallManager.IsMeritHall(hall))
                {
                    InformationManager.DisplayMessage(new InformationMessage("这里不是荣军院。"));
                    return;
                }

                MeritHallRecord rec = MeritHallManager.FindHall(hall);
                if (rec == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("找不到这座荣军院的记录（详见运行日志）。"));
                    return;
                }

                List<SquireInfo> headmen = MeritHallManager.GetStationedHeadmen(hall) ?? new List<SquireInfo>();
                int nobleSlots = MeritHallManager.GetNobleSlots(rec.Level);
                int squireSlots = MeritHallManager.GetSquireSlots(rec.Level);
                int nobles = MeritHallManager.CountNobleHeadmen(hall);
                int commoners = MeritHallManager.CountCommonerHeadmen(hall);
                int commonerSlots = squireSlots - nobleSlots;
                if (commonerSlots < 0) commonerSlots = 0;

                int stationable = CountStationable(hall);

                var elements = new List<InquiryElement>();
                elements.Add(new InquiryElement("station",
                    string.Format("选派侍从进入荣军院（队伍里可派驻 {0} 人）", stationable), null));
                elements.Add(new InquiryElement("swap",
                    string.Format("切换头人身份（当前驻留 {0} 人）", headmen.Count), null));
                elements.Add(new InquiryElement("leave",
                    string.Format("离开荣军院 · 召回（当前驻留 {0} 人）", headmen.Count), null));

                string hallName = hall.Name != null ? hall.Name.ToString() : hall.StringId;
                string desc = string.Format(
                    "「{0}」头人 {1} 人：平民 {2}/{3}，贵族 {4}/{5}。\n"
                    + "平民：每人 +10% 生产；贵族：军事增益（三级院才有贵族栏位）。\n"
                    + "身份只在当值期间有效；换身份与召回都用「离开 / 切换」两项。",
                    hallName, headmen.Count, commoners, commonerSlots, nobles, nobleSlots);

                var data = new MultiSelectionInquiryData(
                    titleText: "头人管理",
                    descriptionText: desc,
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "选择",
                    negativeText: "取消",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen =>
                    {
                        try
                        {
                            if (chosen == null || chosen.Count == 0) return;
                            string id = chosen[0].Identifier as string;
                            if (id == "station") ShowStationPicker(hall);
                            else if (id == "swap") ShowSwapPicker(hall);
                            else if (id == "leave") ShowLeavePicker(hall);
                        }
                        catch (Exception ex) { MeritModSubModule.LogError("头人管理：主菜单选择处理异常", ex); }
                    }),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);

                MBInformationManager.ShowMultiSelectionInquiry(data, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallHeadmanManageUI.Open异常", ex);
            }
        }

        // ══════════════════════ 第 2 层 A：选派侍从进入荣军院 ══════════════════════

        private static void ShowStationPicker(Settlement hall)
        {
            try
            {
                var elements = new List<InquiryElement>();
                int blocked = 0;
                string firstReason = null;

                foreach (SquireInfo info in SquireManager.Squires)
                {
                    if (info == null) continue;
                    Hero hero = MeritDataManager.FindBoundHero(info.HeroStringId);
                    if (hero == null) continue;

                    string reason;
                    if (!MeritHallStationService.CanStation(hero, hall, out reason))
                    {
                        // ⚠️ 只统计"人是活的、但当前不能派驻"的这类（已驻留/已阵亡的不算噪声）
                        if (SquireManager.IsSquire(hero) && hero.IsAlive)
                        {
                            blocked++;
                            if (firstReason == null) firstReason = reason;
                        }
                        continue;
                    }

                    string name = hero.Name != null ? hero.Name.ToString() : hero.StringId;
                    elements.Add(new InquiryElement(hero.StringId, name, null));
                }

                if (elements.Count == 0)
                {
                    string msg = blocked > 0
                        ? string.Format("队伍里没有现在能派驻的侍从（{0} 人不可派驻：{1}）", blocked, firstReason)
                        : "队伍里没有可派驻的侍从（只有本人就在你队伍里、且没有自己部队的侍从能进驻）。";
                    InformationManager.DisplayMessage(new InformationMessage(msg));
                    MeritDebug.Log(LogTag, "[头人管理] 选派：无可派驻侍从｜" + msg);
                    return;
                }

                var data = new MultiSelectionInquiryData(
                    titleText: "选派侍从进入荣军院",
                    descriptionText: "选择一位侍从进驻本院当值。\n"
                        + "只有本人就在你队伍里、且没有带自己部队的侍从可以进驻。"
                        + (blocked > 0 ? string.Format("\n（另有 {0} 人因故不能进驻：{1}）", blocked, firstReason) : ""),
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "选他",
                    negativeText: "返回",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen =>
                    {
                        try
                        {
                            if (chosen == null || chosen.Count == 0) return;
                            string heroId = chosen[0].Identifier as string;
                            Hero hero = MeritDataManager.FindBoundHero(heroId);
                            if (hero == null) return;
                            ShowIdentityPicker(hall, hero);
                        }
                        catch (Exception ex) { MeritModSubModule.LogError("头人管理：选派选中处理异常", ex); }
                    }),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);

                MBInformationManager.ShowMultiSelectionInquiry(data, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallHeadmanManageUI.ShowStationPicker异常", ex);
            }
        }

        // ══════════════════════ 第 3 层 A：选身份并派驻 ══════════════════════

        private static void ShowIdentityPicker(Settlement hall, Hero hero)
        {
            try
            {
                string name = hero != null && hero.Name != null ? hero.Name.ToString() : "他";

                string nobleReason;
                bool nobleOk = MeritHallStationService.CanBeNobleHeadman(hall, out nobleReason);

                var elements = new List<InquiryElement>();
                elements.Add(new InquiryElement("commoner", "平民头人（每人 +10% 生产）", null));
                // ⚠️ 贵族栏位不可用时**不列出该项**（而不是列一条点了没反应的）：
                //    原因写进下面的描述里，玩家照样知道为什么。零猜测：不去赌 InquiryElement 的灰显重载。
                if (nobleOk) elements.Add(new InquiryElement("noble", "贵族头人（军事增益）", null));

                var data = new MultiSelectionInquiryData(
                    titleText: "以什么身份当值",
                    descriptionText: nobleOk
                        ? string.Format("把 {0} 留在本院当值。贵族栏位可用。", name)
                        : string.Format("把 {0} 留在本院当值。贵族栏位当前不可用：{1}", name, nobleReason),
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "就这个",
                    negativeText: "取消",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen =>
                    {
                        try
                        {
                            if (chosen == null || chosen.Count == 0) return;
                            bool asNoble = (chosen[0].Identifier as string) == "noble";

                            string reason;
                            // ⭐ 唯一出口（与侍从对话那条老路同源）：驻留 + 设身份一次事务
                            bool ok = MeritHallStationService.Station(hero, hall, asNoble, out reason);

                            if (ok && string.IsNullOrEmpty(reason))
                                MeritDebug.Log(LogTag, string.Format(
                                    "[头人管理] 已派驻：{0}｜身份={1}｜院={2}",
                                    hero.StringId, asNoble ? "贵族" : "平民", hall.StringId));
                            else if (ok)
                                MeritDebug.Log(LogTag, string.Format(
                                    "[头人管理] 已派驻但身份未落定：{0}｜{1}", hero.StringId, reason));

                            if (!ok && !string.IsNullOrEmpty(reason))
                                InformationManager.DisplayMessage(new InformationMessage(reason));
                            else if (ok && !string.IsNullOrEmpty(reason))
                                InformationManager.DisplayMessage(new InformationMessage(reason));
                        }
                        catch (Exception ex) { MeritModSubModule.LogError("头人管理：派驻执行异常", ex); }
                    }),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);

                MBInformationManager.ShowMultiSelectionInquiry(data, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallHeadmanManageUI.ShowIdentityPicker异常", ex);
            }
        }

        // ══════════════════════ 第 2 层 B：切换头人身份 ══════════════════════

        private static void ShowSwapPicker(Settlement hall)
        {
            try
            {
                var elements = new List<InquiryElement>();
                List<SquireInfo> headmen = MeritHallManager.GetStationedHeadmen(hall) ?? new List<SquireInfo>();

                foreach (SquireInfo info in headmen)
                {
                    if (info == null) continue;
                    // ⚠️ 当值侍女是「职位」不是头人 ⇒ 不进这份列表（与 `SetHeadmanIdentity` 的兜底同口径）
                    if (MeritHallMaidService.IsActiveMaid(info)) continue;

                    Hero hero = MeritDataManager.FindBoundHero(info.HeroStringId);
                    if (hero == null) continue;

                    string name = hero.Name != null ? hero.Name.ToString() : info.HeroStringId;
                    string target = info.IsNobleHeadman ? "改成平民" : "改成贵族";
                    elements.Add(new InquiryElement(hero.StringId,
                        string.Format("{0}（当前：{1} → {2}）", name, info.IsNobleHeadman ? "贵族" : "平民", target),
                        null));
                }

                if (elements.Count == 0)
                {
                    InformationManager.DisplayMessage(new InformationMessage("本院现在没有可切换身份的头人。"));
                    return;
                }

                var data = new MultiSelectionInquiryData(
                    titleText: "切换头人身份",
                    descriptionText: "选一位头人，在「平民 ⇄ 贵族」之间切换。\n贵族需要三级院的贵族栏位，栏位满时会拒绝并说明原因。",
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "切换",
                    negativeText: "取消",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen =>
                    {
                        try
                        {
                            if (chosen == null || chosen.Count == 0) return;
                            string heroId = chosen[0].Identifier as string;
                            Hero hero = MeritDataManager.FindBoundHero(heroId);
                            if (hero == null) return;

                            SquireInfo info = SquireManager.GetSquireByHero(hero);
                            if (info == null) return;

                            bool target = !info.IsNobleHeadman;   // 取反
                            string reason;
                            // ⭐ 唯一出口
                            bool ok = MeritHallStationService.SetHeadmanIdentity(hero, hall, target, out reason);
                            if (!ok && !string.IsNullOrEmpty(reason))
                                InformationManager.DisplayMessage(new InformationMessage(reason));
                        }
                        catch (Exception ex) { MeritModSubModule.LogError("头人管理：切换身份执行异常", ex); }
                    }),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);

                MBInformationManager.ShowMultiSelectionInquiry(data, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallHeadmanManageUI.ShowSwapPicker异常", ex);
            }
        }

        // ══════════════════════ 第 2 层 C：离开荣军院（召回）══════════════════════

        private static void ShowLeavePicker(Settlement hall)
        {
            try
            {
                var elements = new List<InquiryElement>();
                List<SquireInfo> headmen = MeritHallManager.GetStationedHeadmen(hall) ?? new List<SquireInfo>();

                foreach (SquireInfo info in headmen)
                {
                    if (info == null) continue;
                    Hero hero = MeritDataManager.FindBoundHero(info.HeroStringId);
                    if (hero == null) continue;

                    // ⚠️ 侍女**保留在这份列表里**（维护者 2026-09-27：「玩家也可以把她带在身边」）；
                    //    带走后她按 `MeritHallMaidService.IsPostActive` 自动不再当值。
                    bool isMaid = MeritHallMaidService.IsActiveMaid(info);
                    string name = hero.Name != null ? hero.Name.ToString() : info.HeroStringId;
                    string role = isMaid ? "侍女" : (info.IsNobleHeadman ? "贵族头人" : "平民头人");
                    elements.Add(new InquiryElement(hero.StringId,
                        string.Format("{0}（{1}）", name, role), null));
                }

                if (elements.Count == 0)
                {
                    InformationManager.DisplayMessage(new InformationMessage("本院现在没有驻留的人。"));
                    return;
                }

                var data = new MultiSelectionInquiryData(
                    titleText: "离开荣军院（召回）",
                    descriptionText: "选一位让本院放人，他会回到你的队伍、不再当值。\n"
                        + "侍女离开后不再提供本院酒馆加成，但本院不会再出第二位侍女。",
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "召他回来",
                    negativeText: "取消",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen =>
                    {
                        try
                        {
                            if (chosen == null || chosen.Count == 0) return;
                            string heroId = chosen[0].Identifier as string;
                            Hero hero = MeritDataManager.FindBoundHero(heroId);
                            if (hero == null) return;

                            string reason;
                            // ⭐ 唯一出口（含 ClearStationFlags 收尾；外部召回看守对同一处写入）
                            bool ok = MeritHallStationService.Recall(hero, out reason);
                            MeritDebug.Log(LogTag, string.Format("[头人管理] 召回：{0}｜结果={1}｜{2}",
                                hero.StringId, ok, ok ? "已离开荣军院" : reason));
                            if (!ok && !string.IsNullOrEmpty(reason))
                                InformationManager.DisplayMessage(new InformationMessage(reason));
                        }
                        catch (Exception ex) { MeritModSubModule.LogError("头人管理：召回执行异常", ex); }
                    }),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);

                MBInformationManager.ShowMultiSelectionInquiry(data, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallHeadmanManageUI.ShowLeavePicker异常", ex);
            }
        }

        // ══════════════════════ 小工具 ══════════════════════

        /// <summary>队伍里现在能派驻的侍从数（只用于主菜单上的提示数字；判据走同一个 `CanStation`）</summary>
        private static int CountStationable(Settlement hall)
        {
            int n = 0;
            try
            {
                foreach (SquireInfo info in SquireManager.Squires)
                {
                    if (info == null) continue;
                    Hero hero = MeritDataManager.FindBoundHero(info.HeroStringId);
                    if (hero == null) continue;
                    string reason;
                    if (MeritHallStationService.CanStation(hero, hall, out reason)) n++;
                }
            }
            catch { }
            return n;
        }
    }
}
