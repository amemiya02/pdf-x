using System.Text.Json.Serialization;
using PdfX.Workspace.Serialization;
using PdfX.Workspace.Storage;

namespace PdfX.Workspace.Session;

/// <summary>How a view's zoom is determined.</summary>
[JsonConverter(typeof(ForgivingEnumConverter<ZoomMode>))]
public enum ZoomMode
{
    /// <summary>Explicit zoom factor (<c>Zoom</c>).</summary>
    Custom,
    /// <summary>Recomputed to fit page width.</summary>
    FitWidth,
    /// <summary>Recomputed to fit the whole page.</summary>
    FitPage,
}

/// <summary>Orientation of a split tab.</summary>
[JsonConverter(typeof(ForgivingEnumConverter<SplitOrientation>))]
public enum SplitOrientation
{
    /// <summary>Views side by side (vertical divider).</summary>
    Horizontal,
    /// <summary>Views stacked (horizontal divider).</summary>
    Vertical,
}

/// <summary>A position inside a document: page plus top-left anchor in page points, and zoom.</summary>
public sealed class ViewAnchor
{
    /// <summary>0-based page index.</summary>
    public int PageIndex { get; set; }
    /// <summary>Horizontal anchor in page points (PDF user units, origin top-left of the page).</summary>
    public float X { get; set; }
    /// <summary>Vertical anchor in page points (origin top-left of the page).</summary>
    public float Y { get; set; }
    /// <summary>Zoom factor (1 = 100 %), meaningful when <see cref="ZoomMode"/> is <see cref="Session.ZoomMode.Custom"/>.</summary>
    public double Zoom { get; set; } = 1;
    /// <summary>Zoom mode.</summary>
    public ZoomMode ZoomMode { get; set; } = ZoomMode.FitWidth;
    /// <summary>Clockwise quarter turns applied by the reader, 0-3.</summary>
    public int Rotation { get; set; }

    /// <summary>Copy.</summary>
    public ViewAnchor Clone() => (ViewAnchor)MemberwiseClone();
}

/// <summary>One restored tab.</summary>
public sealed class TabState
{
    /// <summary>Absolute document path.</summary>
    public string FilePath { get; set; } = "";
    /// <summary>0-based page index of the primary view.</summary>
    public int PageIndex { get; set; }
    /// <summary>Horizontal anchor in page points.</summary>
    public float X { get; set; }
    /// <summary>Vertical anchor in page points.</summary>
    public float Y { get; set; }
    /// <summary>Zoom factor (1 = 100 %).</summary>
    public double Zoom { get; set; } = 1;
    /// <summary>Zoom mode of the primary view.</summary>
    public ZoomMode ZoomMode { get; set; } = ZoomMode.FitWidth;
    /// <summary>Clockwise quarter turns of the primary view, 0-3.</summary>
    public int Rotation { get; set; }

    /// <summary>Document shown in the secondary (split) view, or <c>null</c> when not split. May equal <see cref="FilePath"/>.</summary>
    public string? SplitFilePath { get; set; }
    /// <summary>Position of the secondary view; ignored when <see cref="SplitFilePath"/> is null.</summary>
    public ViewAnchor? SplitAnchor { get; set; }
    /// <summary>Fraction of space given to the primary view, 0.1–0.9 (default 0.5).</summary>
    public double SplitRatio { get; set; } = 0.5;
    /// <summary>Split orientation.</summary>
    public SplitOrientation SplitOrientation { get; set; } = SplitOrientation.Horizontal;

    /// <summary>Deep copy.</summary>
    public TabState Clone()
    {
        var c = (TabState)MemberwiseClone();
        c.SplitAnchor = SplitAnchor?.Clone();
        return c;
    }
}

/// <summary>Main window placement in physical pixels.</summary>
public sealed class WindowPlacement
{
    /// <summary>Left edge (physical px).</summary>
    public int X { get; set; }
    /// <summary>Top edge (physical px).</summary>
    public int Y { get; set; }
    /// <summary>Width (physical px); 0 = let the shell choose.</summary>
    public int Width { get; set; }
    /// <summary>Height (physical px); 0 = let the shell choose.</summary>
    public int Height { get; set; }
    /// <summary>Window was maximised (X/Y/Width/Height are then the restore bounds).</summary>
    public bool IsMaximized { get; set; }
}

/// <summary>Everything needed to restore the previous session.</summary>
public sealed class SessionState : IVersionedDocument
{
    /// <summary>Current file format version.</summary>
    public const int CurrentSchemaVersion = 1;

    /// <inheritdoc />
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    /// <summary>Main window placement.</summary>
    public WindowPlacement Window { get; set; } = new();
    /// <summary>Open tabs, left to right.</summary>
    public List<TabState> Tabs { get; set; } = [];
    /// <summary>Index into <see cref="Tabs"/>, or -1 when there are no tabs.</summary>
    public int ActiveTabIndex { get; set; } = -1;

    /// <summary>Deep copy.</summary>
    public SessionState Clone() => new()
    {
        SchemaVersion = SchemaVersion,
        Window = new WindowPlacement
        {
            X = Window.X, Y = Window.Y, Width = Window.Width, Height = Window.Height, IsMaximized = Window.IsMaximized,
        },
        Tabs = Tabs.ConvertAll(t => t.Clone()),
        ActiveTabIndex = ActiveTabIndex,
    };

    internal void Normalize()
    {
        SchemaVersion = CurrentSchemaVersion;
        Window ??= new WindowPlacement();
        Tabs ??= [];
        Tabs.RemoveAll(t => t is null || string.IsNullOrWhiteSpace(t.FilePath));
        foreach (var t in Tabs)
        {
            if (!double.IsFinite(t.SplitRatio)) t.SplitRatio = 0.5;
            t.SplitRatio = Math.Clamp(t.SplitRatio, 0.1, 0.9);
            if (!double.IsFinite(t.Zoom) || t.Zoom <= 0) t.Zoom = 1;
            if (t.PageIndex < 0) t.PageIndex = 0;
            t.Rotation &= 3; // four quarter turns are none; also right for negative values
            if (t.SplitFilePath is not null) t.SplitAnchor ??= new ViewAnchor();
            if (t.SplitAnchor is { } split) split.Rotation &= 3;
        }
        ActiveTabIndex = Tabs.Count == 0 ? -1 : Math.Clamp(ActiveTabIndex, 0, Tabs.Count - 1);
    }
}
