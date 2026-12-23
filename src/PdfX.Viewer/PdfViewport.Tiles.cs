using System.Collections.Concurrent;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Dispatching;
using PdfX.Core;
using Windows.Foundation;
using Windows.Graphics.DirectX;
using Windows.UI;

namespace PdfX.Viewer;

public sealed partial class PdfViewport
{
    internal const int TileSize = 512;
    private const int PreviewLongEdge = 320;
    private const int MaxUploadsPerTick = 8;
    private const int MaxPrefetchTiles = 48;

    private readonly struct Want(TileKey key, TileRequest request, RenderPriority priority, double distance)
    {
        public readonly TileKey Key = key;
        public readonly TileRequest Request = request;
        public readonly RenderPriority Priority = priority;
        public readonly double Distance = distance;
    }

    private readonly record struct Completion(TileKey Key, CanvasBitmap? Bitmap, int Generation, int Entries, CancellationTokenSource Cts, Exception? Failure);

    private static readonly Comparison<Want> WantOrder = static (a, b) =>
    {
        int c = a.Priority.CompareTo(b.Priority);
        return c != 0 ? c : a.Distance.CompareTo(b.Distance);
    };

    private readonly Dictionary<TileKey, CancellationTokenSource> _pending = [];
    private readonly HashSet<TileKey> _failed = [];
    private readonly List<int> _recentScales = [];
    private readonly List<Want> _wants = [];
    private readonly HashSet<TileKey> _wantSet = [];
    private readonly List<TileKey> _scratchKeys = [];
    private readonly ConcurrentQueue<Completion> _completions = new();
    private int _drainQueued;
    private int _deviceGen;

    // ───────────────────────────── requests ─────────────────────────────

    private void UpdateTiles()
    {
        if (_closed || _doc == null || !IsReady || _scaleKey == 0) return;
        if (!_canvas.ReadyToDraw) return; // Device throws until the control has created its resources
        var device = _canvas.Device;
        if (device == null) return;
        var doc = _doc;
        var vis = VisibleContentRect();
        double extra = _presenting ? 0 : vis.Height;
        var keep = new Rect(vis.X, Math.Max(0, vis.Y - extra), vis.Width, vis.Height + 2 * extra);
        double cx = vis.X + vis.Width * 0.5, cy = vis.Y + vis.Height * 0.5;

        _wants.Clear();
        _wantSet.Clear();
        float pxPerDip = PxPerDip;
        float scale = pxPerDip * (float)PageLayout.DipPerPt;
        int prefetch = 0;
        bool visibleMissing = false;

        int first = Math.Max(0, _layout.PageAt(keep.Y)), last = first;
        for (int p = first; p < _layout.Count && _layout.Top(p) < keep.Bottom; p++)
        {
            last = p;
            bool pageVisible = _layout.Bottom(p) >= vis.Y && _layout.Top(p) <= vis.Bottom;
            if (pageVisible) EnsurePageInfo(p);

            // Low-resolution whole-page fallback.
            WantPreview(doc, p, Math.Abs(_layout.Top(p) + _layout.PageHeight(p) * 0.5 - cy));

            double left = SnapLeft(p, pxPerDip), top = SnapTop(p, pxPerDip);
            int wpx = PagePixels(_layout.TurnedWidthPt(p), scale), hpx = PagePixels(_layout.TurnedHeightPt(p), scale);
            GetTileRange(keep, left, top, wpx, hpx, pxPerDip, out int tx0, out int ty0, out int tx1, out int ty1);
            for (int ty = ty0; ty <= ty1; ty++)
            {
                for (int tx = tx0; tx <= tx1; tx++)
                {
                    var key = new TileKey(doc, p, _rotation, _scaleKey, tx, ty);
                    if (TileCache.IsCurrent(key)) continue;
                    var r = TileDipRect(left, top, tx, ty, wpx, hpx, pxPerDip);
                    bool visible = r.Right > vis.X && r.X < vis.Right && r.Bottom > vis.Y && r.Y < vis.Bottom;
                    if (_failed.Contains(key))
                    {
                        // Out of reach it is still to come. Damaged, it never will.
                        visibleMissing |= visible && _pages.TryGetValue(p, out var info) && info.IsOutOfReach;
                        continue;
                    }
                    if (visible) visibleMissing = true;
                    else if (++prefetch > MaxPrefetchTiles) continue;
                    double dx = r.X + r.Width * 0.5 - cx, dy = r.Y + r.Height * 0.5 - cy;
                    AddWant(new Want(key, TileRequestFor(p, scale, tx, ty, wpx, hpx),
                        visible ? RenderPriority.Visible : RenderPriority.Prefetch, dx * dx + dy * dy));
                }
            }
        }
        if (_presenting) WantNeighbours(doc, ref prefetch);
        if (!visibleMissing) UncoverFields();
        if (!visibleMissing) DropHeldTiles();
        else foreach (var (old, _) in _heldTiles) TileCache.KeepPages(old, first, last);

        // Cancel what left the keep-zone or belongs to an old scale.
        _scratchKeys.Clear();
        foreach (var kv in _pending)
            if (!_wantSet.Contains(kv.Key)) _scratchKeys.Add(kv.Key);
        foreach (var k in _scratchKeys)
        {
            if (_pending.Remove(k, out var cts)) cts.Cancel();
        }

        _wants.Sort(WantOrder);
        int gen = _gen, devGen = _deviceGen, entries = _entries.Count;
        foreach (var w in _wants)
        {
            if (_pending.ContainsKey(w.Key)) continue;
            var cts = new CancellationTokenSource();
            _pending[w.Key] = cts;
            _ = RenderTileAsync(doc, device, w.Key, w.Request, w.Priority, cts, gen, devGen, entries);
        }
        TrimPageInfos();
    }

