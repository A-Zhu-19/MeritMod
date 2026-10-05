using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;

namespace MeritMod.UI
{
    /// <summary>
    /// 战斗职位面板的一行（持有职位者：在役老兵 / 已晋升的侍从与英雄）。
    /// 与 `HeroMeritItemVM` / `SquireItemVM` 同一套做法：继承 `VeteranItemVM`（复用名字/战功/状态/头像那套绑定），
    /// 只把"点选"改到本面板上 ⇒ 列表样式与英雄功勋、侍从档案 **1:1**。
    /// </summary>
    public class MeritCombatRoleItemVM : VeteranItemVM
    {
        public MeritCombatRoleItemVM(VeteranRecord record, CharacterObject character) : base(record, character) { }

        public override void ExecuteSelect()
        {
            MeritCombatRolePanelVM.Current?.SelectHero(this);
        }
    }
}
