using Bannerlord.UIExtenderEx.Attributes;
using Bannerlord.UIExtenderEx.ViewModels;
using MeritMod.UI;
using TaleWorlds.CampaignSystem.ViewModelCollection.Party;

namespace MeritMod
{
    /// <summary>
    /// 部队界面VM扩展：添加打开士兵功勋 / 英雄功勋 / 侍从档案 / 战斗职位 四个面板的命令
    /// </summary>
    [ViewModelMixin]
    public class PartyScreenVMMixin : BaseViewModelMixin<PartyVM>
    {
        public PartyScreenVMMixin(PartyVM vm) : base(vm) { }

        /// <summary>
        /// 打开士兵功勋面板
        /// </summary>
        [DataSourceMethod]
        public void ExecuteOpenMeritPanel()
        {
            MeritPanelManager.Open();
        }

        /// <summary>
        /// 打开英雄功勋面板（玩家 / 家族成员 / 同伴）
        /// </summary>
        [DataSourceMethod]
        public void ExecuteOpenHeroMerit()
        {
            HeroMeritPanelManager.Open();
        }

        /// <summary>
        /// 打开侍从档案面板
        /// </summary>
        [DataSourceMethod]
        public void ExecuteOpenSquireArchive()
        {
            SquireArchivePanelManager.Open();
        }

        /// <summary>
        /// 打开战斗职位面板（当前总战斗职位增益 + 每位持有职位者的战斗职位与战绩，2026-09-27 新增）
        /// </summary>
        [DataSourceMethod]
        public void ExecuteOpenTitleOverview()
        {
            MeritCombatRolePanelManager.Open();
        }
    }
}
