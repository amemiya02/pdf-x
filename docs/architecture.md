# How pdf-x is put together

Four projects:

| Project | What it is | Knows nothing of |
|---|---|---|
| `src/PdfX.Core` | The PDF engine over PDFium: pages, text, links, references, search, forms, printing | windows |
| `src/PdfX.Workspace` | What outlives a window: settings, notes, session, recent files, updates. Also the command table, palette ranking and Vim keys | PDF, windows |
| `src/PdfX.Viewer` | `PdfViewport`, the control that shows and scrolls pages, with selection, highlights, forms and screen reader support | tabs, files, settings |
| `src/PdfX` | The app: window, tabs, sidebar, palette, dialogs | |

## Rules that hold everywhere

- **PDFium lives on one thread.** It is not thread-safe, so everything native goes through `PdfiumThread`, a queue ordered by
  priority: where a link leads, pages on screen, other views, pages about to be scrolled to, thumbnails. Long work is cut into
  batches of a few milliseconds, so that a page on screen never waits for a whole document. What comes back is a copy.
- **What could not be read is an error, not an empty page.** PDFium cannot tell the two apart. `FileSource` counts failed
  reads, and `NativeDocument.Read`, through which everything is asked of a document, turns them into a
  `PdfLoadException`, so that nothing with a part missing is ever shown, kept or saved. Its `Problem` tells a file
  that is out of reach, which is asked again later, from a damaged page, which is passed over. After a failed read the
  document is opened anew: PDFium keeps what it has made of it, such as a font without its letters.
- **What a reader enters into a form belongs to `PdfDocument`,** not to the PDFium instance, which gets the same entries
  again whenever it is opened anew. A field filled in while the file is out of reach is taken all the same.
- **Coordinates are PDF points from the top left** of the page.
- **Nothing slow stands before the first page.** Links work as soon as a page is there; what “Fig. 2” refers to is looked up
  afterwards. The outline arrives with its titles, and where an entry leads is worked out when it is needed.
- **Text is read once.** `DocumentText` keeps what a search needs of every page, so that a second query takes milliseconds.
  Where the characters are is read again for the few pages that show them.
- **The reader's files are never written to.** Notes are kept beside the settings, and “Save a copy” writes a new file.
- **The app's own files are replaced in one step** (`AtomicFile`). One that cannot be read is kept aside, not overwritten, and
  a single setting that is not known costs that setting only.

## The interface

- **One table of commands**, `MainWindow.Commands.cs`. The keyboard, the palette, the menus, tooltips and the list of shortcuts
  are made from it. Two commands with the same keys are refused.
- **One file of sizes, colours and styles**, `Themes/Tokens.xaml`. Nothing else writes one down.
- **One file of texts**, `Strings.cs`, each in English and Simplified Chinese.
- **Notices** say what happened. A failure says why and stays until it is closed; what can be taken back offers that.
- **Dialogs** are shown by `ShowAsync` alone, one at a time and not before the window is there.

`tests/PdfX.Workspace.Tests/InterfaceTests.cs` checks these rules in the source, and looks for texts, styles and names that
nothing uses. The app is compiled ahead of time (Native AOT), so there is no reflection: bindings are `x:Bind`, JSON goes
through `WorkspaceJsonContext`, native calls through `LibraryImport`.

## Checks

```powershell
dotnet build PdfX.slnx -c Release
dotnet run -c Release --project tests/PdfX.Workspace.Tests
dotnet run -c Release --project tests/PdfX.Core.Probe
dotnet run -c Release --project tests/PdfX.Viewer.Host -- tests/PdfX.Core.Probe/bin/x64/Release/net11.0/probe-out/fixture.pdf --selftest
```

The last one opens windows and needs a desktop, so CI only builds it; it uses the documents the engine checks make. Each takes
`--shard 1/4` to run a part, and the engine and viewer checks take `--only <text>`. Warnings are errors.

`dotnet run -c Release --project tests/PdfX.Core.Probe -- --bench` measures the engine on a book of 1,200 pages it makes itself.
