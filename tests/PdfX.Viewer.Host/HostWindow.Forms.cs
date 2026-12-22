using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using PdfX.Core;
using Windows.Foundation;
using Windows.System;

namespace PdfX.Viewer.Host;

// Filling in forms, against blank-form.pdf and form-*.pdf of the core probe, which lie beside fixture.pdf.
// Keys and clicks go in where the viewport's own handlers would pass them on.
public sealed partial class HostWindow
{
    private PdfDocument Form => _viewport.Document!;

    private async Task WithFormAsync(string path, string name, Func<Task> check)
    {
        var doc = await PdfDocument.OpenAsync(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, name));
        _viewport.Document = doc;
        doc.Release();
        await ResetAsync(1);
        try { await check(); }
        finally
        {
            await ResetAsync(1);
            var fixture = await PdfDocument.OpenAsync(path);
            _viewport.Document = fixture;
            fixture.Release();
            await Settle(200);
        }
    }

    private async Task<FormField> FieldAsync(string name, int page = 0, int nth = 0)
        => (await Form.GetFormFieldsAsync(page)).Where(f => f.Name == name).ElementAt(nth);

    private static async Task<bool> UntilAsync(Func<bool> condition, int ms = 2000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > ms) return false;
            await Task.Delay(15);
        }
        return true;
    }

    /// <summary>Waits until the reader is on this field and its control has the focus.</summary>
    private Task<bool> OnFieldAsync(string name, int page = 0)
        => UntilAsync(() => _viewport.FormFieldInUse is { } f && f.Name == name && f.PageIndex == page && _viewport.FormInput is { } input
            && ReferenceEquals(FocusOwner(input), input));

    /// <summary>The control itself when the focus is on it or inside it.</summary>
    private static object? FocusOwner(Control input)
    {
        for (var at = FocusManager.GetFocusedElement(input.XamlRoot) as DependencyObject; at is not null; at = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(at))
            if (ReferenceEquals(at, input)) return input;
        return null;
    }

    private async Task<bool> ClickAsync(string name, int page = 0, int nth = 0, double x = 0.5, double y = 0.5)
    {
        var field = await FieldAsync(name, page, nth);
        // A page that has only just come into view may still have to read its fields.
        var sw = Stopwatch.StartNew();
        bool hit = await UntilAsync(() =>
        {
            var r = _viewport.PageToViewport(page, field.Bounds)!.Value;
            return _viewport.ClickFieldAt(new Point(r.X + r.Width * x, r.Y + r.Height * y));
        }, 1000);
        if (sw.ElapsedMilliseconds > 10) Log($"{name} on page {page} could be clicked after {sw.ElapsedMilliseconds} ms");
        return hit && await OnFieldAsync(name, page);
    }

    private bool Press(VirtualKey key, bool shift = false) => _viewport.HandleFormKey(key, ctrl: false, shift, alt: false);

    private string Where => _viewport.FormFieldInUse is { } f ? $"{f.Name} on page {f.PageIndex}" : "no field";

    /// <summary>Dark pixels of a field in the window.</summary>
    private int InkOnScreen(PdfRect bounds, int page = 0, PdfViewport? view = null, Shot? shot = null)
    {
        shot ??= Grab();
        view ??= _viewport;
        var r = view.PageToViewport(page, bounds)!.Value;
        var origin = view.TransformToVisual(Content).TransformPoint(new Point(0, 0));
        int dark = 0;
        double step = 1 / shot.Scale;
        for (double y = r.Y + 3; y < r.Bottom - 3; y += step)
            for (double x = r.X + 3; x < r.Right - 3; x += step)
                if (shot.Grey(origin.X + x, origin.Y + y) is >= 0 and < 110) dark++;
        return dark;
    }

    // ───────────────────────── which tiles to draw again ─────────────────────────

    private void CheckTouchedTiles()
    {
        var doc = _viewport.Document!;
        int wrong = 0, tested = 0;
        foreach (var rotation in Rotations)
            foreach (int scale in new[] { 700, 1500, 3000 })
            {
                var layout = new PageLayout(doc.PageSizes, 16, 12, PageSpread.Single, rotation);
                for (int page = 0; page < doc.PageCount; page++)
                {
                    var size = doc.PageSizes[page];
                    var area = new PdfRect(size.Width * 0.55f, size.Height * 0.2f, size.Width * 0.3f, 20);
                    var sheet = layout.PageRect(page);
                    var r = layout.ToContent(page, area);
                    double tile = PdfViewport.TileSize / (scale / 1000.0);
                    for (int ty = 0; ty * tile < sheet.Height; ty++)
                        for (int tx = 0; tx * tile < sheet.Width; tx++)
                        {
                            double x = sheet.X + tx * tile, y = sheet.Y + ty * tile;
                            bool shows = r.X < x + tile && r.Right > x && r.Y < y + tile && r.Bottom > y;
                            tested++;
                            if (TileCache.Touches(new TileKey(doc, page, rotation, scale, tx, ty), new[] { new FormArea(page, area) }) != shows) wrong++;
                        }
                }
            }
        Check(wrong == 0 && tested > 500, $"an entry is drawn again exactly where it shows ({wrong} of {tested} tiles wrong)");
    }

    // ───────────────────────── keyboard ─────────────────────────

    private async Task CheckFormKeysAsync()
    {
        _viewport.Focus(FocusState.Programmatic);
        await UntilAsync(() => _viewport.HandleKey(VirtualKey.Tab, false, false, false));
        bool on = await OnFieldAsync("name");
        Check(on && _viewport is { IsFillingIn: true, HasPendingFormEntry: false }, $"Tab goes to the first field in view ({Where})");
        if (!on) return;

        // Text, in two scripts.
        var box = (TextBox)_viewport.FormInput!;
        box.Text = "Zhang Wei 张伟";
        Check(_viewport.HasPendingFormEntry && !Form.HasUnsavedEntries, "what is being typed is known to be pending");
        await _viewport.CommitFormEntryAsync();
        Check(!_viewport.HasPendingFormEntry && Form.HasUnsavedEntries && (await FieldAsync("name")).Value == "Zhang Wei 张伟" && _viewport.IsFillingIn, "and can be handed over without leaving the field");
        box.Text = "Zhang Wei";

        // Through the whole form and back.
        var forward = new List<string> { "name@0" };
        while (forward.Count < 40)
        {
            string from = Where;
            Press(VirtualKey.Tab);
            if (!await UntilAsync(() => !_viewport.IsFillingIn || Where != from && _viewport.FormInput is not null)) { forward.Add("stuck at " + Where); break; }
            if (_viewport.FormFieldInUse is not { } f) break;
            forward.Add($"{f.Name}@{f.PageIndex}");
        }
        const string All = "name@0 notes@0 code@0 secret@0 agree@0 size@0 country@0 city@0 colour@0 toppings@0 total@0 shared@0 shared@1 upper@1 a@2 b@2 c@2 d@2";
        Check(string.Join(' ', forward) == All, "Tab: " + string.Join(' ', forward));
        Check(!_viewport.IsFillingIn && (await FieldAsync("name")).Value == "Zhang Wei", "leaving a field enters it, and Tab leaves the form after the last one");

        await ClickAsync("d", 2);
        var back = new List<string> { "d@2" };
        while (back.Count < 40)
        {
            string from = Where;
            Press(VirtualKey.Tab, shift: true);
            if (!await UntilAsync(() => !_viewport.IsFillingIn || Where != from && _viewport.FormInput is not null)) { back.Add("stuck at " + Where); break; }
            if (_viewport.FormFieldInUse is not { } f) break;
            back.Add($"{f.Name}@{f.PageIndex}");
        }
        back.Reverse();
        Check(string.Join(' ', back) == All, "Shift+Tab: " + string.Join(' ', back));

        // Faster than the fields come up: nothing typed is lost, or ends up in the field before.
        await ClickAsync("name");
        box = (TextBox)_viewport.FormInput!;
        box.SelectAll();
        Press(VirtualKey.Tab);
        box.SelectedText = "ne";
        await OnFieldAsync("notes");
        Check((await FieldAsync("name")).Value == "Zhang Wei" && _viewport.FormInput is TextBox { Text: "ne" }, $"typed ahead: goes to the next field ({(await FieldAsync("name")).Value}, {(_viewport.FormInput as TextBox)?.Text})");
        for (int i = 0; i < 3; i++) Press(VirtualKey.Tab);
        bool there = await OnFieldAsync("agree");
        Check(there && (await FieldAsync("notes")).Value == "ne", $"Tab three times in a row goes three fields on ({Where})");
        await ClickAsync("notes");
        ((TextBox)_viewport.FormInput!).Text = "";
        Press(VirtualKey.Enter);
        _viewport.Focus(FocusState.Programmatic);
        await UntilAsync(() => !_viewport.IsFillingIn);

        // Each field reached by key is brought into view.
        await ResetAsync(2);
        await ClickAsync("name");
        bool seen = true;
        foreach (string next in new[] { "notes", "code", "secret", "agree", "size", "country" })
        {
            Press(VirtualKey.Tab);
            await OnFieldAsync(next);
            await RestAsync();
            var r = _viewport.PageToViewport(0, _viewport.FormFieldInUse!.Bounds)!.Value;
            seen &= r.Y >= 0 && r.Bottom <= ViewHeight && r.X >= 0 && (r.Right <= ViewWidth || r.Width > ViewWidth);
        }
        Check(seen, "the field with the focus is in view");
        await ResetAsync(1);

        // Escape and Enter.
        await ClickAsync("code");
        box = (TextBox)_viewport.FormInput!;
        Check(box.MaxLength == 5, $"a field takes no more characters than it holds ({box.MaxLength})");
        box.Text = "12345";
        bool enter = Press(VirtualKey.Enter);
        await _viewport.CommitFormEntryAsync();
        Check(enter && !_viewport.IsFillingIn && (await FieldAsync("code")).Value == "12345", "Enter finishes a line");
        await ClickAsync("code");
        ((TextBox)_viewport.FormInput!).Text = "9";
        bool escape = Press(VirtualKey.Escape);
        await _viewport.CommitFormEntryAsync();
        Check(escape && !_viewport.IsFillingIn && (await FieldAsync("code")).Value == "12345", "Escape leaves the field as it was");
        await ClickAsync("notes");
        box = (TextBox)_viewport.FormInput!;
        Check(!Press(VirtualKey.Enter) && box.AcceptsReturn, "Enter begins a new line where there can be several");
        box.Text = "one\rtwo";
        Press(VirtualKey.Tab);
        await OnFieldAsync("code");
        Check((await FieldAsync("notes")).Value.ReplaceLineEndings("|") == "one|two", $"several lines ({(await FieldAsync("notes")).Value.ReplaceLineEndings("|")})");
        await ClickAsync("secret");
        ((PasswordBox)_viewport.FormInput!).Password = "hush";
        Press(VirtualKey.Enter);
        await _viewport.CommitFormEntryAsync();
        Check((await FieldAsync("secret")).Value == "hush", "a password");

        // From the page, Tab goes on where the reader left off, unless that is out of view.
        _viewport.HandleKey(VirtualKey.Tab, false, false, false);
        bool on1 = await OnFieldAsync("agree");
        Press(VirtualKey.Escape);
        _viewport.HandleKey(VirtualKey.Tab, false, true, false);
        bool on2 = await OnFieldAsync("secret");
        Press(VirtualKey.Escape);
        await UntilAsync(() => !_viewport.IsFillingIn);
        _viewport.RestoreAnchor(new ViewAnchor(1, 0, 0, 1, ZoomMode.Custom));
        await Settle(200);
        _viewport.HandleKey(VirtualKey.Tab, false, false, false);
        bool on3 = await OnFieldAsync("shared", 1);
        Check(on1 && on2 && on3, $"Tab from the page goes on from the last field, or starts with the first in view ({on1}, {on2}, {on3}: {Where})");
        await ResetAsync(1);

        // Radio buttons are one stop, and the arrow keys choose among them.
        await ClickAsync("size", nth: 0);
        var chosen = new List<string>();
        foreach (var key in new[] { VirtualKey.Down, VirtualKey.Right, VirtualKey.Right, VirtualKey.Up })
        {
            int before = _viewport.FormFieldInUse!.Index;
            Press(key);
            await UntilAsync(() => _viewport.FormFieldInUse?.Index != before && _viewport.FormInput is not null);
            await _viewport.CommitFormEntryAsync();
            chosen.Add(string.Join('+', (await Form.GetFormFieldsAsync(0)).Where(f => f.Name == "size" && f.IsChecked).Select(f => f.ExportValue)));
        }
        Check(string.Join(' ', chosen) == "Medium Large Small Large", "arrow keys choose a radio button: " + string.Join(' ', chosen));
        Press(VirtualKey.Tab, shift: true);
        await OnFieldAsync("agree");
        Press(VirtualKey.Tab);
        await OnFieldAsync("size");
        Check(_viewport.FormFieldInUse is { ExportValue: "Large" }, $"Tab goes to the one that is chosen ({_viewport.FormFieldInUse?.ExportValue})");

        // A check box is worked by what Space does to the control.
        Press(VirtualKey.Tab, shift: true);
        await OnFieldAsync("agree");
        ((ToggleButton)_viewport.FormInput!).IsChecked = true;
        await _viewport.CommitFormEntryAsync();
        Check((await FieldAsync("agree")).IsChecked, "a check box is ticked");
        ((ToggleButton)_viewport.FormInput!).IsChecked = false;
        await _viewport.CommitFormEntryAsync();
        Check(!(await FieldAsync("agree")).IsChecked, "and cleared again");

        // Choices count at once.
        await ClickAsync("country");
        var combo = (ComboBox)_viewport.FormInput!;
        combo.IsDropDownOpen = false;
        combo.SelectedIndex = 1;
        await _viewport.CommitFormEntryAsync();
        Check((await FieldAsync("country")) is { Value: "fr", Selected: [1] } && _viewport.IsFillingIn, $"a choice is entered at once ({(await FieldAsync("country")).Value})");
        Press(VirtualKey.Tab);
        await OnFieldAsync("city");
        combo = (ComboBox)_viewport.FormInput!;
        await UntilAsync(() => combo.IsLoaded);
        combo.Text = "Lyon";
        Press(VirtualKey.Tab);
        await OnFieldAsync("colour");
        Check((await FieldAsync("city")).Value == "Lyon", $"text of one's own in a list that allows it ({(await FieldAsync("city")).Value})");
        ((ListView)_viewport.FormInput!).SelectedIndex = 2;
        await _viewport.CommitFormEntryAsync();
        Check((await FieldAsync("colour")).Selected is [2], "an option of a list");
        Press(VirtualKey.Tab);
        await OnFieldAsync("toppings");
        var list = (ListView)_viewport.FormInput!;
        list.SelectRange(new Microsoft.UI.Xaml.Data.ItemIndexRange(0, 1));
        list.SelectRange(new Microsoft.UI.Xaml.Data.ItemIndexRange(2, 1));
        Press(VirtualKey.Tab);
        await OnFieldAsync("total");
        Check((await FieldAsync("toppings")).Selected is [0, 2], $"several options of a list ({string.Join(',', (await FieldAsync("toppings")).Selected)})");
        Press(VirtualKey.Enter);
        await Settle(300);
        Capture("50-form-filled");

        // And it can be saved, with the original left alone.
        string copy = Path.Combine(_outDir, "form-copy.pdf");
        byte[] original = await File.ReadAllBytesAsync(Form.FilePath);
        await Form.SaveCopyAsync(copy, []);
        var saved = await PdfDocument.OpenAsync(copy);
        var fields = await saved.GetFormFieldsAsync(0);
        string Value(string name) => fields.First(f => f.Name == name).Value;
        Check(Value("name") == "Zhang Wei" && Value("city") == "Lyon" && Value("country") == "fr" && !Form.HasUnsavedEntries, $"saved: {Value("name")}, {Value("city")}, {Value("country")}");
        Check(original.AsEnumerable().SequenceEqual(await File.ReadAllBytesAsync(Form.FilePath)), "the original file is unchanged");
        saved.Release();
    }

    // ───────────────────────── mouse ─────────────────────────

    private async Task CheckFormMouseAsync()
    {
        await UntilAsync(() => _viewport.DiagnosticsSummary().Contains(" pending=0 "));
        Check(!_viewport.ClickFieldAt(new Point(PageOnScreen(0).X + 5, PageOnScreen(0).Y + 5)) && !_viewport.IsFillingIn, "a click beside the fields is none on a field");
        var locked = _viewport.PageToViewport(0, (await FieldAsync("fixed")).Bounds)!.Value;
        Check(!_viewport.ClickFieldAt(new Point(locked.X + 20, locked.Y + 5)), "nor is one on a field that is read-only");

        // Ticks appear on the page.
        var agree = await FieldAsync("agree");
        int empty = InkOnScreen(agree.Bounds);
        await ClickAsync("agree");
        await _viewport.CommitFormEntryAsync();
        await Settle(200);
        int ticked = InkOnScreen(agree.Bounds);
        await ClickAsync("agree");
        await _viewport.CommitFormEntryAsync();
        await Settle(200);
        Check(empty == 0 && ticked > 50 && InkOnScreen(agree.Bounds) == 0 && !(await FieldAsync("agree")).IsChecked, $"a click ticks a box and another clears it ({empty}, {ticked}, {InkOnScreen(agree.Bounds)} dark)");
        await ClickAsync("size", nth: 2);
        await _viewport.CommitFormEntryAsync();
        await ClickAsync("size", nth: 1);
        await _viewport.CommitFormEntryAsync();
        await ClickAsync("size", nth: 1);
        await _viewport.CommitFormEntryAsync();
        await Settle(200);
        var sizes = (await Form.GetFormFieldsAsync(0)).Where(f => f.Name == "size").ToList();
        Check(sizes.Select(f => f.IsChecked).SequenceEqual(new[] { false, true, false }) && InkOnScreen(sizes[1].Bounds) > 50 && InkOnScreen(sizes[2].Bounds) == 0, "one radio button at a time, and a second click leaves it");

        // The caret goes where the click was.
        await ClickAsync("name");
        ((TextBox)_viewport.FormInput!).Text = "WWWWWWWW";
        await ClickAsync("agree");
        await ClickAsync("name", x: 0.02);
        int start = ((TextBox)_viewport.FormInput!).SelectionStart;
        await ClickAsync("agree");
        await ClickAsync("name", x: 0.25);
        int between = ((TextBox)_viewport.FormInput!).SelectionStart;
        await ClickAsync("agree");
        await ClickAsync("name", x: 0.95);
        int end = ((TextBox)_viewport.FormInput!).SelectionStart;
        Check(start == 0 && between is > 1 and < 8 && end == 8, $"the caret goes to the character clicked ({start}, {between}, {end})");

        // Leaving a field never shows it empty.
        var name = await FieldAsync("name");
        int typed = InkOnScreen(name.Bounds), least = int.MaxValue, frames = 0;
        await ClickAsync("agree");
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 1500) { least = Math.Min(least, InkOnScreen(name.Bounds)); frames++; await Task.Delay(10); }
        Check(typed > 100 && least > typed / 3 && _viewport.FormControls == 1, $"a field left is never seen empty ({typed} dark, at least {least} in {frames} frames), and its control goes ({_viewport.FormControls} left)");

        // Lists.
        await ClickAsync("country");
        bool open = await UntilAsync(() => _viewport.FormInput is ComboBox { IsDropDownOpen: true });
        Check(open && _viewport.IsFillingIn, "a click opens a drop-down list");
        await Task.Delay(300);
        Capture("53-form-list");
        Check(_viewport.FormFieldInUse is { Name: "country" } && !Press(VirtualKey.Escape), "which keeps the field, and takes Escape for itself");
        ((ComboBox)_viewport.FormInput!).IsDropDownOpen = false;
        foreach (int row in new[] { 1, 2, 0 })
        {
            await ClickAsync("agree");
            var colour = await FieldAsync("colour");
            await ClickAsync("colour", y: (1.5 + (row + 0.5) * 12 * 1.11) / colour.Bounds.Height);
            await _viewport.CommitFormEntryAsync();
            Check((await FieldAsync("colour")).Selected is [var got] && got == row, $"a click chooses the row it is on ({row}: {string.Join(',', (await FieldAsync("colour")).Selected)})");
        }

        // Elsewhere: the entry stays, the field is left.
        await ClickAsync("code");
        ((TextBox)_viewport.FormInput!).Text = "777";
        _viewport.Focus(FocusState.Pointer);
        bool left = await UntilAsync(() => !_viewport.IsFillingIn);
        await _viewport.CommitFormEntryAsync();
        Check(left && (await FieldAsync("code")).Value == "777", $"a click elsewhere leaves the field and keeps the entry (left: {left}, {(await FieldAsync("code")).Value})");

        // A calculated field is told apart, once.
        var notices = new List<FormNotice>();
        void Heard(PdfViewport s, FormNotice n) => notices.Add(n);
        _viewport.FormNoticeRaised += Heard;
        bool total = await ClickAsync("total");
        await ClickAsync("agree");
        total &= await ClickAsync("total");
        _viewport.FormNoticeRaised -= Heard;
        Check(notices is [FormNotice.ScriptsAreNotRun], $"a field with a script says so once ({string.Join(',', notices)}; reached: {total}, scripted: {(await FieldAsync("total")).IsScripted})");
    }

    // ───────────────────────── faster than the fields come up ─────────────────────────

    /// <summary>What typing does with the focus where it is now.</summary>
    private void TypeFast(string text)
    {
        object? focused = FocusManager.GetFocusedElement(Content.XamlRoot);
        foreach (char c in text)
        {
            if (focused is TextBox box) { box.SelectedText = c.ToString(); box.Select(box.SelectionStart + box.SelectionLength, 0); }
            else if (focused is PasswordBox secret) secret.Password += c;
            else if (_viewport.TakeCharacter(c)) continue;
            else if (focused is ToggleButton toggle && c == ' ') toggle.IsChecked = toggle.IsChecked != true;
            else if (focused is ComboBox { IsEditable: false } combo) combo.SelectedIndex = combo.Items.ToList().FindIndex(o => o is string s && s.StartsWith(c));
        }
    }

    private async Task ClearFormAsync()
    {
        foreach (var field in await Form.GetFormFieldsAsync(0))
            if (field is { Kind: FormFieldKind.Text, IsReadOnly: false }) await Form.SetFieldTextAsync(field, "");
            else if (field.Kind == FormFieldKind.CheckBox && field.IsChecked) await Form.PressFieldAsync(field);
    }

    private async Task CheckFormHurryAsync()
    {
        // Text and Tab, at speeds that have the keys arrive before, while and after a field comes up.
        foreach (int pause in new[] { 0, 1, 4, 8, 16, 30, 60 })
        {
            await ClearFormAsync();
            await ClickAsync("name");
            foreach (string text in new[] { "ann", "note", "12", "pw", " ", "" })
            {
                foreach (char c in text) { TypeFast(c.ToString()); if (pause > 0) await Task.Delay(pause); }
                Press(VirtualKey.Tab);
                if (pause > 0) await Task.Delay(pause);
            }
            bool there = await OnFieldAsync("country");
            await _viewport.CommitFormEntryAsync();
            string got = string.Join('/', (await FieldAsync("name")).Value, (await FieldAsync("notes")).Value, (await FieldAsync("code")).Value, (await FieldAsync("secret")).Value, (await FieldAsync("agree")).IsChecked);
            Check(there && got == "ann/note/12/pw/True", $"typed with {pause} ms between the keys, everything is in its field ({got}, {Where})");
            Press(VirtualKey.Escape);
            await UntilAsync(() => !_viewport.IsFillingIn);
        }

        // The same from fields without text, over lists, which take longest to come up.
        foreach (int pause in new[] { 0, 1, 5, 20 })
        {
            await ClearFormAsync();
            await ClickAsync("agree");
            foreach (string text in new[] { " ", "", "F", "Lyon", "", "", "sum", "both" })
            {
                TypeFast(text);
                if (pause > 0) await Task.Delay(pause);
                if (text != "both") Press(VirtualKey.Tab);
                if (pause > 0) await Task.Delay(pause);
            }
            bool there = await OnFieldAsync("shared");
            await _viewport.CommitFormEntryAsync();
            string got = string.Join('/', (await FieldAsync("country")).Value, (await FieldAsync("city")).Value, (await FieldAsync("total")).Value, (await FieldAsync("shared")).Value);
            Check(there && got == "fr/Lyon/sum/both", $"over lists with {pause} ms between them ({got}, {Where})");
            Press(VirtualKey.Escape);
            await UntilAsync(() => !_viewport.IsFillingIn);
            await Form.SetFieldSelectionAsync(await FieldAsync("country"), new[] { 2 });
            await Form.SetFieldTextAsync(await FieldAsync("city"), "");
        }

        // Keys that end the entry come after what was typed before them, and may come early too.
        await ClearFormAsync();
        await ClickAsync("name");
        Press(VirtualKey.Tab);
        Press(VirtualKey.Tab);
        TypeFast("345");
        Press(VirtualKey.Enter);
        await _viewport.CommitFormEntryAsync();
        Check(await UntilAsync(() => !_viewport.IsFillingIn) && (await FieldAsync("code")).Value == "345", $"Tab, Tab, text, Enter ({(await FieldAsync("code")).Value}, {Where})");
        await ClickAsync("name");
        Press(VirtualKey.Tab);
        TypeFast("a");
        Press(VirtualKey.Enter);
        TypeFast("b");
        await OnFieldAsync("notes");
        await _viewport.CommitFormEntryAsync();
        Check((await FieldAsync("notes")).Value.ReplaceLineEndings("|") == "a|b", $"Enter in a field with several lines ({(await FieldAsync("notes")).Value.ReplaceLineEndings("|")})");
        Press(VirtualKey.Enter);
        _viewport.Focus(FocusState.Programmatic);
        await UntilAsync(() => !_viewport.IsFillingIn);

        // Clicks one right after the other, and something that ends it all right after those.
        await ClearFormAsync();
        bool Click(FormField f) { var r = _viewport.PageToViewport(0, f.Bounds)!.Value; return _viewport.ClickFieldAt(new Point(r.X + r.Width / 2, r.Y + r.Height / 2)); }
        var (agree, size, name) = (await FieldAsync("agree"), await FieldAsync("size", nth: 2), await FieldAsync("name"));
        bool hit = Click(name) & Click(agree) & Click(size) & Click(name);
        bool pending = _viewport.HasPendingFormEntry;
        TypeFast("x");
        await _viewport.CommitFormEntryAsync();
        Check(hit && pending && (await FieldAsync("agree")).IsChecked && (await FieldAsync("size", nth: 2)).IsChecked && (await FieldAsync("name")).Value == "x",
            $"clicks in quick succession all count, and so does the text after them ({(await FieldAsync("agree")).IsChecked}, {(await FieldAsync("size", nth: 2)).IsChecked}, {(await FieldAsync("name")).Value})");
        Press(VirtualKey.Escape);
        await UntilAsync(() => !_viewport.IsFillingIn);

        // The reader goes elsewhere before the field is there: it must not fetch the focus back, or drop anything.
        var elsewhere = new TextBox { VerticalAlignment = VerticalAlignment.Bottom, Width = 100 };
        ((Grid)Content).Children.Add(elsewhere);
        try
        {
            await UntilAsync(() => elsewhere.IsLoaded);
            await ClearFormAsync();
            await ClickAsync("name");
            Press(VirtualKey.Tab);
            TypeFast("late");
            elsewhere.Focus(FocusState.Programmatic);
            await _viewport.CommitFormEntryAsync();
            await Task.Delay(200);
            Check((await FieldAsync("notes")).Value == "late" && !_viewport.IsFillingIn && elsewhere.FocusState != FocusState.Unfocused, $"going elsewhere at once keeps the text, and the focus there ({(await FieldAsync("notes")).Value}, {Where})");
            await ClickAsync("name");
            ((TextBox)_viewport.FormInput!).Text = "Zhang Wei";
            await ClickAsync("agree");
            var r = _viewport.PageToViewport(0, name.Bounds)!.Value;
            _viewport.ClickFieldAt(new Point(r.Right - 5, r.Y + r.Height / 2));
            TypeFast(" Jr");
            elsewhere.Focus(FocusState.Programmatic);
            await _viewport.CommitFormEntryAsync();
            await Task.Delay(200);
            Check((await FieldAsync("name")).Value == "Zhang Wei Jr" && !_viewport.IsFillingIn, $"after a click the text goes where the click was ({(await FieldAsync("name")).Value}, {Where})");
            bool was = (await FieldAsync("agree")).IsChecked;
            Click(await FieldAsync("agree"));
            elsewhere.Focus(FocusState.Programmatic);
            await _viewport.CommitFormEntryAsync();
            await Task.Delay(200);
            Check((await FieldAsync("agree")).IsChecked != was && !_viewport.IsFillingIn && elsewhere.FocusState != FocusState.Unfocused, $"a click followed by that counts ({Where})");
        }
        finally { ((Grid)Content).Children.Remove(elsewhere); }

        // The field goes away between being put on the page and getting the keyboard.
        foreach (bool present in new[] { true, false })
        {
            bool caught = false;
            for (int go = 0; go < 5 && !caught; go++) // the moment is short, and can be missed
            {
                await ClearFormAsync();
                await ClickAsync("name");
                Press(VirtualKey.Tab);
                TypeFast("kept");
                for (long start = Environment.TickCount64; !caught && _viewport.FormFieldInUse?.Name != "notes" && Environment.TickCount64 - start < 3000;)
                {
                    await Task.Yield();
                    caught = _viewport is { FormFieldInUse.Name: "notes", FormInput: null };
                }
            }
            if (present) _viewport.IsPresenting = true; else ((Grid)Content).Children.Remove(_viewport);
            await _viewport.CommitFormEntryAsync();
            await Task.Delay(200);
            Check(caught && (await FieldAsync("notes")).Value == "kept" && !_viewport.IsFillingIn, $"{(present ? "presenting" : "taking the view away")} just before the field is ready keeps the text ({(await FieldAsync("notes")).Value}, {Where}, in time: {caught})");
            if (present) _viewport.IsPresenting = false; else ((Grid)Content).Children.Add(_viewport);
            await Settle(300);
        }

        // Escape takes back what was typed for the field, also when it was early.
        await ClearFormAsync();
        await ClickAsync("name");
        Press(VirtualKey.Tab);
        TypeFast("no");
        Press(VirtualKey.Escape);
        await _viewport.CommitFormEntryAsync();
        Check((await FieldAsync("notes")).Value == "" && !_viewport.IsFillingIn, $"text and Escape, both early ({(await FieldAsync("notes")).Value}, {Where})");

        // A password that is there already stays in its field, however fast the reader goes past it.
        await ClearFormAsync();
        await Form.SetFieldTextAsync(await FieldAsync("secret"), "old");
        await ClickAsync("code");
        Press(VirtualKey.Tab);
        Press(VirtualKey.Escape);
        Click(await FieldAsync("name"));
        await _viewport.CommitFormEntryAsync();
        await Task.Delay(100);
        Check((await FieldAsync("name")).Value == "" && (await FieldAsync("secret")).Value == "old", $"past a password and back to a text field ({(await FieldAsync("name")).Value}, {(await FieldAsync("secret")).Value}, {Where})");
        Click(await FieldAsync("secret"));
        TypeFast("new");
        _viewport.IsPresenting = true;
        await _viewport.CommitFormEntryAsync();
        await Task.Delay(200);
        Check((await FieldAsync("secret")).Value == "new", $"typing replaces a password, also when its field never comes up ({(await FieldAsync("secret")).Value})");
        _viewport.IsPresenting = false;
        await Settle(300);

        // Characters that a text box or the document changes on the way must not look like something new for ever.
        await ClickAsync("notes");
        ((TextBox)_viewport.FormInput!).Text = "a\u2028b\u0085c\fd\ne";
        await _viewport.CommitFormEntryAsync();
        await Task.Delay(100);
        Check(!_viewport.HasPendingFormEntry && _viewport.IsFillingIn, "unusual line separators are entered once");
        Press(VirtualKey.Escape);
    }

    // ───────────────────────── scrolled lists, damaged pages ─────────────────────────

    private async Task CheckOddFormAsync()
    {
        const double Row = 12 * 1.11;
        async Task<string> PickAsync(string name, int row, bool ctrl = false)
        {
            var field = await FieldAsync(name);
            var r = _viewport.PageToViewport(0, field.Bounds)!.Value;
            await UntilAsync(() => _viewport.ClickFieldAt(new Point(r.X + r.Width / 2, r.Y + r.Height * (1.5 + (row + 0.5) * Row) / field.Bounds.Height), ctrl), 1000);
            await OnFieldAsync(name);
            await _viewport.CommitFormEntryAsync();
            // Its rows are where the page has them.
            var list = (ListView)_viewport.FormInput!;
            var top = (ListViewItem)list.Items[field.TopOption];
            await Task.Delay(100);
            double y = top.TransformToVisual(list).TransformPoint(new Point(0, 0)).Y;
            string chosen = string.Join(',', (await FieldAsync(name)).Selected) + (Near(y, 0, 2) ? "" : $" (row {field.TopOption} at {y:0.#})");
            Capture($"55-form-odd-{name}");
            Press(VirtualKey.Escape);
            await UntilAsync(() => !_viewport.IsFillingIn && _viewport.FormControls == 0);
            await Settle(100);
            return chosen;
        }
        Capture("55-form-odd");
        int expected = (await FieldAsync("many")).TopOption + 1;
        string got = await PickAsync("many", 1);
        Check(got == $"{expected}", $"a click in a scrolled list chooses the option seen there ({got} for {expected})");
        Capture("55-form-odd-after");
        expected = (await FieldAsync("many")).TopOption + 2;
        got = await PickAsync("many", 2);
        Check(got == $"{expected}", $"and again after it was filled in ({got} for {expected})");

        got = await PickAsync("several", 2, ctrl: true);
        Check(got == "3,4,5", $"Ctrl and a click add an option ({got})");
        int offset = (await FieldAsync("several")).TopOption;
        got = await PickAsync("several", 3 - offset, ctrl: true);
        Check(got == "4,5", $"or take one away ({got})");
        offset = (await FieldAsync("several")).TopOption;
        got = await PickAsync("several", 4 - offset);
        Check(got == "4", $"a plain click leaves only that one ({got})");

        // Page 2 cannot be read. Its fields are passed over, both ways, with what is typed meanwhile.
        await ClickAsync("before");
        Press(VirtualKey.Tab);
        TypeFast("beyond");
        bool on = await OnFieldAsync("after", 2);
        await _viewport.CommitFormEntryAsync();
        Check(on && (await FieldAsync("after", 2)).Value == "beyond", $"Tab passes over a page that cannot be read ({Where})");
        Press(VirtualKey.Tab, shift: true);
        Check(await OnFieldAsync("before"), $"and back ({Where})");

        // Hundreds of pages without a field follow the last one. Saving does not wait until they have been searched.
        Press(VirtualKey.Tab);
        await OnFieldAsync("after", 2);
        Press(VirtualKey.Tab);
        await _viewport.CommitFormEntryAsync();
        Check(_viewport.FormFieldInUse is { Name: "after" }, $"a search for the next field gives way to saving ({Where})");
        Press(VirtualKey.Tab);
        Check(await UntilAsync(() => !_viewport.IsFillingIn, 5000), "and otherwise ends with leaving the form");
    }

    // ───────────────────────── zoom, rotation, themes, other revisions ─────────────────────────

    private bool Covers(PdfRect bounds, int page, out string detail)
    {
        var field = _viewport.PageToViewport(page, bounds)!.Value;
        var frame = (FrameworkElement)Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(_viewport.FormInput!);
        while (frame is not Border { BorderThickness.Left: 1.5 }) frame = (FrameworkElement)Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(frame);
        var r = frame.TransformToVisual(_viewport).TransformBounds(new Rect(0, 0, frame.ActualWidth, frame.ActualHeight));
        detail = $"({r.X:0.#},{r.Y:0.#} {r.Width:0.#}x{r.Height:0.#}) over ({field.X:0.#},{field.Y:0.#} {field.Width:0.#}x{field.Height:0.#})";
        return Near(r.X, field.X, 1.5) && Near(r.Y, field.Y, 1.5) && Near(r.Width, field.Width, 1.5) && Near(r.Height, field.Height, 1.5);
    }

    /// <summary>The control hides the field below it, and has its text where the page has it.</summary>
    private async Task CheckFormCoverAsync(string name)
    {
        var field = await FieldAsync(name);
        var r = _viewport.TransformToVisual(Content).TransformBounds(_viewport.PageToViewport(0, field.Bounds)!.Value);
        var page = Grab();
        await ClickAsync(name);
        await OnFieldAsync(name);
        if (_viewport.FormInput is ComboBox combo) { combo.IsDropDownOpen = false; await Task.Delay(300); }
        if (FocusManager.GetFocusedElement(Content.XamlRoot) is TextBox text) text.Select(text.Text.Length, 0); // a selection has other colours
        await Task.Delay(500);
        var control = Grab();
        Capture($"54-form-cover-{name}-{_viewport.Zoom:0.##}");
        // There is no text at the bottom right of these fields, or before the arrow of a drop-down list.
        int lightest = 255;
        double right = r.Right - (field.Kind == FormFieldKind.ComboBox ? 40 : 0);
        for (double x = right - 20; x < right - 3; x += 2)
            for (double y = r.Bottom - 10; y < r.Bottom - 3; y += 2) lightest = Math.Min(lightest, control.Grey(x, y));
        var (was, now) = (Ink(page), Ink(control));
        Check(lightest == 255, $"{name} at {_viewport.Zoom:0.##}: the control hides the field ({lightest} of 255)");
        Check(Near(was.X, now.X, 2) && Near(was.Y, now.Y, 2) && Near(was.Height, now.Height, 2), $"{name} at {_viewport.Zoom:0.##}: its text is where the page has it ({now.X:0.#},{now.Y:0.#} {now.Height:0.#} high for {was.X:0.#},{was.Y:0.#} {was.Height:0.#} high)");
        Press(VirtualKey.Escape);
        await UntilAsync(() => !_viewport.IsFillingIn && _viewport.FormControls == 0);

        // The top left corner of the first letter, relative to the field, and its height. Further on there may be the caret.
        Rect Ink(Shot shot)
        {
            double left = 1000, top = 1000, bottom = 0, step = 1 / shot.Scale;
            for (double y = r.Y + 3; y < Math.Min(r.Bottom - 3, r.Y + 20 * _viewport.Zoom); y += step)
                for (double x = r.X + 3; x < r.X + 9; x += step)
                    if (shot.Grey(x, y) is >= 0 and < 150) (left, top, bottom) = (Math.Min(left, x - r.X), Math.Min(top, y - r.Y), Math.Max(bottom, y - r.Y));
            return new Rect(left, top, 1, Math.Max(0, bottom - top));
        }
    }

    private async Task CheckFormViewAsync()
    {
        await Form.SetFieldTextAsync(await FieldAsync("name"), "Hxg");
        await Form.SetFieldTextAsync(await FieldAsync("notes"), "Hxg");
        await Form.SetFieldTextAsync(await FieldAsync("city"), "Hxg");
        await Form.SetFieldSelectionAsync(await FieldAsync("country"), new[] { 1 });
        foreach (double zoom in new[] { 1, 0.94 })
        {
            _viewport.RestoreAnchor(new ViewAnchor(0, 0, 0, zoom, ZoomMode.Custom));
            await Settle(300);
            foreach (string covered in new[] { "name", "notes", "country", "city", "colour", "toppings" }) await CheckFormCoverAsync(covered);
        }

        await ClickAsync("name");
        ((TextBox)_viewport.FormInput!).Text = "Aligned";
        var name = await FieldAsync("name");
        foreach (double zoom in new[] { 1, 0.6, 2.4 })
        {
            _viewport.RestoreAnchor(new ViewAnchor(0, 0, 0, zoom, ZoomMode.Custom));
            await Settle(200);
            Check(Covers(name.Bounds, 0, out string detail), $"zoom {zoom}: the control is on its field {detail}");
        }
        Capture("51-form-zoomed");
        foreach (var rotation in new[] { PageRotation.Half, PageRotation.Quarter, PageRotation.None })
        {
            _viewport.Rotation = rotation;
            await Settle(200);
            var r = _viewport.PageToViewport(0, name.Bounds)!.Value;
            var input = _viewport.FormInput!.TransformToVisual(_viewport).TransformBounds(new Rect(0, 0, _viewport.FormInput.ActualWidth, _viewport.FormInput.ActualHeight));
            bool upright = rotation != PageRotation.Quarter;
            Check(upright ? Covers(name.Bounds, 0, out _) : input.Width > input.Height && input.Y > r.Y - 2 && input.Bottom < r.Bottom + 2,
                $"turned {rotation}: the control is on its field, upright ({input.Width:0.#}x{input.Height:0.#} at {input.X:0.#},{input.Y:0.#}; field {r.X:0.#},{r.Y:0.#} {r.Width:0.#}x{r.Height:0.#})");
        }
        Check(((TextBox)_viewport.FormInput!).Text == "Aligned" && _viewport.IsFillingIn, "zooming and turning keep what is being typed");

        // What was entered shows at every zoom and rotation, also where bitmaps were kept from before.
        await ResetAsync(1);
        var agree = await FieldAsync("agree");
        (double, PageRotation)[] views = [(1, PageRotation.None), (1.6, PageRotation.None), (1, PageRotation.Half)];
        async Task ShowAsync((double Zoom, PageRotation Rotation) v)
        {
            _viewport.Rotation = v.Rotation;
            _viewport.RestoreAnchor(new ViewAnchor(0, 0, v.Rotation == PageRotation.Half ? 0 : 60, v.Zoom, ZoomMode.Custom));
            await Settle(250);
        }
        foreach (var v in views) await ShowAsync(v);
        await ResetAsync(1);
        await ClickAsync("agree");
        await _viewport.CommitFormEntryAsync();
        var ink = new List<int>();
        foreach (var v in views) { await ShowAsync(v); ink.Add(InkOnScreen(agree.Bounds)); }
        Check(ink.All(i => i > 50), $"an entry shows in every view that was drawn before ({string.Join(", ", ink)} dark)");
        var thumb = await PageThumbnails.RenderAsync(Form, 0, 400);
        Check(thumb is not null, "and there is a thumbnail of it");
        await ResetAsync(1);

        // Ticked while the page is still being drawn.
        bool right = true;
        for (int i = 0; i < 6; i++)
        {
            _viewport.RestoreAnchor(new ViewAnchor(0, 0, 0, 1.1 + i * 0.07, ZoomMode.Custom));
            await Task.Delay(i * 6);
            bool was = (await FieldAsync("agree")).IsChecked;
            await Form.PressFieldAsync(await FieldAsync("agree"));
            await Settle(200);
            right &= InkOnScreen(agree.Bounds) > 50 == !was;
        }
        Check(right, "ticked while the page is being drawn, it is drawn as it is now");

        // Night.
        await ResetAsync(1);
        await ClickAsync("code");
        _viewport.Appearance = PageAppearance.Night;
        await Settle(300);
        Capture("52-form-night");
        var code = _viewport.PageToViewport(0, (await FieldAsync("code")).Bounds)!.Value;
        int grey = Grab().Grey(code.Right - 12, code.Y + code.Height / 2);
        Check(grey is >= 0 and < 90 && _viewport.FormInput!.ActualTheme == ElementTheme.Dark, $"at night the field is dark too ({grey})");
        _viewport.Appearance = PageAppearance.Original;

        // Everything that takes the field away keeps what was typed.
        ((TextBox)_viewport.FormInput!).Text = "1";
        _viewport.IsPresenting = true;
        await _viewport.CommitFormEntryAsync();
        Check(!_viewport.IsFillingIn && (await FieldAsync("code")).Value == "1", "presenting ends the entry and keeps it");
        await Settle(300);
        var shown = _viewport.PageToViewport(0, agree.Bounds)!.Value;
        Check(!_viewport.ClickFieldAt(new Point(shown.X + shown.Width / 2, shown.Y + shown.Height / 2)), "and a click while presenting is none on a field");
        _viewport.IsPresenting = false;
        await Settle(300);
        await ClickAsync("code");
        ((TextBox)_viewport.FormInput!).Text = "2";
        var root = (Grid)Content;
        root.Children.Remove(_viewport);
        await Task.Delay(200);
        Check(!_viewport.IsFillingIn && (await FieldAsync("code")).Value == "2", "so does taking the view out of the window");
        root.Children.Add(_viewport);
        await Settle(300);

        // Another revision of the file.
        var old = Form;
        old.AddRef();
        await ClickAsync("code");
        ((TextBox)_viewport.FormInput!).Text = "3";
        var again = await old.ReopenAsync();
        _viewport.ReplaceDocument(again);
        again.Release();
        await Settle(300);
        Check(!_viewport.IsFillingIn && _viewport.FormControls == 0 && !Form.HasUnsavedEntries && (await FieldAsync("code")).Value == "" && old.HasUnsavedEntries, "another revision starts without the entries");
        old.Release();
        Check(await ClickAsync("code"), "and can be filled in");
        Press(VirtualKey.Escape);
    }

    private async Task CheckFormTwoViewsAsync()
    {
        // The same document side by side, as in a split window.
        var root = (Grid)Content;
        var other = new PdfViewport { Document = Form };
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(other, 1);
        root.Children.Add(other);
        try
        {
            await ResetAsync(0.6);
            other.RestoreAnchor(new ViewAnchor(0, 0, 0, 0.6, ZoomMode.Custom));
            await Settle(400);
            var name = await FieldAsync("name");
            int before = InkOnScreen(name.Bounds, view: other);
            await ClickAsync("name");
            ((TextBox)_viewport.FormInput!).Text = "WWWWMMMMWWWWMMMM";
            Press(VirtualKey.Enter);
            await _viewport.CommitFormEntryAsync();
            await Settle(400);
            Check(before == 0 && InkOnScreen(name.Bounds, view: other) > 20, $"an entry shows in the other view too ({before} -> {InkOnScreen(name.Bounds, view: other)} dark)");

            // The same field in both: only one can have the focus, and the later entry holds.
            await ClickAsync("name");
            ((TextBox)_viewport.FormInput!).Text = "First";
            var r = other.PageToViewport(0, name.Bounds)!.Value;
            other.ClickFieldAt(new Point(r.X + r.Width / 2, r.Y + r.Height / 2));
            bool moved = await UntilAsync(() => other.FormInput is not null && !_viewport.IsFillingIn);
            await _viewport.CommitFormEntryAsync();
            await UntilAsync(() => other.FormInput is TextBox { Text: "First" });
            Check(moved && other.FormInput is TextBox { Text: "First" }, $"going to the other view ends the entry here and shows it there (moved: {moved}, {(other.FormInput as TextBox)?.Text})");
            if (other.FormInput is TextBox box) box.Text = "Second";
            other.HandleFormKey(VirtualKey.Enter, false, false, false);
            await other.CommitFormEntryAsync();
            Check((await FieldAsync("name")).Value == "Second", $"the later entry holds ({(await FieldAsync("name")).Value})");
        }
        finally
        {
            root.Children.Remove(other);
            root.ColumnDefinitions.Clear();
            other.Close();
        }
    }

    private async Task CheckFormNoticesAsync(string path)
    {
        foreach (var (name, expected) in new[] { ("form-Xfa.pdf", FormNotice.XfaCannotBeFilledIn), ("form-Signed.pdf", FormNotice.SignedCannotBeFilledIn), ("form-Restricted.pdf", FormNotice.RestrictedCannotBeFilledIn) })
            await WithFormAsync(path, name, async () =>
            {
                var notices = new List<FormNotice>();
                void Heard(PdfViewport s, FormNotice n) => notices.Add(n);
                _viewport.FormNoticeRaised += Heard;
                var r = _viewport.PageToViewport(0, (await Form.GetFormFieldsAsync(0))[0].Bounds)!.Value; // names can be encrypted
                bool hit = _viewport.ClickFieldAt(new Point(r.X + 20, r.Y + 10));
                bool tab = _viewport.HandleKey(VirtualKey.Tab, false, false, false);
                await Task.Delay(200);
                _viewport.FormNoticeRaised -= Heard;
                Check(hit && !tab && notices is [var one] && one == expected && !_viewport.IsFillingIn && Grab() is var shot && InkOnScreen(new PdfRect(60, 35, 200, 30), shot: shot) > 30,
                    $"{name}: readable, and says that it cannot be filled in ({string.Join(',', notices)})");
            });
    }
}
