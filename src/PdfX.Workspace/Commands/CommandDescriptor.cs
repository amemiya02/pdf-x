namespace PdfX.Workspace.Commands;

/// <summary>
/// Describes one command for the palette, menus and the shortcut cheat sheet. The shell owns execution and
/// availability; this type is pure data.
/// </summary>
public sealed record CommandDescriptor
{
    /// <summary>Stable identifier, e.g. <c>"view.fitWidth"</c>.</summary>
    public required string Id { get; init; }
    /// <summary>Display name, e.g. "Fit Width".</summary>
    public required string Title { get; init; }
    /// <summary>Group shown next to the title, e.g. "View".</summary>
    public string Category { get; init; } = "";
    /// <summary>Aliases searched in addition to the title (English and Chinese, e.g. "标尺", "ruler").</summary>
    public IReadOnlyList<string> Keywords { get; init; } = [];
    /// <summary>Shortcut display string, e.g. "Ctrl+K"; null if none.</summary>
    public string? Shortcut { get; init; }
    /// <summary>Segoe Fluent Icons glyph (e.g. ""); null if none.</summary>
    public string? Glyph { get; init; }
}
