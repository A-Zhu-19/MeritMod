# MeritMod UI 设计与组件复用指南

> **适用范围**：当前工作区（**Bannerlord 1.5.7**，只维护 `Projects/MeritMod_v1.5.7.csproj` 与 `PrefabTemplates/Panels/*.v1.4.xml`）。
> **这一篇回答**：自有 Gauntlet 面板怎么搭、原生控件怎么用、输入框/下拉框/按钮/动态列表怎么复用、面板生命周期和 ESC/焦点怎么排、哪些坑已经踩过。
> **不是这一篇的范围**：某个具体功能的业务规则（看 `部队编制.md` 等对应文档）；原生界面 Mixin/PrefabExtension 的完整历史（看 `面板与原生界面.md`）。

最后核对：2026-12-26 · MeritMod Fork v0.6.14-fork.1.0.0（上游基线 MeritMod v0.6.14）。历史章节中的 v0.6.x 为分支命名前编号。当前工作区的 18 个 v1.4 面板母本与 15 个 `*PanelManager.cs` 是核对对象。

---

## 1. 先看全景：自有 UI 的装配线

```
PrefabTemplates\Panels\<Name>.v1.4.xml     ← 唯一母本（手改这里）
        │  打包脚本：去掉 .v1.4，复制到
        ▼
Modules\MeritMod\GUI\Prefabs\<Name>.xml    ← 运行时真正加载的部署副本
        │  GauntletLayer.LoadMovie("<Name>", viewModel)
        ▼
Gauntlet 控件树 ← DataSource / @属性 / Command.Click 绑定 → ViewModel → 业务服务
```

### 1.1 文件职责

| 层 | 文件/位置 | 说明 |
|---|---|---|
| 面板母本 | `PrefabTemplates\Panels\*.v1.4.xml` | 控件树、尺寸、颜色、数据源与点击命令都在这里。**只改这里**，不要直接改部署副本。 |
| 打包资源 | `Packaging\SubModule.xml`、`Packaging\GUI\` | 每次打包会复制 `GUI`、`ModuleData` 和全部 v1.4 面板母本。 |
| 画刷 | `Packaging\GUI\Brushes\MeritHub.xml` | `MeritHub.*` 自绘样式：按钮底、行底、不透明弹层、关闭按钮、悬停反馈。 |
| 自绘贴图 | `Packaging\GUI\Sprites\` | 本地 PNG；不是图集资源，必须走自定义 `TextureProvider`（见 §2.4）。 |
| ViewModel | `Source\*PanelVM.cs` / 行 VM 类 | `[DataSourceProperty]` 属性、`Command.Click` 方法、列表重建、过滤、选择状态。 |
| 面板管理器 | `Source\*PanelManager.cs` | `GauntletLayer`、`GlobalLayer` 包装、宿主 Screen、焦点、关闭清理、`LoadMovie`/`ReleaseMovie`。 |
| 每帧入口 | `MeritModSubModule.OnApplicationTick` | 热键、ESC 栈、子面板关闭后的焦点归还等。**只有这里裁决 ESC 的优先级**。 |
| 贴图加载 | `Source\MeritHubArtProvider.cs`、`Merit\*ArtProviders.cs`、`MeritTextureProviderRegistry.cs` | 自定义 PNG → GPU 纹理；v0.6.23 起使用共享缓存。 |
| 延迟动作 | `Source\MeritDeferredAction.cs` | 不能在 UI/事件回调栈里同步做的操作推迟一帧再执行。 |

### 1.2 当前面板母本清单（18 个 v1.4）

`MeritHubPanel`、`MeritPanel`、`SquireArchivePanel`、`SquireCommandPanel`、`SquireRecruitPrefPanel`、`SquirePickerPanel`、
`FormationTodoPanel`、`HeroMeritPanel`、`MeritCombatRolePanel`、`MeritIndustryPanel`、`TerritoryPanel`、`TavernPanel`、
`BatchPromotePanel`、`MarriageCandidatePanel`、`ProficiencyAllocPanel`、`SquireTitleInput`、`UnifiedTitlePanel`、`MeritMapKingdomLabel`。

这 18 个是打包脚本 `build_pack_v1.5.7.ps1` 会收集的全部 v1.4 母本。当前 1.5.7 工程不维护 v1.3 副本，也不编译其它游戏版本；旧 `面板与原生界面.md` 中“五版本、双母本”的描述属于历史基线。

### 1.3 层与焦点（最容易出事的一环）

| 管理器 | 层类型/顺序 | 备注 |
|---|---|---|
| `MeritHubPanelManager` | 宿主 `ScreenManager.TopScreen` 的 Screen 层，`HubLayerOrder = 90` | Hub 自己只管入口墙；子面板是否开着由 `HasOpenChild()` 并集判断。 |
| `SquireCommandPanelManager` | Screen 层 `PanelLayerOrder = 103` | 侍从/战团调度台；可从 Hub 子面板打开，也可在“管理士兵 / 管理装备”关闭后直接挂回 MapScreen（恢复原页面与选中项）。 |
| `SquirePickerPanelManager` | Screen 层 `PanelLayerOrder = 104` | 单选/多选人员面板；`enableSquireFilter=true` 时显示“调度情况”筛选（全部/未调度/已调度，仅战团侍从调度多选启用）。 |
| `SquireRecruitPrefPanelManager` | 全局层 `TopLayerOrder = 1_000_000` | 通常从对话/大地图环境打开；不随宿主 Screen 切换被带走。 |
| `FormationTodoPanelManager` | 全局层 `TopLayerOrder = 1_000_100` | 待办独立窗口；比编制面板高一层，自动弹窗也走这里。 |

**全局层要点**：`GlobalLayer.Layer` 是 protected set，必须写一个 `GlobalLayer` 子类在构造里装 `GauntletLayer`（参考 `SquireRecruitPrefPanelManager` / `FormationTodoPanelManager`）。关闭时先 `ScreenManager.RemoveGlobalLayer(_global)`，再 `TryLoseFocus(_layer)`，最后清空全部句柄和 VM。如果从原生界面/对话上打开，Screen 层会被原生界面带走，必须用全局层。

**Screen 层要点**：打开时记录 `_hostScreen = ScreenManager.TopScreen`；关闭前检查 `IsHostUsable()`，不要对已销毁的 Screen 调 `RemoveLayer`。`Open` 里 `GauntletLayer.LoadMovie` 的返回值是 `GauntletMovieIdentifier`，要判空（`movieId?.Movie == null` 就是加载失败）；关闭时 `ReleaseMovie` 并把所有引用置空。

**ESC 与焦点**：不要在某个 VM 里偷偷判 Escape。`MeritModSubModule.OnApplicationTick` 统一从最高优先级的全局层开始判：

1. 原生 Inquiry 活跃 ⇒ 不碰；
2. `FormationTodoPanelManager.IsOpen` ⇒ 只关待办，不关下面的编制面板；
3. `SquirePickerPanelManager.IsOpen` ⇒ 调 `HandleEscape`；
4. `SquireRecruitPrefPanelManager.IsOpen` ⇒ 关编制面板；
5. Hub 子面板 / Hub 自身按 `MeritHubPanelManager.Tick` 的 `childWasOpen` 状态裁决。

新增上级弹窗时，必须同时把它插到这条优先级链的正确位置，并确认“关闭后把焦点还给谁”。`SquireRecruitPrefPanelManager.RestoreFocus()` 只重建焦点，不会重新加载面板。

**延迟打开**：从 Campaign 事件（每小时/每日 tick、评估产生待审批）里不能直接 `AddGlobalLayer`。统一通过 `MeritDeferredAction.Enqueue(...)` 延后一帧，并在执行前再次检查 `IsOpen`、是否已有我方面板、原生 Inquiry、Campaign/Mission 状态，避免抢焦点或重叠。

---

## 2. 视觉系统（先复用，不够再新增）

### 2.1 面板与色值

| 用途 | 写法/色值 | 备注 |
|---|---|---|
| 全屏遮罩 | `Sprite="BlankWhiteSquare_9" Color="#000000FF" AlphaFactor="0.6"` | 让底下的地图/原生界面变暗。 |
| 面板主体 | 固定宽高居中；`StdAssets\Popup\canvas` + `canvas_gradient` + `TextureProviderName="MeritPanelArt<W>x<H>Provider"` | 自绘底图叠在原生画布上；缺图仍有原生画布兜底。 |
| 内描金线 | `#D8B878FF`、`AlphaFactor="0.55"`（上/左）/ `0.30`（下/右），2px，内缩 8px | 装饰全部在 XML；不要另做图层。 |
| 分隔线 | `<ImageWidget ... Sprite="StdAssets\Popup\divider" />` | 可用高度 18；位置改动前先算与相邻行的垂直空间。 |
| 主标题 | 字号 30，颜色 `#FFE8C0FF` | 见各面板顶部 `TextWidget`。 |
| 区标题 | 字号 17，颜色 `#CCCCCCFF` | 左右列标题。 |
| 次级文字 | `#AAAAAAFF` / `#B8A98FFF` | 说明、提示、行内次要信息。 |
| 选中/强调 | `#F0C060FF` | 比例输入、按钮文字、当前选中索引。 |
| 正向/可升级 | `#90EE90FF` | 右栏可升级兵种或正向状态。 |
| 前置兵种子行 | `#A8BED4FF` + 底 `#101826FF` Alpha 0.55 | “↳ 兵种名 · 前置 Tn · 现有 N 人”。 |
| 禁用/无来源 | `#AAAAAAFF` | 可加入行的 `NameColor`。 |

