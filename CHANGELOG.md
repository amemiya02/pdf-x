# Changelog

All notable changes to pdf-x are recorded here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Fixed

- A settings file that was edited by hand and saved with a byte-order mark, as some editors and Windows PowerShell do,
  no longer resets all settings. The same goes for the files with the tabs, recent documents and highlights.

## [0.1.4] - 2026-12-23

### Added

- **The page number is always in sight**, in the title bar. Click it, or press `Ctrl+G`, and type a page.
- **Undo for highlights** (`Ctrl+Z` / `Ctrl+Y`): making, recolouring, deleting and editing a note.
  Deleting one also offers Undo on the spot. With Vim keys, `Ctrl+Y` scrolls unless there is something to redo.
- Search results are a sidebar panel of their own, so you can look at the contents and come back.
- The sidebar says how many highlights there are, and exports them from there.
- A list of all open documents beside the tabs when there are more than fit.
- Commands are found in the palette by their English and their Chinese names.

### Changed

- **Windows can be narrow.** The title bar gives way step by step, the sidebar slides over the page
  instead of squeezing it, and search, palette and start page fit. Before, tabs disappeared and
  buttons lay on top of each other.
- **Searching again is about 150 times faster.** The first search in a 1,200-page book still takes
  two seconds to go through all of it, but the next one takes 12 ms.
- **Documents with a long table of contents open faster**: in the same book the first page no longer
  waits 200 ms for it, and links work at once instead of after two seconds.
- Failures say why, and stay until you close them: a damaged file, one that another program has
  locked, one you may not read, a scan without text to search, a regular expression with a mistake.
- The **⋯** menu is down from 21 entries to 15. Theme and language are in **Settings**, the check for
  updates is in **About** and the palette, and highlights are exported from the sidebar.
- Thumbnails take the colour of the paper: no more white pages beside Night paper.
- Results of a search begin with a whole word.
- **Paper: Automatic** is Night while the app is dark. It replaces the separate setting.
- A new document opens at the last fit you chose (width, page or actual size).

### Removed

- Settings that had one right answer: smooth scrolling and reloading changed files are always on. The
  default zoom and the print size are remembered from when you last chose them. The rest of
  **Settings** is down from 15 choices to 9.

### Fixed

- Highlighting a selection that reaches beyond the pages near the screen marked nothing on the others,
  although the highlights were listed.
- A damaged page ended the search. Now it is passed over, and the result says how many pages could not be read.
- A protected document opened from Explorer often failed without asking for its password.
- While a file could not be read, such as on a network drive that was gone for a moment, its pages were
  taken for empty: no text, no links, highlights lost, white gaps in a saved copy. Now nothing incomplete
  is kept, what is missing on screen comes back by itself, and what you type into a form meanwhile is
  filled in then.
- Copying a long selection could leave out pages without a word.
- A slow regular expression could not be stopped, and showed nothing until it had been through every page.
- A link or search result that took a moment to look up could still move the page after you had gone
  somewhere else.
- One unknown value in the settings file, such as from a newer version, reset every setting; in the
  session file it lost every tab.
- Typing `:12` in the palette also listed unrelated commands.

## [0.1.3] - 2026-12-22

### Added

- **Print** (`Ctrl+P`): printer, page ranges, copies, two-sided and size, with the driver's own
  preferences one click away. Pages are sent as vector graphics in the background, so you can
  keep reading.
- **Documents reload by themselves** when their file changes, at the same place and zoom: rebuild
  a LaTeX paper and keep reading.
- **Highlights follow the text.** When a file changes, its highlights are found again by the words
  they were made on. A passage that is gone stays in the sidebar with its note. If a file was
  rewritten while it was closed and too little of it matches, pdf-x says so and keeps the notes with
  the earlier version.
- **Save a copy** (`Ctrl+S`), with highlights and notes written as standard PDF annotations if you
  like. The original is never touched.
- **Fill in PDF forms**: text, check boxes, radio buttons, drop-down lists and lists, by mouse or
  keyboard (`Tab` / `Shift+Tab`) and in any script your input method can write. What you fill in is
  printed and goes into **Save a copy**; pdf-x asks before closing or reloading a form you have not
  saved. XFA forms and signed forms can be read but not filled in, and scripts in a form are not run.
