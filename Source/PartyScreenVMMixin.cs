using Bannerlord.UIExtenderEx.Attributes;
using Bannerlord.UIExtenderEx.ViewModels;
using MeritMod.UI;
using TaleWorlds.CampaignSystem.ViewModelCollection.Party;

namespace MeritMod
{
    /// <summary>
    /// 部队界面VM扩展：添加打开士兵功勋面板 / 侍从档案面板的命令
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
        /// 打开侍从档案面板
        /// </summary>
        [DataSourceMethod]
        public void ExecuteOpenSquireArchive()
        {
            SquireArchivePanelManager.Open();
        }
    }
}
