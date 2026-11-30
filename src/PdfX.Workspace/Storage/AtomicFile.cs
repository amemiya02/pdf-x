namespace PdfX.Workspace.Storage;

/// <summary>
/// Crash-safe file writes: data goes to a <c>*.tmp</c> sibling, is flushed to disk, and then
/// atomically renamed over the destination (MoveFileEx with REPLACE_EXISTING on NTFS).
/// </summary>
public static class AtomicFile
{
    /// <summary>Atomically replaces <paramref name="path"/> with <paramref name="bytes"/>.</summary>
    /// <exception cref="IOException">The file could not be written after a few retries.</exception>
    public static void WriteAllBytes(string path, ReadOnlySpan<byte> bytes)
    {
        string full = Path.GetFullPath(path);
        string? dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        // Process id in the name keeps two app instances from clobbering each other's temp file.
        string tmp = $"{full}.{Environment.ProcessId}.tmp";
        try
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.None))
            {
                fs.Write(bytes);
                fs.Flush(flushToDisk: true);
            }

            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    File.Move(tmp, full, overwrite: true);
                    return;
                }
                catch (IOException) when (attempt < 4)
                {
                    // Typically a transient sharing violation (antivirus, indexer). Back off briefly.
                    Thread.Sleep(25 * (attempt + 1));
                }
                catch (UnauthorizedAccessException) when (attempt < 4)
                {
                    Thread.Sleep(25 * (attempt + 1));
                }
            }
        }
        catch
        {
            TryDelete(tmp);
            throw;
        }
    }

    internal static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
