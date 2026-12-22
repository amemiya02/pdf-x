namespace PdfX.Viewer.Accessibility;

/// <summary>A stretch of a document's text that belongs to a client, who moves its ends about.</summary>
[WinRT.WinRTExposedType(typeof(Interfaces))]
internal sealed class UiaTextRange(UiaDocument document, TextPos start, TextPos end) : ITextRangeProvider
{
    private sealed class Interfaces() : ExposedInterfaces(typeof(ITextRangeProvider));

    private TextPos _start = start, _end = end;

    private AccessibleText Text { get { _ = document.View; return document.Text; } }
    private TextPos At(int endpoint) => endpoint == 0 ? _start : _end;

    /// <summary>Sets one end. The other one gives way, so that the range never runs backwards.</summary>
    private void Set(int endpoint, TextPos at)
    {
        if (endpoint == 0) { _start = at; if (_end.CompareTo(at) < 0) _end = at; }
        else { _end = at; if (_start.CompareTo(at) > 0) _start = at; }
    }

    private UiaTextRange Other(nint range) =>
        Uia.Object<UiaTextRange>(range) is { } other && other.Document == document ? other : throw new ArgumentException("A range of another document.");

    private UiaDocument Document => document;

    nint ITextRangeProvider.Clone() => Uia.Pointer<ITextRangeProvider>(new UiaTextRange(document, _start, _end));

    int ITextRangeProvider.Compare(nint range) =>
        Uia.Object<UiaTextRange>(range) is { } o && o.Document == document && o._start == _start && o._end == _end ? 1 : 0;

    int ITextRangeProvider.CompareEndpoints(int endpoint, nint targetRange, int targetEndpoint) =>
        At(endpoint).CompareTo(Other(targetRange).At(targetEndpoint));

    void ITextRangeProvider.ExpandToEnclosingUnit(int unit) => (_start, _end) = Text.UnitAt(_start, (TextUnit)unit);

    int ITextRangeProvider.Move(int unit, int count)
    {
        var step = (TextUnit)unit;
        if (count == 0) return 0;
        if (_start == _end)
        {
            _start = _end = Text.Move(_start, step, count, out int steps);
            return steps;
        }
        // From the start of one unit to that of another, all of which the range then covers. The end of
        // the document is not the start of any.
        var from = Text.UnitAt(_start, step).Start;
        var to = Text.Move(from, step, count, out int moved);
        if (to == Text.End)
        {
            to = Text.Move(to, step, -1, out int back);
            moved += back;
        }
        (_start, _end) = Text.UnitAt(to, step);
        return moved;
    }

    int ITextRangeProvider.MoveEndpointByUnit(int endpoint, int unit, int count)
    {
        var at = Text.Move(At(endpoint), (TextUnit)unit, count, out int moved);
        if (moved != 0) Set(endpoint, at);
        return moved;
    }

    void ITextRangeProvider.MoveEndpointByRange(int endpoint, nint targetRange, int targetEndpoint) =>
        Set(endpoint, Other(targetRange).At(targetEndpoint));

    string ITextRangeProvider.GetText(int maxLength) =>
        maxLength < -1 ? throw new ArgumentOutOfRangeException(nameof(maxLength)) : Text.Read(_start, _end, maxLength);

    nint ITextRangeProvider.FindText(string? text, int backward, int ignoreCase) =>
        Text.Find(_start, _end, text ?? "", backward != 0, ignoreCase != 0) is { } found
            ? Uia.Pointer<ITextRangeProvider>(new UiaTextRange(document, found.Start, found.End)) : 0;

    // All that is known of the text is that it cannot be edited.
    nint ITextRangeProvider.FindAttribute(int attributeId, UiaVariant value, int backward) => 0;

    UiaVariant ITextRangeProvider.GetAttributeValue(int attributeId)
    {
        if (attributeId is UiaId.IsReadOnlyAttribute) return UiaVariant.Of(true);
        if (attributeId is UiaId.IsHiddenAttribute) return UiaVariant.Of(false);
        System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(Uia.UiaGetReservedNotSupportedValue(out nint unsupported));
        return UiaVariant.OfUnknown(unsupported);
    }

    nint ITextRangeProvider.GetBoundingRectangles()
    {
        var rects = _start == _end ? [] : document.RectsOnScreen(_start, _end);
        return Uia.Array([.. rects.SelectMany(r => new[] { r.Left, r.Top, r.Width, r.Height })]);
    }

    nint ITextRangeProvider.GetEnclosingElement() => Uia.Pointer<IRawElementProviderSimple>(document.Around(_start, _end));

    nint ITextRangeProvider.GetChildren()
    {
        var around = document.Around(_start, _end);
        return Uia.Array<IRawElementProviderSimple>(document.MarksIn(_start, _end)
            .Where(m => around is not UiaMark a || a.Page != m.Page || a.Number != m.Number).ToArray());
    }

    void ITextRangeProvider.Select() => document.Select(_start, _end);
    void ITextRangeProvider.AddToSelection() => throw Uia.NotPossible("Only one passage can be selected at a time.");
    void ITextRangeProvider.RemoveFromSelection() => throw Uia.NotPossible("Only one passage can be selected at a time.");
    void ITextRangeProvider.ScrollIntoView(int alignToTop) => document.ScrollTo(_start, _end, alignToTop != 0);
}
