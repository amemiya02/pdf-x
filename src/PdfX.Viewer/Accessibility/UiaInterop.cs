using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace PdfX.Viewer.Accessibility;

// The provider side of UI Automation, as declared in the Windows SDK (UIAutomationCore.idl).
//
// XAML offers these interfaces too, but calls all of them on the UI thread. Reading a page means waiting
// for PDFium, so the pages talk to UI Automation directly: without ProviderOptions_UseComThreading it
// calls on threads of its own, where waiting holds up nobody.
//
// Interfaces are passed as pointers. Objects go out through Uia.Pointer, which gives each a single identity.

[GeneratedComInterface, Guid("d6dd68d1-86fd-4332-8666-9abedea2d24c")]
internal partial interface IRawElementProviderSimple
{
    int GetProviderOptions();
    nint GetPatternProvider(int patternId);
    UiaVariant GetPropertyValue(int propertyId);
    nint GetHostRawElementProvider();
}

[GeneratedComInterface, Guid("f7063da8-8359-439c-9297-bbc5299a7d87")]
internal partial interface IRawElementProviderFragment
{
    nint Navigate(int direction);
    nint GetRuntimeId();
    UiaRect GetBoundingRectangle();
    nint GetEmbeddedFragmentRoots();
    void SetFocus();
    nint GetFragmentRoot();
}

[GeneratedComInterface, Guid("3589c92c-63f3-4367-99bb-ada653b77cf2")]
internal partial interface ITextProvider
{
    nint GetSelection();
    nint GetVisibleRanges();
    nint RangeFromChild(nint childElement);
    nint RangeFromPoint(UiaPoint point);
    nint GetDocumentRange();
    int GetSupportedTextSelection();
}

[GeneratedComInterface, Guid("0dc5e6ed-3e16-4bf1-8f9a-a979878bc195")]
internal partial interface ITextProvider2 : ITextProvider
{
    nint RangeFromAnnotation(nint annotationElement);
    void GetCaretRange(out int isActive, out nint range);
}

[GeneratedComInterface, Guid("5347ad7b-c355-46f8-aff5-909033582f63")]
internal partial interface ITextRangeProvider
{
    nint Clone();
    int Compare(nint range);
    int CompareEndpoints(int endpoint, nint targetRange, int targetEndpoint);
    void ExpandToEnclosingUnit(int unit);
    nint FindAttribute(int attributeId, UiaVariant value, int backward);
    nint FindText([MarshalAs(UnmanagedType.BStr)] string? text, int backward, int ignoreCase);
    UiaVariant GetAttributeValue(int attributeId);
    nint GetBoundingRectangles();
    nint GetEnclosingElement();
    [return: MarshalAs(UnmanagedType.BStr)] string GetText(int maxLength);
    int Move(int unit, int count);
    int MoveEndpointByUnit(int endpoint, int unit, int count);
    void MoveEndpointByRange(int endpoint, nint targetRange, int targetEndpoint);
    void Select();
    void AddToSelection();
    void RemoveFromSelection();
    void ScrollIntoView(int alignToTop);
    nint GetChildren();
}

[GeneratedComInterface, Guid("54fcb24b-e18e-47a2-b4d3-eccbe77599a2")]
internal partial interface IInvokeProvider
{
    void Invoke();
}

[GeneratedComInterface, Guid("2360c714-4bf1-4b26-ba65-9b21316127eb")]
internal partial interface IScrollItemProvider
{
    void ScrollIntoView();
}

[GeneratedComInterface, Guid("b38b8077-1fc3-42a5-8cae-d40c2215055a")]
internal partial interface IScrollProvider
{
    void Scroll(int horizontalAmount, int verticalAmount);
    void SetScrollPercent(double horizontalPercent, double verticalPercent);
    double GetHorizontalScrollPercent();
    double GetVerticalScrollPercent();
    double GetHorizontalViewSize();
    double GetVerticalViewSize();
    int GetHorizontallyScrollable();
    int GetVerticallyScrollable();
}

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct UiaPoint(double X, double Y);

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct UiaRect(double Left, double Top, double Width, double Height)
{
    public bool IsEmpty => !(Width > 0 && Height > 0);
}

/// <summary>A VARIANT, for the few types a provider returns. The receiver frees what it holds.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct UiaVariant
{
    private ushort _type;
    private readonly ushort _reserved1, _reserved2, _reserved3;
    private nint _value;
    private readonly nint _more;

    public static UiaVariant Of(int value) => new() { _type = (ushort)VarEnum.VT_I4, _value = value };
    public static UiaVariant Of(bool value) => new() { _type = (ushort)VarEnum.VT_BOOL, _value = value ? 0xFFFF : 0 };
    public static UiaVariant Of(string? value) => string.IsNullOrEmpty(value) ? default
        : new() { _type = (ushort)VarEnum.VT_BSTR, _value = Marshal.StringToBSTR(value) };
    public static UiaVariant OfUnknown(nint value) => new() { _type = (ushort)VarEnum.VT_UNKNOWN, _value = value };
}

