# pdf-x · WinUI 3 XAML 布局骨架与 ThemeResources 规范

**第一阶段界面评审稿**　默认打开 Fluent Light 的论文概览。正文保留学术排版的层次，应用只在标签、导航、引用和选择状态上使用强调色。原型附两份相互引用的虚构文档，共九页，中文工作区配英文论文。

## 主窗口与视口

```text
Microsoft.UI.Xaml.Window ── SystemBackdrop: MicaBackdrop
└─ Root : Grid
   ├─ 标题区 44 DIP ── 系统左 inset / 标识 / TabView / 拖拽留白 / 命令入口 / 系统右 inset
   ├─ CommandBar ── 导航侧栏 / 当前文件 / Portal / 标尺 / 两种分屏
   ├─ SplitView
   │  ├─ Pane ── 文档摘要 / 目录·批注·搜索 / 虚拟化结果 / 主题选择
   │  └─ Content : Grid
   │     ├─ 主视口 ── ScrollViewer → CanvasVirtualControl
   │     ├─ 可拖动分隔条 + 按需创建的第二视口
   │     ├─ 各视口内的透明 Win2D 标尺层
   │     └─ 当前视口页码与缩放浮栏
   ├─ 状态栏 ── 当前章节 / 页码 / 输入模式
   └─ 浮层 ── Portal（非模态）/ Command Palette（模态）
```

### MainWindow.xaml

下面列出原生主窗口的热路径。默认 XML presentation 命名空间由 WinUI 3 项目的 XAML 编译器解析为 `Microsoft.UI.Xaml`。第二视口复用同一套滚动/瓦片结构；标尺、Portal、结果模板和断点状态由下文的控件契约补全。属性、命令及事件处理函数均为下一阶段的编译期接口。

