using Bannerlord.UIExtenderEx.Attributes;
using Bannerlord.UIExtenderEx.ViewModels;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ViewModelCollection.Encyclopedia.Pages;
using TaleWorlds.Library;

namespace MeritMod
{
    /// <summary>
    /// 百科「人物页」的 VM 扩展：给页面挂一个 `ExecuteSendPigeon` 命令，按钮由
    /// `MeritPigeonPrefabExtension` 注入（`Command.Click="ExecuteSendPigeon"`）。
    ///
    /// ⚠️ 取本体走**公开出口** `EncyclopediaPageVM.Obj`（`_args.Obj` 的只读代理），
    ///   ⛔ 不去反射 `EncyclopediaHeroPageVM._hero`（那是上一版 `EncyclopediaHeroPagePatch` 的历史写法，能不用就不用）。
    /// ⚠️ 业务判据全在 `MeritPigeonService`（唯一出口）；本类**只做"拿人 → 问是否可行 → 弹确认 → 转交"**。
    /// ⚠️ 点击回调里**不做重活**：扣钱与落记录都走 `MeritDeferredAction`，防止在 Gauntlet 回调栈里改状态。
    /// </summary>
    [ViewModelMixin("RefreshValues")]
    public class MeritPigeonEncyclopediaMixin : BaseViewModelMixin<EncyclopediaHeroPageVM>
    {
        public MeritPigeonEncyclopediaMixin(EncyclopediaHeroPageVM vm) : base(vm) { }

        /// <summary>「派遣信鸽」按钮绑定的命令。</summary>
        [DataSourceMethod]
        public void ExecuteSendPigeon()
        {
            try
            {
                Hero hero = null;
                try { hero = (ViewModel as EncyclopediaPageVM)?.Obj as Hero; } catch { }
                if (hero == null) { Hint("这一页不是人物，发不了信。"); return; }

                string reason; int distance; int price;
                if (!MeritPigeonService.CanSend(hero, out reason, out distance, out price))
                {
                    Hint(reason);
                    return;
                }

                string name = DisplayName(hero);
                string text = string.Format(
                    "给{0}送一封信。\n路程 {1}，邮资 {2} 第纳尔，路上大约 1~2 天。\n确定放飞信鸽吗？",
                    name, distance, price);

                InformationManager.ShowInquiry(new InquiryData(
                    "派遣信鸽",
                    text,
                    true, true,
                    "放飞",
                    "算了",
                    () => { MeritDeferredAction.Enqueue(() => MeritPigeonService.Dispatch(hero)); },
                    () => { }), false);
            }
            catch (System.Exception ex)
            {
                MeritModSubModule.LogError("信鸽：按钮命令异常", ex);
            }
        }

        private static string DisplayName(Hero hero)
        {
            try
            {
                if (hero == null) return "他";
                if (hero.Name != null) { string s = hero.Name.ToString(); if (!string.IsNullOrEmpty(s)) return s; }
            }
            catch { }
            return "他";
        }

        private static void Hint(string text)
        {
            try { if (!string.IsNullOrEmpty(text)) InformationManager.DisplayMessage(new InformationMessage(text)); }
            catch { }
        }
    }
}
