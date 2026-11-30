using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PdfX.Core.Interop;

namespace PdfX.Core.Engine;

/// <summary>
/// Feeds PDFium from a file handle on demand through <c>FPDF_FILEACCESS</c>. The file is shared
/// for read/write/delete so external tools (e.g. a LaTeX build) can rewrite it while it is open.
/// The native struct and the GC handle stay alive until <see cref="Dispose"/>, which must only
/// run after the PDFium document is closed.
/// </summary>
internal sealed unsafe class FileSource : IDisposable
{
    private readonly SafeFileHandle _handle;
    private GCHandle _self;

    public Pdfium.FPDF_FILEACCESS* Access { get; private set; }
    public long Length { get; }

    public FileSource(string path)
    {
        _handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, FileOptions.RandomAccess);
        try
        {
            Length = RandomAccess.GetLength(_handle);
            // FPDF_FILEACCESS carries a 32-bit length on Windows.
            if (Length > uint.MaxValue)
                throw new PdfLoadException("Files larger than 4 GB are not supported.");

            _self = GCHandle.Alloc(this);
            Access = (Pdfium.FPDF_FILEACCESS*)NativeMemory.AllocZeroed((nuint)sizeof(Pdfium.FPDF_FILEACCESS));
            Access->m_FileLen = (uint)Length;
            Access->m_GetBlock = &GetBlock;
            Access->m_Param = GCHandle.ToIntPtr(_self);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    [UnmanagedCallersOnly]
    private static int GetBlock(nint param, uint position, byte* buffer, uint size)
    {
        try
        {
            var source = (FileSource)GCHandle.FromIntPtr(param).Target!;
            var span = new Span<byte>(buffer, checked((int)size));
            long offset = position;
            while (!span.IsEmpty)
            {
                int read = RandomAccess.Read(source._handle, span, offset);
                if (read <= 0)
                    return 0; // file shrank underneath us
                span = span[read..];
                offset += read;
            }
            return 1;
        }
        catch
        {
            // An exception must never unwind into native code.
            return 0;
        }
    }

    public void Dispose()
    {
        if (Access is not null)
        {
            NativeMemory.Free(Access);
            Access = null;
        }
        if (_self.IsAllocated)
            _self.Free();
        _handle.Dispose();
    }
}