```xml
<Window x:Class="PdfX.MainWindow"
    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:vm="using:PdfX.ViewModels"
    xmlns:canvas="using:Microsoft.Graphics.Canvas.UI.Xaml"
    Title="pdf-x">
    <Window.SystemBackdrop>
        <MicaBackdrop/>
    </Window.SystemBackdrop>
    <Grid x:Name="Root">
        <Grid.Resources>
            <ResourceDictionary>
                <ResourceDictionary.MergedDictionaries>
                    <ResourceDictionary Source="Themes/FluentLight.xaml"/>
                </ResourceDictionary.MergedDictionaries>
            </ResourceDictionary>
        </Grid.Resources>
        <Grid.RowDefinitions>
            <RowDefinition Height="44"/>
            <RowDefinition Height="Auto"/>
            <RowDefinition Height="*"/>
            <RowDefinition Height="26"/>
        </Grid.RowDefinitions>
        <Grid x:Name="AppTitle">
            <Grid.ColumnDefinitions>
                <ColumnDefinition x:Name="LeftInset" Width="0"/>
                <ColumnDefinition Width="Auto"/>
                <ColumnDefinition Width="Auto"/>
                <ColumnDefinition Width="*"/>
                <ColumnDefinition Width="Auto"/>
                <ColumnDefinition x:Name="RightInset" Width="0"/>
            </Grid.ColumnDefinitions>
            <TextBlock Grid.Column="1" Text="pdf-x" Margin="16,0"
                       VerticalAlignment="Center" Style="{ThemeResource SubtitleTextBlockStyle}"/>
            <TabView x:Name="Tabs" Grid.Column="2" IsAddTabButtonVisible="False"
                     TabItemsSource="{x:Bind ViewModel.Documents, Mode=OneWay}"
                     SelectedItem="{x:Bind ViewModel.ActiveDocument, Mode=TwoWay}">
                <TabView.TabItemTemplate>
                    <DataTemplate x:DataType="vm:DocumentTabViewModel">
                        <TabViewItem Header="{x:Bind FileName, Mode=OneWay}" IsClosable="False"/>
                    </DataTemplate>
                </TabView.TabItemTemplate>
            </TabView>
            <Button x:Name="PaletteButton" Grid.Column="4" Content="命令面板"
                    Command="{x:Bind ViewModel.OpenPaletteCommand}"/>
        </Grid>
        <CommandBar Grid.Row="1" Background="{ThemeResource PanelBrush}">
            <AppBarButton Label="侧栏" Command="{x:Bind ViewModel.ToggleSidebarCommand}"/>
            <AppBarButton Label="传送门" Command="{x:Bind ViewModel.PeekCommand}"/>
            <AppBarToggleButton Label="标尺" IsChecked="{x:Bind ViewModel.RulerEnabled, Mode=TwoWay}"/>
            <AppBarButton Label="左右分屏" Command="{x:Bind ViewModel.SplitColumnsCommand}"/>
            <AppBarButton Label="上下分屏" Command="{x:Bind ViewModel.SplitRowsCommand}"/>
        </CommandBar>
        <SplitView Grid.Row="2" DisplayMode="Inline" OpenPaneLength="250"
                   IsPaneOpen="{x:Bind ViewModel.SidebarOpen, Mode=TwoWay}"
                   PaneBackground="{ThemeResource PanelBrush}">
            <SplitView.Pane>
                <ListView ItemsSource="{x:Bind ViewModel.Outline, Mode=OneWay}"
                          SelectedItem="{x:Bind ViewModel.ActiveEntry, Mode=TwoWay}">
                    <ListView.ItemTemplate>
                        <DataTemplate x:DataType="vm:OutlineEntryViewModel">
                            <TextBlock Text="{x:Bind Title}"/>
                        </DataTemplate>
                    </ListView.ItemTemplate>
                </ListView>
            </SplitView.Pane>
            <Grid x:Name="ViewportGrid" Background="{ThemeResource WorkspaceBrush}">
                <ScrollViewer ZoomMode="Enabled" HorizontalScrollMode="Enabled"
                              HorizontalScrollBarVisibility="Auto">
                    <canvas:CanvasVirtualControl x:Name="DocumentCanvas"
                        Width="{x:Bind ViewModel.Primary.ExtentWidth, Mode=OneWay}"
                        Height="{x:Bind ViewModel.Primary.ExtentHeight, Mode=OneWay}"
                        CreateResources="Canvas_CreateResources"
                        RegionsInvalidated="Canvas_RegionsInvalidated"/>
                </ScrollViewer>
                <canvas:CanvasControl x:Name="RulerOverlay" IsHitTestVisible="False"
                    Visibility="{x:Bind ViewModel.RulerVisibility, Mode=OneWay}"
                    Draw="Ruler_Draw"/>
            </Grid>
        </SplitView>
        <TextBlock Grid.Row="3" Margin="14,0" VerticalAlignment="Center"
                   Foreground="{ThemeResource TextMutedBrush}"
                   Text="{x:Bind ViewModel.StatusText, Mode=OneWay}"/>
    </Grid>
</Window>
```

