using System;
using System.Collections.Generic;
using MeritMod;
using MeritMod.Core;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.UI
{
    /// <summary>
    /// 【修改头衔】按钮的统一出口 —— 侍从档案面板与士兵功勋面板**共用这一份**（口径唯一）。
    ///
    /// 背景（2026-10-05 维护者要求）：两个面板各要一个和「查看履历」一样的按钮，点开就能改头衔：
    ///   ① 9 种战功头衔任选（已带衔的**换种类不额外占名额**，`Grant` 只在还没头衔时查名额）；
    ///   ② 当前有头衔时，列表里多一项「撤销头衔」；
    ///   ③ 「普通头衔（改名字）」= 改 `CustomName`（称号）：不占名额、无战场效果，留空 = 清除。
    ///
    /// ⚠️ 弹窗一律用原生 `MBInformationManager.ShowMultiSelectionInquiry` / `InformationManager.ShowTextInquiry`：
    ///    零面板改动、v1.3.15 / v1.4 通用（与 `MeritPanelVM.ExecuteRename` 同一套做法）。
    /// ⚠️ 判据与写入**全部转调 `MeritTitleService`**（唯一出口），本类只负责"选 → 转调 → 报结果"。
    /// ⚠️ 失败绝不静默：被拒原因原样写日志；按维护者 2026-10-05 的要求，**不再弹屏幕通知**（原来那句
    ///    「XXX：本来就没有头衔」已删），成功才给一句屏幕提示。
    /// </summary>
    public static class MeritTitlePickerUI
    {
        private const string NameId = "plain";
        private const string RevokeId = "revoke";
        private const string KindPrefix = "kind:";

        /// <summary>
        /// 打开「修改头衔」弹窗（点「确定」后才落地）。
        /// </summary>
        /// <param name="record">目标档案（士兵或侍从的 `VeteranRecord`）</param>
        /// <param name="allowPromoted">士兵面板传 false（已晋升的请去侍从面板改）；侍从面板传 true</param>
        /// <param name="onChanged">真的改动之后的刷新回调（可为 null）</param>
        public static void Show(VeteranRecord record, bool allowPromoted, Action onChanged)
        {
            try
            {
                if (record == null)
                {
                    MeritModSubModule.LogInfo("[头衔] 修改头衔：没有选中档案 ⇒ 忽略");
                    return;
                }

                // ⚠️ 面板里"关联断裂"时会给出一条合成档案（InstanceId = display_xxx，不入数据层）
                //    ⇒ 在它身上改头衔不会保存（下次打开就没了）⇒ 直接挡住并说清怎么办。
                if (!string.IsNullOrEmpty(record.InstanceId)
                    && record.InstanceId.StartsWith("display_", StringComparison.Ordinal))
                {
                    InformationManager.DisplayMessage(new InformationMessage(
                        "这条是「读档自愈」的临时展示档案，改了不会保存 ⇒ 先存/读一次档让他重新关联"));
                    MeritModSubModule.LogInfo("[头衔] 修改头衔被挡：目标是临时展示档案（InstanceId=" + record.InstanceId + "）");
                    return;
                }

                if (!record.IsAlive)
                {
                    InformationManager.DisplayMessage(new InformationMessage("已阵亡的档案不再占名额，头衔也不能再改了"));
                    MeritModSubModule.LogInfo("[头衔] 修改头衔被挡：档案已阵亡（" + MeritTitleService.DescribeVeteran(record) + "）");
                    return;
                }

                if (record.IsPromoted && !allowPromoted)
                {
                    InformationManager.DisplayMessage(new InformationMessage("已晋升为侍从的档案请在「侍从档案」面板里改头衔"));
                    MeritModSubModule.LogInfo("[头衔] 修改头衔被挡：档案已晋升为侍从（" + MeritTitleService.DescribeVeteran(record) + "）");
                    return;
                }

                string who = MeritTitleService.DescribeVeteran(record);
                MeritTitleKind cur = MeritTitleService.GetKind(record);

                var elements = new List<InquiryElement>();
                for (int i = 0; i < MeritTitleData.All.Count; i++)
                {
                    MeritTitleKind kind = MeritTitleData.All[i];
                    if (kind == null) continue;
                    string hint = kind.Description;
                    if (cur != null && cur.Id == kind.Id) hint = "【当前头衔】" + hint;
                    elements.Add(new InquiryElement(KindPrefix + kind.Id, kind.Name, null, true, hint));
                }
                if (cur != null)
                {
                    elements.Add(new InquiryElement(RevokeId, "撤销头衔", null, true,
                        "清掉战功头衔（名字保留）：战场上不再给同一编队的友军加成，名字前的【头衔】也会去掉"));
                }
                elements.Add(new InquiryElement(NameId, "普通头衔（改名字）", null, true,
                    string.Format("只改称呼（现在的「{0}」）：没有战场效果、也不占名额；留空 = 清除称呼",
                        string.IsNullOrEmpty(record.CustomName) ? "无" : record.CustomName)));

                var data = new MultiSelectionInquiryData(
                    titleText: "修改头衔",
                    descriptionText: string.Format(
                        "{0}\n战功头衔占「2 × 家族等级」名额（现在 {1}/{2}）；**已经带头衔的换种类不额外占名额**。",
                        who, MeritTitleService.CountTitledActive(), MeritTitleService.GetTitleCap()),
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "确定",
                    negativeText: "取消",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen => OnPicked(record, chosen, onChanged)),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);

                MBInformationManager.ShowMultiSelectionInquiry(data, pauseGameActiveState: true, prioritize: false);
                MeritModSubModule.LogInfo(string.Format("[头衔] 打开「修改头衔」：{0}｜当前 {1}｜共 {2} 项",
                    who, cur != null ? "「" + cur.Name + "」" : "无头衔", elements.Count));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("修改头衔：打开弹窗异常", ex);
            }
        }

        /// <summary>弹窗回调：`kind:&lt;id&gt;` = 设头衔；`revoke` = 撤销；`plain` = 去改名字</summary>
        private static void OnPicked(VeteranRecord record, List<InquiryElement> chosen, Action onChanged)
        {
            try
            {
                if (record == null || chosen == null || chosen.Count == 0) return;
                string pick = chosen[0].Identifier as string;
                if (string.IsNullOrEmpty(pick)) return;

                if (pick == NameId)
                {
                    OpenNamePrompt(record, onChanged);
                    return;
                }

                if (pick == RevokeId)
                {
                    bool ok = MeritTitleService.Revoke(record);
                    MeritModSubModule.LogInfo(string.Format("[头衔] 修改头衔：{0} ⇒ 撤销头衔{1}｜当前名额 {2}/{3}",
                        MeritTitleService.DescribeVeteran(record), ok ? "成功" : "无需撤销（本来就没有）",
                        MeritTitleService.CountTitledActive(), MeritTitleService.GetTitleCap()));
                    if (ok && onChanged != null) onChanged();
                    return;
                }

                if (!pick.StartsWith(KindPrefix, StringComparison.Ordinal)) return;
                MeritTitleKind kind = MeritTitleData.Find(pick.Substring(KindPrefix.Length));
                if (kind == null)
                {
                    MeritModSubModule.LogInfo("[头衔] 修改头衔：未知的头衔 id「" + pick + "」⇒ 忽略");
                    return;
                }

                bool granted = MeritTitleService.Grant(record, kind);
                MeritModSubModule.LogInfo(string.Format("[头衔] 修改头衔：{0} ⇒ 设为「{1}」{2}｜名额 {3}/{4}{5}",
                    MeritTitleService.DescribeVeteran(record), kind.Name, granted ? "成功" : "失败",
                    MeritTitleService.CountTitledActive(), MeritTitleService.GetTitleCap(),
                    granted ? "" : ("｜原因：" + (MeritTitleService.LastGrantReject ?? "未知"))));

                if (granted)
                {
                    InformationManager.DisplayMessage(new InformationMessage(
                        string.Format("{0}：头衔已设为「{1}」", MeritTitleService.DescribeVeteran(record), kind.Name)));
                    if (onChanged != null) onChanged();
                }
                else
                {
                    InformationManager.DisplayMessage(new InformationMessage(
                        "改不了：" + (MeritTitleService.LastGrantReject ?? "未知原因")));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("修改头衔：回调异常", ex);
            }
        }

        /// <summary>「普通头衔（改名字）」：原生输入框改称号（留空 = 清除称号，头衔种类保留）</summary>
        private static void OpenNamePrompt(VeteranRecord record, Action onChanged)
        {
            try
            {
                if (record == null) return;
                string currentName = record.CustomName ?? "";
                var inquiryData = new TaleWorlds.Library.TextInquiryData(
                    titleText: "普通头衔（改名字）",
                    text: string.Format("{0}\n输入他的称呼（留空 = 清除称呼，战功头衔保留）",
                        MeritTitleService.DescribeVeteran(record)),
                    isAffirmativeOptionShown: true,
                    isNegativeOptionShown: true,
                    affirmativeText: "确定",
                    negativeText: "取消",
                    affirmativeAction: new Action<string>(s => OnNameDone(record, s, onChanged)),
                    negativeAction: null,
                    shouldInputBeObfuscated: false,
                    textCondition: new Func<string, Tuple<bool, string>>(s =>
                        s != null && s.Length <= 20
                            ? new Tuple<bool, string>(true, "")
                            : new Tuple<bool, string>(false, "名字不能超过20个字符")),
                    soundEventPath: "",
                    defaultInputText: currentName
                );
                InformationManager.ShowTextInquiry(inquiryData, false, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("修改头衔：打开命名弹窗异常", ex);
            }
        }

        /// <summary>命名回调：空串 = 清除称号；真的变了才写 + 刷面板（口径与旧「授勋命名」一致）</summary>
        private static void OnNameDone(VeteranRecord record, string newName, Action onChanged)
        {
            try
            {
                if (record == null) return;
                string trimmed = newName != null ? newName.Trim() : null;
                bool newEmpty = string.IsNullOrEmpty(trimmed);
                string oldName = record.CustomName;
                bool oldEmpty = string.IsNullOrEmpty(oldName);

                bool changed = !(oldEmpty == newEmpty && (oldEmpty || oldName == trimmed));
                if (!changed)
                {
                    MeritModSubModule.LogInfo(string.Format("[头衔] 改名字：{0} 没有任何变化 ⇒ 跳过",
                        MeritTitleService.DescribeVeteran(record)));
                    return;
                }

                record.CustomName = newEmpty ? null : trimmed;
                record.IsNamed = !newEmpty;
                // ⚠️ 称号的**权威源**还有侍从侧一份（`SquireInfo.CustomPrefix`），不同步会两处各说各话
                MeritPanelVM.SyncSquirePrefix(record, newEmpty ? null : trimmed);

                MeritModSubModule.LogInfo(string.Format("[头衔] 改名字：{0} ⇒ 「{1}」（原「{2}」）",
                    MeritTitleService.DescribeVeteran(record),
                    newEmpty ? "清除" : trimmed,
                    oldEmpty ? "无" : oldName));

                if (onChanged != null) onChanged();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("修改头衔：改名字异常", ex);
            }
        }
    }
}
