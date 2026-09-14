using System;
using System.Collections.Generic;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using MeritMod.Core;

namespace MeritMod
{
    /// <summary>
    /// 补丁提亲逻辑：阻止其他领主向我们的侍从主动提亲
    /// 原理：DailyTickClan遍历玩家家族英雄时，对每个英雄调用ConsiderMarriageForPlayerClanMember
    ///       如果该英雄是侍从，Prefix直接返回false跳过，不创建提亲弹窗
    /// 注意：只阻止主动提亲，不影响侍从的结婚能力（IsSuitableForMarriage/CanMarry保持true），
    ///       未来扩展结婚系统时无需修改本补丁
    /// </summary>
    [HarmonyPatch(typeof(MarriageOfferCampaignBehavior), "ConsiderMarriageForPlayerClanMember")]
    public static class MarriageOfferPatch
    {
        /// <summary>日志去重：侍从 StringId → 上次打日志的游戏天。同一侍从每游戏天最多一条。
        /// 原生 ConsiderMarriageForPlayerClanMember 是高频调用（实测每 100~200ms 一批、一次十几行），
        /// 逐次打日志会把 rgl_log 刷满，淹没其它排查线索。</summary>
        private static readonly Dictionary<string, int> _loggedDay = new Dictionary<string, int>();

        static bool Prefix(Hero playerClanHero, ref bool __result)
        {
            try
            {
                if (playerClanHero == null || string.IsNullOrEmpty(playerClanHero.StringId))
                    return true;

                // 侍从身份唯一判定：只认 StringId 前缀（SquireManager），不耦合老兵档案
                if (SquireManager.IsSquire(playerClanHero))
                {
                    __result = false;  // 跳过，不创建提亲
                    // 只在【真正阻止成功】时记日志，且同一侍从每游戏天只打一条（见 _loggedDay 注释）
                    int today = (int)CampaignTime.Now.ToDays;
                    string sid = playerClanHero.StringId;
                    int lastDay;
                    if (!_loggedDay.TryGetValue(sid, out lastDay) || lastDay != today)
                    {
                        _loggedDay[sid] = today;
                        MeritDebug.Log("侍从婚姻", string.Format(
                            "阻止向侍从[{0}]提亲", playerClanHero.Name));
                    }
                    return false;  // 跳过原方法
                }

                return true;  // 非侍从，正常执行
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MarriageOfferPatch异常", ex);
                return true;  // 异常时放行，不影响原生逻辑
            }
        }
    }
}
