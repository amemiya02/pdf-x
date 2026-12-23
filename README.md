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

A native Windows app: WinUI 3, Win2D and PDFium, compiled with .NET Native AOT. One strip
with your tabs, the page and the zoom, a sidebar, and the document. No toolbar, no status bar.

## Features

- **Previews instead of page-flipping.** Hover a link, or a plain-text reference such as
  “Fig. 2”, “Table 1”, “Eq. (4)” or “[12]”, and the target appears in a floating card.
- **Keyboard-first.** Command palette (`Ctrl+K`), optional Vim keys and link hints, alongside
  ordinary mouse and touchpad use.
- **Made for reading.** Single or two-page spreads (with the cover alone, like a book), split
  view, reading ruler, Sepia and Night paper.
- **Highlights that stay put.** Add notes, undo, export them as Markdown, or save a copy of the PDF with
  them inside. If the file changes, highlights are found again by their text.
- **Picks up where you left off.** Tabs, positions and zoom come back on the next launch.
- **LaTeX-friendly.** Documents reload in place when you rebuild them, with SyncTeX in both
  directions.
- **The rest of the job.** Filling in forms, printing, presenting, rotating and printed page numbers.
- **Updates itself** with one click, verified against the checksum GitHub publishes.
- **English and 简体中文**, following Windows by default.

<table>
  <tr>
    <td width="50%"><img src="assets/screenshots/start.png" alt="The start page, with recently read documents shown as covers"></td>
    <td width="50%"><img src="assets/screenshots/palette.png" alt="The command palette over a document"></td>
  </tr>
  <tr>
    <td width="50%"><img src="assets/screenshots/dark.png" alt="Dark theme with Night paper"></td>
    <td width="50%"><img src="assets/screenshots/hints.png" alt="Link hints: every link on screen labelled with two keys"></td>
  </tr>
</table>

## Install

Download `pdf-x-<version>-win-x64.zip` from the
[latest release](https://github.com/amemiya02/pdf-x/releases/latest), extract it anywhere and
run `pdf-x.exe`. Requires 64-bit Windows 10 (2004) or later. The build is not code-signed, so
SmartScreen may ask for confirmation the first time.

```powershell
pdf-x.exe paper.pdf --page 12
```

## Shortcuts

| Keys | Action |
|---|---|
| `Ctrl+O` | Open a file |
| `Ctrl+K` | Command palette |
| `Ctrl+F`, `F3` | Find, next match |
| `Ctrl+G` | Go to page |
| `Ctrl+B` | Sidebar |
| `Ctrl+H` | Highlight the selection |
| `Ctrl+Z` / `Ctrl+Y` | Undo / redo a change to highlights |
| `Ctrl+P` | Print |
| `Ctrl+S` | Save a copy |
| `Tab` / `Shift+Tab` | Next / previous form field |
| `Ctrl+\` | Split view |
| `Ctrl+0` / `Ctrl+2` | Fit page / fit width |
| `Alt+←` / `Alt+→` | Back / forward |
| `Ctrl+]` / `Ctrl+[` | Rotate right / left |
| `Ctrl+Shift+T` | Reopen a closed tab |
| `F5` / `F11` | Present / full screen |
| `Ctrl+,` | Settings |

With Vim keys on: `j`/`k` scroll, `gg`/`G` first/last page, `/` find, `f` link hints, `m`/`'`
marks. Press `F1` in the app for the full list.

## Build

Needs the [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0) and the MSVC build
tools (“Desktop development with C++”).

```powershell
dotnet publish src/PdfX/PdfX.csproj -c Release -r win-x64 -o artifacts/pdf-x-win-x64
```

[How it is put together, and how to run the checks](docs/architecture.md).

## License

[MIT](LICENSE). Built on [PDFium](https://pdfium.googlesource.com/pdfium/),
[Win2D](https://github.com/microsoft/Win2D) and the
[Windows App SDK](https://github.com/microsoft/WindowsAppSDK); inspired by
[SumatraPDF](https://www.sumatrapdfreader.org/) and [Sioyek](https://sioyek.info/).
Screenshots show the TikZ & PGF manual, © Till Tantau and contributors.
