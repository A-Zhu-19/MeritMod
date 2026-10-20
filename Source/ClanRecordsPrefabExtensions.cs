using System.Xml;
using Bannerlord.UIExtenderEx.Attributes;
using Bannerlord.UIExtenderEx.Prefabs2;

namespace MeritMod
{
    /// <summary>
    /// 家族界面「服役记录」四页的**顶层标签按钮**（⭐ 2026-10-19 新批次）。
    ///
    /// 设计稿来源：`D:\QQ\侍从家族界面.prototype.html`（8 页签原型）里的 **士兵 / 侍从 / 骑士 / 封臣** 四页。
    ///
    /// ⚠️ **原生标签栏现状**：`成员(0) / 部队(1) / 封地(2) / 其他(3)` 四个**固定宽**按钮
    ///   （`WidthSizePolicy="Fixed"` + `SuggestedWidth="!Header.Tab.Center.Width.Scaled"`），
    ///   我们的「附庸家族」是第 5 个（`Click=4`，2026-10-03 已上线）。
    ///   ⇒ 现在再加 4 个 = 共 **9 个标签**，按原生宽度会溢出，
    ///   ⚠️ 所以这 4 个按钮**不用原生宽度常量**，改成一个更窄的固定值 `SuggestedWidth="150"`。
    ///   📌 **真机若挤压/溢出，只改这一处 `TabWidth` 常量即可**（不用碰任何逻辑）。
    ///
    /// ⚠️ 4 个按钮各自 `CommandParameter.Click = 5/6/7/8` ⇒ 由 `ClanScreenVassalTabPatch` 统一接管
    ///   （转成 `SetGroup(Soldier/Squire/Knight/Vassal)`），**与「附庸家族」共用同一套切页拦截**。
    /// ⚠️ 页容器**只有一个**（`IsVisible="@IsRecordsSelected"`），四页靠 `Group` 换数据
    ///   —— 原型里 2~5 页本来就是"同一套服役记录视图，只是人群不同"（`isServiceTab()`），
    ///   ⛔ 不写四套 XML（那是同一实现长出四个版本）。
    /// </summary>
    [PrefabExtension("ClanScreen", "descendant::ButtonWidget[@CommandParameter.Click='4']")]
    internal sealed class ClanRecordsTabsInsertPatch : PrefabExtensionInsertPatch
    {
        /// <summary>⚠️ 9 个标签的总宽控制点（原生 4 个不变，我们这 4 个用它）</summary>
        public const int TabWidth = 150;

        public override InsertType Type => InsertType.Append;

        [PrefabExtensionXmlDocument(removeRootNode: true)]
        public XmlDocument Content
        {
            get
            {
                XmlDocument doc = new XmlDocument();
                string xml = @"
<Children>
  <ButtonWidget DoNotPassEventsToChildren=""true"" WidthSizePolicy=""Fixed"" HeightSizePolicy=""Fixed"" SuggestedWidth=""150"" SuggestedHeight=""!Header.Tab.Center.Height.Scaled"" PositionYOffset=""6"" Brush=""Header.Tab.Center"" Command.Click=""SetSelectedCategory"" CommandParameter.Click=""5"" IsVisible=""@IsServiceRecordsEnabled"" IsSelected=""@IsSoldierRecordsSelected"" UpdateChildrenStates=""true"">
    <Children>
      <TextWidget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""StretchToParent"" Brush=""Clan.TabControl.Text"" Text=""士兵"" />
    </Children>
  </ButtonWidget>
  <ButtonWidget DoNotPassEventsToChildren=""true"" WidthSizePolicy=""Fixed"" HeightSizePolicy=""Fixed"" SuggestedWidth=""150"" SuggestedHeight=""!Header.Tab.Center.Height.Scaled"" PositionYOffset=""6"" Brush=""Header.Tab.Center"" Command.Click=""SetSelectedCategory"" CommandParameter.Click=""6"" IsVisible=""@IsServiceRecordsEnabled"" IsSelected=""@IsSquireRecordsSelected"" UpdateChildrenStates=""true"">
    <Children>
      <TextWidget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""StretchToParent"" Brush=""Clan.TabControl.Text"" Text=""侍从"" />
    </Children>
  </ButtonWidget>
  <ButtonWidget DoNotPassEventsToChildren=""true"" WidthSizePolicy=""Fixed"" HeightSizePolicy=""Fixed"" SuggestedWidth=""150"" SuggestedHeight=""!Header.Tab.Center.Height.Scaled"" PositionYOffset=""6"" Brush=""Header.Tab.Center"" Command.Click=""SetSelectedCategory"" CommandParameter.Click=""7"" IsVisible=""@IsServiceRecordsEnabled"" IsSelected=""@IsKnightRecordsSelected"" UpdateChildrenStates=""true"">
    <Children>
      <TextWidget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""StretchToParent"" Brush=""Clan.TabControl.Text"" Text=""骑士"" />
    </Children>
  </ButtonWidget>
  <ButtonWidget DoNotPassEventsToChildren=""true"" WidthSizePolicy=""Fixed"" HeightSizePolicy=""Fixed"" SuggestedWidth=""150"" SuggestedHeight=""!Header.Tab.Center.Height.Scaled"" PositionYOffset=""6"" Brush=""Header.Tab.Center"" Command.Click=""SetSelectedCategory"" CommandParameter.Click=""8"" IsVisible=""@IsServiceRecordsEnabled"" IsSelected=""@IsVassalRecordsSelected"" UpdateChildrenStates=""true"">
    <Children>
      <TextWidget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""StretchToParent"" Brush=""Clan.TabControl.Text"" Text=""封臣"" />
    </Children>
  </ButtonWidget>
</Children>";
                doc.LoadXml(xml);
                return doc;
            }
        }
    }

