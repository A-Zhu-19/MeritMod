using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;

namespace MeritMod.UI
{
    /// <summary>
    /// 英雄功勋面板的一行（玩家 / 家族成员 / 同伴）。
    /// 与 `SquireItemVM` 同一套做法：继承 `VeteranItemVM`（复用名字/战功/状态/头像那套绑定），
    /// 只把"点选"改到英雄面板上。
    /// </summary>
    public class HeroMeritItemVM : VeteranItemVM
    {
        public HeroMeritItemVM(VeteranRecord record, CharacterObject character) : base(record, character) { }

        public override void ExecuteSelect()
        {
            HeroMeritPanelVM.Current?.SelectHero(this);
        }
    }
}
