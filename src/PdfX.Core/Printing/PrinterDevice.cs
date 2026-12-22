using System.ComponentModel;
using System.Runtime.InteropServices;
using PdfX.Core.Interop;

namespace PdfX.Core.Printing;

public enum DuplexMode
{
    /// <summary>One side of the paper.</summary>
    Simplex = 1,
    /// <summary>Both sides, turned like the pages of a book.</summary>
    LongEdge = 2,
    /// <summary>Both sides, turned like a notepad.</summary>
    ShortEdge = 3,
}

/// <summary>
/// An installed printer with the settings for one job: what the driver offers, how many copies, and
/// whatever was chosen in the driver's own preferences sheet. Every member may wait on the printer
/// (a network printer that is switched off can take seconds), so use it off the UI thread.
/// </summary>
public sealed unsafe class PrinterDevice
{
    private readonly byte[] _devMode;

    private PrinterDevice(string name, string port, string driver, byte[] devMode)
    {
        Name = name;
        Port = port;
        FileExtension = driver.Contains("PDF", StringComparison.OrdinalIgnoreCase) ? ".pdf"
            : driver.Contains("XPS", StringComparison.OrdinalIgnoreCase) ? ".oxps" : ".prn";
        _devMode = devMode;
        AsksForFile = string.Equals(port, "PORTPROMPT:", StringComparison.OrdinalIgnoreCase)
            || string.Equals(port, "FILE:", StringComparison.OrdinalIgnoreCase);
        SupportsDuplex = Capability(Winspool.DC_DUPLEX) == 1;
        MaxCopies = Math.Max(1, Capability(Winspool.DC_COPIES));
        SupportsCollate = Capability(Winspool.DC_COLLATE) == 1;
    }

    public string Name { get; }
    public string Port { get; }

    /// <summary>The printer writes a file and would ask where ("Microsoft Print to PDF"): give the job an output file.</summary>
    public bool AsksForFile { get; }

    /// <summary>What such a file is, judging by the driver: a PDF, an XPS document, or raw printer data.</summary>
    public string FileExtension { get; }

    public bool SupportsDuplex { get; }
    /// <summary>The most copies the printer makes by itself. For more, repeat the pages in the job.</summary>
    public int MaxCopies { get; }
    /// <summary>The printer can keep the copies of a document together (1 2 3, 1 2 3).</summary>
    public bool SupportsCollate { get; }

    public DuplexMode Duplex
    {
        get
        {
            fixed (byte* mode = _devMode)
            {
                var head = (Winspool.DEVMODEW_HEAD*)mode;
                return (head->dmFields & Winspool.DM_DUPLEX) != 0 && head->dmDuplex is 2 or 3 ? (DuplexMode)head->dmDuplex : DuplexMode.Simplex;
            }
        }
        set
        {
            if (!SupportsDuplex) return;
            Change(head => { head->dmFields |= Winspool.DM_DUPLEX; head->dmDuplex = (short)value; });
        }
    }

    /// <summary>
    /// The pages to send for a number of collated copies: once when the printer collates by itself,
    /// otherwise the whole run repeated.
    /// </summary>
    public IReadOnlyList<int> PrepareCopies(IReadOnlyList<int> pages, int copies)
    {
        copies = Math.Max(1, copies);
        bool byPrinter = copies > 1 && copies <= MaxCopies && (SupportsCollate || pages.Count == 1);
        Change(head =>
        {
            head->dmFields |= Winspool.DM_COPIES;
            head->dmCopies = (short)(byPrinter ? copies : 1);
            if (!byPrinter || !SupportsCollate) return;
            head->dmFields |= Winspool.DM_COLLATE;
            head->dmCollate = 1;
        });
        if (copies == 1 || byPrinter) return pages;

        // On both sides, an odd number of pages leaves the last back blank: the next copy starts on a new sheet.
        bool pad = Duplex != DuplexMode.Simplex && pages.Count % 2 != 0;
        var all = new List<int>(checked((pages.Count + 1) * copies));
        for (int i = 0; i < copies; i++)
        {
            all.AddRange(pages);
            if (pad && i < copies - 1) all.Add(PrintJob.BlankPage);
        }
        return all;
    }

    /// <summary>The names of the installed printers, sorted. Reads local records only, so it is quick.</summary>
    public static IReadOnlyList<string> Installed()
    {
        const uint flags = Winspool.PRINTER_ENUM_LOCAL | Winspool.PRINTER_ENUM_CONNECTIONS;
        Winspool.EnumPrintersW(flags, null, 4, null, 0, out uint needed, out _);
        if (needed == 0) return [];
        var buffer = new byte[needed];
        fixed (byte* p = buffer)
        {
            if (!Winspool.EnumPrintersW(flags, null, 4, p, needed, out _, out uint count)) return [];
            var names = new string[count];
            for (uint i = 0; i < count; i++) names[i] = new string(((Winspool.PRINTER_INFO_4W*)p)[i].pPrinterName);
            Array.Sort(names, StringComparer.CurrentCultureIgnoreCase);
            return names;
        }
    }

