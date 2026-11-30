using System.IO.Compression;
using System.Security.Cryptography;

namespace PdfX.Workspace.Updates;

/// <summary>The update could not be installed; <see cref="Exception.Message"/> is for logs, not for display.</summary>
public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Installs a downloaded build over the running one. pdf-x is a plain folder, and Windows lets a
/// file that is in use be renamed (though not overwritten), so the update is a set of renames
/// inside the application folder: each current file steps aside into a backup folder and the new
/// one takes its name. The running process keeps using the files it has open; the next start
/// runs the new build.
/// <para>
/// The swap is guarded by a marker file. It is written before the first rename and removed after
/// the last, so a start that finds it knows the folder holds a mix of two builds — the process
/// was killed mid-swap, or an undo could not finish — and <see cref="Recover"/> puts the previous
/// build back. The backup is never deleted while the marker exists.
/// </para>
/// </summary>
public static class UpdateInstaller
{
    /// <summary>Name of the application's executable; a package without it is not a pdf-x build.</summary>
    public const string ExecutableName = "pdf-x.exe";

    private const string WorkFolderName = ".update";
    private const string PendingMarker = "swap-in-progress";
    private const int MaxEntries = 10_000;
    private const long MaxExtractedSize = 2L * 1024 * 1024 * 1024;

    /// <summary>The scratch folder inside the application folder (same volume, so every move is a rename).</summary>
    public static string WorkFolder(string appDirectory) => Path.Combine(appDirectory, WorkFolderName);

    private static string BackupFolder(string appDirectory) => Path.Combine(WorkFolder(appDirectory), "old");
    private static string MarkerPath(string appDirectory) => Path.Combine(WorkFolder(appDirectory), PendingMarker);

