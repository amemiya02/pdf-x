using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Graphics.Canvas;
using PdfX.Core;
using Windows.Foundation;
using Windows.System;
using Windows.UI;

namespace PdfX.Viewer;

/// <summary>Something the reader should know about the form in front of them.</summary>
public enum FormNotice { XfaCannotBeFilledIn, SignedCannotBeFilledIn, RestrictedCannotBeFilledIn, ScriptsAreNotRun }

// Filling in forms. The page shows the fields as the document draws them; only the one the reader is on
// is a control (see FormEditor), lying on the page inside the ScrollViewer. What is entered goes to the
// document when the field is left, and choices at once. The document then tells every viewport showing it
// which parts of the pages to draw again.
public sealed partial class PdfViewport
{
    private readonly FormLayer _formLayer; // see PdfViewport.Accessibility.cs
    private FormSupport _formSupport;
    private FormEditor? _editor;
    private bool _editorHasFocus;               // it has had it, so losing it means something
    private readonly List<FormEditor> _leaving = []; // cover their field until the page shows the entry
    private Task _entering = Task.CompletedTask;
    private Task _moving = Task.CompletedTask;  // the steps to other fields, one after the other
    private Step? _ahead;                       // the last of them, until it has arrived
    private bool _spaceTaken;
    private int _hurries;                       // counts what has a long search for the next field give up
    private (Step Step, bool Clicked, int Limit)? _starting; // for the editor that does not have the keyboard yet
    private bool _scriptsNoticed;
    private FormField? _pressField;
    private FormField? _lastField;              // the one the reader was on last, where Tab goes on from
    // What has been filled in so far. A tile asked for before an entry may arrive after it.
    private readonly List<IReadOnlyList<FormArea>> _entries = [];

    /// <summary>The reader is on a form field, or on the way to one: keys belong to it.</summary>
    public bool IsFillingIn => _editor is not null || _ahead is not null;

    /// <summary>Something was entered that the document does not have yet, or may have been. See <see cref="CommitFormEntryAsync"/>.</summary>
    public bool HasPendingFormEntry => _editor is { IsChanged: true } || _ahead is not null || !_entering.IsCompleted;

    /// <summary>Raised when the reader tries to fill in a form that cannot be, or one that expects more than is done here.</summary>
    public event TypedEventHandler<PdfViewport, FormNotice>? FormNoticeRaised;

    /// <summary>Hands what is being typed to the document, without leaving the field.</summary>
    public async Task CommitFormEntryAsync()
    {
        _hurries++;
        for (Task? done = null; done != _moving;) await (done = _moving);
        await EnterChangesAsync();
    }

    private async Task EnterChangesAsync()
    {
        if (_doc is { } doc && _editor is { IsChanged: true } editor) Enter(editor, doc);
        await _entering;
    }

    private void HookForms()
    {
        _formLayer.PreviewKeyDown += OnFormPreviewKeyDown;
        // Keys the field has no use for must not scroll the document behind it, except from a check box.
        _formLayer.KeyDown += (_, e) =>
        {
            if (_ahead is not null) return; // the character that follows is wanted, and a key that is handled has none
            if (IsDown(VirtualKey.Control) || IsDown(VirtualKey.Menu)) return;
            if (_editor is ButtonEditor && e.Key is VirtualKey.PageUp or VirtualKey.PageDown) HandleKey(e.Key, ctrl: false, IsDown(VirtualKey.Shift), alt: false);
            e.Handled = true;
        };
        // Also those that a drop-down list, say, has made something of.
        AddHandler(CharacterReceivedEvent, new TypedEventHandler<UIElement, CharacterReceivedRoutedEventArgs>((_, e) =>
        {
            if (!_closed && TakeCharacter(e.Character)) e.Handled = true;
        }), handledEventsToo: true);
        _formLayer.BringIntoViewRequested += (_, e) => e.Handled = true; // RevealField does that
    }

