using System.ComponentModel;
using System.Runtime.InteropServices;
using PdfX.Core.Engine;
using PdfX.Core.Interop;

namespace PdfX.Core.Printing;

public enum PrintScaling
{
    /// <summary>Actual size, made smaller only when a page would not fit on the paper.</summary>
    ShrinkToFit,
    /// <summary>As large as the printable area allows.</summary>
    Fit,
    /// <summary>Always 100 %, even if the edges are cut off.</summary>
    ActualSize,
}

/// <param name="DeviceContext">GDI printer device context. The caller keeps ownership and must not use it meanwhile.</param>
/// <param name="Pages">0-based page indexes, in printing order; <see cref="BlankPage"/> leaves a side empty.</param>
/// <param name="Title">Name shown in the print queue.</param>
/// <param name="Scaling">How pages are sized on the paper.</param>
/// <param name="OutputFile">Writes the printer's output to a file instead of the device ("print to file").</param>
public sealed record PrintJob(nint DeviceContext, IReadOnlyList<int> Pages, string Title,
    PrintScaling Scaling = PrintScaling.ShrinkToFit, string? OutputFile = null)
{
    public const int BlankPage = -1;
}

/// <summary>Where a page goes on the sheet, in device pixels relative to the printable area.</summary>
internal readonly record struct PrintPlacement(int X, int Y, int Width, int Height, int QuarterTurns)
{
    /// <summary>The paper as its driver describes it.</summary>
    public readonly record struct Sheet(int PrintableWidth, int PrintableHeight, int PaperWidth, int PaperHeight,
        int OffsetX, int OffsetY, float DpiX, float DpiY);

    /// <summary>
    /// Centres the page on the paper, turning a landscape page on portrait paper (or the reverse) so
    /// that it uses the sheet.
    /// </summary>
    public static PrintPlacement Compute(PdfSize page, Sheet sheet, PrintScaling scaling)
    {
        // Compare in inches: some printers have different resolutions in each direction.
        bool widePaper = sheet.PrintableWidth / sheet.DpiX > sheet.PrintableHeight / sheet.DpiY;
        bool turn = page.Width != page.Height && page.Width > page.Height != widePaper;
        float pageW = turn ? page.Height : page.Width, pageH = turn ? page.Width : page.Height;

        float width = pageW / 72f * sheet.DpiX, height = pageH / 72f * sheet.DpiY;
        float fit = Math.Min(sheet.PrintableWidth / width, sheet.PrintableHeight / height);
        float factor = scaling switch
        {
            PrintScaling.Fit => fit,
            PrintScaling.ActualSize => 1,
            _ => Math.Min(1, fit),
        };
        width *= factor;
        height *= factor;

        // Centre on the physical sheet, then keep it off the unprintable margins when it can be.
        float x = (sheet.PaperWidth - width) / 2 - sheet.OffsetX, y = (sheet.PaperHeight - height) / 2 - sheet.OffsetY;
        if (width <= sheet.PrintableWidth + 0.5f)
            x = Math.Clamp(x, 0, Math.Max(0, sheet.PrintableWidth - width));
        if (height <= sheet.PrintableHeight + 0.5f)
            y = Math.Clamp(y, 0, Math.Max(0, sheet.PrintableHeight - height));
        return new PrintPlacement((int)MathF.Round(x), (int)MathF.Round(y), (int)MathF.Round(width), (int)MathF.Round(height), turn ? 1 : 0);
    }
}

