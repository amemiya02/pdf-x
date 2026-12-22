using System.Runtime.InteropServices;

namespace PdfX.Core.Interop;

/// <summary>Finding printers and reading and writing their settings (DEVMODE).</summary>
internal static unsafe partial class Winspool
{
    private const string Lib = "winspool.drv";

    public const uint PRINTER_ENUM_LOCAL = 2, PRINTER_ENUM_CONNECTIONS = 4;
    public const ushort DC_DUPLEX = 7, DC_COPIES = 18, DC_COLLATE = 22;
    public const uint DM_OUT_BUFFER = 2, DM_IN_PROMPT = 4, DM_IN_BUFFER = 8;
    public const uint DM_COPIES = 0x100, DM_DUPLEX = 0x1000, DM_COLLATE = 0x8000;
    public const int IDOK = 1;

    [StructLayout(LayoutKind.Sequential)]
    public struct PRINTER_INFO_4W
    {
        public char* pPrinterName;
        public char* pServerName;
        public uint Attributes;
    }

    /// <summary>The leading members of PRINTER_INFO_2W; the rest of the structure is not needed.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct PRINTER_INFO_2W_HEAD
    {
        public char* pServerName;
        public char* pPrinterName;
        public char* pShareName;
        public char* pPortName;
        public char* pDriverName;
    }

    /// <summary>The part of DEVMODEW every printer driver shares. Its private data follows in the buffer.</summary>
    [StructLayout(LayoutKind.Explicit)]
    public struct DEVMODEW_HEAD
    {
        [FieldOffset(72)] public uint dmFields;
        [FieldOffset(86)] public short dmCopies;
        [FieldOffset(94)] public short dmDuplex;
        [FieldOffset(100)] public short dmCollate;
    }

    [LibraryImport(Lib, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EnumPrintersW(uint flags, char* name, uint level, byte* buffer, uint size, out uint needed, out uint returned);

    [LibraryImport(Lib, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetDefaultPrinterW(char* buffer, ref uint size);

    [LibraryImport(Lib, SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool OpenPrinterW(string name, out nint printer, nint defaults);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ClosePrinter(nint printer);

    [LibraryImport(Lib, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetPrinterW(nint printer, uint level, byte* buffer, uint size, out uint needed);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf16)]
    public static partial int DeviceCapabilitiesW(string device, string? port, ushort capability, char* output, byte* devMode);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf16)]
    public static partial int DocumentPropertiesW(nint owner, nint printer, string device, byte* output, byte* input, uint mode);

    [LibraryImport("gdi32", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial nint CreateDCW(string driver, string device, nint port, byte* devMode);

    [LibraryImport("gdi32")]
    public static partial int DeleteDC(nint hdc);
}
