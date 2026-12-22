using Microsoft.Graphics.Canvas;
using PdfX.Core;

namespace PdfX.Viewer;

/// <summary>
/// Cache key. <see cref="Scale"/> is device pixels per DIP × 1000 for tiles, or
/// <see cref="TileCache.PreviewScale"/> for the low-resolution whole-page preview.
/// </summary>
internal readonly record struct TileKey(PdfDocument Doc, int Page, PageRotation Rotation, int Scale, int X, int Y);

/// <summary>
/// Process-wide LRU of GPU bitmaps shared by every viewport and document, bounded by a byte budget.
/// All bitmaps live on the Win2D shared device; when that device changes everything is dropped.
/// </summary>
internal static class TileCache
{
    public const int PreviewScale = -1;

    private sealed class Entry
    {
        public TileKey Key;
        public CanvasBitmap Bitmap = null!;
        public long Bytes;
        public bool Stale;
    }

    private static readonly Lock Gate = new();
    private static readonly Dictionary<TileKey, LinkedListNode<Entry>> Map = [];
    private static readonly LinkedList<Entry> Lru = new();
    private static readonly Dictionary<PdfDocument, int> ViewerCounts = [];
    private static long _bytes;
    private static CanvasDevice? _device;

    public static long BudgetBytes { get; set; } = 192L * 1024 * 1024;
    public static long UsedBytes { get { lock (Gate) return _bytes; } }
    public static int Count { get { lock (Gate) return Map.Count; } }

    public static CanvasBitmap? TryGet(in TileKey key)
    {
        lock (Gate)
        {
            if (!Map.TryGetValue(key, out var node)) return null;
            if (node != Lru.First) { Lru.Remove(node); Lru.AddFirst(node); }
            return node.Value.Bitmap;
        }
    }

    public static bool Contains(in TileKey key)
    {
        lock (Gate) return Map.ContainsKey(key);
    }

    /// <summary>False also for a bitmap from before a form field on it was filled in, which is only good until the new one is there.</summary>
    public static bool IsCurrent(in TileKey key)
    {
        lock (Gate) return Map.TryGetValue(key, out var node) && !node.Value.Stale;
    }

    /// <summary>These parts of the pages look different now.</summary>
    public static void MarkStale(PdfDocument doc, IReadOnlyList<FormArea> areas)
    {
        lock (Gate)
            foreach (var entry in Lru)
                if (ReferenceEquals(entry.Key.Doc, doc) && Touches(entry.Key, areas)) entry.Stale = true;
    }

    /// <summary>Whether any of the areas shows on a tile.</summary>
    public static bool Touches(in TileKey key, IReadOnlyList<FormArea> areas)
    {
        foreach (var area in areas)
        {
            if (area.PageIndex != key.Page) continue;
            if (key.Scale == PreviewScale) return true;
            var size = key.Doc.PageSizes[key.Page];
            var r = area.Bounds;
            var (x, y, width, height) = key.Rotation switch
            {
                PageRotation.Quarter => (size.Height - r.Bottom, r.X, r.Height, r.Width),
                PageRotation.Half => (size.Width - r.Right, size.Height - r.Bottom, r.Width, r.Height),
                PageRotation.ThreeQuarter => (r.Y, size.Width - r.Right, r.Height, r.Width),
                _ => (r.X, r.Y, r.Width, r.Height),
            };
            double tile = PdfViewport.TileSize / (key.Scale / 1000.0 * PageLayout.DipPerPt); // side in points
            if (x < (key.X + 1) * tile && x + width > key.X * tile && y < (key.Y + 1) * tile && y + height > key.Y * tile) return true;
        }
        return false;
    }

    /// <summary>Adds a bitmap (ownership transfers to the cache). Returns false if it was rejected.</summary>
    public static bool Add(in TileKey key, CanvasBitmap bitmap)
    {
        List<CanvasBitmap>? toDispose = null;
        lock (Gate)
        {
            if (_device != null && !ReferenceEquals(bitmap.Device, _device))
            {
                toDispose = [bitmap];
                goto done;
            }
            _device ??= bitmap.Device;
            var size = bitmap.SizeInPixels;
            long bytes = (long)size.Width * size.Height * 4;
            if (Map.TryGetValue(key, out var existing))
            {
                Lru.Remove(existing);
                Map.Remove(key);
                _bytes -= existing.Value.Bytes;
                (toDispose ??= []).Add(existing.Value.Bitmap);
            }
            var node = Lru.AddFirst(new Entry { Key = key, Bitmap = bitmap, Bytes = bytes });
            Map[key] = node;
            _bytes += bytes;
            while (_bytes > BudgetBytes && Lru.Last is { } last && last != node)
            {
                Lru.RemoveLast();
                Map.Remove(last.Value.Key);
                _bytes -= last.Value.Bytes;
                (toDispose ??= []).Add(last.Value.Bitmap);
            }
        }
    done:
        if (toDispose != null)
            foreach (var b in toDispose) SafeDispose(b);
        return toDispose == null || !toDispose.Contains(bitmap);
    }

    /// <summary>Called when a control gets its (possibly new) device. Drops everything if the device changed.</summary>
    public static void OnDevice(CanvasDevice device)
    {
        if (ReferenceEquals(_device, device)) return;
        Clear();
        lock (Gate) _device = device;
    }

    public static void Clear()
    {
        List<CanvasBitmap> all;
        lock (Gate)
        {
            all = new List<CanvasBitmap>(Map.Count);
            foreach (var e in Lru) all.Add(e.Bitmap);
            Map.Clear(); Lru.Clear(); _bytes = 0; _device = null;
        }
        foreach (var b in all) SafeDispose(b);
    }

    public static void RemoveDocument(PdfDocument doc) => Remove(doc, 0, -1);

    /// <summary>Drops the bitmaps of all other pages of a document, unless another viewer shows it as well.</summary>
    public static void KeepPages(PdfDocument doc, int first, int last)
    {
        lock (Gate) if (ViewerCounts.GetValueOrDefault(doc) > 1) return;
        Remove(doc, first, last);
    }

    private static void Remove(PdfDocument doc, int keepFirst, int keepLast)
    {
        List<CanvasBitmap> gone = [];
        lock (Gate)
        {
            var node = Lru.First;
            while (node != null)
            {
                var next = node.Next;
                if (ReferenceEquals(node.Value.Key.Doc, doc) && (node.Value.Key.Page < keepFirst || node.Value.Key.Page > keepLast))
                {
                    Lru.Remove(node);
                    Map.Remove(node.Value.Key);
                    _bytes -= node.Value.Bytes;
                    gone.Add(node.Value.Bitmap);
                }
                node = next;
            }
        }
        foreach (var b in gone) SafeDispose(b);
    }

    public static void RegisterViewer(PdfDocument doc)
    {
        lock (Gate) ViewerCounts[doc] = ViewerCounts.TryGetValue(doc, out int n) ? n + 1 : 1;
    }

    /// <summary>Unregisters one viewer; drops the document's bitmaps when no viewer shows it any more.</summary>
    public static void UnregisterViewer(PdfDocument doc)
    {
        bool last;
        lock (Gate)
        {
            ViewerCounts.TryGetValue(doc, out int n);
            last = n <= 1;
            if (last) ViewerCounts.Remove(doc); else ViewerCounts[doc] = n - 1;
        }
        if (last) RemoveDocument(doc);
    }

    private static void SafeDispose(CanvasBitmap b)
    {
        try { b.Dispose(); } catch { }
    }
}
