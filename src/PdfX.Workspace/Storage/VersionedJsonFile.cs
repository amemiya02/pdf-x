using System.Diagnostics;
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

/// <summary>Loads and saves versioned JSON documents through source-generated metadata only.</summary>
internal static class VersionedJsonFile
{
    /// <summary>
    /// Reads <paramref name="path"/>. Missing file → <c>null</c>. Corrupt file → renamed to <c>.bak</c>, <c>null</c>.
    /// File written by a newer app version → copied to <c>.v{N}.bak</c>, <c>null</c>. Never throws.
    /// </summary>
    public static T? TryLoad<T>(string path, JsonTypeInfo<T> typeInfo, int currentVersion)
        where T : class, IVersionedDocument
    {
        byte[] bytes;
        try
        {
            if (!File.Exists(path))
                return null;
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"pdf-x workspace: cannot read {path}: {ex.Message}");
            return null;
        }
        return Interpret(path, bytes, typeInfo, currentVersion);
    }

    /// <summary>Async variant of <see cref="TryLoad{T}"/>; also never throws.</summary>
    public static async Task<T?> TryLoadAsync<T>(string path, JsonTypeInfo<T> typeInfo, int currentVersion)
        where T : class, IVersionedDocument
    {
        byte[] bytes;
        try
        {
            if (!File.Exists(path))
                return null;
            bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"pdf-x workspace: cannot read {path}: {ex.Message}");
            return null;
        }
        return Interpret(path, bytes, typeInfo, currentVersion);
    }

    private static T? Interpret<T>(string path, byte[] bytes, JsonTypeInfo<T> typeInfo, int currentVersion)
        where T : class, IVersionedDocument
    {
        T? value;
        try
        {
            value = JsonSerializer.Deserialize(bytes, typeInfo);
        }
        catch (JsonException)
        {
            value = null;
        }
        catch (NotSupportedException)
        {
            value = null;
        }

        if (value is null || value.SchemaVersion <= 0)
        {
            Backup(path, path + ".bak", move: true);
            return null;
        }
        if (value.SchemaVersion > currentVersion)
        {
            // Written by a newer pdf-x: keep a copy so a later downgrade-then-save cannot lose it.
            Backup(path, $"{path}.v{value.SchemaVersion}.bak", move: false);
            return null;
        }
        return value;
    }

    public static byte[] Serialize<T>(T value, JsonTypeInfo<T> typeInfo) =>
        JsonSerializer.SerializeToUtf8Bytes(value, typeInfo);

    private static void Backup(string path, string backupPath, bool move)
    {
        try
        {
            if (move)
                File.Move(path, backupPath, overwrite: true);
            else
                File.Copy(path, backupPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"pdf-x workspace: cannot back up {path}: {ex.Message}");
        }
    }
}