    private void WantPreview(PdfDocument doc, int p, double distance)
    {
        var key = new TileKey(doc, p, _rotation, TileCache.PreviewScale, 0, 0);
        if (TileCache.IsCurrent(key) || _failed.Contains(key)) return;
        float w = _layout.TurnedWidthPt(p), h = _layout.TurnedHeightPt(p);
        float ps = PreviewLongEdge / Math.Max(w, h);
        int pw = Math.Max(1, (int)Math.Ceiling(w * ps - 0.01));
        int ph = Math.Max(1, (int)Math.Ceiling(h * ps - 0.01));
        AddWant(new Want(key, new TileRequest(p, ps, 0, 0, pw, ph, _rotation), RenderPriority.Secondary, distance));
    }

    private TileRequest TileRequestFor(int p, float scale, int tx, int ty, int wpx, int hpx)
    {
        int x0 = tx * TileSize, y0 = ty * TileSize;
        return new TileRequest(p, scale, x0, y0, Math.Min(TileSize, wpx - x0), Math.Min(TileSize, hpx - y0), _rotation);
    }

    /// <summary>
    /// Presenting: the rows either side of the one shown, at the scale each will be shown at, so that
    /// turning the page finds it ready. The next one comes first.
    /// </summary>
    private void WantNeighbours(PdfDocument doc, ref int prefetch)
    {
        foreach (int row in (ReadOnlySpan<int>)[_layout.NextRowFirst(_presentPage), _layout.PreviousRowFirst(_presentPage)])
        {
            if (row == _layout.RowFirst(_presentPage)) continue;
            int key = ScaleKeyFor(_layout.RowZoom(row, _sv.ActualWidth, _sv.ActualHeight));
            float scale = key / 1000f * (float)PageLayout.DipPerPt;
            for (int p = row; p <= _layout.RowLast(row); p++)
            {
                WantPreview(doc, p, double.MaxValue);
                int wpx = PagePixels(_layout.TurnedWidthPt(p), scale), hpx = PagePixels(_layout.TurnedHeightPt(p), scale);
                for (int ty = 0; ty * TileSize < hpx; ty++)
                    for (int tx = 0; tx * TileSize < wpx; tx++)
                    {
                        var tile = new TileKey(doc, p, _rotation, key, tx, ty);
                        if (TileCache.IsCurrent(tile) || _failed.Contains(tile)) continue;
                        if (++prefetch > MaxPrefetchTiles) return;
                        AddWant(new Want(tile, TileRequestFor(p, scale, tx, ty, wpx, hpx), RenderPriority.Prefetch, prefetch));
                    }
            }
        }
    }