### 2.2 画刷（`MeritHub.xml`）

| 画刷 | 用法 |
|---|---|
| `MeritHub.ActionButton` | 所有金色主按钮的底（悬停/按下状态由 `UpdateChildrenStates="true"` 带上）。 |
| `MeritHub.PaintedButton` | 放在 `MeritHub.ActionButton` 的按钮子层；真正画 `MeritButtonArtWideProvider`/`MeritButtonArtSquareProvider` 提供的贴图。必须 `DoNotAcceptEvents="true"`。 |
| `MeritHub.ListRow` | 列表行底、展开 `[+]` 按钮、弹层列表项底。 |
| `MeritHub.Popup` | **不透明**下拉弹层底：`#1A140FFF` Alpha 0.985，五个状态齐全。不要再拿 `MeritHub.Card` 当弹层，半透明会透出背后文字。 |
| `MeritHub.CardHover` | 关闭按钮 X 的悬浮提亮层。 |
| `MeritHub.CloseButton` | 全透明关闭按钮热区；X 图形已在面板底图上。 |
| `MeritHub.Card` | 普通卡片/底板；不用于下拉弹层。 |

### 2.3 按钮标准写法

```xml
<ButtonWidget DoNotPassEventsToChildren="true"
              WidthSizePolicy="Fixed" HeightSizePolicy="StretchToParent"
              SuggestedWidth="120" Command.Click="ExecuteSaveTemplate"
              Brush="MeritHub.ActionButton" UpdateChildrenStates="true">
  <Children>
    <TextureWidget WidthSizePolicy="StretchToParent" HeightSizePolicy="StretchToParent"
                   DoNotAcceptEvents="true" Brush="MeritHub.PaintedButton"
                   TextureProviderName="MeritButtonArtWideProvider" />
    <TextWidget WidthSizePolicy="StretchToParent" HeightSizePolicy="StretchToParent"
                Brush.FontSize="14" Brush.TextHorizontalAlignment="Center"
                Brush.TextVerticalAlignment="Center" Text="保存模板" />
  </Children>
</ButtonWidget>
```

- 图标按钮（`[+]` / `[-]`、锁定）可以只用 `MeritHub.ActionButton` 或 `MeritHub.ListRow` + 居中文字，不必都挂贴图。
- `Command.Click` 的解析域是**当前控件的 DataContext**：列表行里的按钮写的是行 VM 的方法，不是根 VM 的方法。把方法放到错误对象上会“有音效、无动作、零报错”。
- 不需要把 `TextureProviderName` 挂到每个按钮上才好看；每多挂一个 `TextureWidget` 就多一个 provider 实例。已做共享缓存（§6），但新增同类装饰前仍先想清楚是否必要。

### 2.4 自绘贴图管线（v0.6.23 起有共享缓存）

1. PNG 放 `Packaging\GUI\Sprites\<子目录>\`；例如按钮 `GUI\Sprites\Buttons\button_wide.png`，面板 `GUI\Sprites\Panels\panel_1100x720.png`。
2. 新增子类继承 `MeritHubArtProviderBase`（或 `MeritPanelArtProviderBase` / `MeritButtonArtProviderBase`），类名就是 prefab 的 `TextureProviderName`；重写 `FileName`、`Tag`，必要时重写 `ModuleSubDir`/`UserSubDir`/`LogPrefix`。
3. 在 `Source\MeritTextureProviderRegistry.cs` 补登记（引擎的 provider 表在模块加载前就建好；不补登记 ⇒ 控件空白且没有异常）。
4. 运行时会镜像到 `Documents\Mount and Blade II Bannerlord\MeritMod\Sprites\...`，再用原生 `CreateTextureFromPath` 读；改图要完全重启游戏。
5. **不要绕过缓存直接 `Texture.CreateTextureFromPath/CreateFromMemory` 在每次刷新/每个控件里建图**。旧实现每个 provider 各载各的，列表重建一次就多一批 `SetTextureAsAlwaysValid` 的纹理且永不释放（详见 §6.1）。新增 provider 只需继承基类，缓存自动生效；日志里首次加载打“①原生路径/就绪”，之后只打一次“复用共享贴图缓存”。

---

## 3. 组件 1：不透明下拉框（`AnimatedDropdownWidget`）

这是当前所有筛选/选择下拉的统一实现，首选复制 `SquireArchivePanel.v1.4.xml` 里的 `SqFilter` 块，或 `SquireRecruitPrefPanel.v1.4.xml` 中任意一个 `Fm*` 块，再按前缀改名。

### 3.1 必须同时替换的路径

打开标签里的路径是**相对本控件根**的控件 Id 链，改名时整条路径一起改：

```xml
<AnimatedDropdownWidget DataSource="{XSelector}" Id="XDropdownParent"
    WidthSizePolicy="Fixed" HeightSizePolicy="CoverChildren" SuggestedWidth="240"
    DropdownContainerWidget="XClipWidget\XContainerWidget"
    ListPanel="XClipWidget\XContainerWidget\XScroll\XClipRect\XList"
    Button="XBtnContainer\XButton"
    CurrentSelectedIndex="@SelectedIndex"
    TextWidget="XBtnContainer\XButton\XSelectedText"
    DropdownClipWidget="XClipWidget"
    ScrollbarWidget="XClipWidget\XContainerWidget\XScrollbar">
  <Children>
    <Widget Id="XBtnContainer" WidthSizePolicy="StretchToParent" HeightSizePolicy="Fixed"
            SuggestedHeight="30" HorizontalAlignment="Center" VerticalAlignment="Center">
      <Children>
        <ButtonWidget Id="XButton" WidthSizePolicy="StretchToParent" HeightSizePolicy="StretchToParent"
                      DoNotPassEventsToChildren="true" Brush="MeritHub.ActionButton" UpdateChildrenStates="true">
          <Children>
            <TextureWidget WidthSizePolicy="StretchToParent" HeightSizePolicy="StretchToParent"
                           DoNotAcceptEvents="true" Brush="MeritHub.PaintedButton"
                           TextureProviderName="MeritButtonArtWideProvider" />
            <ScrollingRichTextWidget Id="XSelectedText" WidthSizePolicy="StretchToParent"
                HeightSizePolicy="StretchToParent" HorizontalAlignment="Center" VerticalAlignment="Center"
                MarginLeft="4" MarginRight="4" Brush.FontSize="14"
                Brush="SPOptions.Dropdown.Center.Text" />
            <!-- 选中文字由 AnimatedDropdownWidget 通过 TextWidget 属性写入；prefab 里不要再写 Text 绑定。 -->
          </Children>
        </ButtonWidget>
      </Children>
    </Widget>
    <Widget Id="XClipWidget" WidthSizePolicy="CoverChildren" HeightSizePolicy="Fixed"
            ClipContents="true" WidgetToCopyHeightFrom="XContainerWidget\XScroll">
      <Children>
        <BrushWidget Id="XContainerWidget" WidthSizePolicy="Fixed" HeightSizePolicy="Fixed"
                     VerticalAlignment="Bottom" SuggestedWidth="260" SuggestedHeight="160"
                     HorizontalAlignment="Center" Brush="MeritHub.Popup">
          <!-- 里面还有 XScroll → XClipRect(MaxHeight) → XList(DataSource="{ItemList}") → ItemTemplate -->
          <!-- 完整骨架直接复制母本；每行 29px；文本 Brush.FontSize=14；弹层不透明 Brush=MeritHub.Popup -->
        </BrushWidget>
      </Children>
    </Widget>
  </Children>
</AnimatedDropdownWidget>
```

（上面为便于阅读省略了 ScrollablePanel/Scrollbar/ItemTemplate 的细节，**不要手写省略版**；以母本实际块为准。）

### 3.2 VM 端最小写法

```csharp
private CampaignOptionSelectorVM _xSelector;
private int _xIndex;

[DataSourceProperty]
public CampaignOptionSelectorVM XSelector { get => _xSelector; set { _xSelector = value; OnPropertyChanged(); } }

// 构造函数里
XSelector = new CampaignOptionSelectorVM(
    new List<string> { "带队侍从", "其他侍从", "全部侍从" }, 0, OnXSelected);

