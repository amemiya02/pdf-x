using System.Runtime.CompilerServices;
using PdfX.Core.Engine;

namespace PdfX.Core.Text;

/// <summary>
/// The text of one page for whatever reads whole documents: what it says and where its lines are, without the
/// place of each character, which would take eight times the memory of the text.
/// </summary>
internal sealed class PageProse(int pageIndex, string text, TextLine[] lines)
{
    private NormalizedText? _normalized;

    public int PageIndex => pageIndex;
    public string Text => text;
    public TextLine[] Lines => lines;
    /// <summary>Made when it is first asked for. Two threads may both make it; either is as good.</summary>
    public NormalizedText Normalized => _normalized ??= NormalizedText.Create(Text);
    /// <summary>What it takes in memory, <see cref="Normalized"/> included.</summary>
    public long Bytes => 2L * sizeof(char) * text.Length + (long)Unsafe.SizeOf<TextLine>() * lines.Length;
}

/// <summary>
/// The text of every page read so far. Searching, Smart Jump and finding highlights again all go through the whole
/// document, and getting the text out of PDFium is nearly all of their work: here it is done once, whoever asks first.
/// </summary>
internal sealed class DocumentText(PdfDocument document)
{
    /// <summary>Beyond this pages are read again each time. It is enough for more than 4,000 full pages.</summary>
    private const long MaxBytes = 64 * 1024 * 1024;

    private readonly PageProse?[] _pages = new PageProse?[document.PageCount];
    private long _bytes;
    private int _empty;

    /// <summary>Every page has been read, and none has any text.</summary>
    public bool IsKnownToBeEmpty => _pages.Length > 0 && Volatile.Read(ref _empty) == _pages.Length;

    /// <summary>The text of a page if it has been read already.</summary>
    public PageProse? TryGet(int pageIndex) => Volatile.Read(ref _pages[pageIndex]);

    public async ValueTask<PageProse> GetAsync(int pageIndex, RenderPriority priority, CancellationToken ct) =>
        TryGet(pageIndex) ?? await document.ReadProseAsync(pageIndex, (int)priority, ct).ConfigureAwait(false);

    /// <summary>Keeps the text of a page that has just been read. Called on the PDFium thread only.</summary>
    public void Add(PageProse page)
    {
        if (_pages[page.PageIndex] is not null || _bytes + page.Bytes > MaxBytes) return;
        _bytes += page.Bytes;
        if (page.Text.Length == 0) _empty++;
        Volatile.Write(ref _pages[page.PageIndex], page);
    }
}
