using System.Runtime.InteropServices;
using PdfX.Core.Interop;

namespace PdfX.Core.Engine;

/// <summary>
/// Something the reader entered. Exactly one of text and selection is set; neither means that a check
/// box or radio button was pressed.
/// </summary>
internal sealed record FormEntry(int PageIndex, int Index, string? Text = null, IReadOnlyList<int>? Selected = null);

// Reading and filling in form fields. PDFium has no function to set a value: a field is given the
// focus, changed as if by a reader, and loses the focus again, which is when PDFium stores the value
// and redraws the field. No field keeps the focus in between, so pages can come and go as usual.
internal sealed unsafe partial class NativeDocument
{
    /// <summary>PDFium hands our structure back to every callback, so the owner travels behind it.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct FormHost
    {
        public Pdfium.FPDF_FORMFILLINFO Info;
        public nint Owner;
    }

    // Form fields are drawn by PDFium's form module, not with the page. Zero without a form.
    private nint _form;
    private FormHost* _formHost;
    private FormSupport? _formSupport;
    // Pages PDFium asked for while filling in a field. Kept out of the page cache, where they could push
    // out the page being worked on.
    private readonly Dictionary<int, LoadedPage> _borrowed = [];
    private List<FormArea>? _changed; // collects what PDFium wants redrawn while a field is filled in

    private void InitializeForm()
    {
        if (Pdfium.FPDF_GetFormType(_handle) == Pdfium.FORMTYPE_NONE)
            return;
        _formHost = (FormHost*)NativeMemory.AllocZeroed((nuint)sizeof(FormHost));
        _formHost->Owner = GCHandle.ToIntPtr(GCHandle.Alloc(this));
        _formHost->Info.version = 1;
        _formHost->Info.FFI_Invalidate = (nint)(delegate* unmanaged<FormHost*, nint, double, double, double, double, void>)&OnInvalidate;
        _formHost->Info.FFI_GetPage = (nint)(delegate* unmanaged<FormHost*, nint, int, nint>)&OnGetPage;
        _form = Pdfium.FPDFDOC_InitFormFillEnvironment(_handle, &_formHost->Info);
    }

    /// <summary>After the pages, before the document.</summary>
    private void CloseForm()
    {
        if (_form != 0)
            Pdfium.FPDFDOC_ExitFormFillEnvironment(_form);
        _form = 0;
    }

    /// <summary>After the document, which may still use the callbacks while it closes.</summary>
    private void FreeFormHost()
    {
        if (_formHost == null)
            return;
        GCHandle.FromIntPtr(_formHost->Owner).Free();
        NativeMemory.Free(_formHost);
        _formHost = null;
    }

