using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PdfX.Core;
using Windows.Foundation;
using Windows.System;

namespace PdfX.Viewer;

/// <summary>Where a field was clicked, and whether to add to what is chosen there.</summary>
internal readonly record struct FieldClick(Point At, bool Ctrl);

/// <summary>
/// The control that stands in for a form field while the reader is on it. Real controls bring what a
/// drawn field could not: text input with an IME, the clipboard, undo, and a screen reader's view of it.
/// It lies on the page in page units and so scrolls and zooms along.
/// </summary>
internal abstract class FormEditor
{
    protected const double DipPerPt = PageLayout.DipPerPt;
    private const double DefaultFontPt = 12;
    /// <summary>What most forms are set in, and PDFium's stand-in.</summary>
    protected static FontFamily FormFont => new("Arial");

    protected FormEditor(FormField field, Control input, bool coversField)
    {
        Field = field;
        Input = input;
        CoversField = coversField;
        // Without rounded corners: with them XAML stretches a small picture of the frame, and at some zooms
        // the field shows through the soft edges that gives.
        Frame = new Border { Child = input, BorderThickness = new Thickness(1.5) };
        input.UseSystemFocusVisuals = false;
        input.HorizontalAlignment = HorizontalAlignment.Stretch;
        input.MinWidth = input.MinHeight = 0;
        input.BorderThickness = new Thickness(0);
        AutomationProperties.SetName(input, field.Label ?? field.Name);
    }

    public static FormEditor Create(FormField field, int maxLength) => field.Kind switch
    {
        FormFieldKind.Text when field.IsPassword => new PasswordEditor(field, maxLength),
        FormFieldKind.Text => new TextEditor(field, maxLength),
        FormFieldKind.ComboBox => new ComboEditor(field),
        FormFieldKind.ListBox => new ListEditor(field),
        _ => new ButtonEditor(field),
    };

    /// <summary>The field as last known; its value is what <see cref="IsChanged"/> compares with.</summary>
    public FormField Field { get; protected set; }
    public Control Input { get; }
    public Border Frame { get; }
    /// <summary>False when the field itself stays visible and there is only an outline around it.</summary>
    public bool CoversField { get; }

    /// <summary>The reader has entered something the document does not have yet.</summary>
    public bool IsChanged => !IsHeld && Differs;
    protected abstract bool Differs { get; }

    /// <summary>
    /// The reader is on the way to another field. This one still has the keyboard until that is ready, but
    /// what comes in from now on is not meant for it.
    /// </summary>
    public bool IsHeld { get; private set; }
    public void Hold()
    {
        if (IsHeld) return;
        IsHeld = true;
        CatchTyping();
    }

    /// <summary>The reader stays after all. Take what was typed first: it is dropped.</summary>
    public void Release()
    {
        if (!IsHeld) return;
        TakeTyping();
        EndCatching();
        IsHeld = false;
        if (Differs) Revert();
    }

    /// <summary>What is typed while this is held can be taken from it.</summary>
    public virtual bool CatchesTyping => false;
    protected virtual void CatchTyping() { }
    protected virtual void EndCatching() { }
    /// <summary>What was typed since <see cref="Hold"/>, taken out of this control again.</summary>
    public virtual string TakeTyping() => "";
    /// <summary>Does what typing that here would have done.</summary>
    public virtual void Type(string text) { }
    /// <summary>An IME is composing text and has the keyboard.</summary>
    public virtual bool IsComposing => false;
    /// <summary>A list of options is open and takes Escape and Enter first.</summary>
    public virtual bool HasOpenList => false;
    /// <summary>Closes the list of options, choosing the one the reader has reached in it.</summary>
    public virtual void EndList() { }
    /// <summary>A key pressed in the open list that is not meant for it. Returns whether something was made of it.</summary>
    public event Func<VirtualKey, bool>? KeyInList;
    protected bool PassOn(VirtualKey key) => KeyInList?.Invoke(key) == true;
    /// <summary>Enter ends the entry instead of meaning something to the control.</summary>
    public virtual bool EndsWithEnter => false;

    /// <summary>The reader made a choice that counts at once, without leaving the field.</summary>
    public event Action? Chosen;

    protected bool Updating { get; private set; }

    /// <summary>Hands the entry to the document. Afterwards nothing is changed, whether the field took it or not.</summary>
    public abstract Task EnterAsync(PdfDocument document);

