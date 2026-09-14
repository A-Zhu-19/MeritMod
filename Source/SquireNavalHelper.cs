using System;
using System.Collections.Generic;
using System.Linq;
using Helpers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Naval;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 侍从部队航海支持（战帆 NavalDLC）：
    /// 1) 建队/击溃重建时按侍从等阶自动配船（1阶Light/2阶Medium/3阶Heavy），保证总运力≥部队人数；幂等，已有船不覆盖。
    /// 2) 大地图指令目标点修正：去定居点时在海上走 PortPosition、陆地走 GatePosition；自算点吸附到当前导航能力可通行面，杜绝直线卡山/卡岸。
    /// 航海基础类型(Ship/ShipHull/ChangeShipOwnerAction)位于游戏核心程序集、v1.3-v1.4 全版本存在；
    /// 未装战帆时文化 AvailableShipHulls 为空，配船整体自动跳过，不会因缺 DLC 崩溃。
    /// </summary>
    internal static class SquireNavalHelper
    {
        private const int MaxShipsPerParty = 20;

        /// <summary>为侍从独立带队部队自动配船。MobilePartyCreated 事件与击溃重建后各调用一次，内部幂等。</summary>
        public static void EnsureShipsForParty(MobileParty mp)
        {
            try
            {
                if (mp == null || !mp.IsActive || mp.LeaderHero == null || !mp.IsLordParty) return;
                Hero hero = mp.LeaderHero;
                if (!SquireManager.IsSquire(hero)) return;
                CultureObject culture = hero.Culture;
                if (culture == null || culture.AvailableShipHulls == null || culture.AvailableShipHulls.Count == 0)
                    return; // 未安装战帆或该文化无船型：无航海能力，整体跳过

                int needed = Math.Max(1, mp.Party.NumberOfAllMembers);
                // 已有船则以其总运力为起点：只增不换（不覆盖玩家手配船），运力已够直接返回
                int capacity = 0, existing = 0;
                if (mp.Ships != null)
                    foreach (Ship es in mp.Ships) { capacity += Math.Max(1, es.TotalCrewCapacity); existing++; }
                if (capacity >= needed) return;

                int rank = SquireRank.GetRank(hero);
                // ShipType 枚举顺序 Light=0/Medium=1/Heavy=2（反编译确认）；该枚举在部分版本核心程序集不可直接引用，用整型比较规避
                int wantIdx = rank >= 3 ? 2 : (rank == 2 ? 1 : 0);
                List<ShipHull> pool = culture.AvailableShipHulls.Where(h => h != null && (int)h.Type == wantIdx).ToList();
                if (pool.Count == 0)
                    pool = culture.AvailableShipHulls.Where(h => h != null).ToList(); // 该档次缺失则用本文化全部船型兜底
                if (pool.Count == 0) return;

                int made = 0;
                while (capacity < needed && (existing + made) < MaxShipsPerParty)
                {
                    ShipHull hull = pool[MBRandom.RandomInt(pool.Count)];
                    Ship ship = new Ship(hull);
                    ChangeShipOwnerAction.ApplyByMobilePartyCreation(mp.Party, ship);
                    capacity += Math.Max(1, ship.TotalCrewCapacity);
                    made++;
                }

                // 已有船却无锚地、且正停在港口：绑定锚地（对齐原生加船流程）
                if (!mp.Anchor.IsValid && mp.CurrentSettlement != null && mp.CurrentSettlement.HasPort)
                    mp.Anchor.SetSettlement(mp.CurrentSettlement);

                if (made > 0)
                {
                    string[] tierName = { "轻型", "中型", "重型" };
                    MeritDebug.Log("侍从航海", string.Format("{0} 按{1}阶({2})新增配船{3}艘(原有{4})，运力{5}/兵员{6}",
                        hero.Name, rank, tierName[wantIdx], made, existing, capacity, needed));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("EnsureShipsForParty异常", ex);
            }
        }

        /// <summary>去定居点的正确交互点：部队当前在海上且该点有港→PortPosition，否则 GatePosition（陆地城门）。</summary>
        public static CampaignVec2 GateOrPortPoint(MobileParty mp, Settlement s)
        {
            if (s == null) return (mp != null && mp.Position.IsValid()) ? mp.Position : CampaignVec2.Zero;
            if (mp != null && mp.IsCurrentlyAtSea && s.HasPort) return s.PortPosition;
            return s.GatePosition;
        }

        /// <summary>把任意自算目标点吸附到部队当前导航能力(陆/海/两栖)可通行的导航面；失败回退自身位置，绝不返回无效点/山体。</summary>
        public static CampaignVec2 SnapNavigable(MobileParty mp, CampaignVec2 target)
        {
            try
            {
                if (mp == null) return target;
                MobileParty.NavigationType nav = mp.NavigationCapability;
                if (target.IsValid() && NavigationHelper.IsPositionValidForNavigationType(target, nav))
                    return target;
                int[] invalid = Campaign.Current.Models.PartyNavigationModel.GetInvalidTerrainTypesForNavigationType(nav);
                CampaignVec2 near = Campaign.Current.MapSceneWrapper.GetNearestFaceCenterForPositionWithPath(
                    mp.CurrentNavigationFace, !mp.IsCurrentlyAtSea, Campaign.MapDiagonal * 0.5f, invalid);
                if (near.IsValid()) return near;
                return mp.Position.IsValid() ? mp.Position : target;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SnapNavigable异常", ex);
                return (mp != null && mp.Position.IsValid()) ? mp.Position : target;
            }
        }

        /// <summary>GetBehaviors 出口统一修正指令目标点：GoToSettlement 补门/港点，点类指令吸附可通行面；EngageParty 等跟部队指令不动。</summary>
        public static void FixDirectivePoint(MobileParty mp, SquirePartyBrain.AiDirective dir)
        {
            if (mp == null || dir == null) return;
            switch (dir.Behavior)
            {
                case AiBehavior.GoToSettlement:
                    if (!dir.Point.IsValid())
                    {
                        Settlement s = (dir.Object as PartyBase)?.Settlement;
                        if (s != null) dir.Point = GateOrPortPoint(mp, s);
                    }
                    break;
                case AiBehavior.GoToPoint:
                case AiBehavior.FleeToPoint:
                case AiBehavior.PatrolAroundPoint:
                    dir.Point = SnapNavigable(mp, dir.Point);
                    break;
            }
        }
    }
}
