using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 【领地级分封 · 据点选择器】（⭐ 2026-10-18 计划书 T7）
    ///
    /// 照 `MeritCombatRolePickerUI` 的写法：`MultiSelectionInquiry` 单选 + 确定/取消。
    /// ⚠️ 失败**不静默**：被拒原因原样进日志 + 一句屏幕提示；成功才提示一句。
    /// ⚠️ 只做"选哪儿"，真正落地一律走 `SquireDomainGrantService.GrantDomain` / `RevokeDomain`（唯一写入口）。
    /// </summary>
    public static class SquireDomainPickerUI
    {
        private const string IdPrefix = "settle:";

        /// <summary>打开「赐予领地」弹窗</summary>
        public static void ShowGrant(Hero squire, Action onChanged)
        {
            try
            {
                string reason;
                if (!SquireDomainGrantService.IsEligible(squire, out reason))
                {
                    MeritModSubModule.LogInfo("[领地] 弹窗被挡：" + (reason ?? "未知"));
                    InformationManager.DisplayMessage(new InformationMessage(reason));
                    return;
                }

                List<Settlement> list = SquireDomainGrantService.GetGrantableDomains(squire);
                if (list.Count == 0)
                {
                    MeritModSubModule.LogInfo("[领地] 弹窗被挡：没有可封的据点");
                    InformationManager.DisplayMessage(new InformationMessage("你名下没有可封给他的城镇或城堡"));
                    return;
                }

                var elements = new List<InquiryElement>();
                for (int i = 0; i < list.Count; i++)
                {
                    Settlement s = list[i];
                    if (s == null) continue;
                    string kind = s.IsTown ? "城镇" : "城堡";
                    elements.Add(new InquiryElement(IdPrefix + s.StringId, SafeName(s), null, true,
                        string.Format("{0}｜{1}", kind, s.OwnerClan != null && s.OwnerClan.Name != null
                            ? s.OwnerClan.Name.ToString() : "（无主）")));
                }

                string who = squire.Name != null ? squire.Name.ToString() : squire.StringId;
                var data = new MultiSelectionInquiryData(
                    titleText: "赐予领地",
                    descriptionText: string.Format(
                        "{0}（军衔 {1}）\n选一处城镇或城堡封给他。\n⚠️ 领地会真的转到他的家族名下（和原生同伴受封一样）；你随时可以在他那里的对话中收回。",
                        who, SquireRank.GetRankName(SquireRank.GetRank(squire))),
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "封给他",
                    negativeText: "取消",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen => OnGrantPicked(squire, chosen, onChanged)),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);

                MBInformationManager.ShowMultiSelectionInquiry(data, pauseGameActiveState: true, prioritize: false);
                MeritModSubModule.LogInfo(string.Format("[领地] 打开「赐予领地」：{0}｜可选 {1} 处", who, elements.Count));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireDomainPickerUI.ShowGrant异常", ex);
            }
        }

        private static void OnGrantPicked(Hero squire, List<InquiryElement> chosen, Action onChanged)
        {
            try
            {
                if (chosen == null || chosen.Count == 0) return;
                string id = chosen[0].Identifier as string;
                if (string.IsNullOrEmpty(id) || !id.StartsWith(IdPrefix)) return;
                Settlement s = Settlement.Find(id.Substring(IdPrefix.Length));
                if (s == null) return;

                string detail;
                if (SquireDomainGrantService.GrantDomain(squire, s, out detail))
                {
                    InformationManager.DisplayMessage(new InformationMessage(
                        string.Format("已把「{0}」封给{1}", SafeName(s),
                            squire.Name != null ? squire.Name.ToString() : "他")));
                    if (onChanged != null) onChanged();
                }
                else InformationManager.DisplayMessage(new InformationMessage(detail ?? "无法授予"));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireDomainPickerUI.OnGrantPicked异常", ex);
            }
        }

        /// <summary>打开「迁移领地」弹窗（村→城/堡 或 城/堡→城/堡；列表排除已占的）</summary>
        public static void ShowMigrate(Hero squire, Action onChanged)
        {
            try
            {
                string reason;
                if (!SquireDomainGrantService.IsEligible(squire, out reason))
                {
                    MeritModSubModule.LogInfo("[领地] 迁移弹窗被挡：" + (reason ?? "未知"));
                    InformationManager.DisplayMessage(new InformationMessage(reason));
                    return;
                }

                List<Settlement> list = SquireDomainGrantService.GetMigratableDomains(squire);
                if (list.Count == 0)
                {
                    MeritModSubModule.LogInfo("[领地] 迁移弹窗被挡：没有可迁的据点");
                    InformationManager.DisplayMessage(new InformationMessage("你名下没有可迁给他的城镇或城堡"));
                    return;
                }

                var elements = new List<InquiryElement>();
                for (int i = 0; i < list.Count; i++)
                {
                    Settlement s = list[i];
                    if (s == null) continue;
                    string kind = s.IsTown ? "城镇" : "城堡";
                    elements.Add(new InquiryElement(IdPrefix + s.StringId, SafeName(s), null, true,
                        string.Format("{0}｜{1}", kind, s.OwnerClan != null && s.OwnerClan.Name != null
                            ? s.OwnerClan.Name.ToString() : "（无主）")));
                }

                string who = squire.Name != null ? squire.Name.ToString() : squire.StringId;
                var data = new MultiSelectionInquiryData(
                    titleText: "迁移领地",
                    descriptionText: string.Format(
                        "{0}（军衔 {1}）\n选一处城镇或城堡，把他的封地迁过去。\n⚠️ 旧封地会撤除（村庄骑士领连带旧村驻军）；他的家族与队伍原样不动。",
                        who, SquireRank.GetRankName(SquireRank.GetRank(squire))),
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "迁到这里",
                    negativeText: "取消",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen => OnMigratePicked(squire, chosen, onChanged)),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);

                MBInformationManager.ShowMultiSelectionInquiry(data, pauseGameActiveState: true, prioritize: false);
                MeritModSubModule.LogInfo(string.Format("[领地] 打开「迁移领地」：{0}｜可选 {1} 处", who, elements.Count));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireDomainPickerUI.ShowMigrate异常", ex);
            }
        }

        private static void OnMigratePicked(Hero squire, List<InquiryElement> chosen, Action onChanged)
        {
            try
            {
                if (chosen == null || chosen.Count == 0) return;
                string id = chosen[0].Identifier as string;
                if (string.IsNullOrEmpty(id) || !id.StartsWith(IdPrefix)) return;
                Settlement s = Settlement.Find(id.Substring(IdPrefix.Length));
                if (s == null) return;

                string detail;
                if (SquireDomainGrantService.TryMigrateFief(squire, s, out detail))
                {
                    InformationManager.DisplayMessage(new InformationMessage(detail));
                    if (onChanged != null) onChanged();
                }
                else InformationManager.DisplayMessage(new InformationMessage(detail ?? "无法迁移"));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireDomainPickerUI.OnMigratePicked异常", ex);
            }
        }

        /// <summary>打开「收回领地」弹窗（列出该家族名下的领地）</summary>
        public static void ShowRevoke(VassalClanRecord rec, Action onChanged)
        {
            try
            {
                List<Settlement> list = SquireDomainGrantService.GetGrantedDomains(rec);
                if (list.Count == 0)
                {
                    MeritModSubModule.LogInfo("[领地] 收回弹窗被挡：该家族没有领地");
                    InformationManager.DisplayMessage(new InformationMessage("他家名下没有城镇或城堡"));
                    return;
                }

                var elements = new List<InquiryElement>();
                for (int i = 0; i < list.Count; i++)
                {
                    Settlement s = list[i];
                    if (s == null) continue;
                    elements.Add(new InquiryElement(IdPrefix + s.StringId, SafeName(s), null, true,
                        string.Format("{0}｜收回后回到你的家族（不扣关系）", s.IsTown ? "城镇" : "城堡")));
                }

                var data = new MultiSelectionInquiryData(
                    titleText: "收回领地",
                    descriptionText: "选一处要收回的领地。\n⚠️ 收回不扣关系，他的家族与骑士领照旧保留。",
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "收回",
                    negativeText: "取消",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen => OnRevokePicked(chosen, onChanged)),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);

                MBInformationManager.ShowMultiSelectionInquiry(data, pauseGameActiveState: true, prioritize: false);
                MeritModSubModule.LogInfo(string.Format("[领地] 打开「收回领地」：可选 {0} 处", elements.Count));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireDomainPickerUI.ShowRevoke异常", ex);
            }
        }

        private static void OnRevokePicked(List<InquiryElement> chosen, Action onChanged)
        {
            try
            {
                if (chosen == null || chosen.Count == 0) return;
                string id = chosen[0].Identifier as string;
                if (string.IsNullOrEmpty(id) || !id.StartsWith(IdPrefix)) return;
                Settlement s = Settlement.Find(id.Substring(IdPrefix.Length));
                if (s == null) return;

                string detail;
                if (SquireDomainGrantService.RevokeDomain(s, out detail))
                {
                    InformationManager.DisplayMessage(new InformationMessage(detail));
                    if (onChanged != null) onChanged();
                }
                else InformationManager.DisplayMessage(new InformationMessage(detail ?? "无法收回"));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireDomainPickerUI.OnRevokePicked异常", ex);
            }
        }

        private static string SafeName(Settlement s)
        {
            try
            {
                if (s != null && s.Name != null) return s.Name.ToString();
            }
            catch { }
            return "（未知据点）";
        }
    }
}
