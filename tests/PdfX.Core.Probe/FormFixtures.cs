using System.Security.Cryptography;
using System.Text;

namespace PdfX.Core.Probe;

internal enum FormVariant { Plain, Xfa, Signed, Unsigned, Restricted, SharedByThree }

internal static partial class Fixtures
{
    /// <summary>
    /// Three pages. The first has every kind of field, all empty; positions are user space, so top-left
    /// y is 792 minus them. The second is turned (/Rotate 90). The third asks for its fields row by row.
    /// </summary>
    public static void WriteBlankForm(string path, FormVariant variant = FormVariant.Plain)
    {
        // With every permission but changing, annotating and filling in; readable without a password.
        const int Permissions = -300;
        byte[] id = MD5.HashData(Encoding.ASCII.GetBytes(path)), owner = ComputeOwnerKey("owner", "");
        byte[] fileKey = MD5.HashData([.. Pad(""), .. owner, .. BitConverter.GetBytes(Permissions), .. id])[..5];

        var w = new PdfWriter { EncryptionKey = variant == FormVariant.Restricted ? fileKey : null };
        int catalog = w.Reserve(), pages = w.Reserve(), font = w.Reserve(), symbols = w.Reserve(), first = w.Reserve(), second = w.Reserve(), third = w.Reserve();
        w.Set(font, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        w.Set(symbols, "<< /Type /Font /Subtype /Type1 /BaseFont /ZapfDingbats >>");
        int Look(int size, string content) => w.AddStream($"/Type /XObject /Subtype /Form /BBox [0 0 {size} {size}] /Resources << >>", Encoding.Latin1.GetBytes(content));
        int on = Look(20, "0 g 4 4 12 12 re f"), off = Look(20, "");

        var fields = new List<int>();
        var onPage = new Dictionary<int, List<int>> { [first] = [], [second] = [], [third] = [] };
        const string Border = "/MK << /BC [0.6 0.6 0.6] >> /BS << /W 1 /S /S >>";
        int Widget(int page, string rect, string entries)
        {
            int n = w.Add($"<< /Type /Annot /Subtype /Widget /F 4 /P {page} 0 R /Rect [{rect}] {entries} >>");
            onPage[page].Add(n);
            return n;
        }
        void Field(int page, string rect, string entries) => fields.Add(Widget(page, rect, entries));
        // A field with several widgets: they point to their parent, so the parent's number comes first.
        void Group(string entries, params (int Page, string Rect, string Entries)[] widgets)
        {
            int parent = w.Reserve();
            var kids = widgets.Select(k => Widget(k.Page, k.Rect, $"/Parent {parent} 0 R {k.Entries}")).ToList();
            w.Set(parent, $"<< {entries} /Kids [{string.Join(' ', kids.Select(k => $"{k} 0 R"))}] >>");
            fields.Add(parent);
        }
        const string Text = "/FT /Tx /DA (/F1 12 Tf 0 g)", Choice = "/FT /Ch /DA (/F1 12 Tf 0 g)";
        string Button(string state) => $"/AS /Off /AP << /N << /{state} {on} 0 R /Off {off} 0 R >> >>";

        Field(first, "100 700 300 720", $"{Text} /T (name) /TU (Full name) {Border}");
        Field(first, "100 600 300 680", $"{Text} /T (notes) /Ff 4096 {Border}");
        Field(first, "350 700 450 720", $"{Text} /T (code) /MaxLen 5 {Border}");
        Field(first, "350 660 450 680", $"{Text} /T (secret) /Ff 8192 {Border}");
        Field(first, "100 560 120 580", $"/FT /Btn /T (agree) /V /Off {Button("Yes")}");
        Group("/FT /Btn /Ff 49152 /T (size) /V /Off",
            (first, "100 520 120 540", Button("Small")), (first, "140 520 160 540", Button("Medium")), (first, "180 520 200 540", Button("Large")));
        Field(first, "100 480 300 500", $"{Choice} /Ff 131072 /T (country) /Opt [[(cn) (China)] [(fr) (France)] [(es) (Spain)]] {Border}");
        Field(first, "350 480 500 500", $"{Choice} /Ff 393216 /T (city) /Opt [(Beijing) (Paris)] {Border}");
        Field(first, "100 400 200 460", $"{Choice} /T (colour) /Opt [(Red) (Green) (Blue)] {Border}");
        Field(first, "350 400 450 460", $"{Choice} /Ff 2097152 /T (toppings) /Opt [(Cheese) (Olives) (Basil)] {Border}");
        Field(first, "100 360 300 380", $"{Text} /Ff 1 /T (fixed) /V (Set) {Border}");
        Field(first, "350 360 450 380", $"{Text} /T (total) {Border} /AA << /C << /S /JavaScript /JS (AFSimple_Calculate\\(\"SUM\", \"a\"\\);) >> >>");
        // As in most forms, what it looks like is in the file too, and would go on being shown if nobody changed it.
        string empty = $"{Border} /AP << /N {w.AddStream("/Type /XObject /Subtype /Form /BBox [0 0 200 20] /Resources << >>", "0.6 G 0.5 0.5 199 19 re S"u8.ToArray())} 0 R >>";
        (int, string, string)[] shared = [(first, "100 320 300 340", empty), (second, "100 100 300 120", empty)];
        Group($"{Text} /T (shared) /MaxLen 8", variant == FormVariant.SharedByThree ? [.. shared, (third, "100 100 300 120", empty)] : shared);
        Field(first, "350 320 450 340", $"/FT /Btn /Ff 65536 /T (send) {Border}");
        Field(first, "500 700 600 720", $"{Text} /T (hidden) /F 2");
        Field(second, "300 500 320 700", $"{Text} /T (upper) {Border}");
        foreach (var (letter, x, y) in new[] { ('d', 300, 600), ('b', 300, 700), ('c', 100, 600), ('a', 100, 700) })
            Field(third, $"{x} {y} {x + 100} {y + 20}", $"{Text} /T ({letter}) {Border}");
        if (variant is FormVariant.Signed or FormVariant.Unsigned)
            Field(first, "100 200 300 240", $"/FT /Sig /T (signature) {(variant == FormVariant.Signed ? "/V << /Type /Sig /Filter /Adobe.PPKLite /SubFilter /adbe.pkcs7.detached /ByteRange [0 0 0 0] /Contents <0102030405> >>" : "")}");
        int xfa = variant == FormVariant.Xfa ? w.AddStream("", "<xdp:xdp xmlns:xdp=\"http://ns.adobe.com/xdp/\"/>"u8.ToArray()) : 0;

        string Annots(int page) => $"/Annots [{string.Join(' ', onPage[page].Select(n => $"{n} 0 R"))}]";
        AddPage(w, first, pages, $"<< /Font << /F1 {font} 0 R >> >>", Fixtures.Text(72, 740, "A blank form"), Annots(first));
        // A font of its own, the widths of which are elsewhere in the file: without them PDFium sets the text differently.
        int widths = w.Add($"[{string.Join(' ', Enumerable.Repeat(700, 95))}]");
        int wide = w.Add($"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding /FirstChar 32 /LastChar 126 /Widths {widths} 0 R >>");
        AddPage(w, second, pages, $"<< /Font << /F1 {wide} 0 R >> >>", Fixtures.Text(72, 740, "Second page"), $"/Rotate 90 {Annots(second)}");
        AddPage(w, third, pages, $"<< /Font << /F1 {(variant == FormVariant.SharedByThree ? wide : font)} 0 R >> >>", Fixtures.Text(72, 740, "Third page"), $"/Tabs /R {Annots(third)}");
        w.Set(pages, $"<< /Type /Pages /Kids [{first} 0 R {second} 0 R {third} 0 R] /Count 3 >>");
        w.Set(catalog, $"<< /Type /Catalog /Pages {pages} 0 R /AcroForm << /Fields [{string.Join(' ', fields.Select(n => $"{n} 0 R"))}] "
            + $"/DR << /Font << /F1 {font} 0 R /ZaDb {symbols} 0 R >> >> /DA (/F1 12 Tf 0 g) {(xfa != 0 ? $"/XFA {xfa} 0 R" : "")} >> >>");
        if (variant == FormVariant.Restricted)
        {
            int encrypt = w.Add($"<< /Filter /Standard /V 1 /R 2 /O <{Convert.ToHexString(owner)}> /U <{Convert.ToHexString(Rc4(fileKey, Padding))}> /P {Permissions} >>");
            w.Save(path, catalog, info: null, encrypt, id);
        }
        else
            w.Save(path, catalog, info: null);
    }

    /// <summary>
    /// Two pages with one that cannot be read between them once <c>BreakPages</c> has seen to it, and many
    /// without a field after them. The lists on the first are scrolled: "many" begins with its fourth
    /// option, "several" with its third.
    /// </summary>
    public static void WriteOddForm(string path)
    {
        var w = new PdfWriter();
        int catalog = w.Reserve(), pages = w.Reserve(), font = w.Reserve(), first = w.Reserve(), second = w.Reserve(), third = w.Reserve();
        w.Set(font, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        var fields = new List<int>();
        int Field(int page, string rect, string entries)
        {
            fields.Add(w.Add($"<< /Type /Annot /Subtype /Widget /F 4 /P {page} 0 R /Rect [{rect}] /DA (/F1 12 Tf 0 g) /MK << /BC [0.6 0.6 0.6] >> /BS << /W 1 /S /S >> {entries} >>"));
            return fields[^1];
        }
        string options = "/Opt [" + string.Concat(Enumerable.Range(0, 10).Select(i => $"(Option {i})")) + "]";
        int many = Field(first, "100 600 200 660", $"/FT /Ch /T (many) /TI 3 {options}");
        int several = Field(first, "350 600 450 660", $"/FT /Ch /Ff 2097152 /T (several) /TI 2 /V [(Option 3) (Option 5)] /I [3 5] {options}");
        int before = Field(first, "100 560 300 580", "/FT /Tx /T (before)"), lost = Field(second, "100 700 300 720", "/FT /Tx /T (lost)"), after = Field(third, "100 700 300 720", "/FT /Tx /T (after)");
        string resources = $"<< /Font << /F1 {font} 0 R >> >>";
        AddPage(w, first, pages, resources, Text(72, 740, "Lists"), $"/Annots [{many} 0 R {several} 0 R {before} 0 R]");
        AddPage(w, second, pages, resources, "", $"/Annots [{lost} 0 R]");
        AddPage(w, third, pages, resources, Text(72, 740, "Last page"), $"/Annots [{after} 0 R]");
        List<int> all = [first, second, third];
        for (int i = 0; i < 300; i++)
        {
            all.Add(w.Reserve());
            AddPage(w, all[^1], pages, resources, "");
        }
        w.Set(pages, $"<< /Type /Pages /Kids [{string.Join(' ', all.Select(n => $"{n} 0 R"))}] /Count {all.Count} >>");
        w.Set(catalog, $"<< /Type /Catalog /Pages {pages} 0 R /AcroForm << /Fields [{string.Join(' ', fields.Select(n => $"{n} 0 R"))}] /DR << /Font << /F1 {font} 0 R >> >> /DA (/F1 12 Tf 0 g) >> >>");
        w.Save(path, catalog, info: null);
    }

    /// <summary>Pages full of text fields. The last one on each page is the same field throughout.</summary>
    public static void WriteLongForm(string path, int pages, int fields)
    {
        var w = new PdfWriter();
        int catalog = w.Reserve(), tree = w.Reserve(), font = w.Reserve(), shared = w.Reserve();
        w.Set(font, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        List<int> pageObjects = [], all = [shared], kids = [];
        for (int p = 0; p < pages; p++)
        {
            int page = w.Reserve();
            pageObjects.Add(page);
            var annots = new List<int>();
            for (int i = 0; i < fields; i++)
            {
                int x = 40 + i % 5 * 105, y = 740 - i / 5 * 17;
                bool last = i == fields - 1;
                int n = w.Add($"<< /Type /Annot /Subtype /Widget /F 4 /P {page} 0 R /Rect [{x} {y} {x + 100} {y + 15}] "
                    + (last ? $"/Parent {shared} 0 R" : $"/FT /Tx /T (p{p}f{i}) /DA (/F1 0 Tf 0 g)") + " >>");
                annots.Add(n);
                (last ? kids : all).Add(n);
            }
            AddPage(w, page, tree, $"<< /Font << /F1 {font} 0 R >> >>", "", $"/Annots [{string.Join(' ', annots.Select(n => $"{n} 0 R"))}]");
        }
        w.Set(shared, $"<< /FT /Tx /T (everywhere) /DA (/F1 0 Tf 0 g) /Kids [{string.Join(' ', kids.Select(n => $"{n} 0 R"))}] >>");
        w.Set(tree, $"<< /Type /Pages /Kids [{string.Join(' ', pageObjects.Select(n => $"{n} 0 R"))}] /Count {pages} >>");
        w.Set(catalog, $"<< /Type /Catalog /Pages {tree} 0 R /AcroForm << /Fields [{string.Join(' ', all.Select(n => $"{n} 0 R"))}] /DR << /Font << /F1 {font} 0 R >> >> /DA (/F1 12 Tf 0 g) >> >>");
        w.Save(path, catalog, info: null);
    }
}