    /// <summary>Shows the value of the field, unless something else is being entered.</summary>
    public void Refresh(FormField field)
    {
        if (IsHeld || IsChanged) return;
        bool same = field.IsChecked == Field.IsChecked && field.Selected.SequenceEqual(Field.Selected)
            && (field.Selected.Count > 0 || AsShown(field.Value) == AsShown(Field.Value));
        Field = field;
        if (!same) Revert(); // which moves the caret
    }

    protected static string AsShown(string value) => value.ReplaceLineEndings("\r");

    /// <summary>The option that typing this chooses, or -1.</summary>
    public static int OptionLike(FormField field, string typed)
    {
        for (int i = 0; i < field.Options.Count; i++)
            if (field.Options[i].StartsWith(typed, StringComparison.CurrentCultureIgnoreCase)) return i;
        return -1;
    }

    /// <summary>Back to the value of the field. While this is held it only has what is meant for another one.</summary>
    public void Revert()
    {
        if (!IsHeld) Quietly(Show);
    }

    /// <summary>Changes the control without that being a choice of the reader.</summary>
    protected void Quietly(Action change)
    {
        Updating = true;
        try { change(); }
        finally { Updating = false; }
    }

    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <summary>Done when the control has the keyboard, or was closed before that.</summary>
    public Task Started => _started.Task;
    public void HasStarted() => _started.TrySetResult();

    public virtual bool Focus(FocusState how) => Input.Focus(how);

    /// <summary>The control has the focus. <paramref name="click"/> is where it was clicked, relative to the input, or null when it was reached by key; without <paramref name="stays"/> it is about to be closed again.</summary>
    public virtual void Start(FieldClick? click, bool stays) { }

    protected abstract void Show();

    protected void Choose()
    {
        if (!Updating && !IsHeld) Chosen?.Invoke();
    }

    public virtual void Place(Rect bounds)
    {
        Canvas.SetLeft(Frame, bounds.X);
        Canvas.SetTop(Frame, bounds.Y);
        Frame.Width = bounds.Width;
        Frame.Height = bounds.Height;
        Input.FontSize = FontSizeFor(bounds.Height);
    }

    public virtual void Colour(SolidColorBrush paper, SolidColorBrush accent, ElementTheme theme)
    {
        Frame.Background = CoversField ? paper : null;
        Frame.BorderBrush = accent;
        Frame.RequestedTheme = theme;
    }

    /// <summary>In DIPs. Text that is sized to fit its field is about two thirds of its height.</summary>
    private double FontSizeFor(double height)
    {
        if (Field.FontSize > 0) return Field.FontSize * DipPerPt;
        bool oneLine = Field is { Kind: FormFieldKind.Text, IsMultiline: false } or { Kind: FormFieldKind.ComboBox };
        return Math.Clamp(oneLine ? height * 0.65 : DefaultFontPt * DipPerPt, 4, 60);
    }

    /// <summary>A named part of a control's template.</summary>
    [WinRT.DynamicWindowsRuntimeCast(typeof(FrameworkElement))]
    protected static FrameworkElement? FindPart(DependencyObject parent, string name)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is FrameworkElement part && part.Name == name) return part;
            if (FindPart(child, name) is { } deeper) return deeper;
        }
        return null;
    }

    /// <summary>Lets the frame show through a control whose own background only covers part of what is below.</summary>
    protected static void MakeTransparent(FrameworkElement control, params ReadOnlySpan<string> brushes)
    {
        foreach (string name in brushes) control.Resources[name] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }
}

internal sealed class TextEditor : FormEditor
{
    private readonly TextBox _box;
    private readonly int _maxLength;
    private string _known = ""; // the value the way the box has it, which may not be how it was given
    private bool _composing;

    public TextEditor(FormField field, int maxLength) : this(field, new TextBox(), maxLength) { }

    private TextEditor(FormField field, TextBox box, int maxLength) : base(field, box, coversField: true)
    {
        _box = box;
        _box.MaxLength = _maxLength = maxLength;
        _box.AcceptsReturn = field.IsMultiline;
        _box.TextWrapping = field.IsMultiline ? TextWrapping.Wrap : TextWrapping.NoWrap;
        _box.VerticalAlignment = field.IsMultiline ? VerticalAlignment.Stretch : VerticalAlignment.Center;
        _box.Padding = new Thickness(1, 0, 1, 0);
        _box.FontFamily = FormFont;
        MakeTransparent(_box, "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused",
            "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused");
        // It takes up room, and has a click clear the field.
        _box.Loaded += (_, _) => { if (FindPart(_box, "DeleteButton") is { } button) button.MaxWidth = 0; };
        _box.TextCompositionStarted += (_, _) => _composing = true;
        _box.TextCompositionEnded += (_, _) => _composing = false;
        Revert();
    }

