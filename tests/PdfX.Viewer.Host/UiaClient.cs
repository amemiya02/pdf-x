using System.Runtime.InteropServices;

namespace PdfX.Viewer.Host;

// The client side of UI Automation, which is what screen readers use; from UIAutomationClient.idl.
// _VtblGap members stand for methods that are not needed here.

[StructLayout(LayoutKind.Sequential)]
public record struct UiaPixel(int X, int Y);

[StructLayout(LayoutKind.Sequential)]
public record struct UiaBox(int Left, int Top, int Right, int Bottom);

[ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IUIAutomation
{
    [return: MarshalAs(UnmanagedType.Bool)] bool CompareElements(IUIAutomationElement a, IUIAutomationElement b);
    void _VtblGap1_1();
    IUIAutomationElement GetRootElement();
    IUIAutomationElement ElementFromHandle(nint window);
    IUIAutomationElement ElementFromPoint(UiaPixel point);
    IUIAutomationElement GetFocusedElement();
    void _VtblGap2_5();
    IUIAutomationTreeWalker GetControlViewWalker();
    void _VtblGap3_1();
    IUIAutomationTreeWalker GetRawViewWalker();
    void _VtblGap4_4();
    [return: MarshalAs(UnmanagedType.IUnknown)] object CreateTrueCondition();
    void _VtblGap5_10();
    void AddAutomationEventHandler(int eventId, IUIAutomationElement element, int scope, nint cacheRequest, IUIAutomationEventHandler handler);
    void _VtblGap6_4();
    void AddStructureChangedEventHandler(IUIAutomationElement element, int scope, nint cacheRequest, IUIAutomationStructureChangedEventHandler handler);
    void _VtblGap7_1();
    void AddFocusChangedEventHandler(nint cacheRequest, IUIAutomationFocusChangedEventHandler handler);
    void _VtblGap8_1();
    void RemoveAllEventHandlers();
}

[ComImport, Guid("25F700C8-D816-4057-A9DC-3CBDEE77E256"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IUIAutomation5
{
    void _VtblGap1_65();
    void AddNotificationEventHandler(IUIAutomationElement element, int scope, nint cacheRequest, IUIAutomationNotificationEventHandler handler);
}

[ComImport, Guid("e22ad333-b25f-460c-83d0-0581107395c9")]
public class CUIAutomation8;

[ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IUIAutomationElement
{
    void SetFocus();
    [return: MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_I4)] int[] GetRuntimeId();
    void _VtblGap1_1();
    IUIAutomationElementArray? FindAll(int scope, [MarshalAs(UnmanagedType.IUnknown)] object condition);
    void _VtblGap2_3();
    object? GetCurrentPropertyValue(int propertyId);
    void _VtblGap3_5();
    [return: MarshalAs(UnmanagedType.IUnknown)] object? GetCurrentPattern(int patternId);
    void _VtblGap4_3();
    int GetCurrentProcessId();
    int GetCurrentControlType();
    [return: MarshalAs(UnmanagedType.BStr)] string? GetCurrentLocalizedControlType();
    [return: MarshalAs(UnmanagedType.BStr)] string? GetCurrentName();
    void _VtblGap5_2();
    [return: MarshalAs(UnmanagedType.Bool)] bool GetCurrentHasKeyboardFocus();
    void _VtblGap6_3();
    [return: MarshalAs(UnmanagedType.BStr)] string? GetCurrentClassName();
    [return: MarshalAs(UnmanagedType.BStr)] string? GetCurrentHelpText();
    void _VtblGap7_6();
    [return: MarshalAs(UnmanagedType.Bool)] bool GetCurrentIsOffscreen();
    void _VtblGap8_4();
    UiaBox GetCurrentBoundingRectangle();
}

[ComImport, Guid("14314595-b4bc-4055-95f2-58f2e42c9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IUIAutomationElementArray
{
    int GetLength();
    IUIAutomationElement GetElement(int index);
}

[ComImport, Guid("ce4ae76a-e717-4c98-81ea-47371d028eb6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IUIAutomationTextRangeArray
{
    int GetLength();
    IUIAutomationTextRange GetElement(int index);
}

[ComImport, Guid("4042c624-389c-4afc-a630-9df854a541fc"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IUIAutomationTreeWalker
{
    IUIAutomationElement? GetParentElement(IUIAutomationElement element);
    IUIAutomationElement? GetFirstChildElement(IUIAutomationElement element);
    IUIAutomationElement? GetLastChildElement(IUIAutomationElement element);
    IUIAutomationElement? GetNextSiblingElement(IUIAutomationElement element);
    IUIAutomationElement? GetPreviousSiblingElement(IUIAutomationElement element);
}

[ComImport, Guid("506a921a-fcc9-409f-b23b-37eb74106872"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IUIAutomationTextPattern2
{
    IUIAutomationTextRange? RangeFromPoint(UiaPixel point);
    IUIAutomationTextRange? RangeFromChild(IUIAutomationElement child);
    IUIAutomationTextRangeArray? GetSelection();
    IUIAutomationTextRangeArray? GetVisibleRanges();
    IUIAutomationTextRange GetDocumentRange();
    int GetSupportedTextSelection();
    IUIAutomationTextRange? RangeFromAnnotation(IUIAutomationElement annotation);
    IUIAutomationTextRange? GetCaretRange([MarshalAs(UnmanagedType.Bool)] out bool isActive);
}

[ComImport, Guid("a543cc6a-f4ae-494b-8239-c814481187a8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IUIAutomationTextRange
{
    IUIAutomationTextRange Clone();
    [return: MarshalAs(UnmanagedType.Bool)] bool Compare(IUIAutomationTextRange range);
    int CompareEndpoints(int endpoint, IUIAutomationTextRange range, int targetEndpoint);
    void ExpandToEnclosingUnit(int unit);
    IUIAutomationTextRange? FindAttribute(int attribute, object value, [MarshalAs(UnmanagedType.Bool)] bool backward);
    IUIAutomationTextRange? FindText([MarshalAs(UnmanagedType.BStr)] string text, [MarshalAs(UnmanagedType.Bool)] bool backward, [MarshalAs(UnmanagedType.Bool)] bool ignoreCase);
    object? GetAttributeValue(int attribute);
    [return: MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_R8)] double[]? GetBoundingRectangles();
    IUIAutomationElement? GetEnclosingElement();
    [return: MarshalAs(UnmanagedType.BStr)] string? GetText(int maxLength);
    int Move(int unit, int count);
    int MoveEndpointByUnit(int endpoint, int unit, int count);
    void MoveEndpointByRange(int endpoint, IUIAutomationTextRange range, int targetEndpoint);
    void Select();
    void AddToSelection();
    void RemoveFromSelection();
    void ScrollIntoView([MarshalAs(UnmanagedType.Bool)] bool alignToTop);
    IUIAutomationElementArray? GetChildren();
}

[ComImport, Guid("fb377fbe-8ea6-46d5-9c73-6499642d3059"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IUIAutomationInvokePattern { void Invoke(); }

[ComImport, Guid("b488300f-d015-4f19-9c29-bb595e3645ef"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IUIAutomationScrollItemPattern { void ScrollIntoView(); }

[ComImport, Guid("88f4d42a-e881-459d-a77c-73bbbb7e02dc"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IUIAutomationScrollPattern
{
    void Scroll(int horizontal, int vertical);
    void SetScrollPercent(double horizontal, double vertical);
    double GetCurrentHorizontalScrollPercent();
    double GetCurrentVerticalScrollPercent();
}

[ComImport, Guid("146c3c17-f12e-4e22-8c27-f894b9b79c69"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IUIAutomationEventHandler { void HandleAutomationEvent(IUIAutomationElement sender, int eventId); }

[ComImport, Guid("C7CB2637-E6C2-4D0C-85DE-4948C02175C7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IUIAutomationNotificationEventHandler
{
    void HandleNotificationEvent(IUIAutomationElement sender, int kind, int processing,
        [MarshalAs(UnmanagedType.BStr)] string? displayString, [MarshalAs(UnmanagedType.BStr)] string? activityId);
}

[ComImport, Guid("c270f6b5-5c69-4290-9745-7a7f97169468"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IUIAutomationFocusChangedEventHandler { void HandleFocusChangedEvent(IUIAutomationElement sender); }

[ComImport, Guid("e81d1b4e-11c5-42f8-9754-e7036c79f054"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IUIAutomationStructureChangedEventHandler
{
    void HandleStructureChangedEvent(IUIAutomationElement sender, int change, [MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_I4)] int[]? runtimeId);
}

/// <summary>
/// A stand-in for a screen reader. Everything in it belongs on a thread that is neither the window's own
/// nor an STA one.
/// </summary>
public sealed class UiaReader
{
    public const int Character = 0, Format = 1, Word = 2, Line = 3, Paragraph = 4, Page = 5, Document = 6;
    public const int Start = 0, End = 1;
    public const int DocumentType = 50030, LinkType = 50005, TextType = 50020;

    public IUIAutomation Automation { get; } = (IUIAutomation)new CUIAutomation8();
    public IUIAutomationElement Window { get; }

    public UiaReader(nint window) => Window = Automation.ElementFromHandle(window);

    /// <summary>The first element of a type below another, in the tree of controls.</summary>
    public IUIAutomationElement? Find(IUIAutomationElement from, int type, int depth = 40)
    {
        var walker = Automation.GetControlViewWalker();
        for (var e = depth == 0 ? null : walker.GetFirstChildElement(from); e is not null; e = walker.GetNextSiblingElement(e))
        {
            if (e.GetCurrentControlType() == type) return e;
            if (Find(e, type, depth - 1) is { } found) return found;
        }
        return null;
    }

    public List<IUIAutomationElement> Children(IUIAutomationElement parent)
    {
        var walker = Automation.GetControlViewWalker();
        var all = new List<IUIAutomationElement>();
        for (var e = walker.GetFirstChildElement(parent); e is not null; e = walker.GetNextSiblingElement(e)) all.Add(e);
        return all;
    }

    public static IUIAutomationTextPattern2 TextOf(IUIAutomationElement element) =>
        (IUIAutomationTextPattern2)(element.GetCurrentPattern(10024) ?? throw new InvalidOperationException("no text pattern"));

    public static T? Pattern<T>(IUIAutomationElement element, int id) where T : class => element.GetCurrentPattern(id) as T;

    public static List<IUIAutomationTextRange> List(IUIAutomationTextRangeArray? array) =>
        [.. Enumerable.Range(0, array?.GetLength() ?? 0).Select(array!.GetElement)];
    public static List<IUIAutomationElement> List(IUIAutomationElementArray? array) =>
        [.. Enumerable.Range(0, array?.GetLength() ?? 0).Select(array!.GetElement)];

    public static string Describe(IUIAutomationElement e)
    {
        var b = e.GetCurrentBoundingRectangle();
        return $"{e.GetCurrentLocalizedControlType()} \"{e.GetCurrentName()}\" [{e.GetCurrentClassName()}] help=\"{e.GetCurrentHelpText()}\" " +
            $"{b.Left},{b.Top} {b.Right - b.Left}x{b.Bottom - b.Top} id={string.Join('.', e.GetRuntimeId())}";
    }
}
