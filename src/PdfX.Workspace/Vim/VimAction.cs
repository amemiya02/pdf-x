namespace PdfX.Workspace.Vim;

/// <summary>Action kinds produced by <see cref="VimKeyMachine"/>. Switch over this enum exhaustively.</summary>
public enum VimActionKind
{
    /// <summary>Scroll by <see cref="VimAction.Count"/> lines (negative = up). When the ruler is on the shell may move the ruler instead.</summary>
    ScrollLines,
    /// <summary>Scroll by <see cref="VimAction.Count"/> half viewports (negative = up).</summary>
    ScrollHalfPage,
    /// <summary>Scroll by <see cref="VimAction.Count"/> full viewports (negative = up).</summary>
    ScrollPage,
    /// <summary>Scroll horizontally by <see cref="VimAction.Count"/> steps (negative = left).</summary>
    ScrollHorizontal,
    /// <summary>Go to the first page.</summary>
    GoToFirstPage,
    /// <summary>Go to the last page.</summary>
    GoToLastPage,
    /// <summary>Go to the 1-based page <see cref="VimAction.Count"/>.</summary>
    GoToPage,
    /// <summary>Advance <see cref="VimAction.Count"/> pages.</summary>
    NextPage,
    /// <summary>Go back <see cref="VimAction.Count"/> pages.</summary>
    PreviousPage,
    /// <summary>Zoom in <see cref="VimAction.Count"/> steps.</summary>
    ZoomIn,
    /// <summary>Zoom out <see cref="VimAction.Count"/> steps.</summary>
    ZoomOut,
    /// <summary>Fit the whole page.</summary>
    FitPage,
    /// <summary>Fit page width.</summary>
    FitWidth,
    /// <summary>Open the find box. <see cref="VimAction.Count"/> is 1 for forward (<c>/</c>) or -1 for backward (<c>?</c>).</summary>
    StartSearch,
    /// <summary>Next search match (<see cref="VimAction.Count"/> times).</summary>
    NextMatch,
    /// <summary>Previous search match (<see cref="VimAction.Count"/> times).</summary>
    PreviousMatch,
    /// <summary>Show link hints; choosing one navigates.</summary>
    LinkHintsNavigate,
    /// <summary>Show link hints; choosing one opens a preview card.</summary>
    LinkHintsPreview,
    /// <summary>Save the current position under <see cref="VimAction.Mark"/> (uppercase = global).</summary>
    SetMark,
    /// <summary>Jump to mark <see cref="VimAction.Mark"/>.</summary>
    JumpToMark,
    /// <summary>Toggle the reading ruler.</summary>
    ToggleRuler,
    /// <summary>Navigation history back.</summary>
    Back,
    /// <summary>Navigation history forward.</summary>
    Forward,
    /// <summary>Open the command palette.</summary>
    OpenPalette,
    /// <summary>Toggle the sidebar.</summary>
    ToggleSidebar,
    /// <summary>Show/hide the outline panel.</summary>
    ToggleOutline,
    /// <summary>Highlight the current selection.</summary>
    HighlightSelection,
    /// <summary>Copy the current selection.</summary>
    CopySelection,
    /// <summary>Next tab (<see cref="VimAction.Count"/> times).</summary>
    NextTab,
    /// <summary>Previous tab (<see cref="VimAction.Count"/> times).</summary>
    PreviousTab,
    /// <summary>Esc: close hints / transient layers, clear selection.</summary>
    Escape,
}

/// <summary>
/// An action requested by a key sequence.
/// </summary>
/// <param name="Kind">What to do.</param>
/// <param name="Count">Signed amount (see each <see cref="VimActionKind"/>); 1 when not applicable.</param>
/// <param name="Mark">Mark letter for <see cref="VimActionKind.SetMark"/>/<see cref="VimActionKind.JumpToMark"/>, otherwise '\0'.</param>
public readonly record struct VimAction(VimActionKind Kind, int Count = 1, char Mark = '\0')
{
    /// <inheritdoc />
    public override string ToString() => Mark != '\0' ? $"{Kind}('{Mark}')" : $"{Kind}({Count})";
}
