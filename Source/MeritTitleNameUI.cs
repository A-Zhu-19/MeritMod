using System;
using MeritMod;
using MeritMod.Core;
using TaleWorlds.Library;

namespace MeritMod.UI
{
    /// <summary>
    /// 【头衔】按钮的统一出口 —— 士兵功勋面板与侍从档案面板**共用这一份**。
    ///
    /// ⚠️ 2026-10-05 口径改造：**「头衔」从此只表示称谓**（`VeteranRecord.CustomName`）：
    ///    没有战场效果、**不占名额**、不参与「2 × 家族等级」的战斗职位名额；与**战斗职位**（`MeritCombatRoleKind`）完全分开。
    /// ⚠️ 用原生 `InformationManager.ShowTextInquiry`：零面板改动、v1.3.15 / v1.4 通用。
    /// ⚠️ 留空 = 清除称谓（战斗职位保留）；写入后同步 `SquireInfo.CustomPrefix`（称号的权威源在侍从侧也有一份）。
    /// ⚠️ 前置守卫走 `MeritCombatRoleService.CanEdit`（唯一判据），失败原因写日志 + 一句话提示。
    /// </summary>
    public static class MeritTitleNameUI
    {
        /// <param name="record">目标档案（士兵或侍从的 `VeteranRecord`）</param>
        /// <param name="allowPromoted">士兵面板传 false；侍从面板传 true</param>
        /// <param name="onChanged">真的改动之后的刷新回调（可为 null）</param>
        public static void Show(VeteranRecord record, bool allowPromoted, Action onChanged)
        {
            try
            {
                string reason;
                if (!MeritCombatRoleService.CanEdit(record, allowPromoted, out reason))
                {
                    MeritModSubModule.LogInfo("[头衔] 弹窗被挡：" + (reason ?? "未知"));
                    if (record != null) InformationManager.DisplayMessage(new InformationMessage(reason));
                    return;
                }

                string currentName = record.CustomName ?? "";
                var inquiryData = new TextInquiryData(
                    titleText: "头衔（称呼）",
                    text: string.Format("{0}\n输入他的称呼（留空 = 清除称呼；战斗职位不受影响）",
                        MeritCombatRoleService.DescribeVeteran(record)),
                    isAffirmativeOptionShown: true,
                    isNegativeOptionShown: true,
                    affirmativeText: "确定",
                    negativeText: "取消",
                    affirmativeAction: new Action<string>(s => OnDone(record, s, onChanged)),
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
                MeritModSubModule.LogInfo(string.Format("[头衔] 打开「头衔（称呼）」：{0}｜当前「{1}」",
                    MeritCombatRoleService.DescribeVeteran(record), string.IsNullOrEmpty(currentName) ? "无" : currentName));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("头衔：打开输入框异常", ex);
            }
        }

        /// <summary>输入回调：空串 = 清除称呼；真的变了才写 + 刷面板</summary>
        private static void OnDone(VeteranRecord record, string newName, Action onChanged)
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
                    MeritModSubModule.LogInfo(string.Format("[头衔] 改称呼：{0} 没有任何变化 ⇒ 跳过",
                        MeritCombatRoleService.DescribeVeteran(record)));
                    return;
                }

                record.CustomName = newEmpty ? null : trimmed;
                record.IsNamed = !newEmpty;
                // ⚠️ 称呼的**权威源**在侍从侧还有一份（`SquireInfo.CustomPrefix`），不同步会两处各说各话
                SquireManager.SyncCustomPrefix(record, newEmpty ? null : trimmed);

                MeritModSubModule.LogInfo(string.Format("[头衔] 改称呼：{0} ⇒ 「{1}」（原「{2}」）",
                    MeritCombatRoleService.DescribeVeteran(record),
                    newEmpty ? "清除" : trimmed,
                    oldEmpty ? "无" : oldName));

                if (onChanged != null) onChanged();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("头衔：改称呼异常", ex);
            }
        }
    }
}