    protected override bool Differs => _box.Text != _known;
    public override bool IsComposing => _composing;
    public override bool EndsWithEnter => !Field.IsMultiline;

    protected override void Show()
    {
        _box.Text = AsShown(Field.Value);
        _known = _box.Text;
    }

    public override bool CatchesTyping => true;

    protected override void CatchTyping()
    {
        _box.MaxLength = 0;
        _box.Select(_box.Text.Length, 0);
    }

    protected override void EndCatching() => _box.MaxLength = _maxLength;

    public override string TakeTyping()
    {
        string text = _box.Text;
        if (!IsHeld || text == _known) return "";
        _box.Text = _known;
        _box.Select(_known.Length, 0);
        return text[_known.AsSpan().CommonPrefixLength(text)..]; // at the end, but Backspace may have been pressed first
    }

    public override void Type(string text)
    {
        if (!_box.AcceptsReturn) text = text.Replace("\r", "");
        int room = _maxLength > 0 ? Math.Max(0, _maxLength - _box.Text.Length + _box.SelectionLength) : int.MaxValue;
        if (text.Length > room) text = text[..room];
        _box.SelectedText = text;
        _box.Select(_box.SelectionStart + _box.SelectionLength, 0);
    }

    public override Task EnterAsync(PdfDocument document)
    {
        string text = _known = _box.Text;
        var field = Field;
        Field = field with { Value = text };
        return document.SetFieldTextAsync(field, text);
    }

    public override void Start(FieldClick? click, bool stays)
    {
        if (click is not { At: var point }) { _box.SelectAll(); return; }
        // To the character that was clicked.
        int length = _box.Text.Length, best = length;
        double nearest = double.MaxValue;
        for (int i = 0; length > 0 && i <= Math.Min(length, 5000); i++)
        {
            var r = _box.GetRectFromCharacterIndex(Math.Min(i, length - 1), trailingEdge: i == length);
            double dy = point.Y < r.Y ? r.Y - point.Y : Math.Max(0, point.Y - r.Bottom), distance = dy * 1000 + Math.Abs(point.X - r.X);
            if (distance < nearest) (nearest, best) = (distance, i);
        }
        _box.Select(best, 0);
    }
}

internal sealed class PasswordEditor : FormEditor
{
    private readonly PasswordBox _box;
    private readonly int _maxLength;
    private string _known = "";
    private bool _replaces; // all of it is selected
    private string? _put;   // what was put into the box while the caret, which cannot be moved, is still before it

    public PasswordEditor(FormField field, int maxLength) : this(field, new PasswordBox(), maxLength) { }

