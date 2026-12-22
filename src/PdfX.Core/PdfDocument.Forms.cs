using PdfX.Core.Engine;

namespace PdfX.Core;

// Filling in the form. What the reader enters goes into the open instance, where it is drawn like the
// rest of the page, and into a list. Saving and printing work on a private second instance, which gets
// the same entries in the same order. The file itself is never written.
public sealed partial class PdfDocument
{
    private const int FieldCacheSize = 128;

    private readonly LruCache<int, IReadOnlyList<FormField>> _fields = new(FieldCacheSize);
    private readonly List<FormEntry> _entries = []; // PDFium thread only
    private volatile int _entered;
    private volatile int _saved; // value of _entered that the last saved copy has

    /// <summary>
    /// A field was filled in and these parts of the pages look different. Raised where the entry was
    /// made, so on the UI thread for entries made there.
    /// </summary>
    public event Action<IReadOnlyList<FormArea>>? FormChanged;

    /// <summary>True when something was filled in that no saved copy has.</summary>
    public bool HasUnsavedEntries => _entered != _saved;

    /// <summary>How many entries this instance has taken so far, saved or not.</summary>
    public int EntryCount => _entered;

    /// <summary>True when this instance shows something that is not in the file.</summary>
    public bool IsFilledIn => _entered > 0;

    public Task<FormSupport> GetFormSupportAsync(CancellationToken ct = default) =>
        RunAsync(native => native.FormSupport, MetadataPriority, ct);

    /// <summary>The fields of a page a reader could fill in, in the order Tab visits them. Cached until one of them changes.</summary>
    public Task<IReadOnlyList<FormField>> GetFormFieldsAsync(int pageIndex, CancellationToken ct = default)
    {
        ValidatePage(pageIndex);
        if (ct.IsCancellationRequested)
            return Task.FromCanceled<IReadOnlyList<FormField>>(ct);
        if (_fields.TryGet(pageIndex, out var cached))
            return Task.FromResult(cached);
        return RunAsync(native =>
        {
            if (!_fields.TryGet(pageIndex, out var fields))
            {
                fields = native.ReadFormFields(pageIndex);
                _fields.Add(pageIndex, fields);
            }
            return fields;
        }, MetadataPriority, ct);
    }

    /// <summary>Most characters a text field takes, or 0 for no limit.</summary>
    public Task<int> GetMaxLengthAsync(FormField field, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(field);
        return RunAsync(native => native.ReadMaxLength(field.PageIndex, field.Index), PdfiumThread.ControlPriority, ct);
    }

    /// <summary>
    /// Sets the text of a text field or an editable combo box. True when the field changed; false when it
    /// had this text already or does not take it.
    /// </summary>
    public Task<bool> SetFieldTextAsync(FormField field, string text)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(text);
        return EnterAsync(new FormEntry(field.PageIndex, field.Index, Text: text));
    }

    /// <summary>Chooses options of a combo or list box, by index, in place of those chosen now.</summary>
    public Task<bool> SetFieldSelectionAsync(FormField field, IReadOnlyList<int> selected)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(selected);
        return EnterAsync(new FormEntry(field.PageIndex, field.Index, Selected: [.. selected]));
    }

    /// <summary>Presses a check box, which turns it on or off, or a radio button, which turns it on.</summary>
    public Task<bool> PressFieldAsync(FormField field)
    {
        ArgumentNullException.ThrowIfNull(field);
        return EnterAsync(new FormEntry(field.PageIndex, field.Index));
    }

    private async Task<bool> EnterAsync(FormEntry entry)
    {
        ValidatePage(entry.PageIndex);
        // Ahead of everything else, so that tiles asked for from now on already show the entry.
        var changed = await RunAsync(native =>
        {
            var areas = native.Fill(entry);
            if (areas.Count > 0)
            {
                // Text and selections say all there is to say about a field; presses build on each other.
                if (entry.Text is not null || entry.Selected is not null)
                    _entries.RemoveAll(e => e.PageIndex == entry.PageIndex && e.Index == entry.Index);
                _entries.Add(entry);
                _entered++;
                _fields.Clear();
            }
            return areas;
        }, PdfiumThread.ControlPriority, CancellationToken.None);
        if (changed.Count > 0)
            FormChanged?.Invoke(changed);
        return changed.Count > 0;
    }

    /// <summary>Carries what was filled in over to a private instance. PDFium thread only.</summary>
    private void FillIn(NativeDocument other)
    {
        foreach (var entry in _entries)
            other.Fill(entry);
    }
}
