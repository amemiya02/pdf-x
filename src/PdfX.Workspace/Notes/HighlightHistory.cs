namespace PdfX.Workspace.Notes;

/// <summary>What became of one highlight: made (no <paramref name="Before"/>), removed (no <paramref name="After"/>) or edited.</summary>
/// <param name="Before">As it was.</param>
/// <param name="After">As it is now.</param>
public readonly record struct HighlightChange(Highlight? Before, Highlight? After)
{
    /// <summary>The change that takes this one back.</summary>
    public HighlightChange Reversed => new(After, Before);

    /// <summary>The highlight it is about.</summary>
    public string Id => (Before ?? After)!.Id;
}

/// <summary>
/// The changes the reader has made to the highlights of a document, to be taken back and made again. One step may cover
/// several highlights: those of a selection that reaches across pages were made by one key press.
/// </summary>
public sealed class HighlightHistory
{
    /// <summary>The most steps that are remembered.</summary>
    public const int Capacity = 100;

    private readonly List<HighlightChange[]> _done = [];
    private readonly Stack<HighlightChange[]> _undone = []; // as they were made when taking them back

    /// <summary>Something can be taken back.</summary>
    public bool CanUndo => _done.Count > 0;
    /// <summary>Something that was taken back can be made again.</summary>
    public bool CanRedo => _undone.Count > 0;

    /// <summary>This and nothing else is what <see cref="Undo"/> would take back.</summary>
    public bool IsLast(HighlightChange change) => _done.Count > 0 && _done[^1] is [var only] && only == change;

    /// <summary>Remembers a step. Changes nothing by itself. Whatever had been taken back before cannot be made again after this.</summary>
    public void Add(params HighlightChange[] step)
    {
        if (step.Length == 0) return;
        _undone.Clear();
        _done.Add(step);
        if (_done.Count > Capacity) _done.RemoveAt(0);
    }

    /// <summary>
    /// Takes the last step back. <paramref name="make"/> is given each change for that and returns it as it was really made,
    /// or null if it could not be: the highlight may have been edited or removed in another window since, and what is made
    /// again later is what was there. False when nothing could be done.
    /// </summary>
    public bool Undo(Func<HighlightChange, HighlightChange?> make)
    {
        if (_done.Count == 0) return false;
        var step = _done[^1];
        _done.RemoveAt(_done.Count - 1);
        var made = Reverse(step, make);
        if (made.Length > 0) _undone.Push(made);
        return made.Length > 0;
    }

    /// <summary>Makes the step that was taken back last again, in the same way.</summary>
    public bool Redo(Func<HighlightChange, HighlightChange?> make)
    {
        if (!_undone.TryPop(out var step)) return false;
        var made = Reverse(step, make);
        if (made.Length > 0) _done.Add(made);
        return made.Length > 0;
    }

    private static HighlightChange[] Reverse(HighlightChange[] step, Func<HighlightChange, HighlightChange?> make)
    {
        var made = new List<HighlightChange>(step.Length);
        for (int i = step.Length - 1; i >= 0; i--)
            if (make(step[i].Reversed) is { } change) made.Add(change);
        return [.. made];
    }

    /// <summary>Forgets everything: the document is another one now, and the places of the old one mean nothing in it.</summary>
    public void Clear()
    {
        _done.Clear();
        _undone.Clear();
    }
}
