using System.Xml;
using Bannerlord.UIExtenderEx.Attributes;
using Bannerlord.UIExtenderEx.Prefabs2;

namespace MeritMod
{
    /// <summary>
    /// 家族界面"侍从"折叠头 —— 列表部分。
    /// 顺序：家族 → 侍从 → 同伴（侍从插在 FamilyList 之后，CompanionsList 之前）。
    /// 行模板复用原生 ClanLordTuple，选中/右侧详情/定位/召回/谈话全部走原版逻辑。
    /// removeRootNode=true：去掉包裹用的 Children 根，把内部节点直接插入。
    /// </summary>
    [PrefabExtension("ClanMembers", "descendant::NavigatableListPanel[@Id='FamilyList']")]
    internal sealed class ClanSquireListInsertPatch : PrefabExtensionInsertPatch
    {
        // Append = 插到目标节点之后（同级兄弟），即 FamilyList 之后、CompanionsList 之前
        public override InsertType Type => InsertType.Append;

        [PrefabExtensionXmlDocument(removeRootNode: true)]
        public XmlDocument Content
        {
            get
            {
                XmlDocument doc = new XmlDocument();
                string xml = @"
<Children>
  <NavigationAutoScrollWidget TrackedWidget=""..\SquiresHeader"" />
  <ScrollablePanelFixedHeaderWidget Id=""SquiresHeader"" FixedHeader=""..\..\..\SquiresToggleButton"" WidthSizePolicy=""Fixed"" HeightSizePolicy=""Fixed"" SuggestedWidth=""!Clan.Management.Collapser.Width"" HeaderHeight=""!Clan.Management.Collapser.Height""/>
  <NavigatableListPanel Id=""SquiresList"" DataSource=""{Squires}"" WidthSizePolicy=""CoverChildren"" HeightSizePolicy=""CoverChildren"" HorizontalAlignment=""Right"" StackLayout.LayoutMethod=""VerticalBottomToTop"" UseSelfIndexForMinimum=""true"">
    <ItemTemplate>
      <ClanLordTuple />
    </ItemTemplate>
  </NavigatableListPanel>
</Children>";
                doc.LoadXml(xml);
                return doc;
            }
        }
    }

    /// <summary>
    /// 家族界面"侍从"折叠头 —— 折叠按钮部分。
    /// Prepend 到原生 CompanionsToggleButton 之前（成为其前兄弟），顺序：家族 → 侍从 → 同伴。
    /// ListPanel/WidgetToClose 指向上面注入的 SquiresList，点击即可展开/收起侍从分组。
    /// </summary>
    [PrefabExtension("ClanMembers", "descendant::PartyHeaderToggleWidget[@Id='CompanionsToggleButton']")]
    internal sealed class ClanSquireToggleInsertPatch : PrefabExtensionInsertPatch
    {
        // Prepend = 插到目标节点之前（同级兄弟）
        public override InsertType Type => InsertType.Prepend;

        [PrefabExtensionXmlDocument]
        public XmlDocument Content
        {
            get
            {
                XmlDocument doc = new XmlDocument();
                string xml = @"
<PartyHeaderToggleWidget Id=""SquiresToggleButton"" DoNotPassEventsToChildren=""true"" WidthSizePolicy=""Fixed"" HeightSizePolicy=""Fixed"" SuggestedWidth=""!Clan.Management.Collapser.Width"" SuggestedHeight=""!Clan.Management.Collapser.Height"" CollapseIndicator=""SquireCollapser\SquireCollapseIndicator"" ListPanel=""..\ClanElementsRect\ClanElementsListPanel\SquiresList"" HorizontalAlignment=""Left"" VerticalAlignment=""Top"" Brush=""Clan.Management.Collapser"" RenderLate=""true"" WidgetToClose=""..\ClanElementsRect\ClanElementsListPanel\SquiresList"">
  <Children>
    <ListPanel Id=""SquireCollapser"" WidthSizePolicy=""CoverChildren"" HeightSizePolicy=""CoverChildren"" HorizontalAlignment=""Center"" VerticalAlignment=""Center"">
      <Children>
        <BrushWidget Id=""SquireCollapseIndicator"" WidthSizePolicy=""Fixed"" HeightSizePolicy=""Fixed"" SuggestedWidth=""!Party.Toggle.ExpandIndicator.Width"" SuggestedHeight=""!Party.Toggle.ExpandIndicator.Height"" VerticalAlignment=""Center"" PositionYOffset=""-2"" MarginRight=""5"" Brush=""Party.Toggle.ExpandIndicator"" />
        <TextWidget WidthSizePolicy=""CoverChildren"" HeightSizePolicy=""CoverChildren"" Brush=""Clan.Management.Collapser.Text"" Text=""@SquiresText"" />
      </Children>
    </ListPanel>
  </Children>
</PartyHeaderToggleWidget>";
                doc.LoadXml(xml);
                return doc;
            }
        }
    }
}