    private PasswordEditor(FormField field, PasswordBox box, int maxLength) : base(field, box, coversField: true)
    {
        _box = box;
        _box.MaxLength = _maxLength = maxLength;
        _box.VerticalAlignment = VerticalAlignment.Center;
        _box.Padding = new Thickness(1, 0, 1, 0);
        _box.PasswordRevealMode = PasswordRevealMode.Hidden;
        MakeTransparent(_box, "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused",
            "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused");
        _box.PasswordChanged += (_, _) => PutInOrder();
        _box.PreviewKeyDown += OnPreviewKeyDown;
        _box.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => LetGo()), handledEventsToo: true);
        Revert();
    }

    private string Text
    {
        get { PutInOrder(); return _box.Password; }
    }

    private void Put(string text)
    {
        _put = null;
        _box.Password = ""; // the same text again would leave the caret where it is
        _put = text;
        _box.Password = text;
    }

    /// <summary>What the reader goes on typing comes in before the text that was put there, and belongs after it.</summary>
    private void PutInOrder()
    {
        if (_put is not { } put || _box.Password is var now && now == put) return;
        if (now.EndsWith(put, StringComparison.Ordinal)) Put(put + now[..^put.Length]);
        else _put = null;
    }

    /// <summary>From here on the caret is where the reader has put it.</summary>
    private void LetGo()
    {
        PutInOrder();
        _put = null;
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        PutInOrder();
        if (_put is not { } put) return;
        switch (e.Key)
        {
            case VirtualKey.Back:
                if (put.Length > 0) Put(put[..^1]);
                e.Handled = true;
                break;
            case VirtualKey.Left or VirtualKey.Right or VirtualKey.Delete: // would start from the wrong end
                e.Handled = true;
                break;
            case VirtualKey.Home or VirtualKey.End when PdfViewport.IsDown(VirtualKey.Shift):
                e.Handled = true;
                if (e.Key == VirtualKey.End) break; // nothing follows
                LetGo();
                _box.SelectAll();
                break;
            case VirtualKey.Home or VirtualKey.End:
            case VirtualKey.A when PdfViewport.IsDown(VirtualKey.Control):
                LetGo();
                break;
        }
    }

    protected override bool Differs => Text != _known;
    public override bool EndsWithEnter => true;

    protected override void Show()
    {
        Put(Field.Value);
        _known = _box.Password;
    }

    public override bool CatchesTyping => true;
    protected override void CatchTyping()
    {
        _box.MaxLength = 0;
        _replaces = false;
        Put(""); // there is no telling where its caret is
    }

    protected override void EndCatching() => _box.MaxLength = _maxLength;

    public override string TakeTyping()
    {
        if (!IsHeld) return "";
        string text = Text;
        Put("");
        return text;
    }

    public override void Type(string text)
    {
        text = text.Replace("\r", "");
        if (text.Length == 0) return;
        if (!_replaces) text = Text + text;
        _replaces = false;
        Put(_maxLength > 0 && text.Length > _maxLength ? text[.._maxLength] : text);
    }

    public override Task EnterAsync(PdfDocument document)
    {
        string text = _known = Text;
        var field = Field;
        Field = field with { Value = text };
        return document.SetFieldTextAsync(field, text);
    }

    public override void Start(FieldClick? click, bool stays)
    {
        LetGo();
        _box.SelectAll();
        _replaces = true;
    }
}

internal sealed class ComboEditor : FormEditor
{
    private readonly ComboBox _box;
    private TextBox? _text; // the part to type in
    private string _known = "";
    private bool _isNew = true, _typedEarly;
    private bool _hasMoved; // in the open list, which begins on its first option when none is chosen

    public ComboEditor(FormField field) : this(field, new ComboBox()) { }

    private ComboEditor(FormField field, ComboBox box) : base(field, box, coversField: true)
    {
        _box = box;
        _box.Padding = new Thickness(1, 0, 0, 0);
        _box.FontFamily = FormFont;
        _box.VerticalAlignment = VerticalAlignment.Stretch;
        _box.IsEditable = field.IsEditable;
        foreach (string option in field.Options) _box.Items.Add(option);
        MakeTransparent(_box, "ComboBoxBackground", "ComboBoxBackgroundPointerOver", "ComboBoxBackgroundPressed", "ComboBoxBackgroundFocused", "ComboBoxBackgroundUnfocused",
            "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused",
            "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused");
        _box.SelectionChanged += (_, _) => Choose();
        // The text part of an editable box does not exist before, and would drop what it is given.
        _box.Loaded += (_, _) =>
        {
            FitParts();
            HookList();
            Revert();
        };
        // The box selects all of its text when it hears of the focus. That is late: the reader may have begun, and the next key would replace it.
        _box.GotFocus += (_, _) =>
        {
            if (_isNew && (_typedEarly || Differs)) _text?.Select(_text.Text.Length, 0);
            _isNew = false;
        };
        Revert();
    }

