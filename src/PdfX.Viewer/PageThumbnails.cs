using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PdfX.Core;

namespace PdfX.Viewer;

public static class PageThumbnails
{
    /// <summary>The colour of empty paper.</summary>
    public static Windows.UI.Color PaperOf(PageAppearance appearance) => AppearancePainter.PaperOf(appearance);

    /// <summary>
    /// Renders a page, turned by <paramref name="rotation"/> and on the paper of <paramref name="appearance"/>,
    /// to an ImageSource of the given device-pixel width (Thumbnail priority).
    /// Call on the UI thread; returns null if cancelled or the page cannot be rendered.
    /// </summary>
    public static async Task<ImageSource?> RenderAsync(PdfDocument document, int pageIndex, int pixelWidth,
        PageRotation rotation = PageRotation.None, PageAppearance appearance = PageAppearance.Original, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        var dq = DispatcherQueue.GetForCurrentThread()
                 ?? throw new InvalidOperationException("PageThumbnails.RenderAsync must be called on a UI thread.");
        var sizes = document.PageSizes;
        if (pageIndex < 0 || pageIndex >= sizes.Count || pixelWidth <= 0) return null;
        var size = sizes[pageIndex];
        float w = size.Width > 0 ? size.Width : 612f, h = size.Height > 0 ? size.Height : 792f;
        if (rotation is PageRotation.Quarter or PageRotation.ThreeQuarter) (w, h) = (h, w);
        float scale = pixelWidth / w;
        int ph = Math.Max(1, (int)Math.Ceiling(h * scale - 0.01f));

        RenderedTile? tile;
        try
        {
            tile = await document.RenderAsync(new TileRequest(pageIndex, scale, 0, 0, pixelWidth, ph, rotation), RenderPriority.Thumbnail, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) { return null; }
        if (tile == null) return null;
        if (ct.IsCancellationRequested) { tile.Dispose(); return null; }
        AppearancePainter.Tint(tile.AsSpan(), appearance);

        var tcs = new TaskCompletionSource<ImageSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool queued = dq.TryEnqueue(() =>
        {
            try
            {
                if (ct.IsCancellationRequested) { tcs.TrySetResult(null); return; }
                int tw = tile.Width, th = tile.Height, row = tw * 4;
                var wb = new WriteableBitmap(tw, th);
                using (var stream = wb.PixelBuffer.AsStream())
                {
                    var src = tile.AsSpan();
                    for (int y = 0; y < th; y++) stream.Write(src.Slice(y * tile.Stride, row));
                }
                wb.Invalidate();
                tcs.TrySetResult(wb);
            }
            catch (Exception ex) { tcs.TrySetException(ex); }
            finally { tile.Dispose(); }
        });
        if (!queued) { tile.Dispose(); return null; }
        return await tcs.Task.ConfigureAwait(true);
    }
}
