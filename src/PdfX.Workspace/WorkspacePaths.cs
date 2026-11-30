namespace PdfX.Workspace;

/// <summary>Well-known locations of pdf-x user data.</summary>
public static class WorkspacePaths
{
    /// <summary>Environment variable that relocates all user data (portable installs, isolated test runs).</summary>
    public const string DataDirectoryVariable = "PDFX_DATA_DIR";

    /// <summary>True when <see cref="DefaultRoot"/> came from <see cref="DataDirectoryVariable"/>.</summary>
    public static bool IsCustomRoot { get; private set; }

    /// <summary>Data root: <c>%PDFX_DATA_DIR%</c> when set, otherwise <c>%LOCALAPPDATA%\pdf-x</c>.</summary>
    public static string DefaultRoot { get; } = ResolveRoot();

    private static string ResolveRoot()
    {
        var custom = Environment.GetEnvironmentVariable(DataDirectoryVariable);
        if (!string.IsNullOrWhiteSpace(custom))
        {
            try
            {
                var full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(custom.Trim()));
                Directory.CreateDirectory(full); // a missing drive or a read-only parent fails here, not later
                IsCustomRoot = true;
                return full;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException)
            {
                // An unusable override falls back to the default location.
            }
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "pdf-x");
    }

    /// <summary>Default debounce interval used by all stores.</summary>
    public static TimeSpan DefaultSaveDelay { get; } = TimeSpan.FromMilliseconds(400);

    /// <summary>Normalises a document path for use as a lookup key (absolute; compared case-insensitively).</summary>
    public static string NormalizePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }

    /// <summary>Comparer used for all file-path keys (Windows paths are case-insensitive).</summary>
    public static StringComparer PathComparer => StringComparer.OrdinalIgnoreCase;
}