窗口初始化在 `InitializeComponent()` 后设置 `ExtendsContentIntoTitleBar = true`，调用 `SetTitleBar(AppTitle)`，通过 `AppWindow.TitleBar` 取得左右 inset。Tab 和命令按钮的实际边界乘以 `XamlRoot.RasterizationScale` 转成像素，向 `InputNonClientPointerSource.SetRegionRects(NonClientRegionKind.Passthrough, …)` 登记；拖拽留白交给系统。Loaded、大小、标签重排、DPI 和 presenter 改变时重算。这样保留窗口拖动、双击最大化、系统菜单、贴靠和原生窗口按钮。Win10 采用受支持的标题栏能力和系统配色；Mica 在 Win10、禁用透明等条件下回退为实体底色。[标题栏 API 与命中区域](https://learn.microsoft.com/en-us/windows/apps/develop/title-bar) · [材质回退](https://learn.microsoft.com/en-us/windows/apps/develop/ui/materials)

## 视觉与主题资源

以 4 DIP 为间距单位。标题栏 44、工具条约 50、常规按钮高 32、触控目标扩至 44、侧栏宽 250、分隔线 1 DIP。100% 缩放时对应 1 物理像素；其他 DPI 下随系统取整。应用字体用 Segoe UI Variable，Win10 回退 Segoe UI，中文回退系统 UI 字体；命令提示与页码用 Consolas。文档遵循 PDF 嵌入字体，模拟论文使用 Georgia。按钮角半径 5、面板 8、浮卡 10 DIP。标签激活态用实体表面和细边框，大纲选中态同时使用短侧线；键盘焦点 2 DIP，高对比度使用系统焦点色。常驻区使用 Mica，临时卡用实体或 Acrylic；正文纸面始终不透明。

| 语义资源（Brush 后缀） | Fluent Light | Obsidian Dark | Warm Paper | Smart Dark Invert |
|---|---|---|---|---|
| MicaFallback | `#EEF1F6` | `#202831` | `#EAE1CF` | `#1B252C` |
| Panel | `#F9FAFC` | `#202A34` | `#F5EFDF` | `#202C32` |
| Surface | `#FFFFFF` | `#293641` | `#FFF8EA` | `#26353C` |
| Workspace | `#E9EDF2` | `#151D25` | `#DED6C4` | `#131D22` |
| TextPrimary | `#202C3C` | `#EBF1F5` | `#393528` | `#E4EFEF` |
| TextMuted | `#59697B` | `#B2C1D1` | `#68614F` | `#ACBDC2` |
| Hairline | `#D5DDE5` | `#3E4C59` | `#CEC5B0` | `#3B4D54` |
| Accent | `#285E9C` | `#96C4FF` | `#77532A` | `#8CD1D5` |
| Selection | `#E0EBF7` | `#304962` | `#E9DEC4` | `#304C51` |
| PagePaper | `#FFFFFF` | `#FFFFFF` | `#F8EFD9` | `#263036` |
| PageInk | `#202B36` | `#202B36` | `#403927` | `#E5E9E8` |
| RulerMask | `#30284867` | `#30284867` | `#30284867` | `#59020B12` |

六位值为 RGB，八位值为 XAML 的 AARRGGBB。四个文件导出完全相同的键。Fluent / Warm 使用 `ElementTheme.Light`，Obsidian / Smart 使用 `ElementTheme.Dark`。应用选择器记录四值枚举，通过替换合并字典选择调色板，并同步控件的 `RequestedTheme`。同一明暗组内切换时，显式重新应用已实例化控件使用的语义画刷（或更新持久画刷的 Color），同步更新弹出层根资源并局部失效文档。系统 HighContrast 优先，将前景、背景、选中和焦点映射到系统画刷。

### Fluent Light · FluentLight.xaml

```xml
<ResourceDictionary
    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
    <SolidColorBrush x:Key="MicaFallbackBrush" Color="#EEF1F6"/>
    <SolidColorBrush x:Key="PanelBrush" Color="#F9FAFC"/>
    <SolidColorBrush x:Key="SurfaceBrush" Color="#FFFFFF"/>
    <SolidColorBrush x:Key="WorkspaceBrush" Color="#E9EDF2"/>
    <SolidColorBrush x:Key="TextPrimaryBrush" Color="#202C3C"/>
    <SolidColorBrush x:Key="TextMutedBrush" Color="#59697B"/>
    <SolidColorBrush x:Key="HairlineBrush" Color="#D5DDE5"/>
    <SolidColorBrush x:Key="AccentBrush" Color="#285E9C"/>
    <SolidColorBrush x:Key="SelectionBrush" Color="#E0EBF7"/>
    <SolidColorBrush x:Key="PagePaperBrush" Color="#FFFFFF"/>
    <SolidColorBrush x:Key="PageInkBrush" Color="#202B36"/>
    <SolidColorBrush x:Key="RulerMaskBrush" Color="#30284867"/>
</ResourceDictionary>
```

### Obsidian Dark · ObsidianDark.xaml

```xml
<ResourceDictionary
    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
    <SolidColorBrush x:Key="MicaFallbackBrush" Color="#202831"/>
    <SolidColorBrush x:Key="PanelBrush" Color="#202A34"/>
    <SolidColorBrush x:Key="SurfaceBrush" Color="#293641"/>
    <SolidColorBrush x:Key="WorkspaceBrush" Color="#151D25"/>
    <SolidColorBrush x:Key="TextPrimaryBrush" Color="#EBF1F5"/>
    <SolidColorBrush x:Key="TextMutedBrush" Color="#B2C1D1"/>
    <SolidColorBrush x:Key="HairlineBrush" Color="#3E4C59"/>
    <SolidColorBrush x:Key="AccentBrush" Color="#96C4FF"/>
    <SolidColorBrush x:Key="SelectionBrush" Color="#304962"/>
    <SolidColorBrush x:Key="PagePaperBrush" Color="#FFFFFF"/>
    <SolidColorBrush x:Key="PageInkBrush" Color="#202B36"/>
    <SolidColorBrush x:Key="RulerMaskBrush" Color="#30284867"/>
</ResourceDictionary>
```

### Warm Paper · WarmPaper.xaml

```xml
<ResourceDictionary
    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
    <SolidColorBrush x:Key="MicaFallbackBrush" Color="#EAE1CF"/>
    <SolidColorBrush x:Key="PanelBrush" Color="#F5EFDF"/>
    <SolidColorBrush x:Key="SurfaceBrush" Color="#FFF8EA"/>
    <SolidColorBrush x:Key="WorkspaceBrush" Color="#DED6C4"/>
    <SolidColorBrush x:Key="TextPrimaryBrush" Color="#393528"/>
    <SolidColorBrush x:Key="TextMutedBrush" Color="#68614F"/>
    <SolidColorBrush x:Key="HairlineBrush" Color="#CEC5B0"/>
    <SolidColorBrush x:Key="AccentBrush" Color="#77532A"/>
    <SolidColorBrush x:Key="SelectionBrush" Color="#E9DEC4"/>
    <SolidColorBrush x:Key="PagePaperBrush" Color="#F8EFD9"/>
    <SolidColorBrush x:Key="PageInkBrush" Color="#403927"/>
    <SolidColorBrush x:Key="RulerMaskBrush" Color="#30284867"/>
</ResourceDictionary>
```

### Smart Dark Invert · SmartDarkInvert.xaml

```xml
<ResourceDictionary
    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
    <SolidColorBrush x:Key="MicaFallbackBrush" Color="#1B252C"/>
    <SolidColorBrush x:Key="PanelBrush" Color="#202C32"/>
    <SolidColorBrush x:Key="SurfaceBrush" Color="#26353C"/>
    <SolidColorBrush x:Key="WorkspaceBrush" Color="#131D22"/>
    <SolidColorBrush x:Key="TextPrimaryBrush" Color="#E4EFEF"/>
    <SolidColorBrush x:Key="TextMutedBrush" Color="#ACBDC2"/>
    <SolidColorBrush x:Key="HairlineBrush" Color="#3B4D54"/>
    <SolidColorBrush x:Key="AccentBrush" Color="#8CD1D5"/>
    <SolidColorBrush x:Key="SelectionBrush" Color="#304C51"/>
    <SolidColorBrush x:Key="PagePaperBrush" Color="#263036"/>
    <SolidColorBrush x:Key="PageInkBrush" Color="#E5E9E8"/>
    <SolidColorBrush x:Key="RulerMaskBrush" Color="#59020B12"/>
</ResourceDictionary>
```

### GPU 智能反色

原始 BGRA 瓦片跨主题共享。对页内未保护区域使用 `ColorMatrixEffect` 合成 RGB 反相和 180° 色相旋转。可用以下等价式构造 Win2D 的 5×4 行向量矩阵：取归一化直通道 `c`，亮度 `Y = dot(c, [0.2126, 0.7152, 0.0722])`，则 `u = c + (1 − 2Y)·[1,1,1]`。结果亮度为 `1−Y`，通道差在裁剪前保留。矩阵左上 3×3 的元素为 `M[i,j] = δij − 2w[i]`，平移行 RGB 为 1，alpha 对角为 1。最后在同一工作色域内裁剪并把中性黑白端点映射至 PagePaper / PageInk，透明边缘按约定去预乘、变换、再预乘。对白底不透明测试页验证端点、细字边缘与跨瓦片接缝。[Win2D ColorMatrixEffect](https://microsoft.github.io/Win2D/WinUI3/html/T_Microsoft_Graphics_Canvas_Effects_ColorMatrixEffect.htm) · [Direct2D 色相旋转](https://learn.microsoft.com/en-us/windows/win32/direct2d/hue-rotate)

任意非中性颜色经过上述矩阵都可能发生亮度变化或色域裁剪。为保留图像原色，解析页对象图形状态、变换、剪裁、嵌套表单、遮挡与透明度，用像素覆盖掩模混合原图和变换图。识别出的照片与带图例的彩色图块使用原像素；正文、图外标题、注释覆盖层各走自己的调色路径。整页扫描、复杂混合组和无法可靠分离的组合默认保留原图，提供单页原色覆盖选项。验收样例含彩色线条、半透明贴图、灰阶扫描、正文覆盖图片。原型用已知的论文图层替代 PDF 对象掩模，保留三幅响应场和图例供逐像素对照。

## 五个核心模块

### 1 · 标签与比较阅读

TabView 占标题区左段，剩余空白可拖窗。指针停留 450 ms 展示来自最近可见页的低分辨率缩略图、文件名和页码。切换标签恢复两栏各自的文档、位置、缩放及分隔比例。左右/上下分屏命令在 Grid 中重排两个视口，默认 1∶1；拖动分隔条或聚焦后用方向键微调。点击一栏后浮栏和侧栏跟随该栏。再次点击当前分屏方向收回副栏。窄屏侧栏改覆盖式，浮栏保留页码和缩放，次要命令进入面板。

### 2 · Portal 与 Smart Jump

优先读取 PDF 原生内部链接/命名目的地；对无链接文本提取页坐标，按编号和同类标题匹配文献、图表、公式。多个同名目标按章节、距离排序，显示候选页和片段；低置信度交由用户选择。无文本扫描件保留原生链接能力。聚焦引用按 Enter、点击或悬停约 380 ms 打开；Vim `f` 标注链接后按字母预览。指针从引用移入卡片有约 480 ms 宽限。

使用根 Grid 上的非模态浮动容器，内含标题、第二个 ScrollViewer/虚拟画布、缩放、Pin、跳至原页和关闭。先试引用右侧，其次左侧，再试上下方；空间不足时在原生设计中切换为占位侧栏，保留源行可见。标题可拖、角落可调大小，滚轮只滚卡片，Ctrl+滚轮只缩放卡片。Pin 将当前目标固定到本窗口，跨页、跨标签及键盘焦点变化继续显示。跳转前记录来源锚点，Alt+左回到来源；关闭后焦点回到触发点。文档关闭时保留会话直至最后一张固定卡释放。

### 3 · 命令与键盘

所有入口复用同一份命令描述（ID、显示名、别名、可用状态、快捷键、生成的 ICommand）。模态 ContentDialog 内放 TextBox、虚拟化 ListView 和右侧快捷键提示。`Ctrl+K` 或普通导航态的 `:` 打开；文件名、命令别名和大纲按前缀、子串、顺序字符匹配排序。输入页码可直接跳页。上下选择、Enter 执行、Esc 恢复焦点。标准模式保留鼠标、触控、方向键和命令面板；Vim 模式增加下表。文本框、IME 合成、边注编辑和对话框优先消费输入。

| 输入 | 结果 |
|---|---|
| j / k，gg / G | 向后/前滚动；首/末页；标尺启用时沿行移动 |
| /，f 后跟提示字母 | 搜索当前工作区；就地预览引用并可跳至目标 |
| m + 字母，' + 字母 | 保存、恢复带文件标识、页内位置和缩放的书签 |
| r，p，+ / − | 切换标尺、预览引用、缩放当前视口 |
| Alt+左，Esc | 返回上一阅读锚点；退出提示或关闭当前临时层 |

SyncTeX 使用同目录的 `.synctex` / `.synctex.gz`。正向同步由编辑器传源路径、行、列和输出 PDF，解析后复用已有标签，在指定页短暂标出对应区域。逆向同步由 Ctrl+双击页内位置触发，视口坐标经 DPI、CropBox 和旋转逆变换后查询源文件/行；调用用户配置的编辑器适配器。缺映射时显示对应状态，多个候选可选，PDF 重编译后以版本为界更新索引。HTML 面板中可体验模拟源行双向定位。[SyncTeX 客户端解析器](https://github.com/jlaurens/synctex)

### 4 · 标尺、边注和大纲

标尺在独立透明 Win2D 图层绘制上下遮罩，初始亮带 26 DIP，可吸附当前文本行框；扫描页按固定行高移动。滚轮和 j/k 更新目标行，合成帧内插位置；停用动画时直接定位。切栏即切换标尺归属，选区、链接命中和辅助功能树保持可访问。GPU 丢失时按保留的逻辑坐标重建。

大纲用 TreeView 或可虚拟化的扁平 ListView 展示层级。选择正文后创建高亮，或用边注编辑器输入文本及 LaTeX。原生排版仅支持明确列出的数学子集，可将排好的字形路径缓存后由 Win2D 绘制；无法解析时显示源式。侧车文件存文档标识、修订、页号、PDF 四边形、引用文本/上下文、注释 ID 与原始 LaTeX。通过 JsonSerializerContext 生成元数据，临时文件写完后原子替换；文件重编译先按文本重锚，冲突项保留待确认。导出 UTF-8 Markdown，按页排序、原文引用用引用块，公式保留美元分隔符。原型保存在浏览器本地；文件来源存储受限时可直接导出。

### 5 · 全局搜索

左侧搜索框配 `Aa` 与 `.*`，覆盖已打开文档。PDFium 所有者分批抽取文本与文本框，空闲时建立按文档版本持久化的分页索引；已提取的页先出结果，未索引页显示进度。100 ms 防抖、查询代次和可取消任务避免旧结果覆盖新查询。普通文本走字面量路径，正则优先使用可支持的非回溯模式，其余设超时。错误就地显示，保留查询内容。ListView 按文档/页组织命中，片段强调实际匹配；热力条按页归一化显示密度，点击色块定位页、点击片段定位文本框。纯图像页显示无文本层。

## 原型验收走查

1. 双击同目录的 **03-reader.html**。切换标签，再按“分屏”；点右边附录翻页，左边正文保持锚点。对分隔条拖放并切换上下布局。
2. 在左下依次选择四套主题，检查 Obsidian 保持白纸，Warm 采用暖纸，Smart 的纸墨翻转、图例和响应场原色保留。
3. 点击摘要的 Fig. 2 或 [1]，滚动预览、缩放、拖标题、拖右下角并 Pin。回到正文继续阅读，再跳到引用页并用 Alt+左返回。
4. Ctrl+K 输入 Ruler 并回车，或输入页码。按 / 搜索 field，切换大小写、正则，点击命中及分布条；输入不完整的正则以检查反馈。
5. 在正文选词，通过批注面板添加高亮或含 `$x^2$` 的边注，导出 Markdown。m a 保存位置，G 到末页，' a 返回。命令面板内的 SyncTeX 演示支持选源行返回论文。
6. 原生版需在 Windows 10/11 验收真正的窗口拖拽、Mica、GPU 设备重建、PDF 链接和 SyncTeX。HTML 的标题栏系统按钮为视觉占位；内置地图、字体排版与输入行为供评审，原生时延与内存另按第一份简报测量。
