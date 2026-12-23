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

原生 Windows 应用：WinUI 3、Win2D 与 PDFium，以 .NET Native AOT 编译。一条标题栏放标签页、页码和缩放，
一个边栏，其余都是文档。没有工具栏，也没有状态栏。

## 功能

- **预览，而不是来回翻页。** 鼠标停在链接或“Fig. 2”“Table 1”“Eq. (4)”“[12]”“图 3”这类纯文本引用上，
  目标位置就会出现在浮动卡片里。
- **键盘优先。** 命令面板（`Ctrl+K`）、可选的 Vim 键位和链接提示，同时不影响鼠标和触控板操作。
- **为阅读而做。** 单页或双页并排（可像书一样让封面单独一页）、分屏、阅读标尺、暖纸与夜间纸张。
- **高亮不会丢。** 可以添加批注、撤销、导出为 Markdown，或另存一份带高亮的 PDF。文件内容变化后，
  会按原文重新找到高亮的位置。
- **从上次停下的地方继续。** 下次启动时恢复标签页、阅读位置和缩放。
- **对 LaTeX 友好。** 重新编译后文档原地刷新，并支持双向 SyncTeX。
- **其余该有的也有。** 填写表单、打印、放映、旋转，以及书中印刷的页码。
- **一键自动更新**，并用 GitHub 公布的校验值验证安装包。
- **English 与简体中文**，默认跟随 Windows。

<table>
  <tr>
    <td width="50%"><img src="assets/screenshots/start.png" alt="首页：最近阅读的文档以封面展示"></td>
    <td width="50%"><img src="assets/screenshots/palette.png" alt="文档上方的命令面板"></td>
  </tr>
  <tr>
    <td width="50%"><img src="assets/screenshots/dark.png" alt="深色主题与夜间纸张"></td>
    <td width="50%"><img src="assets/screenshots/hints.png" alt="链接提示：屏幕上每个链接都标上两个按键"></td>
  </tr>
</table>

## 安装

从[最新发布页](https://github.com/amemiya02/pdf-x/releases/latest)下载 `pdf-x-<版本>-win-x64.zip`，
解压到任意位置，运行 `pdf-x.exe`。需要 64 位 Windows 10（2004）或更高版本。程序没有代码签名，
首次运行时 SmartScreen 可能会要求确认。

```powershell
pdf-x.exe paper.pdf --page 12
```

## 快捷键

| 按键 | 操作 |
|---|---|
| `Ctrl+O` | 打开文件 |
| `Ctrl+K` | 命令面板 |
| `Ctrl+F`、`F3` | 查找、下一个匹配 |
| `Ctrl+G` | 跳转到页码 |
| `Ctrl+B` | 边栏 |
| `Ctrl+H` | 高亮选中文字 |
| `Ctrl+Z` / `Ctrl+Y` | 撤销 / 重做对高亮的修改 |
| `Ctrl+P` | 打印 |
| `Ctrl+S` | 保存副本 |
| `Tab` / `Shift+Tab` | 下一个 / 上一个表单域 |
| `Ctrl+\` | 分屏 |
| `Ctrl+0` / `Ctrl+2` | 适合页面 / 适合宽度 |
| `Alt+←` / `Alt+→` | 后退 / 前进 |
| `Ctrl+]` / `Ctrl+[` | 向右 / 向左旋转 |
| `Ctrl+Shift+T` | 重新打开关闭的标签页 |
| `F5` / `F11` | 放映 / 全屏 |
| `Ctrl+,` | 设置 |

开启 Vim 键位时：`j`/`k` 滚动，`gg`/`G` 首页/末页，`/` 查找，`f` 链接提示，`m`/`'` 标记。
在应用里按 `F1` 查看完整列表。

## 构建

需要 [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0) 和 MSVC 构建工具
（“使用 C++ 的桌面开发”）。

```powershell
dotnet publish src/PdfX/PdfX.csproj -c Release -r win-x64 -o artifacts/pdf-x-win-x64
```

[项目结构与检查方法（英文）](docs/architecture.md)。

## 许可证

[MIT](LICENSE)。基于 [PDFium](https://pdfium.googlesource.com/pdfium/)、
[Win2D](https://github.com/microsoft/Win2D) 与
[Windows App SDK](https://github.com/microsoft/WindowsAppSDK) 构建，灵感来自
[SumatraPDF](https://www.sumatrapdfreader.org/) 和 [Sioyek](https://sioyek.info/)。
截图中的文档是 TikZ & PGF 手册，© Till Tantau 及贡献者。
