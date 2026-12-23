using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PdfX.Core;
using Windows.Graphics;

namespace PdfX.Viewer.Host;

public sealed partial class HostWindow : Window
{
    private readonly PdfViewport _viewport = new();
    private readonly string[] _args;
    private readonly string _outDir;
    private readonly StreamWriter _log;
    private int _viewChangedCount, _selectionChangedCount, _selectionCompletedCount;

    public HostWindow(string[] args)
    {
        _args = args;
        int outIdx = Array.IndexOf(args, "--out");
        _outDir = outIdx >= 0 && outIdx + 1 < args.Length ? args[outIdx + 1] : Path.Combine(AppContext.BaseDirectory, "selftest");
        Directory.CreateDirectory(_outDir);
        _log = new StreamWriter(Path.Combine(_outDir, "selftest.log"), false, Encoding.UTF8) { AutoFlush = true };

        Title = "PdfX.Viewer host";
        var root = new Grid { Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0xE6, 0xE7, 0xEA)) };
        root.Children.Add(_viewport);
        Content = root;
        AppWindow.Resize(new SizeInt32(1100, 900));
        if (args.Contains("--selftest"))
        {
            // Somebody may be working on this desktop: stay out of the way, and out of reach of a stray click.
            AppWindow.IsShownInSwitchers = false;
            int place = OwnPlace();
            AppWindow.Move(new PointInt32(-20000 - place % 10 * 1200, -20000 - place / 10 * 1000));
        }

        _viewport.ViewChanged += (s, e) => _viewChangedCount++;
        _viewport.SelectionChanged += (s, e) => _selectionChangedCount++;
        _viewport.SelectionCompleted += (s, e) => _selectionCompletedCount++;
        _viewport.Navigating += (s, a) => Log($"Navigating from {a}");
        _viewport.ExternalLinkRequested += (s, u) => Log($"ExternalLinkRequested {u}");
        _viewport.LinkHoverStarted += (s, e) => Log($"LinkHoverStarted {e.Label} -> p{e.Destination.PageIndex}");

        Application.Current.UnhandledException += (s, e) => Log("UNHANDLED " + e.Exception);
        root.Loaded += async (s, e) => await RunAsync();
    }

    private static Mutex? s_place;

    /// <summary>A number no other running self test has, so that no window lies over another: what is at a point is asked of Windows.</summary>
    private static int OwnPlace()
    {
        for (int i = 0; ; i++)
        {
            s_place = new Mutex(false, $"PdfX.Viewer.Host.Place{i}", out bool isNew);
            if (isNew || i == 99) return i;
            s_place.Dispose();
        }
    }

    private void Log(string line)
    {
        string l = $"[{DateTime.Now:HH:mm:ss.fff}] {line}";
        _log.WriteLine(l);
        Debug.WriteLine(l);
    }

    private string? PdfPath => _args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal) && a.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase));

    private async Task RunAsync()
    {
        bool selftest = _args.Contains("--selftest");
        try
        {
            if (PdfPath is not { } path) { Log("no pdf path"); return; }
            var sw = Stopwatch.StartNew();
            var doc = await PdfDocument.OpenAsync(path);
            Log($"opened {doc.FileName}: {doc.PageCount} pages in {sw.ElapsedMilliseconds} ms; page0={doc.PageSizes[0]}");
            _viewport.Document = doc;
            doc.Release(); // viewport holds its own reference
            _viewport.Focus(FocusState.Programmatic);
            if (selftest)
            {
                if (!_args.Contains("--checks-only")) await SelfTestAsync(doc);
                await FeatureChecksAsync(path);
            }
        }
        catch (Exception ex)
        {
            Log("FATAL " + ex);
            _failed++;
        }
        finally
        {
            if (selftest)
            {
                Log($"RESULT {_passed} passed, {_failed} failed");
                Log("closing");
                _viewport.Close();
                _log.Flush();
                Environment.Exit(_failed); // Application.Exit reports success whatever ExitCode says
            }
        }
    }

    private int _steps;

    private async Task Step(string name, Func<Task> action)
    {
        // --shard 2/4: every fourth step, beginning with the second. --only <text>: just the steps with this in their name.
        if (Array.IndexOf(_args, "--shard") is >= 0 and var at && _args[at + 1].Split('/') is [var shard, var shards] && _steps++ % int.Parse(shards) != int.Parse(shard) - 1) return;
        if (Array.IndexOf(_args, "--only") is >= 0 and var i && i + 1 < _args.Length && !name.Contains(_args[i + 1], StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            Log($"STEP {name} FAILED: {ex}");
            _failed++;
        }
    }

    private async Task Settle(int ms = 1200)
    {
        // Wait until no tiles are pending (or the timeout), then a couple of frames.
        var sw = Stopwatch.StartNew();
        await Task.Delay(150);
        while (sw.ElapsedMilliseconds < ms * 4)
        {
            string d = _viewport.DiagnosticsSummary();
            if (sw.ElapsedMilliseconds > ms && d.Contains(" pending=0 ", StringComparison.Ordinal)) break;
            await Task.Delay(50);
        }
        await Task.Delay(120);
    }

    private async Task SelfTestAsync(PdfDocument doc)
    {
        await Settle(1500);
        Log("initial: " + _viewport.DiagnosticsSummary());
        Log("transform: " + _viewport.DiagnosticsTransformCheck());
        Capture("01-initial");

        await Step("scroll", async () =>
        {
            _viewport.ScrollByViewport(1.0);
            await Settle(800);
            Log("after ScrollByViewport(1): " + _viewport.DiagnosticsSummary());
            _viewport.ScrollByLines(3);
            await Settle(600);
            Log("after ScrollByLines(3): " + _viewport.DiagnosticsSummary());
            Capture("02-scrolled");
            _viewport.ScrollToStart();
            await Settle(600);
        });

        foreach (double z in new[] { 2.0, 0.5, 3.3 })
        {
            await Step("zoom " + z, async () =>
            {
                _viewport.SetZoom(z, animate: true);
                await Settle(1200);
                Log($"after SetZoom({z}): " + _viewport.DiagnosticsSummary());
                Log("transform: " + _viewport.DiagnosticsTransformCheck());
                Capture($"03-zoom-{z.ToString(CultureInfo.InvariantCulture)}");
            });
        }

        await Step("zoom in/out", async () =>
        {
            _viewport.FitWidth();
            await Settle(600);
            Log("FitWidth: " + _viewport.DiagnosticsSummary());
            _viewport.ZoomIn(); _viewport.ZoomIn();
            await Settle(600);
            Log("ZoomIn x2: " + _viewport.DiagnosticsSummary());
            _viewport.ZoomOut();
            await Settle(600);
            Log("ZoomOut: " + _viewport.DiagnosticsSummary());
            _viewport.FitPage();
            await Settle(900);
            Log("FitPage: " + _viewport.DiagnosticsSummary());
            Log("transform: " + _viewport.DiagnosticsTransformCheck());
            Capture("04-fitpage");
            _viewport.FitWidth();
            await Settle(900);
        });

        await Step("appearance", async () =>
        {
            _viewport.Appearance = PageAppearance.Sepia;
            await Settle(400);
            Capture("05-sepia");
            _viewport.Appearance = PageAppearance.Night;
            await Settle(400);
            Capture("06-night");
            _viewport.Appearance = PageAppearance.Original;
            await Settle(300);
        });

        await Step("selection", async () =>
        {
            _viewport.SelectAll();
            for (int i = 0; i < 40 && !_viewport.GetSelection().Any(); i++) await Task.Delay(100);
            await Task.Delay(800);
            string text = _viewport.GetSelectedText();
            var spans = _viewport.GetSelection();
            Log($"SelectAll: HasSelection={_viewport.HasSelection} spans={spans.Count} chars={text.Length} rects(p0)={(spans.Count > 0 ? spans[0].Rects.Count : -1)}");
            Log("text head: " + text[..Math.Min(160, text.Length)].Replace('\n', '|'));
            Capture("07-selectall");
            _viewport.ClearSelection();
            Log($"selectionChanged={_selectionChangedCount} selectionCompleted={_selectionCompletedCount} (expected 0)");
        });

        await Step("search", async () =>
        {
            var hits = new List<SearchHit>();
            string pattern = _args.SkipWhile(a => a != "--find").Skip(1).FirstOrDefault() ?? "the";
            await foreach (var h in doc.SearchAsync(new SearchQuery(pattern)))
            {
                hits.Add(h);
                if (hits.Count >= 50) break;
            }
            Log($"search '{pattern}': {hits.Count} hits");
            _viewport.SetSearchHits(hits, hits.Count > 1 ? 1 : 0);
            var rects = hits.Count > 0 ? (await doc.GetPageTextAsync(hits[0].PageIndex)).GetRangeRects(hits[0].CharIndex, hits[0].Length) : [];
            if (hits.Count > 0) _viewport.GoTo(new PdfDestination(hits[0].PageIndex, null, rects.Count > 0 ? rects[0].Y : null), animate: false);
            await Settle(700);
            Capture("08-search");
            if (rects.Count > 0)
            {
                var r = rects[0];
                var vr = _viewport.PageToViewport(hits[0].PageIndex, r);
                Log($"PageToViewport(hit0)={vr}");
                if (vr is { } v)
                {
                    var back = _viewport.PointToPage(new Windows.Foundation.Point(v.X + v.Width / 2, v.Y + v.Height / 2));
                    Log($"PointToPage(centre)={back} expected≈({r.X + r.Width / 2},{r.Y + r.Height / 2})");
                    _viewport.SetHighlights(new[] { new ViewportHighlight("h1", hits[0].PageIndex, new[] { r }, Windows.UI.Color.FromArgb(255, 0x4C, 0xAF, 0x50)) });
                    Log($"HitTestHighlight={_viewport.HitTestHighlight(new Windows.Foundation.Point(v.X + v.Width / 2, v.Y + v.Height / 2))}");
                    _viewport.Flash(hits[0].PageIndex, r);
                    await Task.Delay(250);
                    Capture("09-flash-highlight");
                }
            }
            _viewport.SetSearchHits(Array.Empty<SearchHit>(), -1);
            _viewport.SetHighlights(Array.Empty<ViewportHighlight>());
        });

        await Step("ruler", async () =>
        {
            _viewport.ScrollToStart();
            await Settle(600);
            _viewport.RulerEnabled = true;
            await Task.Delay(400);
            _viewport.MoveRuler(1); _viewport.MoveRuler(1); _viewport.MoveRuler(1);
            await Task.Delay(500);
            Capture("10-ruler");
            _viewport.RulerEnabled = false;
        });

        await Step("link hints", async () =>
        {
            if (_viewport.PageCount > 2) { _viewport.GoToPage(2, animate: false); await Settle(900); }
            bool any = _viewport.BeginLinkHints(LinkHintAction.Preview);
            Log($"BeginLinkHints={any}");
            if (any)
            {
                await Task.Delay(300);
                Capture("11-hints");
                _viewport.CancelLinkHints();
                bool again = _viewport.BeginLinkHints(LinkHintAction.Navigate);
                bool c1 = _viewport.FeedLinkHintKey('s');
                bool c2 = _viewport.IsShowingLinkHints && _viewport.FeedLinkHintKey('a');
                await Settle(900);
                Log($"hint navigate: begin={again} consumed={c1},{c2} showing={_viewport.IsShowingLinkHints} current={_viewport.CurrentPage}");
                Capture("11b-after-hint");
            }
        });

        await Step("navigation", async () =>
        {
            var before = _viewport.GetAnchor();
            _viewport.GoToPage(_viewport.PageCount - 1, animate: true);
            await Settle(900);
            Log($"GoToPage(last): current={_viewport.CurrentPage} anchor={_viewport.GetAnchor()}");
            _viewport.RestoreAnchor(before);
            await Settle(600);
            Log($"RestoreAnchor: {before} -> {_viewport.GetAnchor()}");
            _viewport.NextPage();
            await Settle(700);
            Log($"NextPage: current={_viewport.CurrentPage}");
            _viewport.PreviousPage();
            await Settle(700);
            Log($"PreviousPage: current={_viewport.CurrentPage}");
            Log($"viewChanged events={_viewChangedCount}");
        });

        await Step("compact", async () =>
        {
            _viewport.IsCompact = true;
            await Settle(600);
            Capture("12-compact");
            _viewport.IsCompact = false;
            await Settle(300);
        });

        await Step("thumbnail", async () =>
        {
            var img = await PageThumbnails.RenderAsync(doc, 0, 160);
            Log($"thumbnail: {(img is WriteableBitmap wb ? $"{wb.PixelWidth}x{wb.PixelHeight}" : img?.GetType().Name ?? "null")}");
        });

        Log("final: " + _viewport.DiagnosticsSummary());
    }

    // ───────────────────────── window capture (PrintWindow → PNG) ─────────────────────────

    private void Capture(string name)
    {
        try
        {
            var shot = Grab();
            string file = Path.Combine(_outDir, name + ".png");
            WritePng(file, shot.Bgra, shot.Width, shot.Height);
            Log($"captured {file} ({shot.Width}x{shot.Height})");
        }
        catch (Exception ex) { Log($"capture {name} failed: {ex.Message}"); }
    }

    private sealed record Shot(byte[] Bgra, int Width, int Height, double Scale)
    {
        /// <summary>0 (black) to 255 (white) at a point given in DIPs; -1 outside the window.</summary>
        public int Grey(double x, double y)
        {
            int px = (int)Math.Floor(x * Scale), py = (int)Math.Floor(y * Scale);
            if (px < 0 || py < 0 || px >= Width || py >= Height) return -1;
            int i = (py * Width + px) * 4;
            return (Bgra[i] + Bgra[i + 1] + Bgra[i + 2]) / 3;
        }
    }

    private Shot Grab()
    {
        nint hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        GetClientRect(hwnd, out var rc);
        int w = rc.Right - rc.Left, h = rc.Bottom - rc.Top;
        nint screenDc = GetDC(0);
        nint memDc = CreateCompatibleDC(screenDc);
        nint bmp = CreateCompatibleBitmap(screenDc, w, h);
        nint old = SelectObject(memDc, bmp);
        PrintWindow(hwnd, memDc, 1 | 2); // PW_CLIENTONLY | PW_RENDERFULLCONTENT
        var bi = new BITMAPINFOHEADER { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        byte[] px = new byte[w * h * 4];
        unsafe
        {
            fixed (byte* p = px) GetDIBits(memDc, bmp, 0, (uint)h, p, ref bi, 0);
        }
        SelectObject(memDc, old);
        DeleteObject(bmp); DeleteDC(memDc); ReleaseDC(0, screenDc);
        return new Shot(px, w, h, Content.XamlRoot.RasterizationScale);
    }

    private static void WritePng(string path, byte[] bgra, int w, int h)
    {
        using var raw = new MemoryStream();
        using (var z = new ZLibStream(raw, CompressionLevel.Fastest, leaveOpen: true))
        {
            byte[] row = new byte[w * 3 + 1];
            for (int y = 0; y < h; y++)
            {
                row[0] = 0;
                for (int x = 0; x < w; x++)
                {
                    int s = (y * w + x) * 4;
                    row[1 + x * 3] = bgra[s + 2]; row[2 + x * 3] = bgra[s + 1]; row[3 + x * 3] = bgra[s];
                }
                z.Write(row);
            }
        }
        using var fs = File.Create(path);
        fs.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        WriteBE(ihdr, 0, w); WriteBE(ihdr, 4, h); ihdr[8] = 8; ihdr[9] = 2;
        Chunk(fs, "IHDR", ihdr);
        Chunk(fs, "IDAT", raw.ToArray());
        Chunk(fs, "IEND", []);
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4]; WriteBE(len, 0, data.Length); s.Write(len);
        var t = Encoding.ASCII.GetBytes(type); s.Write(t); s.Write(data);
        uint crc = Crc(Crc(0xFFFFFFFF, t), data) ^ 0xFFFFFFFF;
        var c = new byte[4]; WriteBE(c, 0, (int)crc); s.Write(c);
    }

    private static uint Crc(uint crc, byte[] data)
    {
        foreach (byte b in data)
        {
            crc ^= b;
            for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
        }
        return crc;
    }

    private static void WriteBE(byte[] b, int o, int v) { b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v; }

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant;
    }

    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetClientRect(nint hwnd, out RECT rc);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool PrintWindow(nint hwnd, nint hdc, uint flags);
    [LibraryImport("user32.dll")] private static partial nint GetDC(nint hwnd);
    [LibraryImport("user32.dll")] private static partial int ReleaseDC(nint hwnd, nint hdc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleDC(nint hdc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleBitmap(nint hdc, int w, int h);
    [LibraryImport("gdi32.dll")] private static partial nint SelectObject(nint hdc, nint obj);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteObject(nint obj);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteDC(nint hdc);
    [LibraryImport("gdi32.dll")] private static unsafe partial int GetDIBits(nint hdc, nint bmp, uint start, uint lines, byte* bits, ref BITMAPINFOHEADER bi, uint usage);
}
