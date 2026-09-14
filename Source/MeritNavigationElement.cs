using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.Core;
using TaleWorlds.Localization;
using Helpers;
using MeritMod.UI;

namespace MeritMod
{
    /// <summary>
    /// 士兵功勋导航元素 —— 实现 INavigationElement 接口
    /// 仅在部队界面可用，点击后打开士兵功勋面板（GauntletLayer弹窗）
    /// </summary>
    public class MeritNavigationElement : INavigationElement
    {
        public string StringId => "party";

        /// <summary>
        /// 仅在部队界面（PartyState）可用
        /// </summary>
        public NavigationPermissionItem Permission
        {
            get
            {
                bool inPartyScreen = Game.Current?.GameStateManager?.ActiveState is PartyState;
                return new NavigationPermissionItem(inPartyScreen, TextObject.GetEmpty());
            }
        }

        public bool IsLockingNavigation => false;

        public bool IsActive => MeritPanelManager.IsOpen;

        public TextObject Tooltip => new TextObject("士兵功勋");

        public bool HasAlert => false;

        public TextObject AlertTooltip => TextObject.GetEmpty();

        public void OpenView()
        {
            if (MeritPanelManager.IsOpen)
                MeritPanelManager.Close();
            else
                MeritPanelManager.Open();
        }

        public void OpenView(object[] parameters)
        {
            OpenView();
        }

        public void GoToLink()
        {
        }
    }
}