/// <summary>
/// Sends pages to a printer as vector graphics. The spooler calls, which can wait on the device, run
/// on a pool thread; only drawing runs on the PDFium thread, one page at a time and behind everything
/// on screen, so reading goes on while a long document prints.
/// </summary>
internal static class Printer
{
    /// <param name="open">Opens a private instance of the document, on the PDFium thread.</param>
    /// <param name="check">Throws once the file behind it has been rewritten; asked before every page.</param>
    public static async Task RunAsync(Func<NativeDocument> open, Action check, PrintJob job, IProgress<int>? progress, CancellationToken ct)
    {
        if (job.DeviceContext == 0 || job.Pages.Count == 0)
            throw new ArgumentException("A print job needs a printer and at least one page.", nameof(job));

        NativeDocument? document = null;
        // Without a token on purpose. A cancelled request returns at once, even while PDFium is still
        // drawing: the device context would then be aborted under its hands, which brings down the process.
        static Task<T> OnPdfium<T>(Func<T> work) =>
            PdfiumRequest<T>.Run(work, (int)RenderPriority.Thumbnail, lifo: false, CancellationToken.None, CancellationToken.None);
        try
        {
            document = await OnPdfium(open).ConfigureAwait(false);
            await Task.Run(() => Start(job), ct).ConfigureAwait(false);
            bool finished = false;
            try
            {
                nint hdc = job.DeviceContext;
                for (int i = 0; i < job.Pages.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    int index = job.Pages[i];
                    // The driver may change paper between pages, so ask again for each.
                    var sheet = await Task.Run(() =>
                    {
                        Check(Gdi.StartPage(hdc));
                        return ReadSheet(hdc);
                    }, CancellationToken.None).ConfigureAwait(false);
                    if (index != PrintJob.BlankPage) await OnPdfium(() =>
                    {
                        ct.ThrowIfCancellationRequested(); // may have waited behind other work
                        check();
                        return document.Read(native =>
                        {
                            var place = PrintPlacement.Compute(native.SizeOf(index), sheet, job.Scaling);
                            native.Print(hdc, index, place.X, place.Y, place.Width, place.Height, place.QuarterTurns);
                            return true;
                        });
                    }).ConfigureAwait(false);
                    await Task.Run(() => Check(Gdi.EndPage(hdc)), CancellationToken.None).ConfigureAwait(false);
                    progress?.Report(i + 1);
                }
                await Task.Run(() => Check(Gdi.EndDoc(hdc)), CancellationToken.None).ConfigureAwait(false);
                finished = true;
            }
            finally
            {
                if (!finished)
                {
                    await Task.Run(() => Gdi.AbortDoc(job.DeviceContext), CancellationToken.None).ConfigureAwait(false);
                    if (job.OutputFile is { } unfinished)
                        await DeleteAsync(unfinished).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            if (document is not null)
                await OnPdfium(() => { document.Dispose(); return true; }).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Removes the empty file an aborted job leaves, once the spooler has let go of it. Anything with
    /// content stays: it may be what was there before, not yet replaced.
    /// </summary>
    private static async Task DeleteAsync(string file)
    {
        for (int attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                if (new FileInfo(file) is { Exists: true, Length: 0 })
                    File.Delete(file);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(100).ConfigureAwait(false);
            }
        }
    }

    private static unsafe void Start(PrintJob job)
    {
        fixed (char* title = job.Title)
        fixed (char* output = job.OutputFile)
        {
            var info = new Gdi.DOCINFOW { cbSize = sizeof(Gdi.DOCINFOW), lpszDocName = title, lpszOutput = output };
            Check(Gdi.StartDocW(job.DeviceContext, &info));
        }
    }

    private static PrintPlacement.Sheet ReadSheet(nint hdc) => new(
        Gdi.GetDeviceCaps(hdc, Gdi.HORZRES), Gdi.GetDeviceCaps(hdc, Gdi.VERTRES),
        Gdi.GetDeviceCaps(hdc, Gdi.PHYSICALWIDTH), Gdi.GetDeviceCaps(hdc, Gdi.PHYSICALHEIGHT),
        Gdi.GetDeviceCaps(hdc, Gdi.PHYSICALOFFSETX), Gdi.GetDeviceCaps(hdc, Gdi.PHYSICALOFFSETY),
        Gdi.GetDeviceCaps(hdc, Gdi.LOGPIXELSX), Gdi.GetDeviceCaps(hdc, Gdi.LOGPIXELSY));

    private static void Check(int result)
    {
        if (result > 0)
            return;
        int error = Marshal.GetLastPInvokeError();
        const int ERROR_CANCELLED = 1223;
        if (error == ERROR_CANCELLED) // the driver's own "save as" dialog was dismissed
            throw new OperationCanceledException();
        throw new IOException(error == 0 ? "The printer did not accept the document." : new Win32Exception(error).Message);
    }
}
