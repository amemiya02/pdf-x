namespace PdfX.Workspace;

/// <summary>Something to say to the reader, with something to do about it if <paramref name="Action"/> is given.</summary>
public sealed record Notice(string Message, bool IsFailure, string? Action = null, Action? Run = null);

/// <summary>
/// What is being said to the reader. There is one place for it, and two kinds: a word in passing gives way to the next one
/// or to time, a failure stays until it is put away, and is there again after a word in passing.
/// </summary>
public sealed class Notices
{
    /// <summary>The most failures shown at once: a session of files on a drive that is gone fails with each of them.</summary>
    public const int MaxFailures = 6;

    private readonly List<string> _failures = [];
    private Notice? _passing;

    /// <summary>What to show now; null when there is nothing to say.</summary>
    public Notice? Shown => _passing ?? (_failures.Count > 0 ? new Notice(string.Join('\n', _failures), IsFailure: true) : null);

    /// <summary>Says something in passing.</summary>
    public void Tell(string message, string? action = null, Action? run = null) => _passing = new Notice(message, IsFailure: false, action, run);

    /// <summary>Tells of a failure, together with those not put away yet. An offer such as Undo gets its time first.</summary>
    public void Fail(string message)
    {
        _failures.Remove(message);
        _failures.Add(message);
        if (_failures.Count > MaxFailures) _failures.RemoveAt(0);
        if (_passing is { Action: null }) _passing = null;
    }

    /// <summary>What is shown has been seen, or its time is over.</summary>
    public void PutAway()
    {
        if (_passing is not null) _passing = null;
        else _failures.Clear();
    }
}
