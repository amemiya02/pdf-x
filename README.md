<div align="center">

<img src="assets/icon.png" width="112" height="112" alt="pdf-x icon">

# pdf-x

**A fast, quiet PDF reader for Windows, built for long reading sessions and research papers.**

[![Build](https://img.shields.io/github/actions/workflow/status/amemiya02/pdf-x/ci.yml?branch=main&label=build)](https://github.com/amemiya02/pdf-x/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/amemiya02/pdf-x?label=release)](https://github.com/amemiya02/pdf-x/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/amemiya02/pdf-x/total)](https://github.com/amemiya02/pdf-x/releases)
[![License: MIT](https://img.shields.io/github/license/amemiya02/pdf-x)](LICENSE)
![Windows 10 and 11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4)
![.NET 11 Native AOT](https://img.shields.io/badge/.NET%2011-Native%20AOT-512BD4)

**English** · [简体中文](README.zh-CN.md)

<br>

<img src="assets/screenshots/reading.png" width="880" alt="Reading a manual in pdf-x: contents in the sidebar, and a floating preview of the section a link points to">

</div>

<br>

pdf-x is a native Windows app: C# compiled ahead of time, WinUI 3 for the window, Win2D for the
page, PDFium for the PDF. The interface is one title strip with your tabs, a sidebar, and the
document. There is no toolbar and no status bar; everything else appears when you ask for it
and leaves when you are done.

## Highlights

- **Previews instead of page-flipping.** Hover a link, or a plain-text reference such as
  “Fig. 2”, “Table 1”, “Eq. (4)” or “[12]”, and the target appears in a floating card. Pin it,
  drag it, resize it, or jump there.
- **Keyboard-first, never keyboard-only.** A command palette (`Ctrl+K`), optional Vim keys and
  link hints sit alongside ordinary mouse, touchpad and scroll-wheel behaviour.
- **Made for reading.** A ruler that snaps to lines of text, Sepia and Night paper, split view,
  and five highlighter inks with notes you can export as Markdown.
- **Picks up where you left off.** Tabs, positions, zoom and split layout come back on the next
  launch; the start page shows what you were reading, by cover.
- **LaTeX-friendly.** SyncTeX in both directions: `Ctrl`+double-click jumps to the source line,
  and your editor can jump to the PDF.
- **English and 简体中文**, following Windows by default.

<table>
  <tr>
    <td width="50%"><img src="assets/screenshots/start.png" alt="The start page, with recently read documents shown as covers"></td>
    <td width="50%"><img src="assets/screenshots/palette.png" alt="The command palette over a document"></td>
  </tr>
  <tr>
    <td align="center"><sub>Start page: continue reading, by cover</sub></td>
    <td align="center"><sub>Command palette: commands, contents, page numbers</sub></td>
  </tr>
  <tr>
    <td width="50%"><img src="assets/screenshots/dark.png" alt="Dark theme with Night paper"></td>
    <td width="50%"><img src="assets/screenshots/hints.png" alt="Link hints: every link on screen labelled with two keys"></td>
  </tr>
  <tr>
    <td align="center"><sub>Dark theme with Night paper</sub></td>
    <td align="center"><sub>Link hints: follow or preview any link from the keyboard</sub></td>
  </tr>
</table>

## Install

1. Download `pdf-x-<version>-win-x64.zip` from the
   [latest release](https://github.com/amemiya02/pdf-x/releases/latest).
2. Extract it anywhere and run `pdf-x.exe`.

There is no installer and nothing else to install; the folder is self-contained. Requires
64-bit (x64) Windows 10 version 2004 (build 19041) or later.

The builds are not code-signed yet, so Windows SmartScreen may ask for confirmation the first
time. pdf-x does not register itself as the default PDF app; to use it that way, right-click a
PDF, choose **Open with → Choose another app**, and browse to `pdf-x.exe`.

### Updates

When a newer release is published, an **Update** button appears in the title bar. Click it,
choose **Install and restart**, and pdf-x downloads the release, checks it against the SHA-256
that GitHub publishes for it, replaces its own files and reopens your documents where you were.
You can also check at any time from **⋯ → Check for updates…**. If an update is cut off
half-way, the next start puts the previous version back.

The check is the only time pdf-x uses the network: one request to the GitHub releases API,
about once a day, carrying nothing but the app's version. Turn it off under
**⋯ → Check for updates automatically**. If pdf-x cannot write to its own folder, it offers
the download page instead.

### Command line

```powershell
pdf-x.exe paper.pdf --page 12
```

```powershell
pdf-x.exe paper.pdf --synctex-forward "128:1:chapter2.tex"
```

A second launch hands its files to the window that is already open. Settings, the session and
your highlights live in `%LOCALAPPDATA%\pdf-x`; set `PDFX_DATA_DIR` to keep them somewhere else
(for a portable copy, for example).

## Features

| | |
|---|---|
| **Reading** | Continuous scrolling; smooth `Ctrl`+wheel zoom, re-rendered sharp at the exact scale; fit width and fit page; split view, side by side or stacked; full screen |
| **Navigation** | Tabs; thumbnails; table of contents; back and forward; go to page; marks |
| **Previews** | Floating previews for links and for plain-text references to figures, tables, equations, sections and citations |
| **Search** | Incremental find with match case and regular expressions; every result listed in the sidebar |
| **Highlights** | Five inks; notes (LaTeX kept as written); export to Markdown. Highlights are stored beside your settings and never written into the PDF |
| **Focus** | Reading ruler; Original, Sepia and Night paper; light and dark themes |
| **Keyboard** | Command palette; Vim keys; link hints |
| **LaTeX** | SyncTeX inverse and forward search, using the `synctex` tool of an installed TeX Live or MiKTeX |
| **Sessions** | Restores tabs and reading positions; a second launch joins the open window (`--new-window` opts out) |
| **Languages** | English, 简体中文 |
| **Updates** | Checks GitHub for a new release about once a day and installs it in place with one click |

### Shortcuts

| Keys | Action |
|---|---|
| `Ctrl+O` | Open a file |
| `Ctrl+K` | Command palette |
| `Ctrl+F`, `F3` / `Shift+F3` | Find, next / previous match |
| `Ctrl+G` | Go to page |
| `Ctrl+B` | Sidebar |
| `Ctrl+H` | Highlight the selection |
| `Ctrl+\` | Split view |
| `Ctrl++` / `Ctrl+-` | Zoom in / out |
| `Ctrl+0` / `Ctrl+1` / `Ctrl+2` | Fit page / actual size / fit width |
| `Alt+←` / `Alt+→` | Back / forward |
| `Ctrl+Tab`, `Alt+1`…`9` | Switch tabs |
| `F11` | Full screen |

With Vim keys on (the default; turn them off under **⋯**):

| Keys | Action |
|---|---|
| `j` / `k`, `d` / `u` | Scroll; half a page |
| `gg` / `G`, `12G` | First / last page; go to page 12 |
| `/`, `n` / `N` | Find; next / previous match |
| `f` / `F` | Link hints: follow / preview |
| `m` + letter, `'` + letter | Set a mark; jump to it |
| `r` | Reading ruler |
| `gt` / `gT` | Next / previous tab |
| `:` | Command palette |

Press `F1` in the app for the complete list.

## Build from source

You need Windows 10 or 11, the [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0),
and the MSVC build tools (“Desktop development with C++” in the Visual Studio installer) for
Native AOT linking.

```powershell
git clone https://github.com/amemiya02/pdf-x.git
```

```powershell
dotnet build src/PdfX/PdfX.csproj
```

```powershell
dotnet publish src/PdfX/PdfX.csproj -c Release -r win-x64 -o artifacts/pdf-x-win-x64
```

For ARM64 use `-r win-arm64 -p:Platform=ARM64`; that also needs the ARM64 C++ build tools.
NuGet restores everything else: PDFium
([bblanchon/pdfium-binaries](https://github.com/bblanchon/pdfium-binaries)), Win2D, the Windows
App SDK and CommunityToolkit.Mvvm.

Run the checks:

```powershell
dotnet run -c Release --project tests/PdfX.Core.Probe
```

```powershell
dotnet run -c Release --project tests/PdfX.Workspace.Tests
```

## How it is built

```
src/
  PdfX.Core/        PDFium interop and the engine. One owner thread makes every PDFium call;
                    text, links, outline, search and reference detection are built on top.
  PdfX.Viewer/      PdfViewport: the Win2D page surface. Tiles, zoom, selection, overlays, ruler.
  PdfX.Workspace/   Settings, session, recent files, highlights, palette ranking, the Vim key
                    machine, the SyncTeX bridge. No UI dependencies.
  PdfX/             The shell: window, tabs, sidebar, palette, previews, find, start page.
tests/
  PdfX.Core.Probe/        Generates fixture PDFs and exercises the whole engine API.
  PdfX.Workspace.Tests/   Tests for the workspace library.
  PdfX.Viewer.Host/       A bare window around PdfViewport with a scripted self-test.
```

A few rules the code keeps:

- **AOT-clean.** `{x:Bind}` only, CommunityToolkit.Mvvm and `System.Text.Json` source
  generators, `[LibraryImport]` for every native call. The app publishes with Native AOT and
  no trim warnings.
- **PDFium is single-threaded.** Nothing outside the engine's owner thread touches it; the UI
  thread never waits on it.
- **The page is a `CanvasVirtualControl`.** The compositor handles zoom and scroll; tiles are
  re-rendered at the exact scale once a gesture settles.
- **A PDF is untrusted input.** Only `http`, `https` and `mailto` links may leave the app.

The original design brief and prototype are in [`docs/design`](docs/design). The shipped
interface deliberately departs from the prototype's layout.

## Status

pdf-x is at 0.1: usable every day, and young. Measured on one development machine (Release,
Native AOT, x64), not a controlled benchmark:

| | Measured | Design goal |
|---|---|---|
| Process start to window | about 0.3 s | 0.25 s |
| Empty window, working set | about 120 MB | 40 MB |
| 100-page document open | about 190–230 MB | 60 MB |
| Download size | about 35 MB zipped, 87 MB extracted | — |

The memory goals are not met. An empty WinUI 3 window already costs about 115 MB before any
document is open, and the rest has not been profiled yet.

Known gaps:

- Night paper inverts images along with text.
- No installer, no file association, and no code signing yet.
- Touch, pen, moving between monitors with different scaling, and GPU device loss have not
  been tested. There is no ARM64 download yet; the project is set up to build for it, but
  that build has not been produced or run.
- Very tall documents (around a million device-independent pixels at the current zoom) are
  rendered at a reduced scale.
- No printing, form filling, or editing. pdf-x is a reader.

## Contributing

Issues and pull requests are welcome. For anything larger than a fix, please open an issue
first so the approach can be agreed before you spend time on it. Run both test projects before
sending a change, and keep the AOT publish free of warnings.

## Acknowledgements

pdf-x stands on [PDFium](https://pdfium.googlesource.com/pdfium/) (via
[pdfium-binaries](https://github.com/bblanchon/pdfium-binaries)),
[Win2D](https://github.com/microsoft/Win2D), the
[Windows App SDK](https://github.com/microsoft/WindowsAppSDK) and the
[.NET Community Toolkit](https://github.com/CommunityToolkit/dotnet). Its ideas owe a great
deal to [SumatraPDF](https://www.sumatrapdfreader.org/) and [Sioyek](https://sioyek.info/).

The screenshots show the TikZ & PGF manual, © Till Tantau and contributors.

## License

[MIT](LICENSE). PDFium is licensed under BSD-3-Clause and Apache-2.0.