- **Rotate** the pages (`Ctrl+]` / `Ctrl+[`), remembered per document.
- **Present** (`F5`): one page at a time on a black screen.
- **Settings** (`Ctrl+,`), including options that had no switch before: smooth scrolling, zoom for
  new documents, Night paper with a dark app, restoring the session and the SyncTeX editor.
- **Document properties** (`Alt+Enter`).
- **Printed page numbers** (“iv”, “A-3”) in the page indicator, thumbnails, contents and search
  results. `Ctrl+G` accepts them.
- Reopen a closed tab (`Ctrl+Shift+T`), copy without line breaks (`Ctrl+Shift+C`), and find whole
  words only.
- Pan by dragging with the middle mouse button, or with `h` / `l` and the arrow keys when a page
  is wider than the window.
- **Pages can be read with a screen reader**, by character, word, line, paragraph and page, with the
  selection shared both ways. Links and highlights with their notes are elements of their own, a new
  page is announced once the view rests on it, and a page without text says that it may be a scan.
- pdf-x can add itself to Windows' list of PDF apps, and remove itself again, from Settings.

### Changed

- The session is saved while you read, so a crash or a power cut no longer loses your tabs.
- At start, the document you were reading opens first and the other tabs follow. Opening a PDF from
  Explorer brings the last session back beside it instead of replacing it, and tabs on a drive that
  is not connected are kept for next time.
- Closing the window while something is being printed or saved asks first, and can wait for it.
- Notes belong to a document's content instead of its path, so they are still there after the file
  is moved or renamed.

### Fixed

- Text and tick marks in filled-in PDF forms are shown. They used to be blank.
- The quoted passage in the note editor is readable when the app is dark and Windows is light.
- Screen readers announce tabs, pages, contents, highlights, search results and commands by name, and
  the menu key opens the menus of tabs, highlights and recent documents.
- A window opened with `--new-window` no longer replaces the main window's session when it closes.
- Default zoom “Fit page” is applied to new documents.
- The window opens again at the size and place it had, maximized if it was.

## [0.1.2] - 2026-12-01

### Added

- Two-page layout: facing pages side by side, or with the first page alone as in a printed
  book. Choose it under **⋯ → Page layout** or from the command palette.

### Fixed

- With the sidebar closed, the first tab no longer slides under the sidebar button.
- In fit-page view, reopening a document no longer lands one page (or spread) early.

## [0.1.1] - 2026-11-30

### Added

- Update check against the project's GitHub releases, about once a day or on demand, with an
  **Update** button in the title bar when a newer version exists.
- One-click install: the release is downloaded, verified against its published SHA-256,
  swapped in place, and the app restarts with the session restored. Can be turned off.

## [0.1.0] - 2026-11-30

The first release.

### Added

- Continuous reading on a Win2D virtual surface, with zoom re-rendered at the exact scale,
  fit width, fit page, split view and full screen.
- Tabs, page thumbnails, table of contents, back/forward history and marks.
- Floating previews for links and for plain-text references to figures, tables, equations,
  sections and citations.
- Incremental find with match case and regular expressions, with results in the sidebar.
- Highlights in five inks with notes, exported as Markdown.
- Reading ruler; Original, Sepia and Night paper; light and dark themes.
- Command palette, optional Vim keys and link hints.
- SyncTeX inverse and forward search.
- Session restore and a single window per user.
- A start page that shows recent documents by their first page.
- English and Simplified Chinese, following Windows by default.

[Unreleased]: https://github.com/amemiya02/pdf-x/compare/v0.1.4...main
[0.1.4]: https://github.com/amemiya02/pdf-x/releases/tag/v0.1.4
[0.1.3]: https://github.com/amemiya02/pdf-x/releases/tag/v0.1.3
[0.1.2]: https://github.com/amemiya02/pdf-x/releases/tag/v0.1.2
[0.1.1]: https://github.com/amemiya02/pdf-x/releases/tag/v0.1.1
[0.1.0]: https://github.com/amemiya02/pdf-x/releases/tag/v0.1.0
