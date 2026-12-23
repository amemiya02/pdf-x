using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace PdfX.Workspace.Storage;

/// <summary>Implemented by every persisted root DTO.</summary>
public interface IVersionedDocument
{
    /// <summary>
    /// Format version written by the app. Files with a newer version are ignored (and backed up); a missing
    /// property is read as version 1 (lenient for hand-edited files); 0 or negative is treated as corrupt.
    /// </summary>
    int SchemaVersion { get; set; }
}

/// <summary>What <see cref="VersionedJsonFile.Read{T}"/> found.</summary>
internal enum JsonFileStatus
{
    /// <summary>There is no such file.</summary>
    Missing,
    /// <summary>Read successfully.</summary>
    Ok,
    /// <summary>The file exists but could not be opened (locked, no access), or is unusable and could not be backed up. Not to be overwritten.</summary>
    Unreadable,
    /// <summary>Not valid JSON of this kind.</summary>
    Corrupt,
    /// <summary>Written by a newer app version.</summary>
    NewerVersion,
}

/// <summary>Loads and saves versioned JSON documents through source-generated metadata only.</summary>
internal static class VersionedJsonFile
{
    /// <summary>
    /// Reads <paramref name="path"/>. Missing file → no value. Corrupt file → renamed to <c>.bak</c>, no value.
    /// File written by a newer app version → copied to <c>.v{N}.bak</c>, no value. Earlier backups are kept. Never throws.
    /// </summary>
    public static JsonFileStatus Load<T>(string path, JsonTypeInfo<T> typeInfo, int currentVersion, out T? value)
        where T : class, IVersionedDocument
    {
        var status = Read(path, typeInfo, currentVersion, out value, out int version);
        bool saved = status switch
        {
            JsonFileStatus.Corrupt => Backup(path, ".bak", move: true),
            JsonFileStatus.NewerVersion => Backup(path, $".v{version}.bak", move: false), // a later save must not lose it
            _ => true,
        };
        return saved ? status : JsonFileStatus.Unreadable;
    }

    /// <summary>
    /// Replaces <paramref name="path"/>, whose content is described by <paramref name="known"/>. One that could not be read
    /// is copied first, for a store that has to go on without it. Throws if that is not possible either.
    /// </summary>
    public static void Write(string path, byte[] bytes, ref JsonFileStatus known)
    {
        if (known == JsonFileStatus.Unreadable && File.Exists(path) && !Backup(path, ".bak", move: false))
            throw new IOException($"'{path}' could be neither read nor backed up, so it is not overwritten.");
        AtomicFile.WriteAllBytes(path, bytes);
        known = JsonFileStatus.Ok;
    }

    /// <summary>Reads <paramref name="path"/> without ever touching it. <paramref name="value"/> is null unless the result is Ok.</summary>
    public static JsonFileStatus Read<T>(string path, JsonTypeInfo<T> typeInfo, int currentVersion, out T? value, out int version)
        where T : class, IVersionedDocument
    {
        value = null;
        version = 0;
        byte[] bytes;
        try
        {
            if (!File.Exists(path))
                return JsonFileStatus.Missing;
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"pdf-x workspace: cannot read {path}: {ex.Message}");
            return JsonFileStatus.Unreadable;
        }

        T? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize(ToPlainUtf8(bytes), typeInfo);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return JsonFileStatus.Corrupt;
        }
        version = parsed?.SchemaVersion ?? 0;
        if (version <= 0)
            return JsonFileStatus.Corrupt;
        if (version > currentVersion)
            return JsonFileStatus.NewerVersion;
        value = parsed;
        return JsonFileStatus.Ok;
    }

    /// <summary>
    /// The content as the JSON reader wants it: UTF-8 without a byte-order mark. pdf-x writes no mark, but some editors do, and
    /// Windows PowerShell does so in UTF-8 and in UTF-16.
    /// </summary>
    private static ReadOnlySpan<byte> ToPlainUtf8(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(Encoding.UTF8.Preamble))
            return bytes[Encoding.UTF8.Preamble.Length..];
        if (bytes.StartsWith(Encoding.Unicode.Preamble))
            return Encoding.UTF8.GetBytes(Encoding.Unicode.GetString(bytes[Encoding.Unicode.Preamble.Length..]));
        return bytes;
    }

    public static byte[] Serialize<T>(T value, JsonTypeInfo<T> typeInfo) =>
        JsonSerializer.SerializeToUtf8Bytes(value, typeInfo);

    /// <summary>Keeps the file under a name that is not taken yet, unless that content has been kept before.</summary>
    private static bool Backup(string path, string suffix, bool move)
    {
        try
        {
            string backup = path + suffix;
            for (int n = 2; File.Exists(backup); n++)
            {
                if (File.ReadAllBytes(backup).AsSpan().SequenceEqual(File.ReadAllBytes(path)))
                {
                    if (move) File.Delete(path);
                    return true;
                }
                backup = $"{path}.{n}{suffix}";
            }
            if (move) File.Move(path, backup);
            else File.Copy(path, backup);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"pdf-x workspace: cannot back up {path}: {ex.Message}");
            return false;
        }
    }
}