private void OnXSelected(SelectorVM<SelectorItemVM> selector)
{
    if (_rebuildingSelectors) return;
    _xIndex = selector != null ? selector.SelectedIndex : 0;
    Refresh(); // 只重建需要重建的列表，不要重建控件本身
}
```

重建 selector 的时候必须加 `_rebuildingSelectors = true/false` 保护，否则重新赋值 `SelectedIndex` 会回调回来递归刷新。

### 3.3 踩过的坑（照着避）

| 现象 | 原因 | 正确做法 |
|---|---|---|
| 下拉选中文字被截断：“等阶:全…”、“文化:卡拉…” | 按钮宽太窄；按钮宽=容器宽，弹层也窄 | 按钮按最长选项留宽（如 100/144/112/132），弹层容器**单独**更宽（132/208/160/168）；选中文字字号 14、左右边距 4。 |
| 弹层半透明，透出背后列表文字 | 用了 `MeritHub.Card` | 用 `MeritHub.Popup`（不透明），并确认 `BrushButton`/容器没有用旧刷子。 |
| 下拉只能看到一两项 | `MaxHeight="80"` 保留旧值，3 个选项就滚动/截断 | 同步改三处：`ClipWidget` 高度跟随、`ContainerWidget SuggestedHeight`、`ClipRect MaxHeight`（例如 team 300/280、template 320/300，或按实际行数）。 |
| **模板下拉“有遮挡”** | 原生 `AnimatedDropdownWidget` 永远在按钮下方展开（`Button.GlobalPosition.Y + Button.Size.Y`）；模板行原先在面板底部（y≈586），320px 列表越出 720px 面板下沿，被屏幕/面板裁掉 | **把带下拉的工具栏放到有足够下方空间的位置**。v0.6.23 把模板行移到顶部第二行（MarginTop=120，约 y154 结束，下拉可完整落到 y≈474），队列状态文字移到面板底部；不要再企图靠 z-order/透明度解决“底部下拉”。 |
| 打开一个下拉后，点击别处没反应/层级错 | 复制时漏了路径或 Id 重名 | 六个路径字段必须齐全且 Id 唯一；用前缀（`FmTier`、`FmCulture`…）批量替换后跑 Id 重复检查。 |
| 选了选项但 VM 没收到 | 没绑定 `CurrentSelectedIndex="@SelectedIndex"`，或 `SelectedIndex` 改了没通知 | 对照母本；`CampaignOptionSelectorVM` 用 `SelectedIndex`，`OnXSelected` 里按 `SelectedIndex` 更新索引，不要自己维护一份与 UI 脱节的选中态。 |

**宽度/高度速查**（v0.6.23 部队编制右栏）：等阶按钮 100 / 弹层 132 / max 300；文化 144 / 208 / 300；兵种 112 / 160 / 220；范围 132 / 168 / 160；队伍 300 / 380 / 280；模板 300 / 420 / 300。按钮宽之和 + 间距 = 500（右栏宽）。

---

## 4. 组件 2：原生样式文本输入框（`EditableTextWidget`）

当前统一用原生 `CustomBattle.Search.TextBox` 画刷 + 自绘暗底金边容器，不再用旧的巨大 `Review.NameInput.Text` 文本。

### 4.1 标准结构

```xml
<Widget WidthSizePolicy="Fixed" HeightSizePolicy="Fixed" SuggestedWidth="420" SuggestedHeight="30">
  <Children>
    <Widget WidthSizePolicy="StretchToParent" HeightSizePolicy="StretchToParent"
            Sprite="BlankWhiteSquare_9" Color="#17120EFF" AlphaFactor="0.96" />
    <Widget WidthSizePolicy="StretchToParent" HeightSizePolicy="Fixed" SuggestedHeight="1"
            VerticalAlignment="Top" Sprite="BlankWhiteSquare_9" Color="#D5B474FF" AlphaFactor="0.75" />
    <Widget WidthSizePolicy="StretchToParent" HeightSizePolicy="Fixed" SuggestedHeight="1"
            VerticalAlignment="Bottom" Sprite="BlankWhiteSquare_9" Color="#7A5C38FF" AlphaFactor="0.55" />
    <Widget WidthSizePolicy="Fixed" HeightSizePolicy="StretchToParent" SuggestedWidth="1"
            HorizontalAlignment="Left" Sprite="BlankWhiteSquare_9" Color="#7A5C38FF" AlphaFactor="0.55" />
    <Widget WidthSizePolicy="Fixed" HeightSizePolicy="StretchToParent" SuggestedWidth="1"
            HorizontalAlignment="Right" Sprite="BlankWhiteSquare_9" Color="#7A5C38FF" AlphaFactor="0.55" />
    <EditableTextWidget WidthSizePolicy="StretchToParent" HeightSizePolicy="StretchToParent"
        MarginLeft="12" MarginRight="12" MarginTop="4" MarginBottom="4"
        Brush="CustomBattle.Search.TextBox" Brush.FontSize="15"
        Brush.TextHorizontalAlignment="Left" Brush.TextVerticalAlignment="Center"
        Brush.FontColor="#F3E7D0FF"
        RealText="@NameFilterText" MaxLength="24"
        DefaultSearchText="按名称或 ID 筛选"
        KeyboardInfoText="按兵种名称或 ID 筛选" />
  </Children>
</Widget>
```

### 4.2 属性名与行为

- `RealText` 是真实值绑定；`DefaultSearchText` 是占位提示，不是默认值；`KeyboardInfoText` 是键盘提示；**最大长度属性叫 `MaxLength`，不是 `MaxTextLength`**。
- 字号必须用 `Brush.FontSize="15"`，不要只写 `FontSize`；输入框容器本身是 `Widget` 叠四边 1px 线，背景 `AlphaFactor=0.96`，避免透字。
- VM 属性应是普通属性 + `OnPropertyChanged("NameFilterText")`（或 `[DataSourceProperty]`）。如果 setter 要刷新列表：只重建候选行/候选列表，**不要重建输入框控件本身**，否则焦点/光标会丢；并且加入“值没变就 return”，防止 `RealText` 回写造成循环。参考 `SquireRecruitPrefPanelVM.NameFilterText`。
- 输入型操作不要在每次按键触发整表 `Refresh` 重建行；见 §4.3 的原地更新模式。
- `IsEnabled` 可以绑定 bool（例如比例输入框 `IsEnabled="@CanSlide"`）；禁用时用户无法输入，由 VM 判断是否可编辑。

### 4.3 比例整数输入 + 实时滑条（同一套状态）

部队编制左栏每行是“百分比整数输入 + SliderWidget”。关键不是控件本身，而是**不要每动一下重建整张列表**：

```xml
<!-- 整数输入（外层 70px 容器 + 暗底金边 + % 标记） -->
<EditableTextWidget SuggestedWidth="46" MarginLeft="8" MarginTop="3" MarginBottom="3"
    Brush="CustomBattle.Search.TextBox" Brush.FontSize="15"
    Brush.TextHorizontalAlignment="Center" Brush.TextVerticalAlignment="Center"
    Brush.FontColor="#F0C060FF"
    RealText="@PercentInputText" MaxLength="3" IsEnabled="@CanSlide"
    KeyboardInfoText="输入整数百分比 1-100" DefaultSearchText="" />

<!-- 实时滑条：不要 UpdateValueOnRelease=true -->
<SliderWidget WidthSizePolicy="Fixed" SuggestedWidth="424" SuggestedHeight="18"
    HorizontalAlignment="Left" VerticalAlignment="Top" MarginLeft="28" MarginTop="34"
    DoNotUpdateHandleSize="true" IsDiscrete="true"
    MinValueFloat="1" MaxValueFloat="100" ValueFloat="@SliderValue"
    UpdateValueOnRelease="false" IsEnabled="@CanSlide"
    Filler="PercentFiller" Handle="PercentHandle">
  <!-- 底轨 / Filler（BlankWhiteSquare_9） / Handle 见母本 -->
</SliderWidget>
```

VM 端模式（`SquireRecruitPrefItemVM.ApplyPercentFromOwner` + `SquireRecruitPrefPanelVM.SetPercentByKey`）：

1. `_prefs` 存整数权重；`NormalizePercentsTo100()` 始终把全队归一为 100 的整数。
2. `SetPercentByKey(key, target, fromInput)` 只修改 `_prefs`，调 `SetWeightsAsPercents(p)`，再遍历现有 `_configuredRows` 调 `row.ApplyPercentFromOwner(p[i])`。
3. `ApplyPercentFromOwner` 只对 `Percent` / `PercentText` / `BarWidth` / `SliderValue` / `PercentInputText` 发通知；**不调用 `Refresh()`、不重建行 VM**。
4. 手动输入：setter 里 `int.TryParse`，空值/非数字直接返回（保留用户正在输入的内容）；合法整数交给同一个 `SetPercentByKey(key, parsed, true)`；返回后再把输入框归一成实际值（被锁定约束夹取时能立刻看到真实值）。
5. 拖动：`SliderValue` setter 调 `SetPercentByKey(..., fromInput:false)`；`ApplyPercentFromOwner` 会同步输入框，所以拖动时百分比文本和输入框都会实时变。
6. 锁定行、仅剩一个未锁定行：`CanSlide=false`，滑条/输入框同时禁用；拖动不会越过锁定上限。
7. 日志按 450ms 节流（拖动是连续的）；不要每个整数 tick 写一行永久日志。
8. 锁定、增删兵种、切换模板等**离散操作**可以 `Refresh`；拖动和手动输入绝不。

---

## 5. 组件 3：动态高列表、展开子行与筛选

### 5.1 动态行高 + 条件子行

`NavigatableListPanel` 的 `ItemTemplate` 根控件可以是普通 `Widget`；把 `HeightSizePolicy="Fixed"` 与 `SuggestedHeight="@RowHeight"` 绑定到行 VM 的 int 属性，列表就能同时容纳管理行和更矮的只读子行：

```xml
<Widget WidthSizePolicy="StretchToParent" HeightSizePolicy="Fixed"
        SuggestedHeight="@RowHeight" MarginTop="2" MarginBottom="2">
  <Children>
    <Widget IsVisible="@IsConfiguredRow" WidthSizePolicy="StretchToParent"
            HeightSizePolicy="StretchToParent"> ... 主行内容 ... </Widget>
    <Widget IsVisible="@IsPrerequisiteRow" WidthSizePolicy="StretchToParent"
            HeightSizePolicy="StretchToParent"> ... 紧凑子行 ... </Widget>
  </Children>