    /// <summary>True when files can be created in the application folder (false under Program Files, on read-only media…).</summary>
    public static bool CanUpdateInPlace(string appDirectory)
    {
        try
        {
            string probe = Path.Combine(appDirectory, $".write-test-{Guid.NewGuid():N}");
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Downloads <paramref name="package"/> into the work folder and verifies its size and SHA-256.
    /// Returns the verified file, still open and locked against other processes, positioned at
    /// its start: pass it straight to <see cref="Extract"/> so that what is unpacked is exactly
    /// what was checked. Throws <see cref="UpdateException"/> if the bytes received are not the
    /// published file.
    /// </summary>
    public static async Task<FileStream> DownloadAsync(HttpClient http, UpdatePackage package, string appDirectory,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(package);
        if (File.Exists(MarkerPath(appDirectory)))
            throw new UpdateException("An earlier update was interrupted and has not been undone yet.");

        string work = WorkFolder(appDirectory);
        ResetWorkFolder(work);
        string target = Path.Combine(work, "package.zip");

        var file = new FileStream(target, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16, useAsync: true);
        try
        {
            using var response = await http.GetAsync(package.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long received = 0;
            await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            {
                var buffer = new byte[1 << 16];
                int n;
                while ((n = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    received += n;
                    // Never write more than was published, whatever the server sends.
                    if (received > package.Size) throw new UpdateException("The download is larger than the published file.");
                    sha.AppendData(buffer, 0, n);
                    await file.WriteAsync(buffer.AsMemory(0, n), cancellationToken).ConfigureAwait(false);
                    progress?.Report((double)received / package.Size);
                }
            }

            if (received != package.Size) throw new UpdateException("The download is incomplete.");
            string actual = Convert.ToHexString(sha.GetHashAndReset());
            if (!string.Equals(actual, package.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new UpdateException("The download does not match the published checksum.");

            await file.FlushAsync(cancellationToken).ConfigureAwait(false);
            file.Position = 0;
            return file;
        }
        catch
        {
            await file.DisposeAsync().ConfigureAwait(false);
            TryDelete(target);
            throw;
        }
    }

    /// <summary>
    /// Unpacks a verified package inside the work folder and returns the folder that holds the
    /// build (the archive root, or its single top-level folder). Entries that would land outside
    /// the target are refused. The stream is left open.
    /// </summary>
    public static string Extract(Stream package, string appDirectory)
    {
        ArgumentNullException.ThrowIfNull(package);
        string destination = Path.Combine(WorkFolder(appDirectory), "new");

        try
        {
            if (Directory.Exists(destination)) Directory.Delete(destination, recursive: true);
            Directory.CreateDirectory(destination);
            string root = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;

            using var archive = new ZipArchive(package, ZipArchiveMode.Read, leaveOpen: true);
            if (archive.Entries.Count > MaxEntries) throw new UpdateException("The package has too many entries.");

            long total = 0;
            foreach (var entry in archive.Entries)
            {
                // A colon can only be a drive letter or an alternate data stream; a build has neither.
                if (entry.FullName.Contains(':'))
                    throw new UpdateException($"The package contains an unusable name: {entry.FullName}");
                string path = Path.GetFullPath(Path.Combine(destination, entry.FullName));
                if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    throw new UpdateException($"The package contains a path outside its folder: {entry.FullName}");

                if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                {
                    Directory.CreateDirectory(path);
                    continue;
                }

                total += entry.Length;
                if (total > MaxExtractedSize) throw new UpdateException("The package is too large when unpacked.");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                entry.ExtractToFile(path, overwrite: false); // two entries for one file is an error, not a choice
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new UpdateException("The package could not be unpacked.", ex);
        }

        if (File.Exists(Path.Combine(destination, ExecutableName))) return destination;
        var folders = Directory.GetDirectories(destination);
        if (folders.Length == 1 && Directory.GetFiles(destination).Length == 0 && File.Exists(Path.Combine(folders[0], ExecutableName)))
            return folders[0];
        throw new UpdateException("The package does not contain pdf-x.");
    }

    /// <summary>
    /// Puts the build in <paramref name="packageRoot"/> in place of the files in
    /// <paramref name="appDirectory"/>. Only files that the package contains are touched, so
    /// anything else kept in the folder (a portable data directory, say) stays as it is.
    /// If a step fails, the steps already taken are undone. If even that cannot finish, the
    /// marker stays behind and the next start completes the undo (<see cref="Recover"/>).
    /// </summary>
    public static void Apply(string packageRoot, string appDirectory)
    {
        if (!File.Exists(Path.Combine(packageRoot, ExecutableName)))
            throw new UpdateException("The package does not contain pdf-x.");
        string marker = MarkerPath(appDirectory);
        if (File.Exists(marker))
            throw new UpdateException("An earlier update was interrupted and has not been undone yet.");

        string backup = BackupFolder(appDirectory);
        string[] sources;
        try
        {
            if (Directory.Exists(backup)) Directory.Delete(backup, recursive: true);
            sources = Directory.GetFiles(packageRoot, "*", SearchOption.AllDirectories);
            File.WriteAllText(marker, DateTime.UtcNow.ToString("O"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UpdateException("The update could not be prepared.", ex);
        }

        // Each completed rename, as (where the file is now, where it came from).
        var done = new List<(string Now, string Before)>();
        try
        {
            foreach (string source in sources)
            {
                string relative = Path.GetRelativePath(packageRoot, source);
                string target = Path.Combine(appDirectory, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);

                if (File.Exists(target))
                {
                    string aside = Path.Combine(backup, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(aside)!);
                    File.Move(target, aside);
                    done.Add((aside, target));
                }
                File.Move(source, target);
                done.Add((target, source));
            }
            File.Delete(marker); // from here on the folder is the new build, whole
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            bool undone = true;
            for (int i = done.Count - 1; i >= 0; i--)
            {
                try { File.Move(done[i].Now, done[i].Before); }
                catch (Exception undo) when (undo is IOException or UnauthorizedAccessException) { undone = false; }
            }
            // Only a complete undo may drop the marker; otherwise the backup must outlive this process.
            if (undone) TryDelete(marker);
            throw new UpdateException(undone ? "A file could not be replaced." : "A file could not be replaced, and the undo is incomplete.", ex);
        }
    }

    /// <summary>
    /// Finishes undoing a swap that did not complete: every file still in the backup goes back to
    /// its place. Call first thing at startup, before anything else in the folder is loaded.
    /// Returns true when the previous build was restored in full, in which case the caller should
    /// start again so that it runs from the restored files.
    /// </summary>
    public static bool Recover(string appDirectory)
    {
        string marker = MarkerPath(appDirectory);
        if (!File.Exists(marker)) return false;

        try
        {
            string backup = BackupFolder(appDirectory);
            string displaced = Path.Combine(WorkFolder(appDirectory), "displaced-" + Guid.NewGuid().ToString("N"));
            bool complete = true;
            int restored = 0;

            if (Directory.Exists(backup))
            {
                foreach (string kept in Directory.GetFiles(backup, "*", SearchOption.AllDirectories))
                {
                    string relative = Path.GetRelativePath(backup, kept);
                    string target = Path.Combine(appDirectory, relative);
                    try
                    {
                        if (File.Exists(target))
                        {
                            // The new build's copy may be the very file that is running: rename it away.
                            string away = Path.Combine(displaced, relative);
                            Directory.CreateDirectory(Path.GetDirectoryName(away)!);
                            File.Move(target, away);
                        }
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        File.Move(kept, target);
                        restored++;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        complete = false;
                    }
                }
            }

            if (!complete) return false; // keep the marker; try again next start
            File.Delete(marker);
            return restored > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Deletes what an earlier update left behind (the previous build and the downloaded package).
    /// Does nothing while a swap is unfinished: then the backup is the only copy of the previous
    /// build. Safe to call when there is nothing to delete.
    /// </summary>
    public static void CleanUp(string appDirectory)
    {
        try
        {
            if (File.Exists(MarkerPath(appDirectory))) return;
            string work = WorkFolder(appDirectory);
            if (Directory.Exists(work)) Directory.Delete(work, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A file may still be in use by a process that is exiting; the next start tries again.
        }
    }

    private static void ResetWorkFolder(string work)
    {
        if (Directory.Exists(work)) Directory.Delete(work, recursive: true);
        var info = Directory.CreateDirectory(work);
        info.Attributes |= FileAttributes.Hidden;
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
