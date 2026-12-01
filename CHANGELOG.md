# Changelog

All notable changes to pdf-x are recorded here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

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

[0.1.2]: https://github.com/amemiya02/pdf-x/releases/tag/v0.1.2
[0.1.1]: https://github.com/amemiya02/pdf-x/releases/tag/v0.1.1
[0.1.0]: https://github.com/amemiya02/pdf-x/releases/tag/v0.1.0
