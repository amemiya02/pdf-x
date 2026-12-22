using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PdfX.Core.Interop;

/// <summary>Tells whether two paths lead to one file, as a mapped drive and its network path do.</summary>
internal static unsafe partial class FileIdentity
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FILE_ID_INFO
    {
        public ulong VolumeSerialNumber;
        public UInt128Parts FileId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UInt128Parts
    {
        public ulong Low, High;
    }

    private const int FileIdInfo = 18;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, FILE_ID_INFO* info, uint size);

    public static bool AreSame(string a, string b)
    {
        if (string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase)) return true;
        return TryRead(a, out var first) && TryRead(b, out var second)
            && first.VolumeSerialNumber == second.VolumeSerialNumber && first.FileId.Low == second.FileId.Low && first.FileId.High == second.FileId.High;
    }

    private static bool TryRead(string path, out FILE_ID_INFO info)
    {
        info = default;
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            fixed (FILE_ID_INFO* p = &info) return GetFileInformationByHandleEx(handle, FileIdInfo, p, (uint)sizeof(FILE_ID_INFO));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false; // a new file, usually
        }
    }
}