internal static class UiaId
{
    // enum ProviderOptions
    public const int ServerSideProvider = 0x2;

    // enum NavigateDirection
    public const int Parent = 0, NextSibling = 1, PreviousSibling = 2, FirstChild = 3, LastChild = 4;

    // patterns
    public const int InvokePattern = 10000, ScrollPattern = 10004, TextPattern = 10014, ScrollItemPattern = 10017, TextPattern2 = 10024;

    // properties
    public const int ControlType = 30003, Name = 30005, HasKeyboardFocus = 30008,
        IsKeyboardFocusable = 30009, IsEnabled = 30010, AutomationId = 30011, ClassName = 30012, HelpText = 30013,
        IsControlElement = 30016, IsContentElement = 30017, IsOffscreen = 30022, ItemStatus = 30026;

    // control types
    public const int Hyperlink = 50005, Text = 50020, Document = 50030;

    // text attributes
    public const int IsHiddenAttribute = 40013, IsReadOnlyAttribute = 40015;

    // events
    public const int FocusChanged = 20005, SelectionChanged = 20014;

    // enums NotificationKind, NotificationProcessing and StructureChangeType
    public const int NotificationOther = 4, NotificationCurrentThenMostRecent = 4, ChildrenInvalidated = 2;

    /// <summary>First number of a runtime id: UI Automation puts what identifies the window in its place.</summary>
    public const int AppendRuntimeId = 3;
}

internal static partial class Uia
{
    public const int ElementNotAvailable = unchecked((int)0x80040201);
    private const int InvalidOperation = unchecked((int)0x80131509), TimedOut = unchecked((int)0x80131505);

    public static Exception NotAvailable() => new COMException("The document is no longer shown.", ElementNotAvailable);
    public static Exception NotPossible(string why) => new COMException(why, InvalidOperation);
    public static Exception TookTooLong() => new COMException("The document did not answer in time.", TimedOut);

