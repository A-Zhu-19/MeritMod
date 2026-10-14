using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.Core;
using TaleWorlds.Localization;
using Helpers;
using MeritMod.UI;

namespace MeritMod
{
    /// <summary>
    /// 【军务台】导航元素 —— 实现 INavigationElement 接口
    /// 仅在部队界面可用，点击后打开/关闭军务台 Hub（GauntletLayer 叠层）
    ///
    /// ⚠️ 2026-10-14（UI-HUB）：底部导航图标（StringId="party"）原本开的是「士兵功勋」，
    ///   现按维护者决议**统一改为开军务台**（IsActive / Tooltip / OpenView 三处同步改），
    ///   士兵功勋面板仍可从军务台的卡片进入。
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

        /// <summary>图标高亮跟随军务台（子面板开着时军务台还在 ⇒ 仍然亮着）</summary>
        public bool IsActive => MeritHubPanelManager.IsOpen;

        public TextObject Tooltip => new TextObject("军务台");

        public bool HasAlert => false;

        public TextObject AlertTooltip => TextObject.GetEmpty();

        /// <summary>
        /// ⚠️ 点一下是"开/关"：军务台开着（含子面板叠着）就整体收起（`CloseAll` 会把子面板一并关掉，
        ///   否则会留下压在上面的子层 ⇒ 表现为"点不动/按键失灵"）。
        /// </summary>
        public void OpenView()
        {
            if (MeritHubPanelManager.IsOpen)
                MeritHubPanelManager.CloseAll();
            else
                MeritHubPanelManager.Open();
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
