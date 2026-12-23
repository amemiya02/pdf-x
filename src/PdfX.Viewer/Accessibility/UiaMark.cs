using PdfX.Core;

namespace PdfX.Viewer.Accessibility;

/// <summary>A link or a highlight on a page.</summary>
/// <param name="number">Tells the marks of a page apart, now and later.</param>
/// <param name="start">Where the text it covers begins; the same as <paramref name="end"/> if it covers none.</param>
/// <param name="name">Empty for a link without text, which goes by where it leads.</param>
/// <param name="link">What to follow; null for a highlight.</param>
[WinRT.WinRTExposedType(typeof(Interfaces))]
internal sealed class UiaMark(UiaDocument document, int page, int number, int start, int end, IReadOnlyList<PdfRect> rects,
    string name, LinkTarget? link) : UiaElement, IInvokeProvider, IScrollItemProvider
{
    private sealed class Interfaces() : ExposedInterfaces(typeof(IRawElementProviderSimple), typeof(IRawElementProviderFragment),
        typeof(IInvokeProvider), typeof(IScrollItemProvider));

    public UiaDocument Document => document;
    public int Page => page;
    public int Number => number;
    public int Start => start;
    public int End => end;

    public bool Contains(PdfPoint point) => rects.Any(r => r.Contains(point));

    protected override int[] RuntimeId => document.RuntimeIdOf(page, number);
    protected override nint Root => document.FragmentRoot;

    protected override UiaRect Bounds
    {
        get
        {
            var all = rects.Aggregate(default(PdfRect), PdfRect.Union);
            return document.OnUi(v => v.ToScreen(page, all));
        }
    }

    // Asked for each time: a page can get its printed name after this was made.
    private string Target => link?.TargetPage is { } leadsTo ? document.Strings.PageName(leadsTo) : link?.Uri ?? "";

    protected override nint Neighbour(int direction) => Uia.Pointer<IRawElementProviderFragment>(direction switch
    {
        UiaId.Parent => document,
        UiaId.NextSibling => document.Beside(this, next: true),
        UiaId.PreviousSibling => document.Beside(this, next: false),
        _ => null,
    });

    protected override nint Pattern(int id) => id switch
    {
        UiaId.InvokePattern when link is not null => Uia.Pointer<IInvokeProvider>(this),
        UiaId.ScrollItemPattern => Uia.Pointer<IScrollItemProvider>(this),
        _ => 0,
    };

    protected override UiaVariant Property(int id) => id switch
    {
        UiaId.ControlType => UiaVariant.Of(link is null ? UiaId.Text : UiaId.Hyperlink),
        UiaId.Name => UiaVariant.Of(name.Length > 0 ? name : document.Strings.LinkTo(Target)),
        UiaId.HelpText => UiaVariant.Of(Target),
        UiaId.ClassName => UiaVariant.Of(link is null ? "PdfHighlight" : "PdfLink"),
        UiaId.IsControlElement or UiaId.IsContentElement or UiaId.IsEnabled => UiaVariant.Of(true),
        UiaId.IsKeyboardFocusable or UiaId.HasKeyboardFocus => UiaVariant.Of(false),
        UiaId.IsOffscreen => UiaVariant.Of(Bounds.IsEmpty),
        _ => default,
    };

    /// <summary>Returns before the link is followed, as a client must not wait for what comes of it.</summary>
    void IInvokeProvider.Invoke() => document.View.FollowForReader(document, link!);

    void IScrollItemProvider.ScrollIntoView() =>
        document.OnUi(v => { v.ShowForReader(page, rects.Count > 0 ? rects[0] : null, true); return true; });
}
