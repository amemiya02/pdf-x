using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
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
    private readonly SharedFile _file;
    private bool _isDisposed;
    private GCHandle _self;

    public Pdfium.FPDF_FILEACCESS* Access { get; private set; }
    public long Length { get; }
    /// <summary>
    /// How often a part of the file could not be read. PDFium takes such a part for an empty one and mostly says nothing:
    /// see <see cref="NativeDocument.Read"/>. PDFium thread only.
    /// </summary>
    public int FailedReads { get; private set; }

    /// <summary>Length and time of the open file itself, which its path may no longer lead to.</summary>
    public (long Length, DateTime WriteTimeUtc) Stamp => (RandomAccess.GetLength(_file.Handle), File.GetLastWriteTimeUtc(_file.Handle));

    public FileSource(string path)
        : this(new SharedFile(File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.RandomAccess)))
    {
    }

    /// <summary>A second reader of the same open file, which keeps working when the path is gone, and may outlive <paramref name="other"/>.</summary>
    public FileSource(FileSource other) : this(other._file)
    {
    }

    private FileSource(SharedFile file)
    {
        _file = file;
        _file.AddReader();
        try
        {
            Length = RandomAccess.GetLength(_file.Handle);
            // FPDF_FILEACCESS carries a 32-bit length on Windows.
            if (Length > uint.MaxValue)
                throw new PdfLoadException("Files larger than 4 GB are not supported.") { Problem = PdfLoadProblem.TooLarge };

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

    /// <summary>
    /// Fingerprint of the content alone, so it survives moving, renaming, copying and re-syncing the
    /// file. The start, middle and end are sampled, which keeps a file on a network share cheap; a
    /// PDF's cross-reference table at the end changes with practically any edit.
    /// </summary>
    public string ComputeContentId()
    {
        const int Sample = 64 * 1024;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> length = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(length, Length);
        hash.AppendData(length);
        byte[] buffer = new byte[Sample];
        long[] offsets = Length <= 3 * Sample ? [0, Sample, 2 * Sample] : [0, Length / 2, Length - Sample];
        foreach (long offset in offsets)
        {
            int filled = 0;
            while (filled < Sample && offset + filled < Length)
            {
                int read = RandomAccess.Read(_file.Handle, buffer.AsSpan(filled), offset + filled);
                if (read <= 0)
                    break;
                filled += read;
            }
            hash.AppendData(buffer.AsSpan(0, filled));
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset().AsSpan(0, 16));
    }

    /// <summary>Writes the file as it is, byte for byte.</summary>
    public void CopyTo(Stream target, CancellationToken ct)
    {
        byte[] buffer = new byte[1 << 20];
        for (long offset = 0; offset < Length;)
        {
            ct.ThrowIfCancellationRequested();
            int read = RandomAccess.Read(_file.Handle, buffer, offset);
            if (read <= 0)
                throw new EndOfStreamException("The file became shorter while it was copied.");
            target.Write(buffer, 0, read);
            offset += read;
        }
    }

    [UnmanagedCallersOnly]
    private static int GetBlock(nint param, uint position, byte* buffer, uint size)
    {
        FileSource? source = null;
        try
        {
            source = (FileSource)GCHandle.FromIntPtr(param).Target!;
            var span = new Span<byte>(buffer, checked((int)size));
            long offset = position;
            while (!span.IsEmpty)
            {
                int read = RandomAccess.Read(source._file.Handle, span, offset);
                if (read <= 0) // file shrank underneath us
                {
                    source.FailedReads++;
                    return 0;
                }
                span = span[read..];
                offset += read;
            }
            return 1;
        }
        catch
        {
            // An exception must never unwind into native code.
            if (source is not null) source.FailedReads++;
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
        if (!Interlocked.Exchange(ref _isDisposed, true))
            _file.RemoveReader();
    }

    /// <summary>An open file, closed when its last reader is done with it.</summary>
    private sealed class SharedFile(SafeFileHandle handle)
    {
        private int _readers;
        public SafeFileHandle Handle => handle;
        public void AddReader() => Interlocked.Increment(ref _readers);
        public void RemoveReader()
        {
            if (Interlocked.Decrement(ref _readers) == 0) handle.Dispose();
        }
    }
}