    // ───────────────────────────── the document ─────────────────────────────

    private void AttachForm(PdfDocument doc)
    {
        doc.FormChanged += OnFormChanged;
        _ = LoadSupportAsync(doc, _gen);
    }

    private bool _supportOutOfReach;

    private async Task LoadSupportAsync(PdfDocument doc, int gen)
    {
        FormSupport support;
        try { support = await doc.GetFormSupportAsync(); }
        catch (Exception ex)
        {
            if (_closed || gen != _gen || !IsOutOfReach(ex)) return;
            _supportOutOfReach = true;
            AskAgainLater();
            return;
        }
        if (_closed || gen != _gen) return;
        _formSupport = support;
        if (support != FormSupport.None) _canvas.Invalidate();
    }

    private void DetachForm(PdfDocument doc)
    {
        CloseEditor();
        ClearLeaving();
        doc.FormChanged -= OnFormChanged;
        _formSupport = FormSupport.None;
        _supportOutOfReach = false;
        _scriptsNoticed = false;
        _pressField = _lastField = null;
        _ahead = null;
        _entries.Clear();
    }

    private void EnsureFields(int page, PageInfo info)
    {
        if (info.FieldsRequested || _doc is not { } doc) return;
        info.FieldsRequested = true;
        _ = LoadFieldsAsync(doc, page, info, _gen);
    }

    private async Task LoadFieldsAsync(PdfDocument doc, int page, PageInfo info, int gen)
    {
        IReadOnlyList<FormField> fields;
        try { fields = await doc.GetFormFieldsAsync(page); }
        catch (Exception ex)
        {
            if (_closed || gen != _gen || !IsOutOfReach(ex)) return;
            info.FieldsRequested = false;
            AskAgainLater(info);
            return;
        }
        if (_closed || gen != _gen) return;
        bool first = info.Fields is null && fields.Count > 0;
        info.Fields = fields;
        if (first) InvalidatePage(page);
        if (_editor is { } editor && editor.Field.PageIndex == page && _entering.IsCompleted
            && fields.FirstOrDefault(f => f.Index == editor.Field.Index) is { } field)
            editor.Refresh(field);
    }

    private void OnFormChanged(IReadOnlyList<FormArea> areas)
    {
        if (_closed || _doc is not { } doc) return;
        _entries.Add(areas);
        TileCache.MarkStale(doc, areas);
        // Being drawn as they were before: ask again.
        foreach (var key in _pending.Keys.Where(k => TileCache.Touches(k, areas)).ToList())
            if (_pending.Remove(key, out var cts)) cts.Cancel();
        foreach (int page in areas.Select(a => a.PageIndex).Distinct())
            if (_pages.TryGetValue(page, out var info) && info.FieldsRequested) _ = LoadFieldsAsync(doc, page, info, _gen);
        UpdateTiles();
    }

    /// <summary>The tile was asked for before an entry that shows on it.</summary>
    private bool IsOutdated(in TileKey key, int entriesThen)
    {
        for (int i = entriesThen; i < _entries.Count; i++)
            if (TileCache.Touches(key, _entries[i])) return true;
        return false;
    }

    // ───────────────────────────── on the page ─────────────────────────────

    private void DrawFormFields(CanvasDrawingSession ds, int page)
    {
        if (_formSupport != FormSupport.Fillable || _presenting || _isCompact || !_pages.TryGetValue(page, out var info) || info.Fields is null) return;
        var tint = _painter.Appearance == PageAppearance.Night ? Color.FromArgb(48, 0x6C, 0xA0, 0xFF) : Color.FromArgb(28, 0x1A, 0x66, 0xFF);
        foreach (var field in info.Fields)
            if (!field.IsReadOnly) ds.FillRectangle(PageRectToContent(page, field.Bounds), tint);
    }

