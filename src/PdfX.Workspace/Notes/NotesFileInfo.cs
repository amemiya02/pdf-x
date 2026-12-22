using System.Text.Json;

namespace PdfX.Workspace.Notes;

/// <summary>What is known about a file of the notes folder without reading all of it.</summary>
/// <param name="Paths">Current and earlier paths of the document, normalised.</param>
/// <param name="ChangedUtc">Last write time.</param>
internal sealed record NotesFileInfo(string[] Paths, DateTime ChangedUtc)
{
    /// <summary>
    /// Reads the start of <paramref name="file"/> up to the highlights. Null when it is not a notes file.
    /// Throws the usual I/O exceptions when it cannot be opened.
    /// </summary>
    public static NotesFileInfo? Read(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0);
        var written = File.GetLastWriteTimeUtc(stream.SafeFileHandle);
        var buffer = new byte[2048];
        int length = 0;
        while (true)
        {
            length += stream.ReadAtLeast(buffer.AsSpan(length), buffer.Length - length, throwOnEndOfStream: false);
            bool whole = length < buffer.Length;
            try
            {
                if (ReadHead(buffer.AsSpan(0, length), written, whole) is { } info)
                    return info;
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) // the latter: text that is not UTF-8
            {
                return null;
            }
            if (whole) return null;
            Array.Resize(ref buffer, buffer.Length * 4);
        }
    }

    /// <summary>Null when <paramref name="json"/> ends before everything was seen.</summary>
    private static NotesFileInfo? ReadHead(ReadOnlySpan<byte> json, DateTime written, bool whole)
    {
        var options = new JsonReaderOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
        var reader = new Utf8JsonReader(json, whole, new JsonReaderState(options));
        if (!reader.Read()) return null;
        if (reader.TokenType != JsonTokenType.StartObject) throw new JsonException();

        string? filePath = null;
        List<string> others = [];
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject) return Result();
            string name = reader.GetString()!;
            if (Is("filePath"))
            {
                if (!reader.Read()) return null;
                if (reader.TokenType != JsonTokenType.String) { if (!reader.TrySkip()) return null; }
                else filePath = reader.GetString();
            }
            else if (Is("otherPaths"))
            {
                if (!reader.Read()) return null;
                if (reader.TokenType != JsonTokenType.StartArray)
                {
                    if (!reader.TrySkip()) return null;
                    continue;
                }
                while (true)
                {
                    if (!reader.Read()) return null;
                    if (reader.TokenType == JsonTokenType.EndArray) break;
                    if (reader.TokenType == JsonTokenType.String) others.Add(reader.GetString()!);
                }
            }
            else if (Is("highlights") && filePath is not null)
            {
                return Result(); // DocumentNotes is written with its highlights and marks last.
            }
            else if (!reader.TrySkip())
            {
                return null;
            }

            bool Is(string property) => name.Equals(property, StringComparison.OrdinalIgnoreCase);
        }
        return null;

        NotesFileInfo Result() =>
            new([.. others.Prepend(filePath ?? "").Where(p => !string.IsNullOrWhiteSpace(p)).Select(WorkspacePaths.NormalizePath)], written);
    }
}
