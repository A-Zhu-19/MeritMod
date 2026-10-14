using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 侍从指令的定居点选择弹窗（方案A：单选滚动列表 + 搜索框，跨版本稳定、不与大地图点击交互冲突）。
    /// 烧村：只列【交战国的城镇/城堡】（选定后劫掠其全部附属村庄，村庄太多不直接列）；
    /// 巡逻/驻守：列【己方/中立的城镇/城堡】。
    /// </summary>
    public static class SquireOrderPicker
    {
        /// <summary>弹出烧村目标选择（敌方城镇/城堡）</summary>
        public static void OpenRaidPicker(Hero squire)
        {
            var list = BuildFortificationList(onlyHostile: true);
            if (list.Count == 0)
            {
                InformationManager.DisplayMessage(new InformationMessage("没有可劫掠的敌方城镇或城堡。"));
                return;
            }
            OpenList("选择劫掠目标", "选择一座敌方城镇或城堡，将劫掠其全部附属村庄：",
                list, id =>
                {
                    Settlement s = Find(id);
                    if (s != null && Validate(squire, SquireCommandService.Raid)) SquirePartyBrain.OrderRaid(squire, s);
                });
        }

        /// <summary>弹出袭扰目标选择（敌方城镇/城堡，无需有可劫掠村庄）</summary>
        public static void OpenHarassPicker(Hero squire)
        {
            var list = BuildFortificationList(onlyHostile: true, requireRaidable: false);
            if (list.Count == 0)
            {
                InformationManager.DisplayMessage(new InformationMessage("没有可袭扰的敌方城镇或城堡。"));
                return;
            }
            OpenList("选择袭扰区域", "选择一座敌方城镇或城堡，部队将在其周边巡逻并攻击敌方部队：",
                list, id =>
                {
                    Settlement s = Find(id);
                    if (s != null && Validate(squire, SquireCommandService.Harass)) SquirePartyBrain.OrderHarass(squire, s);
                });
        }

        /// <summary>弹出巡逻目标选择（己方/中立城镇/城堡）</summary>
        public static void OpenPatrolPicker(Hero squire)
        {
            var list = BuildFortificationList(onlyHostile: false);
            if (list.Count == 0)
            {
                InformationManager.DisplayMessage(new InformationMessage("没有可巡逻的城镇或城堡。"));
                return;
            }
            OpenList("选择巡逻区域", "选择一座城镇或城堡，部队将在其周边（含附属村庄）巡逻：",
                list, id =>
                {
                    Settlement s = Find(id);
                    if (s != null && Validate(squire, SquireCommandService.Patrol)) SquirePartyBrain.OrderPatrol(squire, s);
                });
        }

        /// <summary>弹出驻守目标选择（只列己方/友方城镇/城堡，中立城不再出现）</summary>
        public static void OpenGarrisonPicker(Hero squire)
        {
            var list = BuildFortificationList(onlyHostile: false, onlyFriendly: true);
            if (list.Count == 0)
            {
                InformationManager.DisplayMessage(new InformationMessage("没有可驻守的我方或友方城镇/城堡。"));
                return;
            }
            OpenList("选择驻守地点", "选择一座我方或友方城镇/城堡，部队将进城驻守、参与守城：",
                list, id =>
                {
                    Settlement s = Find(id);
                    if (s != null && Validate(squire, SquireCommandService.Garrison)) SquirePartyBrain.OrderGarrison(squire, s);
                });
        }

        /// <summary>弹出斩首目标选择（交战国在世领主，单选）</summary>
        public static void OpenAssassinatePicker(Hero squire)
        {
            var list = BuildEnemyLordList();
            if (list.Count == 0)
            {
                InformationManager.DisplayMessage(new InformationMessage("当前没有可追杀的交战国领主。"));
                return;
            }
            OpenList("选择斩首目标", "选择一名交战国领主，部队将全力追杀，击溃其部队并将其生擒带回：",
                list, id =>
                {
                    Hero t = FindLord(id);
                    if (t != null && Validate(squire, SquireCommandService.Assassinate)) SquirePartyBrain.OrderAssassinate(squire, t);
                });
        }

        /// <summary>构建交战国在世领主列表（排除玩家家族、只取Occupation=Lord）</summary>
        private static List<InquiryElement> BuildEnemyLordList()
        {
            var result = new List<InquiryElement>();
            IFaction playerMapFaction = Clan.PlayerClan?.MapFaction;
            foreach (Hero h in Campaign.Current.AliveHeroes)
            {
                if (h == null || !h.IsLord) continue;
                if (h.Clan == null || h.Clan == Clan.PlayerClan) continue;
                IFaction mf = h.Clan.MapFaction;
                if (playerMapFaction == null || mf == null || !playerMapFaction.IsAtWarWith(mf)) continue;
                string factionName = mf.Name?.ToString() ?? "";
                result.Add(new InquiryElement(h.StringId, string.Format("{0}（{1}）", h.Name, factionName), null));
            }
            return result.OrderBy(e => e.Title).ToList();
        }

        private static Hero FindLord(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            return Campaign.Current.AliveHeroes.FirstOrDefault(h => h != null && h.StringId == id);
        }

        // ============ 内部 ============
        private static List<InquiryElement> BuildFortificationList(bool onlyHostile, bool requireRaidable = true, bool onlyFriendly = false)
        {
            var result = new List<InquiryElement>();
            IFaction playerFaction = Clan.PlayerClan?.MapFaction;
            foreach (Settlement s in Settlement.All)
            {
                if (s == null || s.IsHideout) continue;
                if (!(s.IsTown || s.IsCastle)) continue; // 只列大型定居点（城镇/城堡）
                bool hostile = playerFaction != null && s.MapFaction != null && playerFaction.IsAtWarWith(s.MapFaction);
                if (onlyHostile)
                {
                    if (!hostile) continue;
                    if (requireRaidable)
                    {
                        // 至少还有一座未被烧的附属村才值得列
                        bool hasRaidable = s.BoundVillages.Any(v => v?.Settlement != null
                            && v.Settlement.Village != null
                            && v.Settlement.Village.VillageState != Village.VillageStates.Looted);
                        if (!hasRaidable) continue;
                    }
                }
                else if (onlyFriendly)
                {
                    // 驻守只列「玩家自己拥有」的大型定居点（城镇/城堡）：
                    // 不含同王国其它家族的、也不含友方/中立的。
                    if (s.OwnerClan == null || s.OwnerClan != Clan.PlayerClan) continue;
                }
                else
                {
                    if (hostile) continue; // 巡逻：只排除敌对（中立可巡逻）
                }
                string factionName = s.MapFaction?.Name?.ToString() ?? "";
                string title = string.Format("{0}（{1}）", s.Name, factionName);
                result.Add(new InquiryElement(s.StringId, title, null));
            }
            return result.OrderBy(e => e.Title).ToList();
        }

        private static void OpenList(string title, string desc, List<InquiryElement> elements, Action<string> onSelected)
        {
            var data = new MultiSelectionInquiryData(
                titleText: title,
                descriptionText: desc,
                inquiryElements: elements,
                isExitShown: true,
                minSelectableOptionCount: 1,
                maxSelectableOptionCount: 1,                       // 单选
                affirmativeText: "确定",
                negativeText: "取消",
                affirmativeAction: new Action<List<InquiryElement>>(chosen =>
                {
                    if (chosen != null && chosen.Count > 0 && chosen[0]?.Identifier is string id)
                    {
                        try { onSelected(id); }
                        catch (Exception ex) { MeritModSubModule.LogError("SquireOrderPicker选择回调异常", ex); }
                    }
                }),
                negativeAction: null,
                soundEventPath: "",
                isSeachAvailable: true);                           // 定居点多，开搜索
            MBInformationManager.ShowMultiSelectionInquiry(data, false);
        }

        private static bool Validate(Hero hero, string action)
        {
            string reason = SquireCommandService.GetBlockedReason(hero, action);
            if (string.IsNullOrEmpty(reason))
            {
                MeritModSubModule.LogInfo("[侍从指令] 目标已确认：" + action + "｜" + hero.StringId);
                return true;
            }
            InformationManager.DisplayMessage(new InformationMessage(reason));
            MeritModSubModule.LogInfo("[侍从指令] 目标确认后未执行：" + action + "｜" + reason);
            return false;
        }

        private static Settlement Find(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            return Settlement.All.FirstOrDefault(s => s != null && s.StringId == id);
        }
    }
}
