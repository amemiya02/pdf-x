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
    private const int TileSize = 512;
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

    private readonly record struct Completion(TileKey Key, CanvasBitmap? Bitmap, int Generation, CancellationTokenSource Cts, bool Failed);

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
        double z = _sv.ZoomFactor;
        var vis = VisibleContentRect();
        double extra = vis.Height;
        var keep = new Rect(vis.X, Math.Max(0, vis.Y - extra), vis.Width, vis.Height + 2 * extra);
        double cx = vis.X + vis.Width * 0.5, cy = vis.Y + vis.Height * 0.5;

        _wants.Clear();
        _wantSet.Clear();
        float pxPerDip = PxPerDip;
        float scale = pxPerDip * (float)PageLayout.DipPerPt;
        int prefetch = 0;

        int first = Math.Max(0, _layout.PageAt(keep.Y));
        for (int p = first; p < _layout.Count && _layout.Top(p) < keep.Bottom; p++)
        {
            bool pageVisible = _layout.Bottom(p) >= vis.Y && _layout.Top(p) <= vis.Bottom;
            if (pageVisible) EnsurePageInfo(p);

            // Low-resolution whole-page fallback.
            var pk = new TileKey(doc, p, TileCache.PreviewScale, 0, 0);
            if (!TileCache.Contains(pk) && !_failed.Contains(pk))
            {
                float ps = PreviewLongEdge / Math.Max(_layout.PageWidthPt(p), _layout.PageHeightPt(p));
                int pw = Math.Max(1, (int)Math.Ceiling(_layout.PageWidthPt(p) * ps - 0.01));
                int ph = Math.Max(1, (int)Math.Ceiling(_layout.PageHeightPt(p) * ps - 0.01));
                double d = Math.Abs(_layout.Top(p) + _layout.PageHeight(p) * 0.5 - cy);
                AddWant(new Want(pk, new TileRequest(p, ps, 0, 0, pw, ph), RenderPriority.Secondary, d));
            }

            double left = SnapLeft(p, pxPerDip), top = SnapTop(p, pxPerDip);
            int wpx = PagePixels(_layout.PageWidthPt(p), scale), hpx = PagePixels(_layout.PageHeightPt(p), scale);
            GetTileRange(keep, left, top, wpx, hpx, pxPerDip, out int tx0, out int ty0, out int tx1, out int ty1);
            for (int ty = ty0; ty <= ty1; ty++)
            {
                for (int tx = tx0; tx <= tx1; tx++)
                {
                    var key = new TileKey(doc, p, _scaleKey, tx, ty);
                    if (TileCache.Contains(key) || _failed.Contains(key)) continue;
                    var r = TileDipRect(left, top, tx, ty, wpx, hpx, pxPerDip);
                    bool visible = r.Right > vis.X && r.X < vis.Right && r.Bottom > vis.Y && r.Y < vis.Bottom;
                    if (!visible && ++prefetch > MaxPrefetchTiles) continue;
                    double dx = r.X + r.Width * 0.5 - cx, dy = r.Y + r.Height * 0.5 - cy;
                    int x0 = tx * TileSize, y0 = ty * TileSize;
                    var req = new TileRequest(p, scale, x0, y0, Math.Min(TileSize, wpx - x0), Math.Min(TileSize, hpx - y0));
                    AddWant(new Want(key, req, visible ? RenderPriority.Visible : RenderPriority.Prefetch, dx * dx + dy * dy));
                }
            }
        }

        // Cancel what left the keep-zone or belongs to an old scale.
        _scratchKeys.Clear();
        foreach (var kv in _pending)
            if (!_wantSet.Contains(kv.Key)) _scratchKeys.Add(kv.Key);
        foreach (var k in _scratchKeys)
        {
            if (_pending.Remove(k, out var cts)) cts.Cancel();
        }

        _wants.Sort(WantOrder);
        int gen = _gen, devGen = _deviceGen;
        foreach (var w in _wants)
        {
            if (_pending.ContainsKey(w.Key)) continue;
            var cts = new CancellationTokenSource();
            _pending[w.Key] = cts;
            _ = RenderTileAsync(doc, device, w.Key, w.Request, w.Priority, cts, gen, devGen);
        }
        TrimPageInfos();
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
        RenderPriority priority, CancellationTokenSource cts, int gen, int devGen)
    {
        CanvasBitmap? bitmap = null;
        bool failed = false;
        RenderedTile? tile = null;
        try
        {
            tile = await doc.RenderAsync(req, priority, cts.Token).ConfigureAwait(false);
            if (tile != null && !cts.IsCancellationRequested && gen == _gen && devGen == _deviceGen)
                bitmap = CreateBitmap(device, tile);
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            failed = !cts.IsCancellationRequested;
        }
        finally
        {
            try { tile?.Dispose(); } catch { }
        }
        _completions.Enqueue(new Completion(key, bitmap, gen * 65536 + devGen, cts, failed));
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
            if (c.Failed && current) _failed.Add(c.Key);
            if (c.Bitmap == null) continue;
            if (!current) { c.Bitmap.Dispose(); continue; }
            if (TileCache.Add(c.Key, c.Bitmap))
            {
                uploaded++;
                _canvas.Invalidate(DirtyRectFor(c.Key));
            }
        }
        if (!_completions.IsEmpty && Interlocked.Exchange(ref _drainQueued, 1) == 0)
            _dq.TryEnqueue(DispatcherQueuePriority.Low, DrainCompletions);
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
            PagePixels(_layout.PageWidthPt(p), scale), PagePixels(_layout.PageHeightPt(p), scale), ppd);
        return new Rect(r.X - 1, r.Y - 1, r.Width + 2, r.Height + 2);
    }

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
        float ppd = _scaleKey != 0 ? PxPerDip : (float)(_rasterizationScale * Math.Max(0.05, _sv.ZoomFactor));
        double z = Math.Max(0.05, ppd / _rasterizationScale);
        double shadow = _isCompact ? 0 : 5 / z;
        int first = Math.Max(0, _layout.PageAt(region.Y - shadow));
        ds.Antialiasing = CanvasAntialiasing.Aliased;
        for (int p = first; p < _layout.Count; p++)
        {
            double top = SnapTop(p, ppd);
            if (top - shadow > region.Bottom) break;
            if (top + _layout.PageHeight(p) + shadow < region.Y) continue;
            DrawPage(ds, p, region, ppd, z);
        }
    }

    private void DrawPage(CanvasDrawingSession ds, int p, Rect region, float ppd, double z)
    {
        var doc = _doc!;
        double left = SnapLeft(p, ppd), top = SnapTop(p, ppd);
        var page = new Rect(left, top, _layout.PageWidth(p), _layout.PageHeight(p));

        if (!_isCompact)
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
            int wpx = PagePixels(_layout.PageWidthPt(p), scale), hpx = PagePixels(_layout.PageHeightPt(p), scale);
            GetTileRange(area, left, top, wpx, hpx, ppd, out int tx0, out int ty0, out int tx1, out int ty1);

            bool complete = true;
            for (int ty = ty0; ty <= ty1 && complete; ty++)
                for (int tx = tx0; tx <= tx1; tx++)
                    if (!TileCache.Contains(new TileKey(doc, p, _scaleKey, tx, ty))) { complete = false; break; }

            if (!complete)
            {
                var preview = TileCache.TryGet(new TileKey(doc, p, TileCache.PreviewScale, 0, 0));
                if (preview != null)
                {
                    var sz = preview.SizeInPixels;
                    _painter.Draw(ds, preview, page, new Rect(0, 0, sz.Width, sz.Height), CanvasImageInterpolation.Linear);
                }
                // Older raster scales, least recent first so the most recent ends on top.
                for (int i = _recentScales.Count - 1; i >= 0; i--)
                    DrawTilesAtScale(ds, doc, p, area, _recentScales[i], CanvasImageInterpolation.Linear);
            }
            DrawTilesAtScale(ds, doc, p, area, _scaleKey, CanvasImageInterpolation.NearestNeighbor);
        }

        // 1-device-pixel hairline just outside the page edge.
        float hair = 1f / ppd;
        var hairColor = _painter.Appearance == PageAppearance.Night ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(26, 0, 0, 0);
        ds.DrawRectangle(Inflate(page, hair * 0.5, hair * 0.5, hair * 0.5, hair * 0.5), hairColor, hair);

        DrawPageOverlays(ds, p, z);
    }

    private void DrawTilesAtScale(CanvasDrawingSession ds, PdfDocument doc, int p, Rect area, int scaleKey, CanvasImageInterpolation interp)
    {
        if (scaleKey <= 0) return;
        float ppd = scaleKey / 1000f;
        float scale = ppd * (float)PageLayout.DipPerPt;
        double left = SnapLeft(p, ppd), top = SnapTop(p, ppd);
        int wpx = PagePixels(_layout.PageWidthPt(p), scale), hpx = PagePixels(_layout.PageHeightPt(p), scale);
        GetTileRange(area, left, top, wpx, hpx, ppd, out int tx0, out int ty0, out int tx1, out int ty1);
        for (int ty = ty0; ty <= ty1; ty++)
        {
            for (int tx = tx0; tx <= tx1; tx++)
            {
                var bmp = TileCache.TryGet(new TileKey(doc, p, scaleKey, tx, ty));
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
