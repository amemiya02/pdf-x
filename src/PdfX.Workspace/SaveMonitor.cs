using PdfX.Workspace.Storage;

namespace PdfX.Workspace;

/// <summary>Watches the saving of all stores it is given to, so that the reader can be told when it does not work.</summary>
public sealed class SaveMonitor
{
    private readonly HashSet<DebouncedSaver> _failing = [];

    /// <summary>
    /// A file could not be saved several times in a row. Raised once, however many files it concerns, and again only after
    /// all of them were saved in between. On a thread-pool thread.
    /// </summary>
    public event EventHandler? KeepsFailing;

    internal void Report(DebouncedSaver saver, bool failing)
    {
        lock (_failing)
        {
            if (!failing) _failing.Remove(saver);
            if (!failing || !_failing.Add(saver) || _failing.Count > 1) return;
        }
        try { KeepsFailing?.Invoke(this, EventArgs.Empty); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"pdf-x workspace: {ex}"); } // saving goes on whatever comes of it
    }
}
