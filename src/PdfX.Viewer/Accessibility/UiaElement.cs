namespace PdfX.Viewer.Accessibility;

/// <summary>
/// An element that UI Automation reads on its own threads. Whatever it answers has to be safe there; what
/// only the UI thread knows is asked for with <see cref="PdfViewport.OnUi{T}"/>.
/// </summary>
internal abstract class UiaElement : IRawElementProviderSimple, IRawElementProviderFragment
{
    protected abstract nint Pattern(int id);
    protected abstract UiaVariant Property(int id);
    protected abstract nint Neighbour(int direction);
    protected abstract int[] RuntimeId { get; }
    protected abstract UiaRect Bounds { get; }
    protected abstract nint Root { get; }
    protected virtual void Focus() { }

    int IRawElementProviderSimple.GetProviderOptions() => UiaId.ServerSideProvider;
    nint IRawElementProviderSimple.GetPatternProvider(int patternId) => Pattern(patternId);
    UiaVariant IRawElementProviderSimple.GetPropertyValue(int propertyId) => Property(propertyId);
    nint IRawElementProviderSimple.GetHostRawElementProvider() => 0;

    nint IRawElementProviderFragment.Navigate(int direction) => Neighbour(direction);
    nint IRawElementProviderFragment.GetRuntimeId() => Uia.Array(RuntimeId);
    UiaRect IRawElementProviderFragment.GetBoundingRectangle() => Bounds;
    nint IRawElementProviderFragment.GetEmbeddedFragmentRoots() => 0;
    void IRawElementProviderFragment.SetFocus() => Focus();
    nint IRawElementProviderFragment.GetFragmentRoot() => Root;
}
