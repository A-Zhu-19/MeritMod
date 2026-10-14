using Bannerlord.UIExtenderEx.Attributes;
using Bannerlord.UIExtenderEx.ViewModels;
using MeritMod.UI;
using TaleWorlds.CampaignSystem.ViewModelCollection.Party;

namespace MeritMod
{
    /// <summary>
    /// 部队界面VM扩展：添加打开【军务台】Hub 的命令。
    ///
    /// ⚠️ 2026-10-14（UI-HUB）：部队界面的 4 个按钮已收拢成 1 个「军务台」入口，
    ///   实际被按钮绑定的是 ExecuteOpenMeritHub。
    ///   下面 4 个旧命令**按维护者要求原样保留**（不删、不重构），只是**不再绑任何按钮**；
    ///   Hub 的 5 张卡片由 `MeritHubPanelVM` 自己的命令打开对应 Manager，两边互不影响。
    ///   ⇒ 以后若要回退入口形态，把 XML 的 Command.Click 换回旧命令名即可，不必改 C#。
    /// </summary>
    [ViewModelMixin]
    public class PartyScreenVMMixin : BaseViewModelMixin<PartyVM>
    {
        public PartyScreenVMMixin(PartyVM vm) : base(vm) { }

        /// <summary>
        /// 打开【军务台】总控面板（部队界面唯一入口按钮绑定的就是它）
        /// </summary>
        [DataSourceMethod]
        public void ExecuteOpenMeritHub()
        {
            MeritHubPanelManager.Open();
        }

        /// <summary>
        /// 打开士兵功勋面板（旧入口命令：保留备用，当前无按钮绑定）
        /// </summary>
        [DataSourceMethod]
        public void ExecuteOpenMeritPanel()
        {
            MeritPanelManager.Open();
        }

        /// <summary>
        /// 打开英雄功勋面板（玩家 / 家族成员 / 同伴）（旧入口命令：保留备用，当前无按钮绑定）
        /// </summary>
        [DataSourceMethod]
        public void ExecuteOpenHeroMerit()
        {
            HeroMeritPanelManager.Open();
        }

        /// <summary>
        /// 打开侍从档案面板（旧入口命令：保留备用，当前无按钮绑定）
        /// </summary>
        [DataSourceMethod]
        public void ExecuteOpenSquireArchive()
        {
            SquireArchivePanelManager.Open();
        }

        /// <summary>
        /// 打开战斗职位面板（当前总战斗职位增益 + 每位持有职位者的战斗职位与战绩，2026-09-27 新增）
        /// （旧入口命令：保留备用，当前无按钮绑定 —— Hub 的「战斗职位」卡片走 MeritHubPanelVM.ExecuteOpenCombatRole）
        /// </summary>
        [DataSourceMethod]
        public void ExecuteOpenTitleOverview()
        {
            MeritCombatRolePanelManager.Open();
        }
    }
}
