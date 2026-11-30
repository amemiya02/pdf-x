using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace PdfX.Workspace.SyncTex;

/// <summary>Result of an inverse search (PDF → source).</summary>
/// <param name="FilePath">Absolute source file path.</param>
/// <param name="Line">1-based line.</param>
/// <param name="Column">1-based column, or -1 when SyncTeX does not know it (the usual case).</param>
public sealed record SyncTexSource(string FilePath, int Line, int Column);

/// <summary>Result of a forward search (source → PDF).</summary>
/// <param name="PageIndex">0-based page index.</param>
/// <param name="X">Left of the box in page points (top-left origin).</param>
/// <param name="Y">Top of the box in page points (top-left origin).</param>
/// <param name="Width">Box width in points (0 if unknown).</param>
/// <param name="Height">Box height in points (0 if unknown).</param>
public sealed record SyncTexTarget(int PageIndex, float X, float Y, float Width, float Height);

/// <summary>An editor invocation produced from a template (no shell involved).</summary>
/// <param name="FileName">Executable as written in the template (resolved against PATH when launched).</param>
/// <param name="Arguments">Arguments, each passed verbatim (the runtime quotes them).</param>
public sealed record EditorInvocation(string FileName, IReadOnlyList<string> Arguments);

/// <summary>
/// Thin wrapper around the <c>synctex</c> command-line tool (TeX Live / MiKTeX).
/// <para>Coordinate assumptions (from <c>synctex help edit</c>/<c>help view</c>): positions are in PostScript "big points"
/// (1/72 in, i.e. PDF user units at 100 %), measured from the <b>top-left</b> corner of the page, y growing downward;
/// pages are 1-based on the command line. This API is 0-based for pages. For <c>view</c>, the record's
/// <c>h</c>/<c>v</c> are the box's left edge and baseline, <c>W</c>/<c>H</c> its width and height, so the returned
/// rectangle is (h, v − H, W, H); when W/H are missing, (x, y) is returned as a zero-size point.</para>
/// <para>All processes run without a window, with redirected output, a 5 s timeout, and are killed on cancellation.</para>
/// </summary>
public sealed class SyncTexBridge
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private readonly Lazy<string?> _exe;

    /// <summary>Creates a bridge; <paramref name="synctexPath"/> overrides discovery.</summary>
    public SyncTexBridge(string? synctexPath = null)
    {
        _exe = new Lazy<string?>(() => synctexPath is not null && File.Exists(synctexPath) ? synctexPath : FindSyncTex());
    }

    /// <summary>True when <c>synctex.exe</c> was found (first access searches the disk).</summary>
    public bool IsAvailable => _exe.Value is not null;

    /// <summary>Resolved path of synctex.exe, or null.</summary>
    public string? ExecutablePath => _exe.Value;

    /// <summary>True when <c>&lt;name&gt;.synctex.gz</c> or <c>&lt;name&gt;.synctex</c> exists beside the PDF.</summary>
    public static bool HasSyncTexFile(string pdfPath)
    {
        if (string.IsNullOrEmpty(pdfPath)) return false;
        string stem = Path.ChangeExtension(pdfPath, null);
        return File.Exists(stem + ".synctex.gz") || File.Exists(stem + ".synctex");
    }

    /// <summary>Runs <c>synctex edit -o "page:x:y:pdf"</c>. Returns null if unavailable, timed out or nothing found.</summary>
    /// <param name="pdfPath">PDF path.</param>
    /// <param name="pageIndex0">0-based page.</param>
    /// <param name="xPt">X in page points from the left edge.</param>
    /// <param name="yPt">Y in page points from the top edge.</param>
    /// <param name="cancellationToken">Kills the process when cancelled.</param>
    public async Task<SyncTexSource?> InverseAsync(string pdfPath, int pageIndex0, float xPt, float yPt, CancellationToken cancellationToken = default)
    {
        string arg = string.Create(CultureInfo.InvariantCulture, $"{pageIndex0 + 1}:{xPt:0.###}:{yPt:0.###}:{pdfPath}");
        string? output = await RunAsync(["edit", "-o", arg], Path.GetDirectoryName(pdfPath), cancellationToken).ConfigureAwait(false);
        if (output is null) return null;
        var results = ParseEditOutput(output, Path.GetDirectoryName(Path.GetFullPath(pdfPath)));
        return results.Count > 0 ? results[0] : null;
    }

    /// <summary>Runs <c>synctex view -i "line:col:tex" -o "pdf"</c>. Returns the first box, or null.</summary>
    public async Task<SyncTexTarget?> ForwardAsync(string pdfPath, string texPath, int line, int column, CancellationToken cancellationToken = default)
    {
        string input = string.Create(CultureInfo.InvariantCulture, $"{line}:{Math.Max(column, 0)}:{texPath}");
        string? output = await RunAsync(["view", "-i", input, "-o", pdfPath], Path.GetDirectoryName(pdfPath), cancellationToken).ConfigureAwait(false);
        if (output is null) return null;
        var results = ParseViewOutput(output);
        return results.Count > 0 ? results[0] : null;
    }

    /// <summary>
    /// Parses <c>synctex edit</c> output (pure). Each <c>Input:</c> starts a record; <c>Line:</c> and <c>Column:</c> complete it.
    /// Relative inputs are resolved against <paramref name="baseDirectory"/> and normalised.
    /// </summary>
    public static IReadOnlyList<SyncTexSource> ParseEditOutput(string output, string? baseDirectory = null)
    {
        var list = new List<SyncTexSource>();
        string? input = null;
        int lineNo = 0, col = -1;
        void Flush()
        {
            if (input is not null && lineNo > 0) list.Add(new SyncTexSource(ResolvePath(input, baseDirectory), lineNo, col));
            input = null; lineNo = 0; col = -1;
        }

        foreach (var (key, value) in Records(output))
        {
            switch (key)
            {
                case "Input":
                    Flush();
                    input = value;
                    break;
                case "Line":
                    lineNo = ParseInt(value);
                    break;
                case "Column":
                    int c = ParseInt(value);
                    col = c > 0 ? c : -1;
                    break;
                case "SyncTeX result end":
                    Flush();
                    break;
            }
        }
        Flush();
        return list;
    }

    /// <summary>Parses <c>synctex view</c> output (pure). Each <c>Output:</c>/<c>Page:</c> starts a record.</summary>
    public static IReadOnlyList<SyncTexTarget> ParseViewOutput(string output)
    {
        var list = new List<SyncTexTarget>();
        int page = 0;
        float x = float.NaN, y = float.NaN, h = float.NaN, v = float.NaN, w = float.NaN, hh = float.NaN;
        void Flush()
        {
            if (page > 0)
            {
                if (!float.IsNaN(h) && !float.IsNaN(v) && !float.IsNaN(w) && !float.IsNaN(hh))
                    list.Add(new SyncTexTarget(page - 1, h, v - hh, w, hh));
                else if (!float.IsNaN(x) && !float.IsNaN(y))
                    list.Add(new SyncTexTarget(page - 1, x, y, 0, 0));
            }
            page = 0;
            x = y = h = v = w = hh = float.NaN;
        }

        foreach (var (key, value) in Records(output))
        {
            switch (key)
            {
                case "Page": Flush(); page = ParseInt(value); break;
                case "x": x = ParseFloat(value); break;
                case "y": y = ParseFloat(value); break;
                case "h": h = ParseFloat(value); break;
                case "v": v = ParseFloat(value); break;
                case "W": w = ParseFloat(value); break;
                case "H": hh = ParseFloat(value); break;
                case "SyncTeX result end": Flush(); break;
            }
        }
        Flush();
        return list;
    }

    /// <summary>
    /// Expands an editor template (pure). The template is split like a Windows command line (whitespace separates,
    /// double quotes group and are removed; <c>""</c> inside quotes is a literal quote) <b>before</b> substitution, so
    /// paths with spaces stay one argument. Placeholders: <c>%f</c> file, <c>%l</c> line, <c>%c</c> column
    /// (1 when unknown), <c>%%</c> percent.
    /// </summary>
    /// <exception cref="ArgumentException">Template is empty.</exception>
    public static EditorInvocation ExpandEditorTemplate(string template, SyncTexSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var tokens = SplitCommandLine(template ?? "");
        if (tokens.Count == 0) throw new ArgumentException("Editor command is empty.", nameof(template));
        var expanded = tokens.Select(t => Substitute(t, source)).ToList();
        return new EditorInvocation(expanded[0], expanded.Skip(1).ToArray());
    }

    /// <summary>
    /// Launches the editor for <paramref name="source"/> using <paramref name="template"/> (see <see cref="ExpandEditorTemplate"/>).
    /// The executable is resolved through PATH/PATHEXT. Batch files (<c>.cmd</c>/<c>.bat</c>, e.g. VS Code's <c>code.cmd</c>)
    /// are run directly (never via <c>cmd /c</c>) and only when no argument contains cmd metacharacters
    /// (<c>" % ! ^ &amp; | &lt; &gt;</c>), to prevent injection. Returns null on failure.
    /// </summary>
    public static Process? LaunchEditor(string template, SyncTexSource source)
    {
        EditorInvocation inv;
        try { inv = ExpandEditorTemplate(template, source); }
        catch (ArgumentException) { return null; }

        string? exe = ResolveExecutable(inv.FileName);
        if (exe is null) return null;
        string ext = Path.GetExtension(exe);
        if ((ext.Equals(".cmd", StringComparison.OrdinalIgnoreCase) || ext.Equals(".bat", StringComparison.OrdinalIgnoreCase))
            && inv.Arguments.Any(a => a.AsSpan().IndexOfAny("\"%!^&|<>\r\n") >= 0))
            return null;

        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(source.FilePath) ?? "",
        };
        foreach (var a in inv.Arguments) psi.ArgumentList.Add(a);
        try { return Process.Start(psi); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            Debug.WriteLine($"pdf-x: cannot launch editor: {ex.Message}");
            return null;
        }
    }

    /// <summary>Splits a command line into tokens (see <see cref="ExpandEditorTemplate"/>); pure.</summary>
    public static IReadOnlyList<string> SplitCommandLine(string commandLine)
    {
        var tokens = new List<string>();
        var sb = new StringBuilder();
        bool inQuotes = false, hasToken = false;
        for (int i = 0; i < commandLine.Length; i++)
        {
            char c = commandLine[i];
            if (c == '"')
            {
                if (inQuotes && i + 1 < commandLine.Length && commandLine[i + 1] == '"')
                {
                    sb.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
                hasToken = true;
            }
            else if (!inQuotes && char.IsWhiteSpace(c))
            {
                if (hasToken) tokens.Add(sb.ToString());
                sb.Clear();
                hasToken = false;
            }
            else
            {
                sb.Append(c);
                hasToken = true;
            }
        }
        if (hasToken) tokens.Add(sb.ToString());
        return tokens;
    }

    private static string Substitute(string token, SyncTexSource src)
    {
        var sb = new StringBuilder(token.Length + src.FilePath.Length);
        for (int i = 0; i < token.Length; i++)
        {
            if (token[i] == '%' && i + 1 < token.Length)
            {
                switch (token[i + 1])
                {
                    case 'f': sb.Append(src.FilePath); i++; continue;
                    case 'l': sb.Append(src.Line.ToString(CultureInfo.InvariantCulture)); i++; continue;
                    case 'c': sb.Append((src.Column > 0 ? src.Column : 1).ToString(CultureInfo.InvariantCulture)); i++; continue;
                    case '%': sb.Append('%'); i++; continue;
                }
            }
            sb.Append(token[i]);
        }
        return sb.ToString();
    }

    private async Task<string?> RunAsync(string[] args, string? workingDirectory, CancellationToken cancellationToken)
    {
        string? exe = _exe.Value;
        if (exe is null) return null;

        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            WorkingDirectory = string.IsNullOrEmpty(workingDirectory) ? "" : workingDirectory,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        Process? process = null;
        try
        {
            process = Process.Start(psi);
            if (process is null) return null;
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            string text = await stdout.ConfigureAwait(false);
            await stderr.ConfigureAwait(false);
            return text;
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            cancellationToken.ThrowIfCancellationRequested();
            return null; // timed out
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            TryKill(process);
            return null;
        }
        finally
        {
            process?.Dispose();
        }
    }

    private static void TryKill(Process? p)
    {
        try { if (p is { HasExited: false }) p.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
    }

    private static IEnumerable<(string Key, string Value)> Records(string output)
    {
        foreach (var raw in (output ?? "").Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.StartsWith("SyncTeX result end", StringComparison.Ordinal))
            {
                yield return ("SyncTeX result end", "");
                continue;
            }
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            yield return (line[..colon], line[(colon + 1)..].Trim());
        }
    }

    private static string ResolvePath(string path, string? baseDirectory)
    {
        try
        {
            if (!Path.IsPathRooted(path) && !string.IsNullOrEmpty(baseDirectory))
                path = Path.Combine(baseDirectory, path);
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }

    private static int ParseInt(string s) =>
        int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 0;

    private static float ParseFloat(string s) =>
        float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : float.NaN;

    /// <summary>Searches PATH, then common TeX Live and MiKTeX install folders.</summary>
    private static string? FindSyncTex()
    {
        var candidates = new List<string>();
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            candidates.Add(Path.Combine(dir.Trim('"'), "synctex.exe"));

        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        candidates.Add(Path.Combine(local, @"Programs\MiKTeX\miktex\bin\x64\synctex.exe"));
        candidates.Add(Path.Combine(pf, @"MiKTeX\miktex\bin\x64\synctex.exe"));

        foreach (var texRoot in new[] { @"C:\texlive", Path.Combine(pf, "texlive") })
        {
            try
            {
                if (!Directory.Exists(texRoot)) continue;
                foreach (var year in Directory.GetDirectories(texRoot).OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
                {
                    candidates.Add(Path.Combine(year, @"bin\windows\synctex.exe"));
                    candidates.Add(Path.Combine(year, @"bin\win64\synctex.exe"));
                    candidates.Add(Path.Combine(year, @"bin\win32\synctex.exe"));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        foreach (var c in candidates)
        {
            try { if (File.Exists(c)) return c; }
            catch (Exception ex) when (ex is ArgumentException or IOException) { }
        }
        return null;
    }

    private static string? ResolveExecutable(string name)
    {
        try
        {
            if (Path.IsPathRooted(name) || name.Contains('\\') || name.Contains('/'))
                return File.Exists(name) ? Path.GetFullPath(name) : null;

            string[] exts = Path.HasExtension(name)
                ? [""]
                : (Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD").Split(';', StringSplitOptions.RemoveEmptyEntries);
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                foreach (var ext in exts)
                {
                    string candidate = Path.Combine(dir.Trim('"'), name + ext);
                    if (File.Exists(candidate)) return candidate;
                }
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException) { }
        return null;
    }
}