</Widget>
```

- 状态（例如 `_expandedPrereqKeys`）放根 VM，不要放行 VM；根 VM `Refresh` 重建 `ConfiguredRows` 时按 key 重新插入展开子行。
- 基础行用 `RowKind` 区分（Configured/Troop/GroupHeader/Prerequisite…），而 `IsConfiguredRow`、`IsPrerequisiteRow`、`RowHeight` 等只读属性供绑定。
- 子行不可点、不可拖、不可锁、不可移除；不要给它挂只对主行有意义的 `Command.Click`。
- 行内点击方法（`ExecuteTogglePrerequisites`、`ExecuteSelect` 等）必须在**行 VM** 上。
- 展开时只在需要时扫描一次名册并构造统计字典；不要每次 `Refresh` 全量扫名册。`FormationCatalog.PrerequisiteTroops`（升级树全部正规祖先，不限阶级、不含目标自身）结果和升级反向图都做了缓存，`Invalidate()` 时清空。v0.6.22 曾错误地只保留同阶祖先，导致高阶兵没有 `[+]`、看不到前置；v0.6.25 已改回与引擎「前置」人数一致的全祖先口径。

### 5.2 筛选：可见列表 ≠ 选中集合

`SquirePickerPanelVM`（战团侍从调度多选）的经验：

- 保留 `_allItems` 作为唯一全量真源，`Items` 只是当前筛选的可见子集；切换筛选只替换 `Items`（`MBBindingList`）。
- `SelectionCountText`、上限判断、`ExecuteConfirm` 全部遍历 `_allItems`，不要遍历 `Items`；否则切换筛选会把隐藏的已选成员丢掉，确认时漏提交。
- **“调度情况”筛选（v0.6.24 起，仅此多选 picker）**：`0=全部（默认）`、`1=未调度（不在本战团成员名单）`、`2=已调度（当前在本战团）`。筛选字段 `SquirePickerOption.IsDispatched` 由 `ExecuteWbRosterManage` 按 `inThis = wb.MemberHeroIds.Contains(heroId)` 构建时冻结，不要在筛选时反复查战团。
- 已调度成员在打开时 `InitialSelected=true`（左金条 + 右侧 `@SelectMark` 的 ✓ + “已调度 · 可移出”）；中栏 `MarginRight` 130→164 给 28px 勾选列让位（右栏保持 122px）。点它取消勾选（✓ 消失）、再点「确认调动」即由回调按 `oldIds − newSet` 调 `RemoveMemberFromWarband` 移出。切换“未调度”筛选只隐藏该行，不丢它的选中状态；要移出必须先切到“全部/已调度”取消勾选。
- 侍从调度台自己的筛选仍是 `0=带队侍从（默认）`、`1=其他侍从（全部−带队）`、`2=全部侍从`，它是另一套 selector（`SquireCommandPanelVM.FilterSelector`），别和战团调度的“调度情况”混用；档案面板的「存活/阵亡」与「全部/带队/其他」仍是 AND。
- 若 picker 不显示筛选，也给它一个非空 selector 并让 `ApplySquireFilter` 在 `_enableSquireFilter=false` 时放行全部，避免隐藏控件的数据源为 null。

### 5.3 其余可复用行/菜单模式

- **组头行**：右栏文化组用 `RowKind.GroupHeader`，点整行 `ExecuteSelect` → `ToggleGroup`；`NameText` 可带 `[+]/[-]`，NameColor 用强调金。
- **空态/提示**：`CountText`、`HintText`、`QueueText` 都是纯 VM 字符串；不要让空列表去撑一个可见空框。提示行在列表空时直接显示“无…”文案。
- **右栏标题/计数**：随筛选变化重新计算并 `OnPropertyChanged`；不要只改列表不更新计数。
- **只读摘要与根 VM**：`Plan.LastSummary`、`QueueText`、`HintText` 统一由 VM 生成；不要把业务字段拼装散落在 prefab 的多个 `TextWidget` 里。
- **展示层不要把存档 ID 直接拼给玩家**：`VeteranHistoryEntry.EntryType==6` 的 `TransferFromTroop/TransferToTroop` 存的是兵种 StringId；`ToHistoryText()` 显示时经 `FormationService.CatalogName(id)` 翻成当前语言的兵种名（旧档无需迁移；目录不可用才回退 ID）。同理，凡展示 `TroopId / HeroStringId / SettlementId` 的文本都要走各自的名字解析函数。
- **模板只展示名称，且名称非空唯一（v0.6.25）**：模板下拉与模板状态只显示 `t.Name`，不要再拼 ` · 修订 N`；模板改名/保存前先用 `FormationTemplates.TryNormalizeName` 校验 1~30 字（去首尾空白），再用 `NameExists(name, t.Id)` 查重（Trim 后不区分大小写）。空名不得自动生成 `队伍·编制 N` 之类的名字，也不得创建模板；重名直接提示并保持面板不动。后端 `SaveAsTemplate` 对空/重名返回 `null`，`Rename` 返回 `bool`，UI 与后端双重拦截；内部 `Revision` 仍用于跟随刷新与日志/存档，不再做成玩家可见文案。
- **选中行最低人数输入框（v0.6.25）**：底部原来「最低-1 / 最低+1」两个按钮已删；改为一个 `EditableTextWidget`，绑定根 VM 的 `@SelectedMinimumInput`（`RealText`，`MaxLength=3`，`IsEnabled="@HasSelectedConfigured"`），样式复用行内百分比输入（暗底、金边、`CustomBattle.Search.TextBox`、单位“人”）。输入完整整数 0–999 即原地生效并夹到范围；空/非数字不提交。`SetSelectedMinimum` 只更新 `_draftMinimum[key]`、`_draftDirty` 和选中行 `ApplyMinimumFromOwner(target)`（更新“最低 N [· 无来源]”文本），不 `Refresh`、不丢焦点。换选/刷新由 `SyncSelectedMinimumInput` 回填当前行值；无选中行时清空并禁用。
- **三态整编保护与「恢复自动」（v0.6.26；v0.6.30 阵亡/已遣散士兵不显示按钮）**：`MeritPanelVM` 的 `FormationProtection` 是 0自动 / 1手动保护 / 2手动解除 三态；原“禁止整编”按钮只按最终 bool 在 1↔2 间切换，0 一旦离开就没有入口回去。现在 `ShowFormationProtectionControls` = 选中记录 `Record != null && Record.IsAlive`，主按钮 `IsVisible="@ShowFormationProtectionControls"`：阵亡、已遣散或无选中时不显示；`IsFormationProtectionManual` = `选中记录.IsAlive && FormationProtection != Auto`，仅存活且手动状态下在按钮旁显示「恢复自动」（`IsVisible="@IsFormationProtectionManual"`，`Command.Click="ExecuteResetFormationProtectionAuto"`）；点击调 `FormationService.SetProtection(v, Auto)` 并通知 `FormationProtectionButtonText`/`IsFormationProtectionManual`，按“已赐名或有战斗职位”重算最终是否受保护并说明结果。`SelectedVeteran` 切换必须通知 `ShowFormationProtectionControls`、`FormationProtectionButtonText`、`IsFormationProtectionManual`。两个 Execute 方法遇到非存活记录时提示“已阵亡/已遣散，无需设置…”并直接返回，不写字段。底栏新增按钮 110 宽 + `MarginRight=12`，原保护按钮 `MarginRight` 40→12，总宽 1064/1100（隐藏时更短），不要加到溢出。
- **军务台顶部固定复用调度台侍从模式的 CountText（v0.6.27 初版 / v0.6.28 按澄清修正）**：Hub 顶部不再自建统计、也不显示战团模式统计，固定为 `部队界面功能总入口 · 侍从 {shown}/{alive} 人｜独立带队 {cur}/{cap}｜战团 {N} 支`。`SquireCommandPanelVM` 提供 `BuildSquireSummaryTextForFilter(filterIndex)`（0=带队侍从/1=其他侍从/2=全部侍从；`alive` 与 `total` 同口径，`shown` 与 `RefreshSquires` 的 `list.Count` 同口径）与 `BuildDefaultSquireSummaryText()`（筛选 0 wrapper）；`FormatSquireCountText` 为唯一格式。`RefreshSquires` 设置 `CountText` 后调 `MeritHubPanelManager.NotifyDispatchView(_filterIndex)`；`RefreshWarbands` **不调用**。Manager → Hub VM `SetDispatchFilterState(filterIndex)`，Hub VM 只记 `_dispatchFilterKnown/_dispatchFilterIndex` 并在 `Refresh()` 用 `BuildSquireSummaryTextForFilter` 重算（从未开过调度台用默认筛选 0；新开 Hub 重置）。因此切到战团模式时 Hub 顶部保持侍从行不做战团统计，切回侍从（`RefreshSquires` 用当前筛选索引）或改筛选时同步为当前侍从行；关闭调度台后返回 Hub 仍按最后侍从筛选重算。Hub 日志为 `[军务台] 调度台顶部统计：…`。

### 5.4 原生管理界面关闭后返回来源面板（管理士兵 / 管理装备）

从 `SquireCommandPanelManager.RequestNative` 进入原生界面时，**调度台会被关闭**，所以要在关闭前保存现场并在原生界面退栈后重开：

1. `var panelState = _vm.CaptureState()`：记录侍从/战团模式、菜单、选中侍从、选中战团与成员、筛选索引。
2. `MeritHubPanelManager.CloseAll(); Close();`；若来源是 `PartyState`，先 `PartyScreenClosePatch.ForceClosePartyPresentation(true,false)` 并等旧 `PartyState` 退出；若已经是 `MapState`（上一次返回后挂在地图上），直接进入第 3 步（`Troops` 与 `Equipment` 都允许）。
3. `MeritDeferredAction` 中调用 `SquireCommandService.OpenNative(hero, action)`；返回 true 后再写 `_pendingReturn = panelState; _pendingReturnKind = action; _returnArmedAt = TickCount`。**一定要在打开成功之后才登记**——否则旧界面强关时的 hook 会误触发返回。
4. 关闭信号分两条：`Troops` 走 `PartyScreenClosePatch.Postfix(bool isForced,bool fromCancel)` → `SquireCommandPanelManager.OnPartyScreenClosed(fromCancel)`；`Equipment` 走 `InventoryVMFinalizePatch.Postfix`（`SPInventoryVM.OnFinalize`，Done/Cancel 共同出口）→ `OnInventoryScreenClosed()`。两个 hook 都只在自己 `_pendingReturnKind` 匹配时才继续；Inventory 的 `OnFinalize` 也会被仓库/交易/战利品界面触发，必须用 kind 过滤。
5. `BeginReopenAfterNative` 清掉 pending（防重入）并 `MeritDeferredAction.Enqueue`；`TryReopenAfterNative` 逐帧等到 `ActiveState` **既不是 `PartyState` 也不是 `InventoryState`**、`TopScreen` 可用、无 Inquiry、无其它我方面板，再 `Open(panelState)`（内部 `RestoreState` 恢复选择并 Refresh），并显示返回反馈。8 秒超时放弃，已有其它界面则让位。
6. 返回后的调度台宿主是 `MapScreen`；再次点管理士兵/装备仍可走同一条链。超过 60 秒未收到关闭信号的 pending 作废。

**反面教材**：只对 `Troops` 写 pending；`OnPartyScreenClosed` 不判 kind 就消费 pending（Inventory 关闭不会触发 Party hook，但其它 Party 关闭可能误消费）；`OnFinalize` 里不判 kind 就重开（仓库/交易关闭也会弹调度台）；`ActiveState` 只等 `PartyState` 不等 `InventoryState`（会在关闭动画/退栈过程中重开，宿主异常）。

---

## 6. 显存/性能与生命周期（v0.6.23 重点）

### 6.1 D3D11 “create_render_texture 内存资源不足”根因与修复

**实机证据（v0.6.22，用户日志）**：一次约 15 分钟的会话里：

- `[按钮贴图] 横向绘制按钮 就绪：560x140` 出现 **198 次**；仅这张图的原始 RGBA 就 `198 × 560 × 140 × 4 ≈ 59.2 MB`（不含驱动/对齐/mip 开销）；
- 同一张 `1100x720` 面板底图在 16:42、16:48 多次重新加载；
- 16:49:15 面板停留/操作时又连续加载一批按钮纹理，随后 D3D11 报 `rglGPU_device_d3d11::create_render_texture 内存资源不足`。

**根因**：`TextureWidget` 自己持有一个 `TextureProvider` 实例。旧 `MeritHubArtProviderBase.OnGetTextureForRender` 是**每个 provider 实例**第一次取图时 `Texture.CreateTextureFromPath(...)` + `SetTextureAsAlwaysValid()`，生成 `TaleWorlds.TwoDimension.Texture` 后保存在实例里；`TextureProvider.Clear` 不释放，provider 断开后旧的 engine 纹理也没有任何释放点。列表 `Refresh` 会重建行里的按钮 `TextureWidget`，于是每次刷新所有按钮都合法地又创一张同图纹理。旧的“单 provider 缓存”只解决了同一个控件，不解决“同图 N 个控件 + 多次重建”。这不是 GC 能回收的托管对象，而是引擎纹理（原生 GPU 资源）。

**修复**：`MeritHubArtProviderBase` 增加进程级 `SharedCache`，key = `ModuleSubDir|UserSubDir|FileName`，值是共享的 `Engine.Texture` + `TwoDimension.Texture` 包装；同一张图的所有 provider 复用同一个 wrapper：

- 缓存命中：直接 `_wrapped = cached.Wrapped`，不再 `CreateTextureFromPath`，不再新建 GPU 纹理；
- 未命中：加载一次、`SetTextureAsAlwaysValid()`、写入缓存；并保留 `①原生路径 → ②CreateFromMemory → ③LoadTextureFromPath` 的兜底和日志；
- 若缓存条目 `Engine.IsReleased`：移除并重新加载（防引擎主动释放后的悬空使用）；
- 每个 key 只在第一次缓存命中时打一行“复用共享贴图缓存”，首次加载仍有“①原生路径/就绪”；新增贴图不再会在每次刷新时反复出现“①原生路径”。
- `SetTargetSize` 的尺寸日志也改为“provider 类型 + 布局尺寸”全局只记一次（原先每个按钮实例各记一次，会把真正有用的加载次数淹没）。
- 缓存纹理不能 `Release`：多个控件共享；`AlwaysValid` 让它们保留到进程结束；缓存规模被“不同贴图文件数”封顶（不是控件数/刷新次数）。

**验收方法**：重启游戏后进入编制面板并反复筛选/展开/刷新 5–10 分钟，日志里同一贴图应只出现一次“①原生路径/就绪”，之后只有一次“复用共享贴图缓存”；不应再出现几十次 `560x140 就绪`。这是残余风险最低的判定；真实 GPU 占用仍建议用外部监控复核（本次未实机复测）。

### 6.2 其他 UI 性能红线

| 红线 | 理由/替代 |
|---|---|
| 不在 `OnApplicationTick` 里做全表重建、`FormationParties.All()`、扫全量 `Veterans` | 每帧只做低成本状态判断；列表刷新由明确事件驱动。 |
| 不在拖动滑条/手动输入的每次变化里 `Refresh()` | 重建行与子控件会断拖动、丢焦点，并制造大量控件/纹理 churn。用原地 `ApplyPercentFromOwner`（§4.3）。 |
| 不在 `OnGetTextureForRender` 里每次新建纹理 | 走共享缓存的 provider；不要在 ItemTemplate 里放无谓的 `TextureWidget`。 |
| 不在每帧/每次 tick 写永久日志 | 拖动日志 450ms 节流；小时推进 ≥25ms 才写 `[性能]`；缓存复用每个 key 只写一次。 |
| 不在每帧重复解析 MCM 字符串/全量升级图/名册 | 热键缓存解析结果；升级反向图 + 前置结果缓存；名册只在展开时分组一次；每小时老兵按队伍分组一次。 |
| 不在没有必要时重建所有 selector | 过滤/展开只需重算列表时，不重建右侧或其它 selector；`Refresh` 内重建 selector 必须有 `_rebuildingSelectors` 保护，避免回调递归。 |

> 业务层的性能优化（小时推进 `HourlyTick` 一次扫计划、`ActiveRecordsByParty`、`ProcessPendingEvaluations` 一次建 `ctxByKey` 等）详见 `部队编制.md` §14，别在本篇另写一套。

### 6.3 层/控件清理检查

- 关闭：移除 global layer（或用宿主 Screen `RemoveLayer`）、`TryLoseFocus`、`ReleaseMovie`、`_vm.OnFinalize()`（如 VM 有）、全部句柄/回调置空。
- 可选地检查日志中是否反复出现“打开…”而没有对应“关闭…”。`ScreenManager.AddGlobalLayer` 前再次检查 `IsOpen`，`Open` 失败路径也要 `Cleanup`。
- 行列表重建只替换 `MBBindingList` 数据源；不要每次刷新都去重新 `LoadMovie`/重建 layer（除非确实要换面板）。
- 弹出层/自动待办窗口必须走当前 ESC 优先级；关闭时 `SquireRecruitPrefPanelManager.RestoreFocus()` 仅当主面板仍存在时自行处理，不要无条件 `TrySetFocus` 到已释放层。

---

## 7. 布局与空间感（v0.6.23 部队编制蓝图）

当前 `SquireRecruitPrefPanel`（1100×720，自绘底图）的实际布局，是这套组件最完整的参考：

| 区域 | 位置/高度 | 说明 |
|---|---|---|
| 标题/副标题 | y12–64 / y62–82 | 左右居中；副标题字号 15。 |
| 顶部第一行：队伍/自动/保存/待办 | y85–115（高 30） | 队伍下拉按钮 300、弹层 380；自动按钮 130、保存按钮 150、待办 110。 |
| 顶部第二行：模板工具栏（**v0.6.23 移上来**） | y120–154（高 34） | 标签 40 + 模板下拉 300（弹层 420，高 320） + 模板名输入 280 + 保存模板 120 + 删除模板 110 + 模式提示 166。 |
| 左右列 | y164 起，底部距 140（约到 y580） | 左列宽 500、竖线 3、右列宽 500，左右各 margin 24。 |
| 左列标题 / 列表 | y164 / y196 起 | 标题 17；列表 `MarginBottom=44` 给底部“最低±”按钮；列表 `RowHeight` 主行 82、前置子行 30，根 margin 上下 2。 |
| 右列标题 + 筛选两行 | y164 / y196–220 / y230–254 | 第一行名称输入 420 + 清除 72；第二行等阶 100 / 文化 144 / 兵种 112 / 范围 132（间距各 4，总宽 500）；列表从 y260 起。 |
| 底部队列状态 | 底距 110，高 20（约 y590–610） | `@QueueText`；v0.6.23 从顶部迁下来，给模板行腾位置。 |
| 提示 | 底距 62，高 30（约 y628–658） | 12 号、`#B8A98FFF`；显示操作提示/待办二次确认。 |
| 关闭按钮 | 底距 10，高 40（约 y670–710） | 居中，宽度 160。 |

