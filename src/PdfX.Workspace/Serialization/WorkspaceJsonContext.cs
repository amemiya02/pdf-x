using System.Text.Json;
using System.Text.Json.Serialization;
using PdfX.Workspace.Notes;
using PdfX.Workspace.Recent;
using PdfX.Workspace.Session;
using PdfX.Workspace.Settings;

namespace PdfX.Workspace.Serialization;

/// <summary>Source-generated JSON metadata for every persisted workspace document (AOT/trim safe).</summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(SessionState))]
[JsonSerializable(typeof(RecentFilesData))]
[JsonSerializable(typeof(DocumentNotes))]
[JsonSerializable(typeof(GlobalMarksData))]
[JsonSerializable(typeof(PdfX.Workspace.Updates.GitHubRelease))]
public sealed partial class WorkspaceJsonContext : JsonSerializerContext
{
}