    /// <summary>
    /// 家族界面「服役记录」**整页**（左列表 + 右详情）—— 四个页签**共用**这一个容器。
    /// 锚点与「附庸家族」页相同（`ClanIncome`，Append）⇒ 成为它的兄弟页。
    /// </summary>
    [PrefabExtension("ClanScreen", "descendant::ClanIncome")]
    internal sealed class ClanRecordsPageInsertPatch : PrefabExtensionInsertPatch
    {
        public override InsertType Type => InsertType.Append;

        [PrefabExtensionXmlDocument(removeRootNode: true)]
        public XmlDocument Content
        {
            get
            {
                XmlDocument doc = new XmlDocument();
                string xml = @"
<Children>
  <Widget Id=""MeritRecordsPage"" IsVisible=""@IsRecordsSelected"" WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""StretchToParent"" DoNotAcceptEvents=""true"">
    <Children>
      <Widget DataSource=""{ClanRecords}"" WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""StretchToParent"" DoNotAcceptEvents=""true"">
        <Children>
          <ListPanel WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""StretchToParent"" StackLayout.LayoutMethod=""HorizontalRightToLeft"" DoNotAcceptEvents=""true"">
            <Children>

              <!--═════════ 右：选中者的服役记录（多行文本）═════════-->
              <Widget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""StretchToParent"" MarginLeft=""10"" MarginRight=""290"" IsVisible=""@HasSelection"">
                <Children>
                  <ScrollablePanel Id=""MeritRecordsScroll"" WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""StretchToParent"" MarginRight=""14"" ClipRect=""MeritRecordsClip"" InnerPanel=""MeritRecordsClip\MeritRecordsList"" AutoHideScrollBars=""true"" MouseScrollAxis=""Vertical"" VerticalScrollbar=""..\MeritRecordsBar"">
                    <Children>
                      <Widget Id=""MeritRecordsClip"" WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""StretchToParent"" ClipContents=""true"">
                        <Children>
                          <ListPanel Id=""MeritRecordsList"" WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""CoverChildren"" VerticalAlignment=""Center"" StackLayout.LayoutMethod=""VerticalTopToBottom"" MarginTop=""30"" MarginBottom=""10"">
                            <Children>
                              <TextWidget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""CoverChildren"" HorizontalAlignment=""Left"" Brush=""Clan.RightPanel.Name.SubText"" Brush.TextHorizontalAlignment=""Left"" Brush.FontSize=""20"" Text=""@DetailText"" ClipContents=""false"" />
                            </Children>
                          </ListPanel>
                        </Children>
                      </Widget>
                    </Children>
                  </ScrollablePanel>
                  <ScrollbarWidget Id=""MeritRecordsBar"" WidthSizePolicy=""Fixed"" HeightSizePolicy=""StretchToParent"" SuggestedWidth=""6"" HorizontalAlignment=""Right"" VerticalAlignment=""Center"" MarginRight=""0"" MarginTop=""30"" MarginBottom=""10"" AlignmentAxis=""Vertical"" Handle=""MeritRecordsBarHandle"" MaxValue=""100"" MinValue=""0"">
                    <Children>
                      <Widget WidthSizePolicy=""Fixed"" HeightSizePolicy=""StretchToParent"" SuggestedWidth=""3"" HorizontalAlignment=""Center"" Sprite=""BlankWhiteSquare_9"" AlphaFactor=""0.2"" Color=""#5a4033FF"" />
                      <ImageWidget Id=""MeritRecordsBarHandle"" WidthSizePolicy=""Fixed"" HeightSizePolicy=""Fixed"" SuggestedWidth=""6"" SuggestedHeight=""10"" HorizontalAlignment=""Center"" Brush=""FaceGen.Scrollbar.Handle"" />
                    </Children>
                  </ScrollbarWidget>
                </Children>
              </Widget>

              <!--═════════ 右：空状态 ═════════-->
              <Widget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""StretchToParent"" MarginLeft=""10"" MarginRight=""290"" IsVisible=""@IsEmpty"">
                <Children>
                  <TextWidget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""CoverChildren"" VerticalAlignment=""Center"" Brush=""Clan.RightPanel.Name.SubText"" Brush.TextHorizontalAlignment=""Center"" Text=""@EmptyText"" ClipContents=""false"" />
                </Children>
              </Widget>

              <!--═════════ 左：名单 ═════════-->
              <BrushListPanel WidthSizePolicy=""CoverChildren"" HeightSizePolicy=""StretchToParent"" VerticalAlignment=""Bottom"" MarginTop=""6"" MarginBottom=""9"" MarginLeft=""17"" Brush=""Frame1Brush"" StackLayout.LayoutMethod=""VerticalTopToBottom"">
                <Children>
                  <TextWidget WidthSizePolicy=""CoverChildren"" HeightSizePolicy=""CoverChildren"" HorizontalAlignment=""Left"" MarginLeft=""12"" MarginTop=""12"" MarginBottom=""6"" Brush=""Clan.LeftPanel.Header.Text"" Text=""@TitleText"" ClipContents=""false"" />
                  <Widget Id=""RecordsRect"" WidthSizePolicy=""CoverChildren"" HeightSizePolicy=""StretchToParent"" ClipContents=""true"">
                    <Children>
                      <NavigatableListPanel Id=""ServiceRecordsList"" DataSource=""{Rows}"" WidthSizePolicy=""CoverChildren"" HeightSizePolicy=""CoverChildren"" HorizontalAlignment=""Right"" StackLayout.LayoutMethod=""VerticalTopToBottom"" UseSelfIndexForMinimum=""true"">
                        <ItemTemplate>
                          <ButtonWidget DoNotPassEventsToChildren=""true"" WidthSizePolicy=""Fixed"" HeightSizePolicy=""Fixed"" SuggestedWidth=""585"" SuggestedHeight=""62"" Brush=""Clan.Item.Tuple"" Command.Click=""ExecuteSelect"" IsSelected=""@IsSelected"" UpdateChildrenStates=""true"">
                            <Children>
                              <ListPanel WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""StretchToParent"" MarginLeft=""10"" MarginRight=""12"" DoNotAcceptEvents=""true"">
                                <Children>
                                  <TextWidget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""CoverChildren"" VerticalAlignment=""Center"" Brush=""Clan.Tuple.Name.Text"" Brush.TextHorizontalAlignment=""Left"" Text=""@NameText"" ClipContents=""false"" />
                                  <TextWidget WidthSizePolicy=""CoverChildren"" HeightSizePolicy=""CoverChildren"" VerticalAlignment=""Center"" MarginLeft=""6"" Brush=""Clan.Tuple.Location.Text"" Brush.TextHorizontalAlignment=""Left"" Text=""@WhereText"" ClipContents=""false"" />
                                  <TextWidget WidthSizePolicy=""CoverChildren"" HeightSizePolicy=""CoverChildren"" VerticalAlignment=""Center"" MarginLeft=""6"" Brush=""Clan.Tuple.Location.Text"" Brush.TextHorizontalAlignment=""Left"" Text=""@MeritText"" ClipContents=""false"" />
                                </Children>
                              </ListPanel>
                            </Children>
                          </ButtonWidget>
                          </ItemTemplate>
                        </NavigatableListPanel>
                      </Children>
                    </Widget>
                </Children>
              </BrushListPanel>

            </Children>
          </ListPanel>
        </Children>
      </Widget>
    </Children>
  </Widget>
</Children>";
                doc.LoadXml(xml);
                return doc;
            }
        }
    }
}