**布局硬规则**：

1. **带下拉的行必须在按钮下方留出弹层高度 + 余量**。`AnimatedDropdownWidget` 向下展开，不可用“提高 z-order/改不透明底”解决出屏。模板行从底部移到 y120 就是因为 320px 弹层需要约 480px 的下方空间；不要再把它移回底部。
2. 右侧宽 500：四个筛选按钮宽度 + 3×4 间距 = 500；弹层宽度可以大于按钮（用于完整显示选项），但要保证居中后仍在面板内（如范围按钮 132、弹层 168：x=944..1076，弹层 926..1094，面板 1100 内）。
3. 列容器 `MarginBottom=140` 是给底部三行留位；改底部结构时重新算：内容区底 ≈ `720 - MarginBottom`，提示/关闭不能和它重叠。
4. 输入框字号 14–15；标题 30、区标题 17、正文 13–16、提示 12；避免旧 `Review.NameInput.Text` 那种过大的字体撑坏行高。
5. 控件树用固定宽/高 + `HorizontalAlignment`/`VerticalAlignment` 时，先在纸上加一遍 x/y；图上“看起来能放”不等于 Gauntlet 不裁切。所有新行都按“最大选项长度 + 左右边距 + 箭头”预留。

**侍从调度台顶部对齐（v0.6.24）**：筛选与“切换战团调度”按钮在**同一行**：都从 y=108 开始、高 36。筛选组 = 标签 40 + 间距 4 + 按钮/弹层 210/240（`MarginLeft=25`，x=25..279）；切换按钮宽 220、`MarginLeft=287`（x=287..507，距右侧详情区 x=515 留 8px）。`CmdFilter2BtnContainer` 高度 30→36，筛选标签改为 `HeightSizePolicy="StretchToParent"`；不要再把“筛选”标签+下拉做成竖排或保留旧的 y=100 竖排布局。侍从调度台自己的筛选选项仍是带队/其他/全部；战团调度 picker 的“调度”筛选是另一回事（§5.2）。 **v0.6.28/29 补漏**：拆为 `MhSwitchToWarbandButton`（侍从模式，MarginLeft=287）与 `MhSwitchToSquireButton`（战团模式）两个按钮；v0.6.29 最终确认两者共用**同一布局位置**，均 MarginLeft=287、220×36、MarginTop=108，只随 IsSquireMode/IsWarbandMode 切换显隐和文字（v0.6.28 曾把切回按钮左移到 25，已改回 287）。
**最低人数输入（v0.6.25）**：底部行总宽 500：标签“选中行最低人数”126 + 输入容器 100 + 间距 10 + 提示“0-999，输入即生效”150。输入容器内 `EditableTextWidget` 宽 68、左距 8、右距由宽 100 与“人”16+右边距 5 留出；不要改回两个 92px 按钮，也不要把它挪进行模板（它不是行内控件，值跟随当前选中行）。