    [UnmanagedCallersOnly]
    private static void OnInvalidate(FormHost* host, nint page, double left, double top, double right, double bottom)
    {
        try
        {
            var self = (NativeDocument)GCHandle.FromIntPtr(host->Owner).Target!;
            if (self._changed is { } changed && self.FindLoaded(page) is var (index, loaded))
            {
                var area = loaded.Geometry.ToTopLeft(left, top, right, bottom);
                changed.Add(new FormArea(index, new PdfRect(area.X - 1, area.Y - 1, area.Width + 2, area.Height + 2)));
            }
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); } // must never unwind into native code
    }

    [UnmanagedCallersOnly]
    private static nint OnGetPage(FormHost* host, nint document, int index)
    {
        try
        {
            return ((NativeDocument)GCHandle.FromIntPtr(host->Owner).Target!).Borrow(index);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return 0;
        }
    }

    private (int Index, LoadedPage Page)? FindLoaded(nint handle)
    {
        foreach (var (index, page) in _borrowed)
            if (page.Handle == handle) return (index, page);
        foreach (var (index, page) in _pages.Snapshot())
            if (page.Handle == handle) return (index, page);
        return null;
    }

    private nint Borrow(int index)
    {
        if ((uint)index >= (uint)PageCount)
            return 0;
        if (_borrowed.TryGetValue(index, out var page) || _pages.TryGet(index, out page))
            return page.Handle;
        // Outside of an entry nobody would give the page back.
        if (_changed is null || _leftOut.Contains(index))
            return 0;
        int failed = _file.FailedReads;
        try { page = LoadPage(index); }
        finally
        {
            if (_file.FailedReads != failed) _leftOut.Add(index);
        }
        _lent.Add(index);
        return (_borrowed[index] = page).Handle;
    }

    private readonly HashSet<int> _leftOut = [], _lent = [];

    /// <summary>Pages that show a field that was filled in, whether or not they could be read.</summary>
    public IReadOnlyCollection<int> Lent => _lent;

    /// <summary>Pages that show a field that was filled in but could not be read at the time.</summary>
    public IReadOnlyCollection<int> LeftOut => _leftOut;

    /// <summary>Fills in without these pages. Asking for one of them is an error from now on, as it lacks an entry.</summary>
    public void LeaveOut(IEnumerable<int> pages) => _leftOut.UnionWith(pages);

    public FormSupport FormSupport => _formSupport ??= ReadFormSupport();

    private FormSupport ReadFormSupport()
    {
        int type = Pdfium.FPDF_GetFormType(_handle);
        if (type == Pdfium.FORMTYPE_NONE || _form == 0)
            return FormSupport.None;
        if (type != Pdfium.FORMTYPE_ACRO_FORM)
            return FormSupport.Xfa;
        // An empty signature field is only an invitation to sign.
        for (int i = 0, count = Pdfium.FPDF_GetSignatureCount(_handle); i < count; i++)
            if (Pdfium.FPDF_GetSignatureObject(_handle, i) is not 0 and var signature && Pdfium.FPDFSignatureObj_GetContents(signature, null, 0) > 0)
                return FormSupport.Signed;
        // The bits PDFium itself looks at: change the document, annotate it, fill in fields.
        const uint Fill = 1 << 3 | 1 << 5 | 1 << 8;
        return (Pdfium.FPDF_GetDocPermissions(_handle) & Fill) != 0 ? FormSupport.Fillable : FormSupport.Restricted;
    }

    /// <summary>The fields of a page a reader could fill in, in the order Tab visits them.</summary>
    public IReadOnlyList<FormField> ReadFormFields(int pageIndex)
    {
        if (_form == 0)
            return [];
        LoadedPage page = GetPage(pageIndex);
        var fields = new List<FormField>();
        for (int i = 0, count = Pdfium.FPDFPage_GetAnnotCount(page.Handle); i < count; i++)
        {
            nint annot = Pdfium.FPDFPage_GetAnnot(page.Handle, i);
            if (annot == 0)
                continue;
            try
            {
                if (ReadFormField(pageIndex, page, i, annot) is { } field)
                    fields.Add(field);
            }
            finally { Pdfium.FPDFPage_CloseAnnot(annot); }
        }
        if (fields.Count < 2 || FormSupport != FormSupport.Fillable)
            return fields;
        return InTabOrder(fields, WalkFields(page, fields.Count));
    }

    /// <summary>
    /// The order is that of the file unless the page asks for rows or columns (/Tabs). No function tells
    /// which, only the way PDFium itself goes. It enters a row at the wrong end, though, so its way is
    /// used to recognise the kind of order and not as the order.
    /// </summary>
    private static List<FormField> InTabOrder(List<FormField> fields, Dictionary<int, int> walked)
    {
        var visited = fields.Where(f => walked.ContainsKey(f.Index)).ToList();
        if (Detours(visited) == 0)
            return fields;
        var rows = ByLine(visited, f => (f.Bounds.Y, f.Bounds.Bottom), f => f.Bounds.X);
        var columns = ByLine(visited, f => (f.Bounds.X, f.Bounds.Right), f => f.Bounds.Y);
        return [.. Detours(columns) < Detours(rows) ? columns : rows, .. fields.Except(visited)];

        // Pairs of fields that PDFium visits the other way round.
        int Detours(List<FormField> order)
        {
            int count = 0;
            for (int i = 0; i < order.Count; i++)
                for (int k = i + 1; k < order.Count; k++)
                    count += walked[order[i].Index] > walked[order[k].Index] ? 1 : 0;
            return count;
        }

        static List<FormField> ByLine(List<FormField> fields, Func<FormField, (float From, float To)> across, Func<FormField, float> along)
        {
            var result = new List<FormField>();
            var line = new List<FormField>();
            foreach (var field in fields.OrderBy(f => across(f).From))
            {
                // On the same line while its middle is beside the first field there.
                if (line.Count > 0 && (across(field).From + across(field).To) / 2 > across(line[0]).To)
                {
                    result.AddRange(line.OrderBy(along));
                    line.Clear();
                }
                line.Add(field);
            }
            result.AddRange(line.OrderBy(along));
            return result;
        }
    }

    private FormField? ReadFormField(int pageIndex, LoadedPage page, int index, nint annot)
    {
        const int Unseen = Pdfium.FPDF_ANNOT_FLAG_INVISIBLE | Pdfium.FPDF_ANNOT_FLAG_HIDDEN | Pdfium.FPDF_ANNOT_FLAG_NOVIEW;
        if (Pdfium.FPDFAnnot_GetSubtype(annot) != Pdfium.FPDF_ANNOT_WIDGET)
            return null;
        FormFieldKind? kind = Pdfium.FPDFAnnot_GetFormFieldType(_form, annot) switch
        {
            Pdfium.FPDF_FORMFIELD_TEXTFIELD => FormFieldKind.Text,
            Pdfium.FPDF_FORMFIELD_CHECKBOX => FormFieldKind.CheckBox,
            Pdfium.FPDF_FORMFIELD_RADIOBUTTON => FormFieldKind.RadioButton,
            Pdfium.FPDF_FORMFIELD_COMBOBOX => FormFieldKind.ComboBox,
            Pdfium.FPDF_FORMFIELD_LISTBOX => FormFieldKind.ListBox,
            _ => null,
        };
        int annotFlags = Pdfium.FPDFAnnot_GetFlags(annot);
        Pdfium.FS_RECTF rect;
        if (kind is not { } known || (annotFlags & Unseen) != 0 || Pdfium.FPDFAnnot_GetRect(annot, &rect) == 0)
            return null;
        var bounds = page.Geometry.ToTopLeft(rect.left, rect.top, rect.right, rect.bottom);
        if (bounds.IsEmpty)
            return null;

        int flags = Pdfium.FPDFAnnot_GetFormFieldFlags(_form, annot);
        bool scripted = false;
        for (int trigger = Pdfium.FPDF_ANNOT_AACTION_KEY_STROKE; trigger <= Pdfium.FPDF_ANNOT_AACTION_CALCULATE; trigger++)
            scripted |= Pdfium.FPDFAnnot_GetFormAdditionalActionJavaScript(_form, annot, trigger, null, 0) > 2;
        bool choice = known is FormFieldKind.ComboBox or FormFieldKind.ListBox, text = known == FormFieldKind.Text;
        var options = new List<string>();
        var selected = new List<int>();
        for (int i = 0, count = choice ? Pdfium.FPDFAnnot_GetOptionCount(_form, annot) : 0; i < count; i++)
        {
            int option = i;
            options.Add(ReadString((buffer, size) => Pdfium.FPDFAnnot_GetOptionLabel(_form, annot, option, (void*)buffer, size)));
            if (Pdfium.FPDFAnnot_IsOptionSelected(_form, annot, i) != 0)
                selected.Add(i);
        }
        float fontSize = 0;
        if (text || choice)
            Pdfium.FPDFAnnot_GetFontSize(_form, annot, &fontSize);
        float top = 0;
        if (known == FormFieldKind.ListBox)
            Pdfium.FPDFAnnot_GetNumberValue(annot, "TI", &top);
        string label = ReadString((buffer, size) => Pdfium.FPDFAnnot_GetFormFieldAlternateName(_form, annot, (void*)buffer, size)).Trim();
        return new FormField
        {
            PageIndex = pageIndex,
            Index = index,
            Kind = known,
            Bounds = bounds,
            Name = ReadString((buffer, size) => Pdfium.FPDFAnnot_GetFormFieldName(_form, annot, (void*)buffer, size)),
            Label = label.Length > 0 ? label : null,
            Value = ReadString((buffer, size) => Pdfium.FPDFAnnot_GetFormFieldValue(_form, annot, (void*)buffer, size)),
            ExportValue = known is FormFieldKind.CheckBox or FormFieldKind.RadioButton
                ? ReadString((buffer, size) => Pdfium.FPDFAnnot_GetFormFieldExportValue(_form, annot, (void*)buffer, size)) : "",
            IsChecked = Pdfium.FPDFAnnot_IsChecked(_form, annot) != 0,
            // Choosing a file to send along is not something a saved copy could do.
            IsReadOnly = (flags & Pdfium.FPDF_FORMFLAG_READONLY) != 0 || (annotFlags & Pdfium.FPDF_ANNOT_FLAG_READONLY) != 0
                || text && (flags & Pdfium.FPDF_FORMFLAG_TEXT_FILESELECT) != 0,
            IsMultiline = text && (flags & Pdfium.FPDF_FORMFLAG_TEXT_MULTILINE) != 0,
            IsPassword = text && (flags & Pdfium.FPDF_FORMFLAG_TEXT_PASSWORD) != 0,
            IsEditable = known == FormFieldKind.ComboBox && (flags & Pdfium.FPDF_FORMFLAG_CHOICE_EDIT) != 0,
            IsMultiSelect = known == FormFieldKind.ListBox && (flags & Pdfium.FPDF_FORMFLAG_CHOICE_MULTI_SELECT) != 0,
            IsScripted = scripted,
            FontSize = fontSize,
            Options = options,
            Selected = selected,
            TopOption = Math.Clamp((int)top, 0, Math.Max(0, options.Count - 1)),
        };
    }

    private delegate uint StringReader(nint buffer, uint size);

    /// <summary>The usual two calls for UTF-16 text: how long it is, then the text.</summary>
    private static string ReadString(StringReader read)
    {
        uint bytes = read(0, 0);
        if (bytes <= 2)
            return "";
        var buffer = new byte[bytes];
        fixed (byte* p = buffer)
            read((nint)p, bytes);
        return DecodeUtf16(buffer);
    }

    /// <summary>Annotation index → when PDFium gets there by pressing Tab again and again.</summary>
    private Dictionary<int, int> WalkFields(LoadedPage page, int most)
    {
        var order = new Dictionary<int, int>();
        Pdfium.FORM_ForceToKillFocus(_form);
        // Push buttons and signatures have a turn as well, hence some room.
        for (int step = 0; step < most * 2 + 16; step++)
        {
            int pageIndex;
            nint annot;
            if (Pdfium.FORM_OnKeyDown(_form, page.Handle, Pdfium.FWL_VKEY_Tab, 0) == 0 && step > 0
                || Pdfium.FORM_GetFocusedAnnot(_form, &pageIndex, &annot) == 0 || annot == 0)
                break;
            int index = Pdfium.FPDFPage_GetAnnotIndex(page.Handle, annot);
            Pdfium.FPDFPage_CloseAnnot(annot);
            if (!order.TryAdd(index, order.Count))
                break; // back at the start
        }
        Pdfium.FORM_ForceToKillFocus(_form);
        return order;
    }

    /// <summary>
    /// Fills in a field and returns what has to be drawn again: nothing when the field already had the
    /// value or did not take it. Other pages that show the field may be out of reach: then the value is in
    /// the document, but this instance is spoilt, and the pages are among those <see cref="LeftOut"/>.
    /// </summary>
    public IReadOnlyList<FormArea> Fill(FormEntry entry)
    {
        if (FormSupport != FormSupport.Fillable)
            return [];
        LoadedPage page = GetPage(entry.PageIndex);
        nint annot = Pdfium.FPDFPage_GetAnnot(page.Handle, entry.Index);
        if (annot == 0)
            return [];
        int failed = _file.FailedReads;
        _changed = [];
        try
        {
            if (ReadFormField(entry.PageIndex, page, entry.Index, annot) is not { IsReadOnly: false } before
                || Pdfium.FORM_SetFocusedAnnot(_form, annot) == 0)
                return [];
            if (entry.Text is { } text)
            {
                Pdfium.FORM_SelectAllText(_form, page.Handle);
                Pdfium.FORM_ReplaceSelection(_form, page.Handle, text);
            }
            else if (entry.Selected is { } selected)
                Select(page, before, selected);
            else
                Pdfium.FORM_OnChar(_form, page.Handle, ' ', 0);
            Pdfium.FORM_ForceToKillFocus(_form); // stores the value

            var after = ReadFormField(entry.PageIndex, page, entry.Index, annot);
            return after is not null && after.Value == before.Value && after.IsChecked == before.IsChecked && after.Selected.SequenceEqual(before.Selected)
                ? [] : _changed;
        }
        finally
        {
            _changed = null;
            Pdfium.FPDFPage_CloseAnnot(annot);
            foreach (var borrowed in _borrowed.Values)
                borrowed.Close();
            _borrowed.Clear();
            IsSpoilt |= _file.FailedReads != failed;
        }
    }

    /// <summary>
    /// Most characters a text field takes, or 0 for no limit. Fields that inherit the limit do not show
    /// it through any function, so those are asked to take a long text, which is then taken back.
    /// </summary>
    public int ReadMaxLength(int pageIndex, int index)
    {
        const int Long = 1000;
        if (FormSupport != FormSupport.Fillable)
            return 0;
        LoadedPage page = GetPage(pageIndex);
        nint annot = Pdfium.FPDFPage_GetAnnot(page.Handle, index);
        if (annot == 0)
            return 0;
        try
        {
            float own;
            if (Pdfium.FPDFAnnot_GetNumberValue(annot, "MaxLen", &own) != 0)
                return Math.Max(0, (int)own);
            if (ReadFormField(pageIndex, page, index, annot) is not { Kind: FormFieldKind.Text, IsReadOnly: false } field
                || Pdfium.FORM_SetFocusedAnnot(_form, annot) == 0)
                return 0;
            Pdfium.FORM_SelectAllText(_form, page.Handle);
            Pdfium.FORM_ReplaceSelection(_form, page.Handle, new string('i', Long));
            int taken = (int)Pdfium.FORM_GetFocusedText(_form, page.Handle, null, 0) / sizeof(char) - 1;
            Pdfium.FORM_SelectAllText(_form, page.Handle);
            Pdfium.FORM_ReplaceSelection(_form, page.Handle, field.Value);
            Pdfium.FORM_ForceToKillFocus(_form);
            return taken is > 0 and < Long ? taken : 0;
        }
        finally { Pdfium.FPDFPage_CloseAnnot(annot); }
    }

    private void Select(LoadedPage page, FormField field, IReadOnlyList<int> selected)
    {
        if (field.IsMultiSelect)
        {
            for (int i = 0; i < field.Options.Count; i++)
                Pdfium.FORM_SetIndexSelected(_form, page.Handle, i, selected.Contains(i) ? 1 : 0);
        }
        else if (selected.Count > 0)
            Pdfium.FORM_SetIndexSelected(_form, page.Handle, selected[0], 1);
        else if (field is { Kind: FormFieldKind.ListBox, Selected: [var chosen, ..] })
            Pdfium.FORM_SetIndexSelected(_form, page.Handle, chosen, 0);
    }
}