    private void AddWant(in Want w)
    {
        _wants.Add(w);
        _wantSet.Add(w.Key);
    }

    private void CancelAllRequests()
    {
        foreach (var cts in _pending.Values) cts.Cancel();
        _pending.Clear();
    }

    private async Task RenderTileAsync(PdfDocument doc, CanvasDevice device, TileKey key, TileRequest req,
        RenderPriority priority, CancellationTokenSource cts, int gen, int devGen, int entries)
    {
        CanvasBitmap? bitmap = null;
        Exception? failure = null;
        RenderedTile? tile = null;
        try
        {
            tile = await doc.RenderAsync(req, priority, cts.Token).ConfigureAwait(false);
            if (tile != null && !cts.IsCancellationRequested && gen == _gen && devGen == _deviceGen)
                bitmap = CreateBitmap(device, tile);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested) failure = ex;
        }
        finally
        {
            try { tile?.Dispose(); } catch { }
        }
        _completions.Enqueue(new Completion(key, bitmap, gen * 65536 + devGen, entries, cts, failure));
        if (Interlocked.Exchange(ref _drainQueued, 1) == 0)
        {
            if (!_dq.TryEnqueue(DispatcherQueuePriority.Normal, DrainCompletions))
            {
                // Dispatcher gone (window closed): release everything.
                Volatile.Write(ref _drainQueued, 0);
                while (_completions.TryDequeue(out var c)) c.Bitmap?.Dispose();
            }
        }
    }

    /// <summary>Copies a finished raster into a GPU bitmap. Runs on a pool thread; Win2D devices are multithread-safe.</summary>
    internal static CanvasBitmap CreateBitmap(CanvasDevice device, RenderedTile tile)
    {
        int w = tile.Width, h = tile.Height, row = w * 4, n = row * h;
        byte[] buffer = RentStaging(n);
        var src = tile.AsSpan();
        if (tile.Stride == row) src[..n].CopyTo(buffer);
        else
            for (int y = 0; y < h; y++)
                src.Slice(y * tile.Stride, row).CopyTo(buffer.AsSpan(y * row, row));
        return CanvasBitmap.CreateFromBytes(device, buffer, w, h, DirectXPixelFormat.B8G8R8A8UIntNormalized, 96f, CanvasAlphaMode.Premultiplied);
    }

    // Win2D needs an array of exactly the bitmap's size; tile sizes repeat (full tiles + a few edge sizes),
    // so each pool thread keeps a handful of exact-size staging buffers instead of allocating 1 MB per tile.
    [ThreadStatic] private static byte[]?[]? t_staging;

    private static byte[] RentStaging(int n)
    {
        var slots = t_staging ??= new byte[]?[4];
        for (int i = 0; i < slots.Length; i++)
        {
            if (slots[i] is { } b && b.Length == n)
            {
                if (i > 0) { (slots[0], slots[i]) = (slots[i], slots[0]); }
                return slots[0]!;
            }
        }
        var fresh = new byte[n];
        for (int i = slots.Length - 1; i > 0; i--) slots[i] = slots[i - 1];
        slots[0] = fresh;
        return fresh;
    }

    private void DrainCompletions()
    {
        Volatile.Write(ref _drainQueued, 0);
        int uploaded = 0;
        while (uploaded < MaxUploadsPerTick && _completions.TryDequeue(out var c))
        {
            if (_pending.TryGetValue(c.Key, out var cts) && ReferenceEquals(cts, c.Cts)) _pending.Remove(c.Key);
            c.Cts.Dispose();
            bool current = !_closed && c.Generation == _gen * 65536 + _deviceGen;
            if (c.Failure is not null && current)
            {
                _failed.Add(c.Key);
                if (IsOutOfReach(c.Failure)) AskAgainLater(_pages.GetValueOrDefault(c.Key.Page));
            }
            if (c.Bitmap == null) continue;
            if (!current || IsOutdated(c.Key, c.Entries)) { c.Bitmap.Dispose(); continue; }
            if (TileCache.Add(c.Key, c.Bitmap))
            {
                uploaded++;
                // Turned meanwhile: it is not on screen, and may lie where a turned page has no tile at all.
                if (c.Key.Rotation == _rotation) InvalidateContent(DirtyRectFor(c.Key));
            }
        }
        if (uploaded > 0 && (_heldTiles.Count > 0 || _leaving.Count > 0)) UpdateTiles(); // may have been the last one waited for
        if (!_completions.IsEmpty && Interlocked.Exchange(ref _drainQueued, 1) == 0)
            _dq.TryEnqueue(DispatcherQueuePriority.Low, DrainCompletions);
    }

    // ───────────────────────────── a file out of reach ─────────────────────────────

    /// <summary>The drive is gone, or the file is being written this very moment. Unlike a damaged page, it may be there again soon.</summary>
    private static bool IsOutOfReach(Exception failure) => failure is PdfLoadException { Problem: PdfLoadProblem.Unreadable };

    private DispatcherQueueTimer? _reachTimer;
    private int _reachWait;       // seconds
    private long _reachAskedLast; // Environment.TickCount64; 0 when nothing has been out of reach for this document

    /// <summary>
    /// Asks once more in a moment for what is in view and missing; and again after that for as long as it fails, less and
    /// less often: a bad spot on a disk may stay unreadable, and every try can hold up all other documents.
    /// </summary>
    private void AskAgainLater(PageInfo? page = null)
    {
        if (_closed) return;
        if (page is not null) page.IsOutOfReach = true;
        if (_reachTimer is null)
        {
            _reachTimer = _dq.CreateTimer();
            _reachTimer.IsRepeating = false;
            _reachTimer.Tick += (_, _) => AskAgain();
        }
        if (_reachTimer.IsRunning) return;
        bool isAnother = _reachAskedLast == 0 || Environment.TickCount64 - _reachAskedLast > 300_000; // than the last time
        _reachWait = isAnother ? 2 : Math.Min(_reachWait * 2, 30);
        _reachTimer.Interval = TimeSpan.FromSeconds(_reachWait);
        _reachTimer.Start();
    }

    private void AskAgain()
    {
        if (_closed) return;
        _reachAskedLast = Environment.TickCount64;
        _failed.Clear();
        foreach (var info in _pages.Values) info.IsOutOfReach = false;
        if (_supportOutOfReach && _doc is { } doc)
        {
            _supportOutOfReach = false;
            _ = LoadSupportAsync(doc, _gen);
        }
        UpdateTiles();
    }

    private Rect DirtyRectFor(in TileKey key)
    {
        int p = key.Page;
        if (p < 0 || p >= _layout.Count) return new Rect(0, 0, 0, 0);
        if (key.Scale == TileCache.PreviewScale) return _layout.PageRect(p);
        float ppd = key.Scale / 1000f;
        float scale = ppd * (float)PageLayout.DipPerPt;
        double left = SnapLeft(p, ppd), top = SnapTop(p, ppd);
        var r = TileDipRect(left, top, key.X, key.Y,
            PagePixels(_layout.TurnedWidthPt(p), scale), PagePixels(_layout.TurnedHeightPt(p), scale), ppd);
        return new Rect(r.X - 1, r.Y - 1, r.Width + 2, r.Height + 2);
    }

    // ───────────────────────────── tiles of an earlier revision ─────────────────────────────
    //
    // After ReplaceDocument the new file still has to be drawn. Until it is, the bitmaps of the old one
    // keep the page from flashing white. Only the bitmaps are held, by staying registered with the cache:
    // the document itself is released at once and serves as nothing but part of their key. They go once
    // everything in view has been drawn, and before that when their page is no longer near the view.

    private readonly List<(PdfDocument Doc, IReadOnlyList<PdfSize> Sizes)> _heldTiles = [];
    private DispatcherQueueTimer? _heldTimer;

    private void HoldTiles(PdfDocument old)
    {
        _heldTiles.Add((old, old.PageSizes));
        // A file rewritten several times in a row. The first one held is the last that was drawn
        // completely; those after it were replaced before they were.
        if (_heldTiles.Count > 3)
        {
            TileCache.UnregisterViewer(_heldTiles[1].Doc);
            _heldTiles.RemoveAt(1);
        }
        if (_heldTimer is null)
        {
            _heldTimer = _dq.CreateTimer();
            _heldTimer.Interval = TimeSpan.FromSeconds(30); // a page that has not been drawn by then may never be
            _heldTimer.IsRepeating = false;
            _heldTimer.Tick += (_, _) => DropHeldTiles();
        }
        _heldTimer.Stop();
        _heldTimer.Start();
    }

    private void DropHeldTiles()
    {
        if (_heldTiles.Count == 0) return;
        _heldTimer!.Stop();
        foreach (var (doc, _) in _heldTiles) TileCache.UnregisterViewer(doc);
        _heldTiles.Clear();
        _canvas.Invalidate(); // the canvas draws a little beyond the view, where old tiles may still be showing
    }

    /// <summary>Held tiles only stand in for a page that still has the same size.</summary>
    private bool CanStandIn(IReadOnlyList<PdfSize> sizes, int p)
        => p < sizes.Count && _doc!.PageSizes is { } now && p < now.Count && sizes[p] == now[p];

    // ───────────────────────────── geometry helpers ─────────────────────────────

    private static int PagePixels(float pt, float scale) => Math.Max(1, (int)Math.Ceiling(pt * scale - 0.01f));

    private double SnapLeft(int p, float ppd) => Math.Round(_layout.Left(p) * ppd) / ppd;
    private double SnapTop(int p, float ppd) => Math.Round(_layout.Top(p) * ppd) / ppd;

    private static Rect TileDipRect(double left, double top, int tx, int ty, int wpx, int hpx, float ppd)
    {
        double x0 = left + tx * TileSize / (double)ppd;
        double y0 = top + ty * TileSize / (double)ppd;
        double x1 = left + Math.Min((tx + 1) * TileSize, wpx) / (double)ppd;
        double y1 = top + Math.Min((ty + 1) * TileSize, hpx) / (double)ppd;
        return new Rect(x0, y0, x1 - x0, y1 - y0);
    }

    private static void GetTileRange(Rect area, double left, double top, int wpx, int hpx, float ppd,
        out int tx0, out int ty0, out int tx1, out int ty1)
    {
        int nx = (wpx + TileSize - 1) / TileSize, ny = (hpx + TileSize - 1) / TileSize;
        tx0 = Math.Clamp((int)Math.Floor((area.X - left) * ppd / TileSize), 0, nx - 1);
        tx1 = Math.Clamp((int)Math.Floor((area.Right - left) * ppd / TileSize), 0, nx - 1);
        ty0 = Math.Clamp((int)Math.Floor((area.Y - top) * ppd / TileSize), 0, ny - 1);
        ty1 = Math.Clamp((int)Math.Floor((area.Bottom - top) * ppd / TileSize), 0, ny - 1);
        if (area.Right < left || area.Bottom < top || area.X > left + wpx / (double)ppd || area.Y > top + hpx / (double)ppd)
        {
            tx1 = tx0 - 1; ty1 = ty0 - 1; // empty
        }
    }

    // ───────────────────────────── device ─────────────────────────────

    private void OnCreateResources(CanvasVirtualControl sender, CanvasCreateResourcesEventArgs args)
    {
        if (_closed) return;
        if (args.Reason == CanvasCreateResourcesReason.DpiChanged) return;
        var device = sender.Device;
        if (device == null) return;
        if (args.Reason == CanvasCreateResourcesReason.NewDevice)
        {
            _deviceGen++;
            CancelAllRequests();
            _failed.Clear();
            _painter.Reset();
            _hintFormat?.Dispose(); _hintFormat = null;
        }
        TileCache.OnDevice(device);
        UpdateTiles();
        sender.Invalidate();
    }

    // ───────────────────────────── drawing ─────────────────────────────

    private void OnRegionsInvalidated(CanvasVirtualControl sender, CanvasRegionsInvalidatedEventArgs args)
    {
        if (_closed) return;
        try
        {
            foreach (var region in args.InvalidatedRegions)
            {
                using var ds = sender.CreateDrawingSession(region);
                DrawRegion(ds, region);
            }
        }
        catch (Exception ex) when (sender.Device is { } d && d.IsDeviceLost(ex.HResult))
        {
            d.RaiseDeviceLost();
        }
    }

    private void DrawRegion(CanvasDrawingSession ds, Rect region)
    {
        if (_doc == null || _layout.Count == 0) return;
        double z = RasterZoom;
        float ppd = _scaleKey != 0 ? PxPerDip : (float)(_rasterizationScale * z);
        ds.Antialiasing = CanvasAntialiasing.Aliased;
        if (_presenting)
        {
            for (int p = _layout.RowFirst(_presentPage); p <= _layout.RowLast(_presentPage); p++) DrawPage(ds, p, region, ppd, z);
            return;
        }
        double shadow = _isCompact ? 0 : 5 / z;
        int first = Math.Max(0, _layout.PageAt(region.Y - shadow));
        for (int p = first; p < _layout.Count; p++)
        {
            double top = SnapTop(p, ppd);
            if (top - shadow > region.Bottom) break;
            if (top + _layout.PageHeight(p) + shadow < region.Y) continue;
            DrawPage(ds, p, region, ppd, z);
        }
    }

    /// <summary>Zoom the surface is rasterised at, for sizes meant in screen DIPs.</summary>
    private double RasterZoom => Math.Max(0.05, _scaleKey != 0 ? PxPerDip / _rasterizationScale : ViewZoom);

    private void DrawPage(CanvasDrawingSession ds, int p, Rect region, float ppd, double z)
    {
        var doc = _doc!;
        double left = SnapLeft(p, ppd), top = SnapTop(p, ppd);
        var page = new Rect(left, top, _layout.PageWidth(p), _layout.PageHeight(p));

        if (!_isCompact && !_presenting)
        {
            double u = 1 / z;
            ds.FillRectangle(Inflate(page, 3 * u, 3 * u, 3 * u, 5 * u), Color.FromArgb(8, 0, 0, 0));
            ds.FillRectangle(Inflate(page, 1.5 * u, 1.5 * u, 1.5 * u, 3 * u), Color.FromArgb(12, 0, 0, 0));
            ds.FillRectangle(Inflate(page, 0.5 * u, 0, 0.5 * u, 1.5 * u), Color.FromArgb(22, 0, 0, 0));
        }
        ds.FillRectangle(page, _painter.Paper);

        var area = Intersect(region, page);
        if (area.Width > 0 && area.Height > 0)
        {
            float scale = ppd * (float)PageLayout.DipPerPt;
            int wpx = PagePixels(_layout.TurnedWidthPt(p), scale), hpx = PagePixels(_layout.TurnedHeightPt(p), scale);
            GetTileRange(area, left, top, wpx, hpx, ppd, out int tx0, out int ty0, out int tx1, out int ty1);

            bool complete = true;
            for (int ty = ty0; ty <= ty1 && complete; ty++)
                for (int tx = tx0; tx <= tx1; tx++)
                    if (!TileCache.Contains(new TileKey(doc, p, _rotation, _scaleKey, tx, ty))) { complete = false; break; }

            if (!complete)
            {
                foreach (var (old, sizes) in _heldTiles)
                    if (CanStandIn(sizes, p)) DrawPreview(ds, old, p, page);
                DrawPreview(ds, doc, p, page);
                // Older raster scales, least recent first so the most recent ends on top.
                for (int i = _recentScales.Count - 1; i >= 0; i--)
                    DrawTilesAtScale(ds, doc, p, area, _recentScales[i], CanvasImageInterpolation.Linear);
                // The previous revision, sharp, is a better stand-in than this one blurred.
                foreach (var (old, sizes) in _heldTiles)
                {
                    if (!CanStandIn(sizes, p)) continue;
                    for (int i = _recentScales.Count - 1; i >= 0; i--)
                        DrawTilesAtScale(ds, old, p, area, _recentScales[i], CanvasImageInterpolation.Linear);
                    DrawTilesAtScale(ds, old, p, area, _scaleKey, CanvasImageInterpolation.NearestNeighbor);
                }
            }
            DrawTilesAtScale(ds, doc, p, area, _scaleKey, CanvasImageInterpolation.NearestNeighbor);
        }

        if (!_presenting)
        {
            // 1-device-pixel hairline just outside the page edge.
            float hair = 1f / ppd;
            var hairColor = _painter.Appearance == PageAppearance.Night ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(26, 0, 0, 0);
            ds.DrawRectangle(Inflate(page, hair * 0.5, hair * 0.5, hair * 0.5, hair * 0.5), hairColor, hair);
        }

        DrawPageOverlays(ds, p, z);
    }

    private void DrawPreview(CanvasDrawingSession ds, PdfDocument doc, int p, Rect page)
    {
        if (TileCache.TryGet(new TileKey(doc, p, _rotation, TileCache.PreviewScale, 0, 0)) is not { } preview) return;
        var sz = preview.SizeInPixels;
        _painter.Draw(ds, preview, page, new Rect(0, 0, sz.Width, sz.Height), CanvasImageInterpolation.Linear);
    }

    private void DrawTilesAtScale(CanvasDrawingSession ds, PdfDocument doc, int p, Rect area, int scaleKey, CanvasImageInterpolation interp)
    {
        if (scaleKey <= 0) return;
        float ppd = scaleKey / 1000f;
        float scale = ppd * (float)PageLayout.DipPerPt;
        double left = SnapLeft(p, ppd), top = SnapTop(p, ppd);
        int wpx = PagePixels(_layout.TurnedWidthPt(p), scale), hpx = PagePixels(_layout.TurnedHeightPt(p), scale);
        GetTileRange(area, left, top, wpx, hpx, ppd, out int tx0, out int ty0, out int tx1, out int ty1);
        for (int ty = ty0; ty <= ty1; ty++)
        {
            for (int tx = tx0; tx <= tx1; tx++)
            {
                var bmp = TileCache.TryGet(new TileKey(doc, p, _rotation, scaleKey, tx, ty));
                if (bmp == null) continue;
                var dest = TileDipRect(left, top, tx, ty, wpx, hpx, ppd);
                var sz = bmp.SizeInPixels;
                _painter.Draw(ds, bmp, dest, new Rect(0, 0, Math.Min(sz.Width, dest.Width * ppd + 0.01), Math.Min(sz.Height, dest.Height * ppd + 0.01)), interp);
            }
        }
    }

    private static Rect Inflate(Rect r, double l, double t, double rr, double b)
        => new(r.X - l, r.Y - t, r.Width + l + rr, r.Height + t + b);

    private static Rect Intersect(Rect a, Rect b)
    {
        double x0 = Math.Max(a.X, b.X), y0 = Math.Max(a.Y, b.Y);
        double x1 = Math.Min(a.Right, b.Right), y1 = Math.Min(a.Bottom, b.Bottom);
        return x1 > x0 && y1 > y0 ? new Rect(x0, y0, x1 - x0, y1 - y0) : new Rect(0, 0, 0, 0);
    }
}
