<div align="center">

<img src="assets/icon.png" width="112" height="112" alt="pdf-x 图标">

# pdf-x

**安静、迅速的 Windows PDF 阅读器，为长时间阅读和读论文而做。**

[![构建](https://img.shields.io/github/actions/workflow/status/amemiya02/pdf-x/ci.yml?branch=main&label=build)](https://github.com/amemiya02/pdf-x/actions/workflows/ci.yml)
[![版本](https://img.shields.io/github/v/release/amemiya02/pdf-x?label=release)](https://github.com/amemiya02/pdf-x/releases/latest)
[![下载量](https://img.shields.io/github/downloads/amemiya02/pdf-x/total)](https://github.com/amemiya02/pdf-x/releases)
[![许可证：MIT](https://img.shields.io/github/license/amemiya02/pdf-x)](LICENSE)
![Windows 10 与 11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4)
![.NET 11 Native AOT](https://img.shields.io/badge/.NET%2011-Native%20AOT-512BD4)

[English](README.md) · **简体中文**

<br>

<img src="assets/screenshots/reading.png" width="880" alt="用 pdf-x 阅读手册：边栏是目录，链接指向的章节显示在浮动预览卡里">

</div>

<br>

pdf-x 是一个原生 Windows 应用：C# 预先编译为本机代码，窗口用 WinUI 3，页面用 Win2D，
PDF 解析与渲染用 PDFium。界面只有一条放标签页的标题栏、一个边栏和文档本身，没有工具栏，
也没有状态栏；其余的东西在你需要时出现，用完就退场。

## 亮点

- **预览，而不是来回翻页。** 把鼠标停在链接上，或停在“Fig. 2”“Table 1”“Eq. (4)”“[12]”“图 3”
  这样的纯文本引用上，目标位置就会出现在一张浮动卡片里。可以固定、拖动、缩放，也可以直接跳过去。
- **键盘优先，但不强迫你用键盘。** 命令面板（`Ctrl+K`）、可选的 Vim 键位和链接提示，
  与普通的鼠标、触控板、滚轮操作并存。
- **为阅读而做。** 吸附到文字行的阅读标尺、暖纸与夜间纸张、分屏，以及五种颜色的高亮和批注，
  批注可以导出为 Markdown。
- **从上次停下的地方继续。** 下次启动时恢复标签页、阅读位置、缩放和分屏布局；
  首页用封面列出你最近在读的文档。
- **对 LaTeX 友好。** 双向 SyncTeX：`Ctrl`+双击跳到源码行，编辑器也可以反过来跳到 PDF。
- **English 与简体中文**，默认跟随 Windows 的显示语言。

<table>
  <tr>
    <td width="50%"><img src="assets/screenshots/start.png" alt="首页：最近阅读的文档以封面展示"></td>
    <td width="50%"><img src="assets/screenshots/palette.png" alt="文档上方的命令面板"></td>
  </tr>
  <tr>
    <td align="center"><sub>首页：按封面继续阅读</sub></td>
    <td align="center"><sub>命令面板：命令、目录、页码</sub></td>
  </tr>
  <tr>
    <td width="50%"><img src="assets/screenshots/dark.png" alt="深色主题与夜间纸张"></td>
    <td width="50%"><img src="assets/screenshots/hints.png" alt="链接提示：屏幕上每个链接都标上两个按键"></td>
  </tr>
  <tr>
    <td align="center"><sub>深色主题与夜间纸张</sub></td>
    <td align="center"><sub>链接提示：用键盘跳转或预览任意链接</sub></td>
  </tr>
</table>

<sub>截图为英文界面；应用内可在 **⋯ → 语言** 中切换。</sub>

## 安装

1. 从[最新发布页](https://github.com/amemiya02/pdf-x/releases/latest)下载
   `pdf-x-<版本>-win-x64.zip`。
2. 解压到任意位置，运行 `pdf-x.exe`。

没有安装程序，也不需要另装运行库，整个文件夹是自包含的。需要 64 位（x64）Windows 10
2004（内部版本 19041）或更高版本。

目前的构建还没有代码签名，首次运行时 Windows SmartScreen 可能会要求确认。pdf-x 不会把自己
注册为默认 PDF 应用；如果想这样用，请右键某个 PDF，选择**打开方式 → 选择其他应用**，
然后找到 `pdf-x.exe`。

### 更新

有新版本发布时，标题栏会出现一个**更新**按钮。点击它，选择**安装并重启**，pdf-x 会下载该版本，
用 GitHub 为它公布的 SHA-256 校验，替换自身的文件，然后重新打开你的文档并回到原来的位置。
也可以随时在 **⋯ → 检查更新…** 里手动检查。如果更新中途被打断，下次启动时会自动恢复到原来的版本。

检查更新是 pdf-x 唯一会联网的时候：大约每天向 GitHub 的发布接口发一次请求，
除了应用的版本号之外不带任何信息。可以在 **⋯ → 自动检查更新** 里关闭。
如果 pdf-x 无法写入自己所在的文件夹，它会改为提供下载页面。

### 命令行

```powershell
pdf-x.exe paper.pdf --page 12
```

```powershell
pdf-x.exe paper.pdf --synctex-forward "128:1:chapter2.tex"
```

再次启动时，文件会交给已经打开的那个窗口。设置、会话和高亮保存在 `%LOCALAPPDATA%\pdf-x`；
设置环境变量 `PDFX_DATA_DIR` 可以把它们放到别处（比如做成便携版）。

## 功能

| | |
|---|---|
| **阅读** | 连续滚动；`Ctrl`+滚轮平滑缩放，停下后按精确比例重新渲染；适合宽度与适合页面；左右或上下分屏；全屏 |
| **导航** | 标签页；缩略图；目录；后退与前进；跳转到页码；标记 |
| **预览** | 链接，以及对图、表、公式、章节、参考文献的纯文本引用，都可以浮动预览 |
| **查找** | 边输入边查找，支持区分大小写和正则表达式；所有结果列在边栏里 |
| **高亮** | 五种颜色；批注（LaTeX 原样保留）；导出为 Markdown。高亮保存在设置旁边，不会写入 PDF |
| **专注** | 阅读标尺；原色、暖纸、夜间三种纸张；浅色与深色主题 |
| **键盘** | 命令面板；Vim 键位；链接提示 |
| **LaTeX** | SyncTeX 正向与反向搜索，使用已安装的 TeX Live 或 MiKTeX 自带的 `synctex` 工具 |
| **会话** | 恢复标签页和阅读位置；再次启动会并入已打开的窗口（`--new-window` 可另开） |
| **语言** | English、简体中文 |
| **更新** | 大约每天向 GitHub 检查一次新版本，一键原地安装 |

### 快捷键

| 按键 | 操作 |
|---|---|
| `Ctrl+O` | 打开文件 |
| `Ctrl+K` | 命令面板 |
| `Ctrl+F`、`F3` / `Shift+F3` | 查找，下一个 / 上一个匹配 |
| `Ctrl+G` | 跳转到页码 |
| `Ctrl+B` | 边栏 |
| `Ctrl+H` | 高亮选中文字 |
| `Ctrl+\` | 分屏 |
| `Ctrl++` / `Ctrl+-` | 放大 / 缩小 |
| `Ctrl+0` / `Ctrl+1` / `Ctrl+2` | 适合页面 / 实际大小 / 适合宽度 |
| `Alt+←` / `Alt+→` | 后退 / 前进 |
| `Ctrl+Tab`、`Alt+1`…`9` | 切换标签页 |
| `F11` | 全屏 |

开启 Vim 键位时（默认开启，可在 **⋯** 菜单里关闭）：

| 按键 | 操作 |
|---|---|
| `j` / `k`、`d` / `u` | 滚动；半页 |
| `gg` / `G`、`12G` | 第一页 / 最后一页；跳转到第 12 页 |
| `/`、`n` / `N` | 查找；下一个 / 上一个匹配 |
| `f` / `F` | 链接提示：跳转 / 预览 |
| `m` + 字母、`'` + 字母 | 设置标记；跳转到标记 |
| `r` | 阅读标尺 |
| `gt` / `gT` | 下一个 / 上一个标签页 |
| `:` | 命令面板 |

在应用里按 `F1` 可以看到完整列表。

## 从源码构建

需要 Windows 10 或 11、[.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0)，
以及用于 Native AOT 链接的 MSVC 构建工具（Visual Studio 安装程序里的“使用 C++ 的桌面开发”）。

```powershell
git clone https://github.com/amemiya02/pdf-x.git
```

```powershell
dotnet build src/PdfX/PdfX.csproj
```

```powershell
dotnet publish src/PdfX/PdfX.csproj -c Release -r win-x64 -o artifacts/pdf-x-win-x64
```

ARM64 使用 `-r win-arm64 -p:Platform=ARM64`，另外还需要 ARM64 的 C++ 构建工具。
其余依赖由 NuGet 还原：PDFium
（[bblanchon/pdfium-binaries](https://github.com/bblanchon/pdfium-binaries)）、Win2D、
Windows App SDK 和 CommunityToolkit.Mvvm。

运行检查：

```powershell
dotnet run -c Release --project tests/PdfX.Core.Probe
```

```powershell
dotnet run -c Release --project tests/PdfX.Workspace.Tests
```

## 它是怎么做的

```
src/
  PdfX.Core/        PDFium 互操作与引擎。所有 PDFium 调用都在唯一的所有者线程上进行；
                    文本、链接、目录、搜索和引用识别都建立在它之上。
  PdfX.Viewer/      PdfViewport：基于 Win2D 的页面表面。瓦片、缩放、选区、叠加层、标尺。
  PdfX.Workspace/   设置、会话、最近文件、高亮、命令面板排序、Vim 按键状态机、SyncTeX 桥。
                    不依赖任何界面库。
  PdfX/             外壳：窗口、标签页、边栏、命令面板、预览卡、查找、首页。
tests/
  PdfX.Core.Probe/        生成测试用 PDF，并覆盖引擎的全部 API。
  PdfX.Workspace.Tests/   工作区库的测试。
  PdfX.Viewer.Host/       只包着 PdfViewport 的空窗口，带脚本化自测。
```

代码始终遵守的几条规则：

- **对 AOT 干净。** 只用 `{x:Bind}`，使用 CommunityToolkit.Mvvm 和 `System.Text.Json` 的
  源生成器，所有本机调用都用 `[LibraryImport]`。应用以 Native AOT 发布，没有裁剪警告。
- **PDFium 是单线程的。** 引擎的所有者线程之外，没有任何代码碰它；界面线程也从不等它。
- **页面是一个 `CanvasVirtualControl`。** 缩放和滚动交给合成器；手势停下后，
  瓦片再按精确比例重新渲染。
- **PDF 是不可信输入。** 只有 `http`、`https` 和 `mailto` 链接可以离开应用。

最初的设计稿和原型在 [`docs/design`](docs/design)。最终的界面有意偏离了原型的布局。

## 现状

pdf-x 目前是 0.1 版：可以日常使用，但还很年轻。下面的数字是在一台开发机上测得的
（Release、Native AOT、x64），不是受控的基准测试：

| | 实测 | 设计目标 |
|---|---|---|
| 进程启动到出现窗口 | 约 0.3 秒 | 0.25 秒 |
| 空窗口的工作集 | 约 120 MB | 40 MB |
| 打开 100 页文档 | 约 190–230 MB | 60 MB |
| 下载大小 | 压缩包约 35 MB，解压后约 87 MB | — |

内存目标没有达到。在打开任何文档之前，一个空的 WinUI 3 窗口就已经占用约 115 MB，
其余部分还没有做过剖析。

已知的不足：

- 夜间纸张会连图片一起反色。
- 还没有安装程序、文件关联和代码签名。
- 触控、手写笔、在缩放比例不同的显示器之间移动窗口，以及 GPU 设备丢失，都没有测试过。
  目前没有 ARM64 的下载；项目已经为它做了配置，但还没有实际构建和运行过。
- 非常长的文档（在当前缩放下约一百万设备无关像素高）会以降低的比例渲染。
- 不支持打印、填写表单和编辑。pdf-x 只是一个阅读器。

## 参与贡献

欢迎提交 issue 和 pull request。如果改动比修一个 bug 更大，请先开一个 issue 把方案谈妥，
免得白费工夫。提交之前请运行两个测试项目，并保持 AOT 发布没有警告。

## 致谢

pdf-x 建立在 [PDFium](https://pdfium.googlesource.com/pdfium/)（通过
[pdfium-binaries](https://github.com/bblanchon/pdfium-binaries)）、
[Win2D](https://github.com/microsoft/Win2D)、
[Windows App SDK](https://github.com/microsoft/WindowsAppSDK) 和
[.NET Community Toolkit](https://github.com/CommunityToolkit/dotnet) 之上。
它的许多想法来自 [SumatraPDF](https://www.sumatrapdfreader.org/) 和
[Sioyek](https://sioyek.info/)。

截图中的文档是 TikZ & PGF 手册，© Till Tantau 及贡献者。

## 许可证

[MIT](LICENSE)。PDFium 采用 BSD-3-Clause 与 Apache-2.0 许可证。
