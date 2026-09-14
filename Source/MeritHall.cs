using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;

namespace MeritMod.Core
{
    /// <summary>
    /// 荣军院的自建定居点组件（阶段0 探针用最小实现）。
    ///
    /// 【为什么必须自建，而不能直接用原生 Hideout】
    /// · 原生 Hideout 的 MapFaction 固定返回**劫匪派系** ⇒ 我们的据点会被当成劫匪巢穴，
    ///   可能被玩家/AI 当清剿目标、进入"劫匪巢穴"相关原生逻辑 —— 与原版混在一起，不符合设计。
    /// · 自建子类后，类型天然与 Town/Village/Castle/Hideout 区分开，
    ///   为阶段1 的「点击归属判定」提供干净依据（原生按类型判菜单，我们可按自己的类型改判）。
    ///
    /// 反编译依据：
    ///   · SettlementComponent 是 public abstract class : MBObjectBase（SettlementComponent.cs:11）
    ///   · MapFaction 是 public abstract IFaction（SettlementComponent.cs:61）⇒ 必须覆写
    /// </summary>
    public class MeritHall : SettlementComponent
    {
        /// <summary>荣军院不属于任何原生派系（自建，不参与原生派系战争/劫掠/清剿逻辑）。</summary>
        public override IFaction MapFaction => null;
    }
}
