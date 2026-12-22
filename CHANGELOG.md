# Changelog

All notable changes to pdf-x are recorded here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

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

[0.1.3]: https://github.com/amemiya02/pdf-x/releases/tag/v0.1.3
[0.1.2]: https://github.com/amemiya02/pdf-x/releases/tag/v0.1.2
[0.1.1]: https://github.com/amemiya02/pdf-x/releases/tag/v0.1.1
[0.1.0]: https://github.com/amemiya02/pdf-x/releases/tag/v0.1.0