    // The open list is not part of the page, so its keys do not come by there.
    [WinRT.DynamicWindowsRuntimeCast(typeof(Popup))]
    private void HookList()
    {
        if (FindPart(_box, "Popup") is not Popup { Child: { } list }) return;
        _box.DropDownOpened += (_, _) => _hasMoved = false;
        list.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Tab) e.Handled = PassOn(e.Key);
            else if (e.Key is VirtualKey.Up or VirtualKey.Down or VirtualKey.Home or VirtualKey.End or VirtualKey.PageUp or VirtualKey.PageDown) _hasMoved = true;
        };
        list.AddHandler(UIElement.CharacterReceivedEvent, new TypedEventHandler<UIElement, CharacterReceivedRoutedEventArgs>((_, e) =>
        {
            if (OptionLike(Field, e.Character.ToString()) >= 0) _hasMoved = true;
        }), handledEventsToo: true);
    }

    [WinRT.DynamicWindowsRuntimeCast(typeof(ComboBoxItem))]
    public override void EndList()
    {
        if (!_box.IsDropDownOpen) return;
        int reached = _hasMoved && _box.XamlRoot is { } root && FocusManager.GetFocusedElement(root) is ComboBoxItem item ? _box.IndexFromContainer(item) : -1;
        _box.IsDropDownOpen = false;
        if (reached >= 0) _box.SelectedIndex = reached;
        Focus(FocusState.Programmatic);
    }

    // They are made for a box twice as high, with nothing around it.
    [WinRT.DynamicWindowsRuntimeCast(typeof(TextBox))]
    private void FitParts()
    {
        foreach (string name in new[] { "HighlightBackground", "Pill" }) // the frame shows the focus, and the bar would cover a letter
            if (FindPart(_box, name) is { } part) part.Visibility = Visibility.Collapsed;
        if (!_box.IsEditable || FindPart(_box, "EditableText") is not TextBox text) return;
        _text = text;
        text.MinHeight = 0;
        text.Padding = new Thickness(1, 0, 32, 0);
        text.BorderThickness = new Thickness(0);
        text.VerticalAlignment = VerticalAlignment.Center;
    }

    // The box passes the focus on to its text part by itself, but only after a moment in which typing is lost.
    public override bool Focus(FocusState how)
        => _text is { } text && text.Focus(how) || base.Focus(how);

    // An open list has the keyboard, and would not know where to leave it.
    protected override void CatchTyping()
    {
        if (!_box.IsDropDownOpen) return;
        _box.IsDropDownOpen = false;
        Focus(FocusState.Programmatic);
    }

    private int Selected => Field.Selected.Count > 0 ? Field.Selected[0] : -1;
    private string ShownValue => Selected >= 0 ? Field.Options[Selected] : Field.Value;

    protected override bool Differs => _box.IsEditable && _box.IsLoaded ? _box.Text != _known : _box.SelectedIndex >= 0 && _box.SelectedIndex != Selected;
    public override bool HasOpenList => _box.IsDropDownOpen;
    public override bool EndsWithEnter => _box.IsEditable;

    protected override void Show()
    {
        _box.SelectedIndex = Selected;
        if (!_box.IsEditable) return;
        _box.Text = ShownValue;
        _known = _box.Text;
    }

    public override Task EnterAsync(PdfDocument document)
    {
        var field = Field;
        _known = _box.Text;
        // Typing an option's text is choosing it.
        int chosen = _box.IsEditable ? field.Options.ToList().IndexOf(_box.Text) : _box.SelectedIndex;
        if (chosen >= 0)
        {
            int[] selected = [chosen];
            Field = field with { Selected = selected, Value = field.Options[chosen] };
            return document.SetFieldSelectionAsync(field, selected);
        }
        Field = field with { Selected = Array.Empty<int>(), Value = _box.Text };
        return document.SetFieldTextAsync(field, _box.Text);
    }

    public override void Type(string text)
    {
        text = text.Replace("\r", "");
        if (text.Length == 0) return;
        if (_text is { } part)
        {
            part.SelectedText = text;
            part.Select(part.SelectionStart + part.SelectionLength, 0);
            _typedEarly = true;
        }
        else if (OptionLike(Field, text) is >= 0 and var option) _box.SelectedIndex = option;
    }

    public override void Start(FieldClick? click, bool stays)
    {
        _text?.SelectAll();
        if (click is not null && stays) _box.IsDropDownOpen = true;
    }
}

internal sealed class ListEditor : FormEditor
{
    private readonly ListView _list;
    private readonly List<ListViewItem> _rows = [];
    private readonly SolidColorBrush _selected = new() { Opacity = 0.3 };

    public ListEditor(FormField field) : this(field, new ListView()) { }

    private ListEditor(FormField field, ListView list) : base(field, list, coversField: true)
    {
        _list = list;
        _list.Padding = new Thickness(0);
        _list.SelectionMode = field.IsMultiSelect ? ListViewSelectionMode.Extended : ListViewSelectionMode.Single;
        _list.VerticalAlignment = VerticalAlignment.Stretch;
        _list.ItemContainerTransitions = null; // the options were there already, on the page
        // The rows are too low for the usual bar beside the selected one, and too close to the edge.
        _list.Resources["ListViewItemSelectionIndicatorVisualEnabled"] = false;
        foreach (string name in new[] { "ListViewItemBackgroundSelected", "ListViewItemBackgroundSelectedPointerOver", "ListViewItemBackgroundSelectedPressed" })
            _list.Resources[name] = _selected;
        foreach (string option in field.Options)
        {
            var row = new ListViewItem { Content = option, MinHeight = 0, MinWidth = 0, Padding = new Thickness(1, 0, 1, 0), FontFamily = FormFont };
            _rows.Add(row);
            _list.Items.Add(row);
        }
        _list.SelectionChanged += (_, _) => Choose();
        Revert();
    }