    private FormField? HitField(Point content)
    {
        if (_presenting || _isCompact || _formSupport == FormSupport.None || HitPage(content, clampToPage: false) is not { } hit
            || !_pages.TryGetValue(hit.Page, out var info) || info.Fields is not { } fields) return null;
        FormField? found = null;
        foreach (var field in fields) // the last one lies on top
            if (!field.IsReadOnly && field.Bounds.Contains(hit.Point) && (found is null || field.Index > found.Index)) found = field;
        return found;
    }

    /// <summary>A press on a field: the click it may become is dealt with on release.</summary>
    private bool BeginFieldPress(Point content, PointerRoutedEventArgs e)
    {
        if ((_pressField = HitField(content)) is null) return false;
        ClearSelection();
        Capture(e.Pointer);
        e.Handled = true;
        return true;
    }

    private bool EndFieldPress(PointerRoutedEventArgs e)
    {
        if (_pressField is not { } field) return false;
        _pressField = null;
        ReleaseCapture();
        e.Handled = true;
        var content = e.GetCurrentPoint(_canvas).Position;
        if (HitField(content) is { } over && IsSame(over, field)) ClickField(field, content);
        return true;
    }

    private static InputSystemCursorShape CursorFor(FormField field)
        => field.Kind == FormFieldKind.Text ? InputSystemCursorShape.IBeam : InputSystemCursorShape.Hand;

    private static bool IsSame(FormField a, FormField b) => a.PageIndex == b.PageIndex && a.Index == b.Index;

    internal void ClickField(FormField field, Point content, bool ctrl = false)
    {
        if (_formSupport != FormSupport.Fillable)
        {
            FormNoticeRaised?.Invoke(this, _formSupport switch
            {
                FormSupport.Xfa => FormNotice.XfaCannotBeFilledIn,
                FormSupport.Signed => FormNotice.SignedCannotBeFilledIn,
                _ => FormNotice.RestrictedCannotBeFilledIn,
            });
            return;
        }
        _hurries++;
        var click = new FieldClick(content, ctrl || IsDown(VirtualKey.Control));
        Queue(step => OpenFieldAsync(step, field, click, press: true));
    }

    // ───────────────────────────── on the way to a field ─────────────────────────────

    /// <summary>
    /// A click on a field, or a key that leads to another one. It takes a moment until the field is ready,
    /// and the reader does not wait for it: what they do next is done after it, and what they type in
    /// between is typed there.
    /// </summary>
    private sealed class Step(int gen, int hurries)
    {
        /// <summary>The document it was made in.</summary>
        public readonly int Gen = gen;
        public readonly int Hurries = hurries;
        public string Typed = "";
        public bool HasArrived;
    }

    private bool IsCurrent(Step step) => !_closed && step.Gen == _gen && _doc is not null;

