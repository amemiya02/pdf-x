using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace PdfX.Core.Probe;

/// <summary>Writes small, hand-assembled PDF files with exactly the features the probe checks.</summary>
internal static partial class Fixtures
{
    public const string UserPassword = "user";

    // Letter page. Body text is Helvetica 11 pt.
    public static void WriteMain(string path)
    {
        var w = new PdfWriter();
        int catalog = w.Reserve(), pages = w.Reserve(), f1 = w.Reserve(), f2 = w.Reserve(), outlines = w.Reserve();
        int[] page = [.. Enumerable.Range(0, 6).Select(_ => w.Reserve())];

        w.Set(f1, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        int descriptor = w.Add("<< /Type /FontDescriptor /FontName /STSong-Light /Flags 6 /FontBBox [-25 -254 1000 880] " +
                               "/ItalicAngle 0 /Ascent 880 /Descent -120 /CapHeight 880 /StemV 93 >>");
        int cidFont = w.Add("<< /Type /Font /Subtype /CIDFontType0 /BaseFont /STSong-Light " +
                            $"/CIDSystemInfo << /Registry (Adobe) /Ordering (GB1) /Supplement 2 >> /FontDescriptor {descriptor} 0 R /DW 1000 >>");
        w.Set(f2, $"<< /Type /Font /Subtype /Type0 /BaseFont /STSong-Light /Encoding /UniGB-UCS2-H /DescendantFonts [{cidFont} 0 R] >>");
        string resources = $"<< /Font << /F1 {f1} 0 R /F2 {f2} 0 R >> >>";

        // Page 0: introduction with every kind of reference, a hyphenated line break and links.
        var c0 = new StringBuilder()
            .Append(Text(72, 740, "1 Introduction", 14))
            .Append(Text(72, 710, "As shown in Fig. 2, the accuracy improves steadily. See Table 1 for the"))
            .Append(Text(72, 696, "numbers and Eq. (4) for the loss. Prior work [1] and [2, 3] studied this"))
            .Append(Text(72, 682, "problem, see also [4-6] and Section 2.1 for details. The experi-"))
            .Append(Text(72, 668, "ment confirms the hypothesis. Visit http://example.com/auto for code."))
            .Append(Text(72, 654, "Figure 2 here is linked by an annotation."))
            .Append(Text(72, 640, "Example Org homepage"))
            .Append(Cjk(72, 620, "如图 3 所示"));
        int goToLink = w.Add($"<< /Type /Annot /Subtype /Link /Rect [70 650 130 664] /Border [0 0 0] /Dest [{page[2]} 0 R /XYZ 72 300 0] >>");
        int uriLink = w.Add("<< /Type /Annot /Subtype /Link /Rect [70 636 190 650] /Border [0 0 0] /A << /S /URI /URI (https://example.org/) >> >>");
        AddPage(w, page[0], pages, resources, c0.ToString(), $"/Annots [{goToLink} 0 R {uriLink} 0 R]");

        // Page 1: two columns written column by column, a numbered equation and section headings.
        var c1 = new StringBuilder()
            .Append(Text(72, 740, "2 Method", 14));
        for (int i = 0; i < 5; i++)
            c1.Append(Text(72, 720 - 14 * i, $"Left column line {Ordinal(i)} alpha"));
        c1.Append(Text(72, 640, "2.1 Experimental Setup", 12))
          .Append(Text(100, 600, "L = a + b"))
          .Append(Text(270, 600, "(4)"));
        for (int i = 0; i < 5; i++)
            c1.Append(Text(320, 740 - 14 * i, $"Right column line {Ordinal(i)} beta"));
        int actionLink = w.Add($"<< /Type /Annot /Subtype /Link /Rect [318 736 480 750] /Border [0 0 0] /A << /S /GoTo /D [{page[5]} 0 R /XYZ 0 792 0] >> >>");
        AddPage(w, page[1], pages, resources, c1.ToString(), $"/Annots [{actionLink} 0 R]");

        // Page 2: table caption, a "figure" and its caption, a Chinese caption.
        var c2 = new StringBuilder()
            .Append(Text(72, 740, "Table 1: Main results."))
            .Append(Text(72, 720, "Method Accuracy"))
            .Append("0.5 g 72 300 468 300 re f 0 g\n")
            .Append(Text(72, 280, "Figure 2. Accuracy over time."))
            .Append(Cjk(72, 260, "图 3 中文标题"));
        AddPage(w, page[2], pages, resources, c2.ToString());

        // Page 3: /Rotate 90 with a black box near the unrotated top edge.
        string c3 = Text(72, 720, "Rotated page text sample") + "0 g 300 700 100 50 re f\n";
        AddPage(w, page[3], pages, resources, c3, "/Rotate 90");

        // Page 4: crop box with a non-zero origin and non-integer size.
        string c4 = Text(60, 480, "Cropped page text") + "0 g 100 100 100 100 re f\n";
        AddPage(w, page[4], pages, resources, c4, "/CropBox [50.5 60.25 351.4 500.95]");

        // Page 5: bibliography.
        var c5 = new StringBuilder().Append(Text(72, 740, "References", 14));
        string[] entries =
        [
            "[1] A. Author. A first paper. Journal of Tests, 2020.",
            "[2] B. Author. Second paper. 2021.",
            "[3] C. Author. Third paper. 2022.",
            "[4] D. Author. Fourth paper. 2019.",
            "[5] E. Author. Fifth paper. 2018.",
            "[6] F. Author. Sixth paper. 2017.",
        ];
        for (int i = 0; i < entries.Length; i++)
            c5.Append(Text(72, 716 - 14 * i, entries[i]));
        AddPage(w, page[5], pages, resources, c5.ToString());

        w.Set(pages, $"<< /Type /Pages /Kids [{string.Join(" ", page.Select(p => $"{p} 0 R"))}] /Count {page.Length} >>");

        // Outline: Introduction (child Background), Figures, References.
        int intro = w.Reserve(), background = w.Reserve(), figures = w.Reserve(), refs = w.Reserve();
        w.Set(intro, $"<< /Title (Introduction) /Parent {outlines} 0 R /Next {figures} 0 R /First {background} 0 R /Last {background} 0 R /Count 1 /Dest [{page[0]} 0 R /XYZ 72 740 0] >>");
        w.Set(background, $"<< /Title (Background) /Parent {intro} 0 R /Dest [{page[1]} 0 R /XYZ 0 600 0] >>");
        w.Set(figures, $"<< /Title (Figures) /Parent {outlines} 0 R /Prev {intro} 0 R /Next {refs} 0 R /Dest [{page[2]} 0 R /Fit] >>");
        w.Set(refs, $"<< /Title <FEFF53C280036587732E> /Parent {outlines} 0 R /Prev {figures} 0 R /A << /S /GoTo /D [{page[5]} 0 R /XYZ 72 760 0] >> >>");
        w.Set(outlines, $"<< /Type /Outlines /First {intro} 0 R /Last {refs} 0 R /Count 3 >>");

        w.Set(catalog, $"<< /Type /Catalog /Pages {pages} 0 R /Outlines {outlines} 0 R /PageMode /UseOutlines >>");
        int info = w.Add("<< /Title (Probe Fixture) /Author (PdfX Probe) /Subject () >>");
        w.Save(path, catalog, info);
    }

    /// <summary>One page, RC4 40-bit standard security handler (R2) with a user password.</summary>
    public static void WriteEncrypted(string path)
    {
        byte[] id = MD5.HashData(Encoding.ASCII.GetBytes(path));
        const int permissions = -44;
        byte[] owner = ComputeOwnerKey("owner", UserPassword);
        byte[] fileKey = MD5.HashData([.. Pad(UserPassword), .. owner, .. BitConverter.GetBytes(permissions), .. id])[..5];
        byte[] user = Rc4(fileKey, Padding);

        var w = new PdfWriter { EncryptionKey = fileKey };
        int catalog = w.Reserve(), pages = w.Reserve(), font = w.Reserve(), page = w.Reserve();
        w.Set(font, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        AddPage(w, page, pages, $"<< /Font << /F1 {font} 0 R >> >>", Text(72, 700, "Secret text"));
        w.Set(pages, $"<< /Type /Pages /Kids [{page} 0 R] /Count 1 >>");
        w.Set(catalog, $"<< /Type /Catalog /Pages {pages} 0 R >>");
        int encrypt = w.Add($"<< /Filter /Standard /V 1 /R 2 /O <{Convert.ToHexString(owner)}> /U <{Convert.ToHexString(user)}> /P {permissions} >>");
        w.Save(path, catalog, info: null, encrypt, id);
    }

    /// <summary>
    /// A text document with one string per line and page, for the checks that edit and rebuild a file.
    /// Pages are numbered i, ii and then from 1, and the information dictionary is filled in.
    /// </summary>
    public static void WriteLines(string path, params string[][] pageLines)
    {
        var w = new PdfWriter();
        int catalog = w.Reserve(), pages = w.Reserve(), font = w.Reserve();
        w.Set(font, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        var kids = new List<int>();
        foreach (var lines in pageLines)
        {
            int page = w.Reserve();
            AddPage(w, page, pages, $"<< /Font << /F1 {font} 0 R >> >>", string.Concat(lines.Select((l, i) => Text(72, 740 - 14 * i, l))));
            kids.Add(page);
        }
        w.Set(pages, $"<< /Type /Pages /Kids [{string.Join(" ", kids.Select(k => $"{k} 0 R"))}] /Count {kids.Count} >>");
        int labels = w.Add("<< /Nums [0 << /S /r >> 2 << /S /D >>] >>");
        w.Set(catalog, $"<< /Type /Catalog /Pages {pages} 0 R /PageLabels {labels} 0 R >>");
        int info = w.Add("<< /Title (Lines) /Producer (Probe) /Keywords (a, b) /CreationDate (D:20240229133015+08'00') /ModDate (D:2025) >>");
        w.Save(path, catalog, info);
    }

    /// <summary>A page of thousands of separate strokes, which takes long enough to draw to be interrupted.</summary>
    public static void WriteHeavy(string path)
    {
        var w = new PdfWriter();
        int catalog = w.Reserve(), pages = w.Reserve(), page = w.Reserve();
        var random = new Random(1);
        var strokes = new StringBuilder();
        for (int i = 0; i < 60_000; i++)
            strokes.Append($"{random.Next(612)} {random.Next(792)} m {random.Next(612)} {random.Next(792)} l S\n");
        AddPage(w, page, pages, "<< >>", strokes.ToString());
        w.Set(pages, $"<< /Type /Pages /Kids [{page} 0 R] /Count 1 >>");
        w.Set(catalog, $"<< /Type /Catalog /Pages {pages} 0 R >>");
        w.Save(path, catalog, null);
    }

    /// <summary>
    /// A filled-in AcroForm: a text field and a ticked box that carry their own appearances, and a
    /// field with only a value. <paramref name="needAppearances"/> asks the reader to redraw them all.
    /// </summary>
    public static void WriteForm(string path, bool needAppearances)
    {
        var w = new PdfWriter();
        int catalog = w.Reserve(), pages = w.Reserve(), font = w.Reserve(), page = w.Reserve();
        w.Set(font, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        int Form(string box, string content) => w.AddStream(
            $"/Type /XObject /Subtype /Form /BBox {box} /Resources << /Font << /F1 {font} 0 R >> >>", Encoding.Latin1.GetBytes(content));

        int textLook = Form("[0 0 200 20]", "/Tx BMC q 0 g 0 0 200 20 re f Q EMC");
        int on = Form("[0 0 20 20]", "0 g 0 0 20 20 re f"), off = Form("[0 0 20 20]", "");
        int text = w.Add($"<< /Type /Annot /Subtype /Widget /FT /Tx /T (name) /V (Ada) /DA (/F1 12 Tf 0 g) /F 4 /P {page} 0 R /Rect [100 700 300 720] /AP << /N {textLook} 0 R >> >>");
        int box = w.Add($"<< /Type /Annot /Subtype /Widget /FT /Btn /T (agree) /V /Yes /AS /Yes /F 4 /P {page} 0 R /Rect [100 650 120 670] /AP << /N << /Yes {on} 0 R /Off {off} 0 R >> >> >>");
        int bare = w.Add($"<< /Type /Annot /Subtype /Widget /FT /Tx /T (city) /V (MMMMMMMM) /DA (/F1 16 Tf 0 g) /F 4 /P {page} 0 R /Rect [100 600 300 620] >>");
        AddPage(w, page, pages, $"<< /Font << /F1 {font} 0 R >> >>", Text(72, 740, "A form"), $"/Annots [{text} 0 R {box} 0 R {bare} 0 R]");
        w.Set(pages, $"<< /Type /Pages /Kids [{page} 0 R] /Count 1 >>");
        w.Set(catalog, $"<< /Type /Catalog /Pages {pages} 0 R /AcroForm << /Fields [{text} 0 R {box} 0 R {bare} 0 R] /NeedAppearances {(needAppearances ? "true" : "false")} /DR << /Font << /F1 {font} 0 R >> >> /DA (/F1 12 Tf 0 g) >> >>");
        w.Save(path, catalog, info: null);
    }

    private static void AddPage(PdfWriter w, int pageObject, int parent, string resources, string content, string extra = "")
    {
        int stream = w.AddStream("", Encoding.Latin1.GetBytes(content));
        w.Set(pageObject, $"<< /Type /Page /Parent {parent} 0 R /MediaBox [0 0 612 792] /Resources {resources} /Contents {stream} 0 R {extra} >>");
    }

    private static string Text(double x, double y, string s, double size = 11) =>
        FormattableString.Invariant($"BT /F1 {size} Tf {x} {y} Td ({Escape(s)}) Tj ET\n");

    private static string Cjk(double x, double y, string s) =>
        FormattableString.Invariant($"BT /F2 11 Tf {x} {y} Td <{Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(s))}> Tj ET\n");

    private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");

    private static string Ordinal(int i) => i switch { 0 => "one", 1 => "two", 2 => "three", 3 => "four", _ => "five" };

    private static readonly byte[] Padding = Convert.FromHexString("28BF4E5E4E758A4164004E56FFFA01082E2E00B6D0683E802F0CA9FE6453697A");

    private static byte[] Pad(string password)
    {
        byte[] bytes = Encoding.Latin1.GetBytes(password);
        return [.. bytes.Take(32), .. Padding.Take(32 - Math.Min(32, bytes.Length))];
    }

    private static byte[] ComputeOwnerKey(string ownerPassword, string userPassword) =>
        Rc4(MD5.HashData(Pad(ownerPassword))[..5], Pad(userPassword));

    public static byte[] Rc4(byte[] key, byte[] data)
    {
        var s = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
        for (int i = 0, j = 0; i < 256; i++)
        {
            j = (j + s[i] + key[i % key.Length]) & 255;
            (s[i], s[j]) = (s[j], s[i]);
        }
        var output = new byte[data.Length];
        for (int k = 0, i = 0, j = 0; k < data.Length; k++)
        {
            i = (i + 1) & 255;
            j = (j + s[i]) & 255;
            (s[i], s[j]) = (s[j], s[i]);
            output[k] = (byte)(data[k] ^ s[(s[i] + s[j]) & 255]);
        }
        return output;
    }

    /// <summary>
    /// The same document with its objects far apart, and where each of them is. PDFium reads by the block: only so can one
    /// object be lost by itself.
    /// </summary>
    public static IReadOnlyList<(long Offset, long Length)> Spread(string source, string target)
    {
        byte[] bytes = File.ReadAllBytes(source);
        string text = Encoding.Latin1.GetString(bytes);
        int xref = int.Parse(text[(text.LastIndexOf("startxref", StringComparison.Ordinal) + 10)..].Split('\n')[0], CultureInfo.InvariantCulture);
        string[] table = text[xref..].Split('\n');
        int[] from = [.. table.Skip(3).TakeWhile(l => l.EndsWith(" n ", StringComparison.Ordinal)).Select(l => int.Parse(l[..10], CultureInfo.InvariantCulture)), xref];
        using var output = new MemoryStream();
        void Write(string s) => output.Write(Encoding.Latin1.GetBytes(s));
        void Pad() => Write(new string(' ', 2047) + "\n");
        output.Write(bytes.AsSpan(0, from[0]));
        var places = new List<(long, long)>();
        for (int i = 0; i + 1 < from.Length; i++)
        {
            Pad();
            places.Add((output.Position, from[i + 1] - from[i]));
            output.Write(bytes.AsSpan(from[i]..from[i + 1]));
        }
        Pad();
        long start = output.Position;
        Write(string.Join('\n', table.Take(3)) + "\n");
        foreach (var (offset, _) in places) Write(offset.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
        string trailer = text[text.LastIndexOf("trailer", StringComparison.Ordinal)..];
        Write(trailer[..trailer.IndexOf("startxref", StringComparison.Ordinal)] + $"startxref\n{start}\n%%EOF\n");
        File.WriteAllBytes(target, output.ToArray());
        return places;
    }

    private sealed class PdfWriter
    {
        private readonly List<byte[]?> _objects = [];

        public byte[]? EncryptionKey { get; init; }

        public int Reserve()
        {
            _objects.Add(null);
            return _objects.Count;
        }

        public void Set(int number, string body) => _objects[number - 1] = Encoding.Latin1.GetBytes(body);

        public int Add(string body)
        {
            int n = Reserve();
            Set(n, body);
            return n;
        }

        public int AddStream(string dictEntries, byte[] data)
        {
            int n = Reserve();
            if (EncryptionKey is not null)
            {
                byte[] objectKey = MD5.HashData([.. EncryptionKey, (byte)n, (byte)(n >> 8), (byte)(n >> 16), 0, 0])
                    [..Math.Min(EncryptionKey.Length + 5, 16)];
                data = Rc4(objectKey, data);
            }
            byte[] head = Encoding.Latin1.GetBytes($"<< {dictEntries} /Length {data.Length} >>\nstream\n");
            _objects[n - 1] = [.. head, .. data, .. "\nendstream"u8];
            return n;
        }

        public void Save(string path, int root, int? info, int? encrypt = null, byte[]? id = null)
        {
            using var output = new MemoryStream();
            void Write(string s) => output.Write(Encoding.Latin1.GetBytes(s));
            Write("%PDF-1.7\n%âãÏÓ\n");
            var offsets = new long[_objects.Count];
            for (int i = 0; i < _objects.Count; i++)
            {
                offsets[i] = output.Position;
                Write($"{i + 1} 0 obj\n");
                output.Write(_objects[i] ?? throw new InvalidOperationException($"Object {i + 1} was never set."));
                Write("\nendobj\n");
            }
            long xref = output.Position;
            Write($"xref\n0 {_objects.Count + 1}\n0000000000 65535 f \n");
            foreach (long offset in offsets)
                Write(offset.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
            Write($"trailer\n<< /Size {_objects.Count + 1} /Root {root} 0 R");
            if (info is not null) Write($" /Info {info} 0 R");
            if (encrypt is not null) Write($" /Encrypt {encrypt} 0 R");
            if (id is not null) Write($" /ID [<{Convert.ToHexString(id)}> <{Convert.ToHexString(id)}>]");
            Write($" >>\nstartxref\n{xref}\n%%EOF\n");
            File.WriteAllBytes(path, output.ToArray());
        }
    }
}