    public static string? DefaultName()
    {
        uint size = 0;
        Winspool.GetDefaultPrinterW(null, ref size);
        if (size == 0) return null;
        var buffer = new char[size];
        fixed (char* p = buffer) return Winspool.GetDefaultPrinterW(p, ref size) ? new string(p) : null;
    }

    /// <summary>Reads a printer's current settings. Throws <see cref="IOException"/> when it is gone or does not answer.</summary>
    public static PrinterDevice Open(string name)
    {
        nint printer = OpenHandle(name);
        try
        {
            int size = Winspool.DocumentPropertiesW(0, printer, name, null, null, 0);
            if (size <= 0) throw Failure();
            var mode = new byte[size];
            fixed (byte* p = mode)
                if (Winspool.DocumentPropertiesW(0, printer, name, p, null, Winspool.DM_OUT_BUFFER) != Winspool.IDOK) throw Failure();
            var (port, driver) = ReadPortAndDriver(printer);
            return new PrinterDevice(name, port, driver, mode);
        }
        finally { Winspool.ClosePrinter(printer); }
    }

    /// <summary>
    /// Shows the driver's own preferences (paper, tray, quality, colour) above <paramref name="owner"/>
    /// and keeps the choice for this job. Blocks until it is closed: call it on its own STA thread.
    /// Returns false when it was cancelled.
    /// </summary>
    public bool ShowPreferences(nint owner)
    {
        nint printer = OpenHandle(Name);
        try
        {
            var chosen = new byte[_devMode.Length];
            fixed (byte* input = _devMode)
            fixed (byte* output = chosen)
            {
                const uint mode = Winspool.DM_IN_BUFFER | Winspool.DM_IN_PROMPT | Winspool.DM_OUT_BUFFER;
                if (Winspool.DocumentPropertiesW(owner, printer, Name, output, input, mode) != Winspool.IDOK) return false;
            }
            chosen.CopyTo(_devMode, 0);
            return true;
        }
        finally { Winspool.ClosePrinter(printer); }
    }

    /// <summary>A device context with these settings, for <see cref="PrintJob"/>. Release it with <see cref="DeleteContext"/>.</summary>
    public nint CreateContext()
    {
        fixed (byte* mode = _devMode)
        {
            nint hdc = Winspool.CreateDCW("WINSPOOL", Name, 0, mode);
            return hdc != 0 ? hdc : throw Failure();
        }
    }

    public static void DeleteContext(nint hdc) => Winspool.DeleteDC(hdc);

    private delegate void Edit(Winspool.DEVMODEW_HEAD* head);

    /// <summary>Changes the shared settings, then lets the driver check them and bring its private ones in line.</summary>
    private void Change(Edit edit)
    {
        fixed (byte* mode = _devMode) edit((Winspool.DEVMODEW_HEAD*)mode);

        nint printer = OpenHandle(Name);
        try
        {
            var merged = new byte[_devMode.Length];
            fixed (byte* input = _devMode)
            fixed (byte* output = merged)
                if (Winspool.DocumentPropertiesW(0, printer, Name, output, input, Winspool.DM_IN_BUFFER | Winspool.DM_OUT_BUFFER) != Winspool.IDOK)
                    return;
            merged.CopyTo(_devMode, 0);
        }
        finally { Winspool.ClosePrinter(printer); }
    }

    private int Capability(ushort capability) => Winspool.DeviceCapabilitiesW(Name, Port, capability, null, null);

    private static nint OpenHandle(string name) =>
        Winspool.OpenPrinterW(name, out nint printer, 0) ? printer : throw Failure();

    private static (string Port, string Driver) ReadPortAndDriver(nint printer)
    {
        Winspool.GetPrinterW(printer, 2, null, 0, out uint needed);
        if (needed == 0) return ("", "");
        var buffer = new byte[needed];
        fixed (byte* p = buffer)
        {
            if (!Winspool.GetPrinterW(printer, 2, p, needed, out _)) return ("", "");
            var info = (Winspool.PRINTER_INFO_2W_HEAD*)p;
            return (new string(info->pPortName), new string(info->pDriverName));
        }
    }

    private static IOException Failure()
    {
        int error = Marshal.GetLastPInvokeError();
        return new IOException(error == 0 ? "The printer is not available." : new Win32Exception(error).Message);
    }
}