    private void Queue(Func<Step, Task> take)
    {
        if (_doc is not { } doc) return;
        GatherTyping();
        if (_editor is { } editor) EnterAndHold(editor, doc);
        var step = _ahead = new Step(_gen, _hurries);
        _moving = TakeAsync(_moving);

        async Task TakeAsync(Task before)
        {
            await before;
            // Nothing may end the queue: saving and closing wait for it.
            try
            {
                try { if (IsCurrent(step)) await take(step); }
                finally { if (!step.HasArrived) Arrive(step); } // it led nowhere: the reader stays where they are
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            finally { if (ReferenceEquals(_ahead, step)) _ahead = null; }
        }
    }

    /// <summary>What the controls that are being left have caught since the last step belongs to the field that leads to.</summary>
    private void GatherTyping()
    {
        if (_ahead is not { } step) return;
        foreach (var left in _leaving) step.Typed += left.TakeTyping();
        if (_editor is { } editor) step.Typed += editor.TakeTyping();
    }

    /// <summary>The field is ready: from now on it has the keyboard itself, unless the reader is on the way to the next one already.</summary>
    private void Arrive(Step step)
    {
        if (!IsCurrent(step)) return;
        GatherTyping();
        step.HasArrived = true;
        bool stays = ReferenceEquals(_ahead, step);
        if (stays) _ahead = null;
        if (_editor is not { } editor || _doc is not { } doc) return;
        editor.Release();
        if (step.Typed.Length > 0) editor.Type(step.Typed);
        if (!stays) EnterAndHold(editor, doc);
    }

    /// <summary>Text fields catch what is typed while they are being left, an IME's words too. For anything else that is done here.</summary>
    private bool IsTypingCaught => _editor is { CatchesTyping: true } editor && HoldsFocus(editor) || _leaving.Exists(left => left.CatchesTyping && HoldsFocus(left));

    /// <summary>Keeps a character for the field the reader is on the way to.</summary>
    internal bool TakeCharacter(char c)
    {
        if (_ahead is not { } step || char.IsControl(c) || IsTypingCaught) return false;
        if (c == ' ' && _spaceTaken) { _spaceTaken = false; return true; }
        GatherTyping();
        step.Typed += c;
        return true;
    }

    /// <summary>The same for Space as a key, which a check box takes for itself. Its character may still follow.</summary>
    private bool TakeSpace()
    {
        _spaceTaken = false;
        return _spaceTaken = TakeCharacter(' ');
    }

    /// <summary>The focus has gone to something else in the window, such as the search box or a dialog.</summary>
    private bool IsFocusElsewhere
        => XamlRoot is { } root && FocusManager.GetFocusedElement(root) is { } focused && !IsWithin(focused, this)
            && _editor is not { HasOpenList: true } && !_leaving.Exists(left => left.HasOpenList); // a list is not in the page either

    // ───────────────────────────── the field being filled in ─────────────────────────────

    /// <summary>
    /// Puts the reader on a field. <paramref name="click"/> is where it was clicked, or null when it was
    /// reached by key; <paramref name="press"/> works a check box or radio button right away.
    /// </summary>
    private async Task OpenFieldAsync(Step step, FormField field, FieldClick? click, bool press)
    {
        if (_doc is not { } doc) return;
        if (_editor is { } before && !IsSame(before.Field, field)) EnterAndHold(before, doc);
        await EnterChangesAsync(); // may be to this very field, elsewhere on the pages
        int limit = 0;
        var now = (await doc.GetFormFieldsAsync(field.PageIndex)).FirstOrDefault(f => IsSame(f, field));
        if (now is { Kind: FormFieldKind.Text }) limit = await doc.GetMaxLengthAsync(now);
        if (now is null || !IsCurrent(step)) return;
        if (!_loaded || _presenting)
        {
            GatherTyping();
            EnterUnseen(step, doc, now, limit, click is not null, press);
            return;
        }

        if (_editor is { } open && IsSame(open.Field, now))
        {
            GatherTyping();
            open.Release();
            open.Refresh(now);
        }
        else
        {
            var editor = FormEditor.Create(now, limit);
            editor.Chosen += () => { if (ReferenceEquals(_editor, editor) && _doc is { } d && editor.IsChanged) Enter(editor, d); };
            editor.KeyInList += key => ReferenceEquals(_editor, editor) && HandleFormKey(key, IsDown(VirtualKey.Control), IsDown(VirtualKey.Shift), IsDown(VirtualKey.Menu));
            CloseEditor();
            _editor = editor;
            _editorHasFocus = false;
            _starting = (step, click is not null, limit);
            PlaceEditor();
            ColourEditor(editor);
            editor.Input.Loaded += (_, _) => _ = StartEditorAsync(editor, step, click); // before that it has no text layout to find a character in
            _formLayer.Children.Add(editor.Frame);
        }
        if (press && _editor is ButtonEditor button) button.Press();
        if (click is null) RevealField(now);
        if (now.IsScripted && !_scriptsNoticed)
        {
            _scriptsNoticed = true;
            FormNoticeRaised?.Invoke(this, FormNotice.ScriptsAreNotRun);
        }
        // Normally there by the next frame, but a window that is minimised right now has none.
        if (_editor is not { } opened) return;
        while (await Task.WhenAny(opened.Started, Task.Delay(3000)) != opened.Started)
            if (ReferenceEquals(_editor, opened) && !IsComposingInLeaving) CloseEditor();
    }

    /// <summary>The field does not come up, because the page is gone from view. What the reader did to it still counts.</summary>
    private void EnterUnseen(Step step, PdfDocument doc, FormField field, int limit, bool clicked, bool press)
    {
        string typed = field.IsMultiline ? step.Typed : step.Typed.Replace("\r", "");
        step.Typed = "";
        if (field.Kind is FormFieldKind.CheckBox or FormFieldKind.RadioButton)
        {
            int presses = typed.Count(c => c == ' ') + (press ? 1 : 0);
            if (field.Kind == FormFieldKind.CheckBox ? presses % 2 != 0 : presses > 0 && !field.IsChecked) Enter(() => doc.PressFieldAsync(field));
        }
        else if (typed.Length == 0) return;
        else if (field.Kind == FormFieldKind.Text || field.IsEditable)
        {
            // A click leaves what is there, except in a password, and a key replaces it.
            string text = clicked && field is { Kind: FormFieldKind.Text, IsPassword: false } ? field.Value + typed : typed;
            Enter(() => doc.SetFieldTextAsync(field, limit > 0 && text.Length > limit ? text[..limit] : text));
        }
        else if (field.Kind == FormFieldKind.ComboBox && FormEditor.OptionLike(field, typed) is >= 0 and var option)
            Enter(() => doc.SetFieldSelectionAsync(field, new[] { option }));
    }

    private bool IsComposingInLeaving => _leaving.Exists(left => left.IsComposing);

    private async Task StartEditorAsync(FormEditor editor, Step step, FieldClick? click)
    {
        // An IME may be composing what was begun in the field before. Taking the keyboard away now would break that off.
        for (long start = Environment.TickCount64; IsComposingInLeaving && step.Hurries == _hurries && Environment.TickCount64 - start < 60_000;) await Task.Delay(15);
        if (!ReferenceEquals(_editor, editor)) return;
        _starting = null;
        bool elsewhere = IsFocusElsewhere; // then it takes what was meant for it, and goes
        if (!elsewhere)
        {
            if (!_editorHasFocus) FocusManager.GotFocus += OnFocusMoved;
            _editorHasFocus = true;
            var how = click is null ? FocusState.Keyboard : FocusState.Pointer;
            if (!editor.Focus(how))
            {
                editor.Input.UpdateLayout(); // a list can only have it once it has made its rows
                editor.Focus(how);
            }
        }
        editor.Start(click is { } c ? new FieldClick(_canvas.TransformToVisual(editor.Input).TransformPoint(c.At), c.Ctrl) : null, stays: !elsewhere);
        if (!step.HasArrived) Arrive(step);
        if (elsewhere) { CloseEditor(); return; }
        foreach (var left in _leaving) left.Input.IsTabStop = false;
        if (_leaving.Count > 0) UpdateTiles(); // they waited for this
        editor.HasStarted();
    }

    private void EnterAndHold(FormEditor editor, PdfDocument doc)
    {
        if (editor.IsChanged) Enter(editor, doc);
        editor.Hold();
    }

    private void PlaceEditor()
    {
        if (_editor is not { } editor || editor.Field.PageIndex >= _layout.Count) return;
        var r = _layout.ToContent(editor.Field.PageIndex, editor.Field.Bounds);
        // Text runs along the field, but the control is always upright: give one lying on its side some room.
        if (editor.CoversField && editor.Field is { IsMultiline: false, Kind: not FormFieldKind.ListBox } && r.Width < r.Height * 0.8)
            r = new Rect(r.X, r.Y + (r.Height - 28) / 2, Math.Max(r.Width, 160), 28);
        editor.Place(r);
    }

    private void ColourEditor(FormEditor editor) => editor.Colour(new SolidColorBrush(_painter.Paper), new SolidColorBrush(AccentColor(255)),
        _painter.Appearance == PageAppearance.Night ? ElementTheme.Dark : ElementTheme.Light);

    private void Enter(FormEditor editor, PdfDocument doc) => Enter(() => editor.EnterAsync(doc));

    private void Enter(Func<Task> enter)
    {
        _entering = EnterAsync(_entering);

        async Task EnterAsync(Task before)
        {
            try
            {
                var entry = enter();
                await before;
                await entry;
            }
            // Closed meanwhile, with everything that was entered. Whatever else it was, saving must not wait in vain.
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }
    }

    /// <summary>
    /// Ends the entry, keeping it. The control stays until the page shows what was entered, and until then
    /// also has the focus if it had it, so that this does not wander off before it is given to something else.
    /// </summary>
    private void CloseEditor()
    {
        if (_editor is not { } editor) return;
        if (_starting is { } starting && _doc is { } its)
        {
            GatherTyping();
            if (!starting.Step.HasArrived) EnterUnseen(starting.Step, its, editor.Field, starting.Limit, starting.Clicked, press: false);
        }
        _starting = null;
        _editor = null;
        _lastField = editor.Field;
        if (_editorHasFocus) FocusManager.GotFocus -= OnFocusMoved;
        _editorHasFocus = false;
        if (_doc is { } doc) EnterAndHold(editor, doc);
        editor.Frame.IsHitTestVisible = false;
        if (!editor.CoversField) editor.Frame.BorderBrush = null;
        _leaving.Add(editor);
        editor.HasStarted(); // or never will
        _ = UncoverAsync(_entering);

        async Task UncoverAsync(Task entering)
        {
            await Task.Yield(); // until the next field is there, if there is one
            await entering;
            if (!_closed) UpdateTiles(); // which uncovers the field once the page is up to date
        }
    }

    /// <summary>Everything in view has been drawn as it is now.</summary>
    private void UncoverFields()
    {
        if (_leaving.Count > 0 && _entering.IsCompleted && (_editor is null || _editorHasFocus)) ClearLeaving();
    }

    private void ClearLeaving()
    {
        if (_leaving.Count == 0) return;
        GatherTyping();
        // Left to itself, the focus of a control that goes away wanders off to any other in the window.
        if (_leaving.Exists(HoldsFocus) && _editor?.Focus(FocusState.Programmatic) != true) Focus(FocusState.Programmatic);
        foreach (var editor in _leaving) _formLayer.Children.Remove(editor.Frame);
        _leaving.Clear();
    }

    private static bool HoldsFocus(FormEditor editor)
        => editor.Input.XamlRoot is { } root && IsWithin(FocusManager.GetFocusedElement(root), editor.Frame);

    [WinRT.DynamicWindowsRuntimeCast(typeof(DependencyObject))]
    private static bool IsWithin(object? element, UIElement ancestor)
    {
        for (var at = element as DependencyObject; at is not null; at = VisualTreeHelper.GetParent(at))
            if (ReferenceEquals(at, ancestor)) return true;
        return false;
    }

    /// <summary>The focus went somewhere. Menus and lists of the field borrow it; anything else on the page or beside it ends the entry.</summary>
    private void OnFocusMoved(object? sender, FocusManagerGotFocusEventArgs e)
    {
        // The event comes late, when the focus may have moved on: look where it is now.
        if (_editor is not { } editor || XamlRoot is not { Content: { } content } root) return;
        object? focused = FocusManager.GetFocusedElement(root);
        if (IsWithin(focused, content) && !IsWithin(focused, editor.Frame)) CloseEditor();
    }

    /// <summary>Back to reading. The entry stays unless it is to be <paramref name="revert"/>ed.</summary>
    private void LeaveForm(bool revert = false)
    {
        if (_editor is not { } editor) return;
        if (revert) editor.Revert();
        bool hadFocus = HoldsFocus(editor);
        CloseEditor();
        if (hadFocus) Focus(FocusState.Programmatic);
    }

    /// <summary>Scrolls no further than needed to have the field in view with some room around it.</summary>
    private void RevealField(FormField field)
    {
        if (!IsReady || _presenting) return;
        var r = _layout.ToContent(field.PageIndex, field.Bounds);
        var (x, y, z) = Rest;
        const double Room = 48;
        double toX = Into(x, r.X * z, r.Right * z, ViewportWidth), toY = Into(y, r.Y * z, r.Bottom * z, ViewportHeight);
        if (Math.Abs(toX - x) > 0.5 || Math.Abs(toY - y) > 0.5) MoveTo(toX, toY, animate: true);

        static double Into(double offset, double from, double to, double length)
        {
            double room = Math.Min(Room, Math.Max(0, (length - (to - from)) / 2));
            return from - room < offset ? from - room : to + room > offset + length ? Math.Min(to + room - length, from) : offset;
        }
    }

    // ───────────────────────────── keys ─────────────────────────────

    private void OnFormPreviewKeyDown(object sender, KeyRoutedEventArgs e)
        => e.Handled = HandleFormKey(e.Key, IsDown(VirtualKey.Control), IsDown(VirtualKey.Shift), IsDown(VirtualKey.Menu));

    internal bool HandleFormKey(VirtualKey key, bool ctrl, bool shift, bool alt)
    {
        if (!IsFillingIn || _editor is { IsComposing: true } || IsComposingInLeaving || ctrl || alt) return false;
        switch (key)
        {
            case VirtualKey.Space:
                return TakeSpace();
            case VirtualKey.Tab:
                _editor?.EndList();
                Queue(step => MoveFieldAsync(step, shift ? -1 : 1));
                return true;
            case VirtualKey.PageUp or VirtualKey.PageDown or VirtualKey.Home or VirtualKey.End when _ahead is not null:
                _hurries++;
                return false;
            case VirtualKey.Escape when _ahead is not null:
                _hurries++;
                GatherTyping();
                _ahead.Typed = ""; // that is what it takes back
                Queue(step => UseKeyAsync(step, key));
                return true;
            case VirtualKey.Enter or VirtualKey.Down or VirtualKey.Right or VirtualKey.Up or VirtualKey.Left when _ahead is not null:
                Queue(step => UseKeyAsync(step, key)); // meant for the field the reader is on the way to
                return true;
            case VirtualKey.Escape when _editor is { HasOpenList: false }:
                LeaveForm(revert: true);
                return true;
            case VirtualKey.Enter when _editor is { EndsWithEnter: true, HasOpenList: false }:
                LeaveForm();
                return true;
            case VirtualKey.Down or VirtualKey.Right or VirtualKey.Up or VirtualKey.Left when _editor is { Field.Kind: FormFieldKind.RadioButton }:
                Queue(step => MoveInGroupAsync(step, Direction(key)));
                return true;
            default:
                return false;
        }
    }

    private static int Direction(VirtualKey arrow) => arrow is VirtualKey.Down or VirtualKey.Right ? 1 : -1;

    /// <summary>A key that came before the field it was meant for.</summary>
    private Task UseKeyAsync(Step step, VirtualKey key)
    {
        if (_editor is not { } editor) return Task.CompletedTask;
        if (key == VirtualKey.Escape) LeaveForm(revert: true);
        else if (key != VirtualKey.Enter) return editor.Field.Kind == FormFieldKind.RadioButton ? MoveInGroupAsync(step, Direction(key)) : Task.CompletedTask;
        else if (editor.EndsWithEnter) LeaveForm();
        else step.Typed = "\r" + step.Typed;
        return Task.CompletedTask;
    }

    /// <summary>Where Tab stops: every field that can be filled in, and one button of each group of radio buttons.</summary>
    private static List<FormField> Stops(IReadOnlyList<FormField> fields)
    {
        var stops = new List<FormField>();
        foreach (var field in fields)
        {
            if (field.IsReadOnly) continue;
            if (field.Kind == FormFieldKind.RadioButton)
            {
                var group = Group(fields, field);
                if (!IsSame(group.FirstOrDefault(f => f.IsChecked) ?? group[0], field)) continue;
            }
            stops.Add(field);
        }
        return stops;
    }

    private static List<FormField> Group(IReadOnlyList<FormField> fields, FormField button)
        => [.. fields.Where(f => f.Kind == FormFieldKind.RadioButton && !f.IsReadOnly && f.Name == button.Name)];

    private async Task MoveFieldAsync(Step step, int direction)
    {
        if (_doc is not { } doc || (_editor?.Field ?? _lastField) is not { } from) return;
        await EnterChangesAsync();
        FormField? next = null;
        for (int page = from.PageIndex; next is null && page >= 0 && page < doc.PageCount; page += direction)
        {
            if (page != from.PageIndex && (step.Hurries != _hurries || IsFocusElsewhere))
            {
                // There may be hundreds of pages without a field ahead. Text that waits for one is worth it, a mere Tab is not.
                GatherTyping();
                if (step.Typed.Length == 0) return;
            }
            List<FormField> stops;
            try { stops = Stops(await doc.GetFormFieldsAsync(page)); }
            catch (PdfLoadException) { continue; } // nothing can be filled in on a damaged page
            if (!IsCurrent(step)) return;
            if (stops.Count == 0) continue;
            int at = page != from.PageIndex ? direction > 0 ? -1 : stops.Count
                : stops.FindIndex(f => IsSame(f, from) || f.Kind == FormFieldKind.RadioButton && from.Kind == f.Kind && f.Name == from.Name);
            next = stops.ElementAtOrDefault(at + direction);
        }
        if (next is not null) { await OpenFieldAsync(step, next, click: null, press: false); return; }

        // The end of the form is not a dead end: go on with what follows the document.
        LeaveForm();
        if (direction > 0 && !IsFocusElsewhere && XamlRoot?.Content is { } content)
            FocusManager.TryMoveFocus(FocusNavigationDirection.Next, new FindNextElementOptions { SearchRoot = content });
    }

    private async Task MoveInGroupAsync(Step step, int direction)
    {
        if (_doc is not { } doc || _editor is not { } editor) return;
        var group = Group(await doc.GetFormFieldsAsync(editor.Field.PageIndex), editor.Field);
        int at = group.FindIndex(f => IsSame(f, editor.Field));
        if (group.Count > 1) await OpenFieldAsync(step, group[(at + direction + group.Count) % group.Count], click: null, press: true);
    }

    /// <summary>Tab from the page goes on from the field the reader was on last while that is in view, otherwise to the first one that is.</summary>
    private bool EnterForm(int direction)
    {
        if (_formSupport != FormSupport.Fillable || _isCompact || !IsReady) return false;
        var vis = VisibleContentRect();
        if (_lastField is { } last && last.PageIndex < _layout.Count && Overlaps(vis, _layout.ToContent(last.PageIndex, last.Bounds)))
        {
            Queue(step => MoveFieldAsync(step, direction));
            return true;
        }
        if (direction < 0) return false;
        for (int p = Math.Max(0, _layout.PageAt(vis.Y)); p < _layout.Count && _layout.Top(p) < vis.Bottom; p++)
        {
            if (!_pages.TryGetValue(p, out var info) || info.Fields is null) continue;
            foreach (var field in Stops(info.Fields))
                if (Overlaps(vis, _layout.ToContent(p, field.Bounds)))
                {
                    Queue(step => OpenFieldAsync(step, field, click: null, press: false));
                    return true;
                }
        }
        return false;
    }
}
