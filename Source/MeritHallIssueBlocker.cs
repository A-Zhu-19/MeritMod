using System;
using TaleWorlds.CampaignSystem;

namespace MeritMod.Core
{
    /// <summary>
    /// 荣军院头人「禁止被发任务」（模块2 第一步收口）。
    ///
    /// 【需求】维护者的定位：驻留的侍从头人是**私人头人 / 直控的村庄领导者**，
    ///   他要出现在招募栏位里，但**不接任何原生任务委托**（`Issue`）。
    ///
    /// 【零 patch 实现】反编译核实（v1.4.8）：
    ///   · `Hero.CanHaveCampaignIssues()`（Hero.cs:2028-2038）内部：
    ///       if (Issue != null) return false;
    ///       bool result = true;
    ///       CampaignEventDispatcher.Instance.CanHaveCampaignIssues(this, ref result);
    ///       return result;
    ///   · 事件本体：`CampaignEvents.cs:583/1137`
    ///       private readonly ReferenceMBEvent&lt;Hero, bool&gt; _canHaveCampaignIssues;
    ///       public  static  ReferenceIMBEvent&lt;Hero, bool&gt; CanHaveCampaignIssuesEvent =&gt; ...
    ///   ⇒ 是**带 ref 的可订阅事件**，监听器里把 result 置 false 即可，
    ///     **不需要 Harmony patch**（符合铁律9）。
    ///
    /// 【影响面】`IssuesCampaignBehavior.CreateAnIssueForSettlementNotables`（:229-267）
    ///   遍历 `settlement.Notables` 时会先问 `notable.CanHaveCampaignIssues()`，
    ///   我们返回 false ⇒ 原生不会给侍从头人挂任务。
    ///   ⚠️ 只拦"我们的人"（`IsHallHeadman` = IsHeadman &amp;&amp; squire_ 前缀），
    ///      普通头人与其它名流一律不碰。
    /// </summary>
    public class MeritHallIssueBlocker : CampaignBehaviorBase
    {
        public override void RegisterEvents()
        {
            try
            {
                CampaignEvents.CanHaveCampaignIssuesEvent.AddNonSerializedListener(this, OnCanHaveCampaignIssues);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallIssueBlocker.RegisterEvents异常", ex);
            }
        }

        public override void SyncData(IDataStore dataStore) { }

        private void OnCanHaveCampaignIssues(Hero hero, ref bool result)
        {
            try
            {
                if (!result) return;
                // 荣军院的私人头人：不接受任何任务委托
                if (MeritHallStationService.IsHallHeadman(hero)) result = false;
            }
            catch { /* 拦截器绝不能抛出去影响原生流程 */ }
        }
    }
}
