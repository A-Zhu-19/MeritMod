using System.Xml;
using Bannerlord.UIExtenderEx.Attributes;
using Bannerlord.UIExtenderEx.Prefabs2;

namespace MeritMod
{
    /// <summary>
    /// 在部队界面右面板的升级按钮所在水平容器最前面，一次并排插入四个按钮：
    /// ① 英雄功勋（ExecuteOpenHeroMerit，玩家/家族/同伴）、② 侍从档案（ExecuteOpenSquireArchive）、
    /// ③ 士兵功勋（ExecuteOpenMeritPanel）、④ 战斗职位（ExecuteOpenTitleOverview，2026-09-27 维护者要求「加一个战斗职位总览界面」（当时叫战斗职位管理））。
    /// 用同一个Extension输出一个水平ListPanel，保证四按钮相对顺序100%确定
    /// （避免多个Extension都用Index=0时插入顺序不稳定）。
    /// </summary>
    [PrefabExtension("PartyScreen", "descendant::ListPanel[.//ButtonWidget[@Command.Click='ExecuteOpenUpgradePopUp']]/Children")]
    internal sealed class PartyScreenMeritButtonExtension : PrefabExtensionInsertPatch
    {
        public override InsertType Type => InsertType.Child;
        // 插入到Children最前面（索引0），即升级按钮左边
        public override int Index => 0;

        [PrefabExtensionXmlDocument]
        public XmlDocument ButtonContent
        {
            get
            {
                XmlDocument doc = new XmlDocument();
                // 水平容器包裹三个与升级按钮同尺寸(80x40)的按钮，英雄功勋在左、侍从档案居中、士兵功勋在右
                string xml = @"
<ListPanel WidthSizePolicy=""CoverChildren"" HeightSizePolicy=""Fixed"" SuggestedHeight=""40""
    StackLayout.LayoutMethod=""HorizontalLeftToRight"">
  <Children>
    <ButtonWidget
        Id=""HeroMeritButton""
        DoNotPassEventsToChildren=""true""
        WidthSizePolicy=""Fixed""
        HeightSizePolicy=""Fixed""
        SuggestedWidth=""80""
        SuggestedHeight=""40""
        MarginRight=""4""
        Command.Click=""ExecuteOpenHeroMerit""
        Brush=""Inventory.Tuple.Extension.StockButton""
        UpdateChildrenStates=""true"">
      <Children>
        <TextWidget
          WidthSizePolicy=""StretchToParent""
          HeightSizePolicy=""StretchToParent""
          Brush.FontSize=""16""
          Brush.TextHorizontalAlignment=""Center""
          Brush.TextVerticalAlignment=""Center""
          Text=""英雄功勋"" />
      </Children>
    </ButtonWidget>
    <ButtonWidget
        Id=""SquireArchiveButton""
        DoNotPassEventsToChildren=""true""
        WidthSizePolicy=""Fixed""
        HeightSizePolicy=""Fixed""
        SuggestedWidth=""80""
        SuggestedHeight=""40""
        MarginRight=""4""
        Command.Click=""ExecuteOpenSquireArchive""
        Brush=""Inventory.Tuple.Extension.StockButton""
        UpdateChildrenStates=""true"">
      <Children>
        <TextWidget
          WidthSizePolicy=""StretchToParent""
          HeightSizePolicy=""StretchToParent""
          Brush.FontSize=""16""
          Brush.TextHorizontalAlignment=""Center""
          Brush.TextVerticalAlignment=""Center""
          Text=""侍从档案"" />
      </Children>
    </ButtonWidget>
    <ButtonWidget
        Id=""MeritPanelButton""
        DoNotPassEventsToChildren=""true""
        WidthSizePolicy=""Fixed""
        HeightSizePolicy=""Fixed""
        SuggestedWidth=""80""
        SuggestedHeight=""40""
        MarginRight=""4""
        Command.Click=""ExecuteOpenMeritPanel""
        Brush=""Inventory.Tuple.Extension.StockButton""
        UpdateChildrenStates=""true"">
      <Children>
        <TextWidget
          WidthSizePolicy=""StretchToParent""
          HeightSizePolicy=""StretchToParent""
          Brush.FontSize=""16""
          Brush.TextHorizontalAlignment=""Center""
          Brush.TextVerticalAlignment=""Center""
          Text=""士兵功勋"" />
      </Children>
    </ButtonWidget>
    <ButtonWidget
        Id=""TitleOverviewButton""
        DoNotPassEventsToChildren=""true""
        WidthSizePolicy=""Fixed""
        HeightSizePolicy=""Fixed""
        SuggestedWidth=""80""
        SuggestedHeight=""40""
        Command.Click=""ExecuteOpenTitleOverview""
        Brush=""Inventory.Tuple.Extension.StockButton""
        UpdateChildrenStates=""true"">
      <Children>
        <TextWidget
          WidthSizePolicy=""StretchToParent""
          HeightSizePolicy=""StretchToParent""
          Brush.FontSize=""16""
          Brush.TextHorizontalAlignment=""Center""
          Brush.TextVerticalAlignment=""Center""
          Text=""战斗职位"" />
      </Children>
    </ButtonWidget>
  </Children>
</ListPanel>";
                doc.LoadXml(xml);
                return doc;
            }
        }
    }
}
