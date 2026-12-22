using System.Runtime.InteropServices;

namespace PdfX.Core.Interop;

/// <summary>The few GDI calls a print job needs.</summary>
internal static unsafe partial class Gdi
{
    private const string Lib = "gdi32";

    public const int HORZRES = 8, VERTRES = 10, LOGPIXELSX = 88, LOGPIXELSY = 90;
    public const int PHYSICALWIDTH = 110, PHYSICALHEIGHT = 111, PHYSICALOFFSETX = 112, PHYSICALOFFSETY = 113;

    [StructLayout(LayoutKind.Sequential)]
    public struct DOCINFOW
    {
        public int cbSize;
        public char* lpszDocName;
        public char* lpszOutput;
        public char* lpszDatatype;
        public uint fwType;
    }

    [LibraryImport(Lib)] public static partial int GetDeviceCaps(nint hdc, int index);
    [LibraryImport(Lib, SetLastError = true)] public static partial int StartDocW(nint hdc, DOCINFOW* info);
    [LibraryImport(Lib, SetLastError = true)] public static partial int EndDoc(nint hdc);
    [LibraryImport(Lib)] public static partial int AbortDoc(nint hdc);
    [LibraryImport(Lib, SetLastError = true)] public static partial int StartPage(nint hdc);
    [LibraryImport(Lib, SetLastError = true)] public static partial int EndPage(nint hdc);
}