---

## 8. 新增一个面板/组件的标准步骤

1. **先查能否复用**：优先复制现有下拉（`SquireArchivePanel` 的 `SqFilter`）、输入框（`SquireRecruitPrefPanel` 的模板名/百分比输入）、按钮（§2.3）或列表行（§5.1）。不要为“看起来像”另创一套组件。
2. **母本**：新建/修改 `PrefabTemplates\Panels\<Name>.v1.4.xml`；控件 Id 加唯一前缀；DataSource/Command.Click/属性名先在 VM 侧确定。
3. **VM**：属性加 `[DataSourceProperty]`；Command.Click 同名 public 方法；列表重建入口做保护；必要状态放根 VM，行 VM 只放展示和行内命令。
4. **Manager**：参考 `SquireRecruitPrefPanelManager.cs`（全局层）或 `SquireCommandPanelManager.cs`（宿主 Screen 层）；`LoadMovie` 产物判空，关闭释放全部句柄。
5. **工程与打包**：
   - 把新增 `.cs` 加入 `Projects\MeritMod_v1.5.7.csproj` 的 `<Compile Include="..\Source\..."/>`；
   - 母本放 `PrefabTemplates\Panels\*.v1.4.xml` 后打包脚本会自动复制；若是“必需面板”，同时更新 `build_pack_v1.5.7.ps1` 的 `$requiredPanels`；
   - 新增自绘贴图须按 §2.4 建 provider 并在 `MeritTextureProviderRegistry` 登记；新增画刷写 `Packaging\GUI\Brushes\MeritHub.xml`；
   - 若加入 Hub 子面板：同步 `MeritHubPanelManager` 的 `IsOpen` 并集、关闭清单、`HasOpenChild()` 以及 `MeritModSubModule.OnApplicationTick` 的 ESC 判定。
6. **延迟/自动弹窗**：不要从 Campaign tick 回调里直接加层；使用 `MeritDeferredAction.Enqueue` 并加门禁（已有面板/Inquiry/IsOpen）。
7. **验证**：跑 §9 的静态检查 + 构建 + 测试 + 打包；游戏内逐项手测（无实机不宣称已验收）。
8. **文档**：同轮更新本指南（新组件/新坑）与对应功能文档、版本号；`_功能索引.md` 登记入口。

---

## 9. 交付前静态检查与手测清单

### 9.1 自动检查（所有改动过的母本都要跑）

```powershell
# 1) XML 能解析、无重复 Id
$files = 'PrefabTemplates\Panels\SquireRecruitPrefPanel.v1.4.xml',
         'PrefabTemplates\Panels\SquirePickerPanel.v1.4.xml',
         'PrefabTemplates\Panels\SquireArchivePanel.v1.4.xml',
         'PrefabTemplates\Panels\SquireCommandPanel.v1.4.xml'
foreach ($f in $files) {
    [xml]$x = [IO.File]::ReadAllText((Join-Path (Get-Location) $f), [Text.Encoding]::UTF8)
    $ids = @($x.SelectNodes('//*[@Id]') | ForEach-Object { $_.GetAttribute('Id') })
    $dups = @($ids | Group-Object | Where-Object Count -gt 1)
    if ($dups.Count) { throw "$f 有重复 Id: $($dups.Name -join ',')" }
}
```

- 每个 `Command.Click="X"` 能在 `Source\*.cs` 中找到 public 方法 `X(`（列表行要额外确认在行 VM 上）。
- 每个 `@Token` 在对应 VM/行 VM/绑定的 selector VM 上有 public 属性；常见非本类 token：`SelectedIndex`、`StringItem`、`CanBeSelected`、`AdditionalArgs`。
- 没有残留旧 Id/旧按钮方法；大范围前缀替换后要检查 `Brush`/`Sprite`/路径是否破坏。
- 打包后核对 zip：`SubModule.xml` 版本、`MeritMod/GUI/Prefabs/<Name>.xml` 存在、`GUI/Brushes/MeritHub.xml` 含新画刷、正斜杠条目、DLL 版本与文件时间。

### 9.2 游戏内手测（未实机前不写“已验收”）