    private List<int> Selected
    {
        get
        {
            var selected = new List<int>();
            foreach (var range in _list.SelectedRanges)
                for (int i = range.FirstIndex; i <= range.LastIndex; i++) selected.Add(i);
            selected.Sort();
            return selected;
        }
    }

    protected override bool Differs => !Selected.SequenceEqual(Field.Selected);

    protected override void Show()
    {
        if (!Field.IsMultiSelect) { _list.SelectedIndex = Field.Selected.Count > 0 ? Field.Selected[0] : -1; return; }
        if (_rows.Count > 0) _list.DeselectRange(new ItemIndexRange(0, (uint)_rows.Count));
        foreach (int i in Field.Selected) _list.SelectRange(new ItemIndexRange(i, 1));
    }

    public override Task EnterAsync(PdfDocument document)
    {
        var selected = Selected;
        var field = Field;
        Field = field with { Selected = selected };
        return document.SetFieldSelectionAsync(field, selected);
    }

    public override void Colour(SolidColorBrush paper, SolidColorBrush accent, ElementTheme theme)
    {
        base.Colour(paper, accent, theme);
        _selected.Color = accent.Color;
    }

    // As far apart as PDFium draws them, so that the option clicked is the one that was seen there.
    private double RowHeight => _list.FontSize * 1.11;

    public override void Place(Rect bounds)
    {
        base.Place(bounds);
        foreach (var row in _rows)
        {
            row.Height = RowHeight;
            row.FontSize = _list.FontSize;
        }
    }

    public override void Start(FieldClick? click, bool stays)
    {
        if (_rows.Count == 0) return;
        _list.ScrollIntoView(_rows[Field.TopOption], ScrollIntoViewAlignment.Leading); // as the page has it
        if (click is not { } c) { if (_list.SelectedIndex >= 0) _list.ScrollIntoView(_rows[_list.SelectedIndex]); return; }
        int row = Field.TopOption + (int)Math.Floor(c.At.Y / RowHeight);
        if (row < 0 || row >= _rows.Count) return;
        if (!Field.IsMultiSelect) { _list.SelectedIndex = row; return; }
        bool was = Selected.Contains(row);
        Quietly(() =>
        {
            if (!c.Ctrl) _list.DeselectRange(new ItemIndexRange(0, (uint)_rows.Count));
            if (c.Ctrl && was) _list.DeselectRange(new ItemIndexRange(row, 1));
            else _list.SelectRange(new ItemIndexRange(row, 1));
        });
        Choose();
    }
}

/// <summary>A check box or radio button: the page shows it, this gives it the keyboard and a voice.</summary>
internal sealed class ButtonEditor : FormEditor
{
    private readonly ToggleButton _button;

    public ButtonEditor(FormField field) : this(field, field.Kind == FormFieldKind.RadioButton ? new RadioButton() : new CheckBox()) { }

    private ButtonEditor(FormField field, ToggleButton button) : base(field, button, coversField: false)
    {
        _button = button;
        _button.Opacity = 0;
        Frame.IsHitTestVisible = false; // a click is one on the page
        if (field.Kind == FormFieldKind.RadioButton && field.ExportValue.Length > 0)
            AutomationProperties.SetName(_button, $"{field.Label ?? field.Name}, {field.ExportValue}");
        _button.Checked += (_, _) => Choose();
        _button.Unchecked += (_, _) => Choose();
        Revert();
    }

    protected override bool Differs => (_button.IsChecked == true) != Field.IsChecked;

    protected override void Show() => _button.IsChecked = Field.IsChecked;

    public override Task EnterAsync(PdfDocument document)
    {
        var field = Field;
        Field = field with { IsChecked = _button.IsChecked == true };
        return document.PressFieldAsync(field);
    }

    public override void Type(string text)
    {
        foreach (char c in text)
            if (c == ' ') Press();
    }

    public void Press() => _button.IsChecked = Field.Kind == FormFieldKind.RadioButton || _button.IsChecked != true;

    public override void Place(Rect bounds)
        => base.Place(new Rect(bounds.X - 2, bounds.Y - 2, bounds.Width + 4, bounds.Height + 4));
}