    /// <summary>A counted reference to one of the interfaces of <paramref name="provider"/>, to hand out. 0 for null.</summary>
    public static nint Pointer<T>(object? provider) where T : class
    {
        if (provider is null) return 0;
        nint unknown = WinRT.MarshalInspectable<object>.FromManaged(provider);
        try
        {
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unknown, typeof(T).GUID, out nint result));
            return result;
        }
        finally { Marshal.Release(unknown); }
    }

    /// <summary>The provider behind a pointer that was handed out earlier; null if it is not one of ours.</summary>
    public static T? Object<T>(nint pointer) where T : class =>
        pointer != 0 && ComWrappers.TryGetObject(pointer, out object? provider) ? provider as T : null;

    /// <summary>A SAFEARRAY of interfaces. UI Automation wants no array at all, rather than an empty one, for nothing.</summary>
    public static nint Array<T>(IReadOnlyCollection<object> providers) where T : class
    {
        if (providers.Count == 0) return 0;
        nint array = SafeArrayCreateVector((ushort)VarEnum.VT_UNKNOWN, 0, (uint)providers.Count);
        if (array == 0) throw new OutOfMemoryException();
        try
        {
            int i = 0;
            foreach (object provider in providers)
            {
                nint pointer = Pointer<T>(provider);
                int hr = SafeArrayPutElement(array, i++, pointer); // counts a reference of its own
                Marshal.Release(pointer);
                Marshal.ThrowExceptionForHR(hr);
            }
            return array;
        }
        catch
        {
            SafeArrayDestroy(array);
            throw;
        }
    }

    public static nint Array(ReadOnlySpan<int> values) => Filled(VarEnum.VT_I4, values);
    public static nint Array(ReadOnlySpan<double> values) => Filled(VarEnum.VT_R8, values);

    private static unsafe nint Filled<T>(VarEnum type, ReadOnlySpan<T> values) where T : unmanaged
    {
        nint array = SafeArrayCreateVector((ushort)type, 0, (uint)values.Length);
        if (array == 0) throw new OutOfMemoryException();
        Marshal.ThrowExceptionForHR(SafeArrayAccessData(array, out nint data));
        values.CopyTo(new Span<T>((void*)data, values.Length));
        SafeArrayUnaccessData(array);
        return array;
    }

    [LibraryImport("oleaut32.dll")] private static partial nint SafeArrayCreateVector(ushort type, int lowerBound, uint count);
    [LibraryImport("oleaut32.dll")] private static partial int SafeArrayDestroy(nint array);
    [LibraryImport("oleaut32.dll")] private static partial int SafeArrayPutElement(nint array, in int index, nint value);
    [LibraryImport("oleaut32.dll")] private static partial int SafeArrayAccessData(nint array, out nint data);
    [LibraryImport("oleaut32.dll")] private static partial int SafeArrayUnaccessData(nint array);

    [LibraryImport("uiautomationcore.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool UiaClientsAreListening();
    [LibraryImport("uiautomationcore.dll")] public static partial int UiaGetReservedNotSupportedValue(out nint value);
    [LibraryImport("uiautomationcore.dll")] public static partial int UiaRaiseAutomationEvent(nint provider, int eventId);
    [LibraryImport("uiautomationcore.dll")] public static partial int UiaRaiseStructureChangedEvent(nint provider, int change, nint runtimeId, int runtimeIdLength);
    [LibraryImport("uiautomationcore.dll")]
    public static partial int UiaRaiseNotificationEvent(nint provider, int kind, int processing,
        [MarshalAs(UnmanagedType.BStr)] string displayString, [MarshalAs(UnmanagedType.BStr)] string activityId);
    [LibraryImport("uiautomationcore.dll")] public static partial int UiaDisconnectProvider(nint provider);
}

/// <summary>
/// The XAML side of the border between the two trees. Its interfaces belong to the UI thread: what
/// <see cref="Resolve"/> returns can be used on the calling thread, and calls over to that one.
/// </summary>
internal sealed unsafe partial class XamlFragment : IDisposable
{
    private readonly Lock _gate = new();
    private nint _agile;

    /// <summary>
    /// What represents a peer in UI Automation. XAML makes it when UI Automation comes to the peer, and drops
    /// it with the last client that has it, unless it is held as here. Null while there is none.
    /// </summary>
    public static XamlFragment? Of(Microsoft.UI.Xaml.Automation.Peers.AutomationPeer peer)
    {
        Guid fragment = typeof(IRawElementProviderFragment).GUID;
        if (Marshal.QueryInterface(((WinRT.IWinRTObject)peer).NativeObject.ThisPtr, fragment, out nint wrapper) < 0) return null;
        try { return RoGetAgileReference(0, fragment, wrapper, out nint agile) < 0 ? null : new XamlFragment { _agile = agile }; }
        finally { Marshal.Release(wrapper); }
    }

    public nint Resolve()
    {
        lock (_gate)
        {
            if (_agile == 0) throw Uia.NotAvailable();
            Guid fragment = typeof(IRawElementProviderFragment).GUID;
            nint result;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[MemberFunction]<nint, Guid*, nint*, int>)(*(void***)_agile)[3])(_agile, &fragment, &result));
            return result;
        }
    }

    public nint GetRoot()
    {
        nint fragment = Resolve(), root;
        try
        {
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[MemberFunction]<nint, nint*, int>)(*(void***)fragment)[8])(fragment, &root));
            return root;
        }
        finally { Marshal.Release(fragment); }
    }

    /// <summary>The way to a peer that no client has come to yet: asked for as a child, XAML makes what represents it.</summary>
    public nint LastChild()
    {
        nint fragment = Resolve(), child;
        try
        {
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[MemberFunction]<nint, int, nint*, int>)(*(void***)fragment)[3])(fragment, UiaId.LastChild, &child));
            return child;
        }
        finally { Marshal.Release(fragment); }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_agile != 0) Marshal.Release(_agile);
            _agile = 0;
        }
    }

    [LibraryImport("ole32.dll")] private static partial int RoGetAgileReference(int options, in Guid iid, nint unknown, out nint reference);
}

/// <summary>
/// What a provider class offers to COM, for the wrappers that C#/WinRT makes. These also have the
/// IInspectable through which XAML passes a provider on, and the IMarshal that lets any thread use it.
/// </summary>
internal abstract class ExposedInterfaces(params Type[] interfaces) : WinRT.IWinRTExposedTypeDetails
{
    public unsafe ComWrappers.ComInterfaceEntry[] GetExposedInterfaces()
    {
        var entries = new ComWrappers.ComInterfaceEntry[interfaces.Length];
        for (int i = 0; i < entries.Length; i++)
        {
            var details = StrategyBasedComWrappers.DefaultIUnknownInterfaceDetailsStrategy.GetIUnknownDerivedDetails(interfaces[i].TypeHandle)!;
            entries[i] = new ComWrappers.ComInterfaceEntry { IID = details.Iid, Vtable = (nint)details.ManagedVirtualMethodTable };
        }
        return entries;
    }
}