1. **长驻**：进入部队编制，停留/反复筛选/展开/选模板/拖滑条 10+ 分钟；看 `MeritMod.log`：同一贴图不应反复 `①原生路径/就绪`，应只有首次加载 + 一次缓存复用；不得再出现 D3D 内存报错。
2. **模板下拉**：在最低与最高游戏分辨率/UI 缩放下打开模板下拉；顶部、中部、最底部模板都能滚动；下拉不被输入框、提示或关闭按钮盖住/裁掉。
3. **其它下拉**：队伍/等阶/文化/兵种/范围选择后，选中文本完整不截断，弹层不透明。
4. **输入框**：名称筛选输入/清除；百分比输入 1..100、非整数/空/超界；模板名 1..30；失焦/保存/重开后的显示。
5. **滑条**：连续拖动不中断、整数值与输入框实时同步、锁定上限生效、合计恒 100。
6. **前置展开**：有/无前置、多个前置、展开后折叠、新增/移除兵种后保持或清理状态。
7. **筛选**：侍从调度台默认带队侍从；战团侍从调度多选显示“调度情况”全部（默认）/未调度/已调度，已调度成员可取消勾选→确认移出，隐藏已选项仍计数并在确认时提交；侍从档案存活/阵亡与全部/带队/其他 AND。三处语义不要混。
8. **焦点/ESC/原生返回**：待办打开时 ESC 只关待办；编制/待办/自动弹窗互不误关；管理士兵与管理装备的确认/取消都回到原调度台并保留模式/选中项；返回后再次打开原生界面也能回来。
9. **热键**：默认 Ctrl+P 与改写后的组合；与原生 P 同时出现时的稳定落点；编辑控件/其它面板打开时不误触。
10. **履历显示**：打开侍从档案/履历，确认 EntryType=6 整编记录显示中文兵种名（不再是 `vlandian_banner_knight` 等 StringId）；切换语言后应随游戏本地化名称。
11. **军务台顶部信息**：打开军务台（此前未开调度台）顶部应显示与调度台默认一致的 `部队界面功能总入口 · 侍从 X/Y 人｜独立带队 X/Y｜战团 N 支`；X/Y 与调度台当前筛选口径一致（0默认带队/1其他/2全部），不是旧的“带队侍从/全部登记”写法；日志写 `[军务台] 调度台顶部统计`。
12. **模板命名**：模板下拉只显示名称（无“· 修订 N”）；空名称点保存必须提示且不创建/不改名；输入已有模板名（含大小写/首尾空格差异）必须拦截；改名成功/仅改内容/未变化三种反馈均不再带修订号。
13. **已设兵种前置**：选高阶已设兵种（如巴旦尼亚费奥纳冠军、库赛特可汗卫士、瓦兰迪亚方旗骑士、诺德侍卫）应出现 `[+]`；展开后列出升级树全部前置兵种（含低阶）及各自“前置 Tn / 现有 N 人”，可 `[-]` 收起；已在编制中单列为目标的兵种不重复出现在子行。
14. **最低人数输入**：左右点选已设兵种，底部输入框应回填该行最低人数；输入 0/5/999 立即更新该行“最低 N”，`保存并评估 *` 与未保存摘要同步变化；清空/非数字/负数/超过 999 不应破坏原值；切换选中行与刷新后输入框显示正确；无选中时禁用。
15. **结业日志合并**：同一批同一队伍 21 人同一种 `A→B` 完成时，游戏消息只出现一条“【部队整编】xx队 已完成 21 人转训：A→B，…”；`MeritMod.log` 同批同转换只有一条 `[部队整编] xx队 已完成 21 人转训` 汇总，逐人“结业明细”只有打开 MCM 调试日志才出现；不同转换/不同队仍各一条。
16. **整编保护恢复自动**：选中已赐名/有战斗职位或普通士兵 → 点“禁止整编”进入手动保护/手动解除（按钮旁出现「恢复自动」）；点「恢复自动」应回到“（自动）”，最终是/否按赐名/战斗职位重新判定，按钮立即隐藏，消息说明依据；再次切到手动后仍可恢复；切换选中士兵时按钮显隐正确，底部按钮不挤出 1100 面板。
17. **军务台顶部同步 + 切换按钮同位置（v0.6.28/29）**：只在 Hub 打开、未开调度台时记下默认侍从行；打开调度台切到战团，Hub 顶部应**仍为侍从行**（不出现“战团编制…”）；切回侍从并分别试 0/1/2 筛选后关闭，Hub 顶部应同步为该筛选下的侍从行；重新开军务台应回到默认侍从·带队侍从。布局：侍从模式筛选组在 x=25..279 + 切换战团按钮在 x=287..507；切到战团后筛选组隐藏，显示“切回：侍从队伍调度”按钮且仍在 **x=287..507**（MarginLeft=287，220×36，顶 108）；切回侍从后筛选组恢复，按钮仍原位。
18. **阵亡/已遣散士兵隐藏整编保护按钮（v0.6.30）**：在士兵功勋面板分别筛选存活、阵亡、已遣散：选中阵亡或已遣散的士兵时，底栏「禁止整编」与「恢复自动」都不显示；切到存活士兵且其为手动保护/手动解除时两按钮恢复按原规则显示；未选中时主按钮也不显示；如有旧绑定/脚本调用 `ExecuteToggleFormationProtection`/`ExecuteResetFormationProtectionAuto`，应提示“该士兵已阵亡/已遣散，无需设置…”且不修改 `FormationProtection`。
19. **训练中阵亡/遣散/升级等失效清理（v0.6.30）**：安排至少一名在训士兵，分别测试：① 演练/战斗阵亡；② 被遣散/移出本队；③ 原生升级（TroopId 变化）；④ 晋升侍从或转入英雄档案（如可触发）；⑤ 改模板修订/手动保护。在自动整编开启、自动关闭、因最低人数暂停三种状态下，下一次小时轮询后或直接重开编制面板时，对应任务都应从 `plan.Training` 移除，队列不再计入该人、预计玩家支出/侍从自费同步减少；永久日志显示 `取消未完成转训：…，原因：士兵已阵亡` / `士兵已遣散` / `士兵兵种已变化（已升级或已转训）` 等，而不是统一“离队或缺失”。其他有效任务继续原进度，已结业任务不回滚，同一实例不把进度转给其他士兵。

---

## 10. 常见翻车速查

| 症状 | 先查 |
|---|---|
| 点击按钮只有音效没反应 | `Command.Click` 方法在 DataContext（根 VM 还是行 VM）上是否存在；prefab 是否被真正加载（LIVE 副本是否更新）。 |
| 页面空白/无异常 | `LoadMovie` 返回的 `GauntletMovieIdentifier.Movie == null`；部署副本路径/名字是否对应；新 provider 是否登记。 |
| 下拉文字被截断/弹层窄 | 按钮宽、弹层宽、字体、边距；容器与 ClipRect 最大高度三处是否同改。 |
| 下拉底部选项出屏/被裁 | `AnimatedDropdownWidget` 只向下开：按钮下方空间够不够；模板行在 v0.6.23 已移至顶部，不要移回底部。 |
| 弹层半透明透字 | 是否仍用 `MeritHub.Card`；统一用 `MeritHub.Popup`。 |
| 输入框字体巨大/不刷新 | 是否用 `Review.NameInput.Text` 旧法；应使用 `EditableTextWidget` + `Brush.FontSize`。 |
| 输入框一动就丢焦点 | setter 是否重建了控件树/整张 `Refresh`；只改数据源并保留输入控件。 |
| 拖动滑条一顿一顿 | 是否在值 setter 里 `Refresh()`；改为原地更新所有行；是否仍 `UpdateValueOnRelease=true`。 |
| 展开前置后列表错位/行高不齐 | `SuggestedHeight="@RowHeight"` 是否绑定在根 Widget；子行与主行是否都放在同一根下并用 `IsVisible` 切换；行高改变后是否重建列表。 |
| GPU 内存持续上涨/D3D OOM | 日志里同一贴图是否反复 `就绪`；新增 `TextureWidget`/provider 是否绕过 `MeritHubArtProviderBase` 共享缓存；是否每次刷新都新建纹理。 |
| 弹窗叠层/ESC 关错 | ESC 优先级链（Todo→Picker→RecruitPref→Hub）；新全局层是否插对位置；`IsOpen` 与焦点恢复是否成对。 |
| 待办/界面在战斗或看板中弹出 | 自动打开是否经过 `MeritDeferredAction` + 门禁（Campaign/Inquiry/我方其它面板）；不要从 Campaign tick 直接加层。 |
| 选中项切换后列表计数不对 | 是否从可见 `Items` 统计而应遍历 `_allItems`；筛选后是否丢了隐藏的已选项。 |
| 履历里整编显示成 `vlandian_banner_knight` 这类 ID | 展示层是否直接拼了 `TransferFromTroop/TransferToTroop`；必须经 `FormationService.CatalogName` 翻名称，ID 只存数据层。 |
| 管理装备正常，关闭后却回大地图/回不来 | 是否把 `Equipment` 纳入可返回动作；是否在 `SPInventoryVM.OnFinalize`（`InventoryVMFinalizePatch`）里通知；重开前是否同时等 `PartyState` 和 `InventoryState` 退出；hook 是否按 `_pendingReturnKind` 只消费一次。 |
| 战团侍从调度看不到要移出的成员 | 看筛选是否仍在旧的带队/其他/全部；v0.6.24 起是 全部/未调度/已调度，“已调度”= 在本战团；取消勾选后确认才会移出。 |
| 军务台顶部与调度台显示不一致 | v0.6.28 起 Hub 顶部固定为侍从模式计数（**不显示战团统计**）：`部队界面功能总入口 · 侍从 shown/alive 人｜独立带队 cur/cap｜战团 N 支`；`shown` 按调度台当前筛选索引 0/1/2，`alive` = 存活且 IsSquire 的侍从总数；不要再写旧的“带队侍从 X/Y（全部侍从）”。 |
| 切到战团再切回侍从后军务台顶部不对 | 只在 `RefreshSquires` 设置 CountText 后调 `MeritHubPanelManager.NotifyDispatchView(_filterIndex)`；`RefreshWarbands` 不调用（切战团不改 Hub 顶部）；Hub VM 存 `_dispatchFilterIndex`，Refresh 用 `BuildSquireSummaryTextForFilter` 重算；切回侍从时 `RefreshSquires` 用当前 `_filterIndex` 再回写。 |
| 切回：侍从队伍调度按钮位置与切换战团调度不同 | 两个按钮必须共用同一布局位置：`MhSwitchToSquireButton`（`IsVisible="@IsWarbandMode"`）和 `MhSwitchToWarbandButton`（`IsVisible="@IsSquireMode"`）均 `MarginLeft=287`、220×36、`MarginTop=108`；模式切换只换显隐和 `SwitchModeText`，不移动位置（v0.6.28 曾左移到 25，v0.6.29 已改回）。 |
| 阵亡士兵仍显示禁止整编/恢复自动按钮 | v0.6.30：`ShowFormationProtectionControls` 要求选中 `Record.IsAlive`；`MeritPanel.v1.4.xml` 主保护按钮绑定它，`IsFormationProtectionManual` 也要求 `IsAlive`；两个 Execute 方法对非存活记录提示“已阵亡/已遣散，无需设置…”且不写字段；无选中同样隐藏。 |
| 自动关闭或最低人数暂停后，阵亡/遣散/升级的在训任务不清理 | v0.6.30：`HourlyTick` 先对全部有 `Training` 的方案执行 `FormationExecution.ReconcileInvalidTasks`，再筛活跃方案；`FormationService.ReconcileTrainingQueue` 在编制面板构造时也会调用；原因由 `FormationLifecycle` 区分（阵亡/遣散/晋升/英雄档案/调离/兵种变化等）；不要只在 `AdvanceAndSettle` 的自动推进分支里校验。 |
| 切到战团再切回侍从后军务台顶部没跟着变 | `RefreshSquires`/`RefreshWarbands` 设置 CountText 后必须调 `MeritHubPanelManager.NotifyDispatchView(isWarband,_filterIndex)`；Hub VM 用 `_dispatchWarbandMode/_dispatchFilterIndex` 重算，新 Hub 实例默认“侍从·带队侍从”；检查是否只在打开时算了一次。 |
| 模板下拉仍出现“· 修订 2” / 模板改名反馈带版本号 | 检查模板选择器构造、`TemplateNameText`、`ExecuteSaveTemplate` 的提示；只准拼 `t.Name`，`Revision` 仅内部用。 |
| 模板空名被自动保存 / 出现同名模板 | 是否还保留旧的 `_heroName + "·编制 N"` 自动命名；必须先 `TryNormalizeName` 再 `NameExists(name, exceptId)`；后端 Save/Rename 同样失败返回。 |
| 已设兵种没有 `[+]`、展不开前置 | 是否仍只返回同阶祖先（`SameTierPrerequisites` 旧实现）；应为 `FormationCatalog.PrerequisiteTroops` 全祖先，且 `CanExpand` 仅排除已在 `_prefs` 的目标；`[+]` 文本只在 `CanExpand=true` 时输出。 |
| 最低人数输入框改了但行内“最低 N”不更新 / 焦点丢失 | 不要调 `Refresh`；应走 `SetSelectedMinimum` → `_draftMinimum` + `ApplyMinimumFromOwner` 原地改 `WeightText`；换选/刷新靠 `SyncSelectedMinimumInput` 回填；检查 `hasSource` 是否随行传入。 |
| 21 人同转换仍刷出十几条完成通知/日志 | 是否在循环内直接 `Say`；应先按 `(FromTroopId, ToTroopId)` 聚合，循环结束每组只发一条；逐人“结业明细”只在 `MeritDebug.MasterEnabled` 时用 `MeritDebug.Log` 输出。 |

