// Public contract for interactive forms. Coordinates follow the convention in Contracts.cs.
namespace PdfX.Core;

/// <summary>Whether a document's form can be filled in here, and if not, why.</summary>
public enum FormSupport
{
    /// <summary>The document has no form.</summary>
    None,
    Fillable,
    /// <summary>The answers belong into an XFA packet, which PDFium cannot write; other readers would ignore ours.</summary>
    Xfa,
    /// <summary>The document is signed, and writing it out again would break the signature.</summary>
    Signed,
    /// <summary>The document's permissions do not allow filling it in.</summary>
    Restricted,
}

public enum FormFieldKind { Text, CheckBox, RadioButton, ComboBox, ListBox }

/// <summary>
/// One field as it appears on a page. A field that appears in several places has one of these for
/// each, with the same <see cref="Name"/>. Push buttons and signatures are left out: there is nothing
/// to fill in.
/// </summary>
public sealed record FormField
{
    public required int PageIndex { get; init; }
    /// <summary>Position among the annotations of the page: together with the page, the field's identity.</summary>
    public required int Index { get; init; }
    public required FormFieldKind Kind { get; init; }
    public required PdfRect Bounds { get; init; }
    public string Name { get; init; } = "";
    /// <summary>What the author calls the field in front of readers, or null.</summary>
    public string? Label { get; init; }
    /// <summary>Text, or the chosen option of a combo box.</summary>
    public string Value { get; init; } = "";
    /// <summary>What a check box or radio button stands for when it is on.</summary>
    public string ExportValue { get; init; } = "";
    public bool IsChecked { get; init; }
    public bool IsReadOnly { get; init; }
    public bool IsMultiline { get; init; }
    public bool IsPassword { get; init; }
    /// <summary>A combo box that also takes text which is not among its options.</summary>
    public bool IsEditable { get; init; }
    public bool IsMultiSelect { get; init; }
    /// <summary>The form expects a script to check, format or calculate the value. Scripts are not run.</summary>
    public bool IsScripted { get; init; }
    /// <summary>In points; 0 when the text is sized to fit the field.</summary>
    public float FontSize { get; init; }
    public IReadOnlyList<string> Options { get; init; } = [];
    public IReadOnlyList<int> Selected { get; init; } = [];
    /// <summary>The first option in view of a list box that has more than fit.</summary>
    public int TopOption { get; init; }
}

/// <summary>Part of a page that looks different after a field was filled in.</summary>
public readonly record struct FormArea(int PageIndex, PdfRect Bounds);