---

## 11. 版本记录与仍未验证

- **v0.6.22**：新增原生风格名称/模板名/百分比输入框；六个下拉重做（不透明 `MeritHub.Popup`、加宽/加高）；模板行合并为单行；左栏前置展开、整数输入、实时滑条；三处侍从筛选；军务台可配置快捷键；主队隐藏侍从自费；管理士兵返回调度台；待办自动弹窗；小时推进性能优化。
- **v0.6.23**：修复自绘贴图 provider 反复新建 GPU 纹理的显存泄漏（共享缓存）；模板工具栏从底部移到顶部第二行，避免原生下拉向下展开越出面板而被裁；队列状态文字移到底部；新增本篇 UI 设计/组件复用指南。构建和 `FormationTests` 结果以发布说明为准。
- **v0.6.24**：履历整编记录显示本地化兵种名；侍从调度台筛选/切换战团同一行对齐；管理装备关闭后返回原调度台（与士兵同一套 pending 状态机 + `SPInventoryVM.OnFinalize` hook）；战团侍从调度改为 全部/未调度/已调度 筛选并支持取消勾选移出；军务台带队侍从分母明确为全部登记侍从（按 HeroStringId 去重）并写统计日志。
- **v0.6.25**：整编结业同队同转换按数量合并（游戏消息与永久汇总日志各一条/组，逐人明细降为调试级）；模板下拉/状态只显示名称、不显示修订号，模板名称非空且不可重名（前后端双重校验，空名不再自动命名）；已设兵种 `[+]` 恢复并展开升级树全部前置兵种（含低阶，显示 `前置 Tn`、现有 N 人）；选中行最低人数由“最低±1”按钮改为 0–999 实时整数输入框。
- **v0.6.26**：个人整编保护新增「恢复自动」入口（手动保护/手动解除 → Auto，重新按赐名/战斗职位判定）；同步清理文档中的旧来源与独立插件表述，统一为 MeritMod 内置实现。
- **v0.6.27**：军务台顶部改为复用调度台顶部 CountText 的首版实现（当时误把战团模式也纳入）。
- **v0.6.28**：按澄清补齐前面遗漏——军务台顶部只显示侍从模式 `侍从 shown/alive 人｜独立带队 cur/cap｜战团 N 支`（不显示战团统计；切战团不回写、切回侍从/切筛选再同步）；拆分切换按钮：侍从模式「切换：战团调度」在 x=287，战团模式「切回：侍从队伍调度」最初在 x=25（后于 v0.6.29 改回与切换按钮同位置 x=287），随 IsSquireMode/IsWarbandMode 同步显隐布局。
- **v0.6.29**：最终确认切回侍从调度按钮与切换战团调度按钮共用同一布局位置（均 MarginLeft=287、x=287..507、y=108..144、220×36）；v0.6.28 的左移理解作废；军务台顶部固定侍从计数修正保留。
- **v0.6.30**：阵亡或已遣散士兵隐藏「禁止整编」与「恢复自动」按钮，并在两个 Execute 方法拦截写入；整编训练中阵亡、遣散、原生升级/兵种变化、晋升、英雄档案、调离、受保护或模板修订变化统一取消并释放未付预算；清理不再依赖自动整编开启或最低人数暂停，小时轮询、打开面板与评估前均执行；新增 `FormationLifecycle` 纯判定与 37 项测试（`FormationTests OK: 46750 checks`）。
- **v0.6.31**：侍从自动募兵改为真实村庄志愿者槽位（`SquireVillageRecruit`，只取当前村 `VolunteerTypes` 非空槽位并清槽）；统一编制用 `FormationRecruitPlanner` 将实际候选按目标缺口匹配（修复四类 6 阶目标被 `RealSourceIds` 误当直接可招而虚空生成）；逐人先检查并扣除侍从金库成功后才入队，金库不足立即停止；已付清指令募兵/旧兼容募兵队保留原路径。
- **v0.6.32**：解决募兵在途与自动整编冲突——已付清指令募兵的新兵记入任务账本（版本+实例 ID 随档保存），整编快照/选人/待审批/结业排除任务兵，任务结束释放；旧档任务未结束前按目标树保守冻结。自动真实募兵目标树只取当前正缺口行，途中缺口归零即停止/改道，到达再复核；自动募兵只能用扣除未付侍从训练承诺后的可支配金库，逐人不足即停。
- **v0.6.33（中间实现，已被 v0.6.34 取代）**：曾把关闭自动整编视为暂停在训任务，仅修复自动募兵的暂停投影；维护者随后澄清关闭自动整编不应暂停已批准的在训任务。
- **v0.6.34**：关闭自动整编后，已批准的在训任务继续按小时推进/结业/扣款，仅不再自动评估或生成新整编；自动募兵继续把在训任务作为完成投影并预留未付侍从承诺；仅 `PausedForMinimum` 仍暂停训练；重新开启自动整编后恢复自动评估。
- **v0.6.35（历史版本号）**：自动募兵比例改为按自动募兵目标人数计算完整配额，不再按每批最多 10 人计算；每批 10 人只作为选人上限，A 村 10 个步兵在步兵目标缺口足够时可全部招走；村内招到人后立即用新名册重算剩余目标树，避免同帧换村沿用旧目标。
- **仍未实机验证**：共享缓存在真实长时间刷选/重建下的显存曲线（仅静态代码+日志证据，需重启后复测）；模板下拉在最低/最高分辨率的实际显示；新的顶部模板行与底部队列文字的全分辨率布局；其余 v0.6.22 实机交互项；以及 v0.6.24 五项、v0.6.25 四项、v0.6.26 的整编保护恢复自动、v0.6.28/29 的军务台顶部/切换按钮补漏、v0.6.30 的阵亡保护按钮显隐与训练失效清理、v0.6.31 的自动募兵真实村庄槽位/金库限制与 v0.6.32 的募兵-整编冲突修复及 v0.6.34 的自动整编关闭语义修正（在训任务继续、仅停止自动触发新整编；见 §9.2 第 12–19 条；募兵规则详见 `部队编制.md` §23–§24、§26）。实机验收由维护者在 1.5.7 中进行，本文不把“编译通过/静态检查通过”写成“已验收”。
- **已知边界**：共享缓存按贴图文件 key 保留到进程结束（一个图一份）；它是显示资源缓存，不是可热替换资源的机制，换图后必须重启。缓存纹理不逐个 `Release`，否则会导致其它控件悬空引用；若引擎主动标记 `IsReleased` 会自动重载。只维护 1.5.7 与 v1.4 母本，其它版本不在此文档范围。

---

## 12. 相关文档

- `面板与原生界面.md`：旧面板历史、层序/ESC 历史、自绘底图铺设、原生界面扩展（本篇的架构补充，但有“五版本/双母本”历史基线，当前以本篇和 1.5.7 工程为准）。
- `装备与渲染.md`：装备贴图/渲染链路，不要与本文的 UI 贴图 provider 混用。
- `部队编制.md`：v0.6.22–v0.6.26 组件所在的业务面板、模板/比例/性能/待办/整编记录、返回流程与整编保护规则的完整规则与验证边界。
- `_功能索引.md`：功能入口、源文件和对应文档的总索引。
