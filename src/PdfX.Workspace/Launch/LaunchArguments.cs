using System.Globalization;

namespace PdfX.Workspace.Launch;

/// <summary>A forward-search request from an editor.</summary>
/// <param name="TexPath">Absolute source path.</param>
/// <param name="Line">1-based line.</param>
/// <param name="Column">1-based column, 0 when unknown.</param>
public sealed record ForwardSearchRequest(string TexPath, int Line, int Column);

/// <summary>
/// Command-line options of pdf-x.
/// <code>
/// pdf-x [options] file.pdf[#page=N] ...
///   --page N | -p N | --page=N             open the first file at 1-based page N
///   --synctex-forward "line:col:file.tex"  forward search (also --synctex-forward=...)
///   -forward-search file.tex line          SumatraPDF-compatible form (also --forward-search)
///   --new-window                           do not hand off to an existing instance
///   --                                     everything after is a file
/// </code>
/// Unknown options are collected in <see cref="Unrecognized"/> and otherwise ignored.
/// </summary>
public sealed class LaunchArguments
{
    /// <summary>Absolute document paths, in order.</summary>
    public IReadOnlyList<string> Files { get; init; } = [];
    /// <summary>1-based page for the first file, or null.</summary>
    public int? Page { get; init; }
    /// <summary>Forward-search request, or null.</summary>
    public ForwardSearchRequest? ForwardSearch { get; init; }
    /// <summary>Force a new window/process instead of reusing a running instance.</summary>
    public bool NewWindow { get; init; }
    /// <summary>Options that were not understood (for diagnostics).</summary>
    public IReadOnlyList<string> Unrecognized { get; init; } = [];

    /// <summary>Parses <paramref name="args"/>; relative paths are made absolute against <paramref name="baseDirectory"/> (default: current directory). Never throws on bad input.</summary>
    public static LaunchArguments Parse(string[] args, string? baseDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        string baseDir = baseDirectory ?? Environment.CurrentDirectory;
        var files = new List<string>();
        var unknown = new List<string>();
        int? page = null;
        ForwardSearchRequest? forward = null;
        bool newWindow = false, onlyFiles = false;

        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i] ?? "";
            if (a.Length == 0) continue;
            if (onlyFiles || !(a.StartsWith('-') && a.Length > 1))
            {
                AddFile(a);
                continue;
            }
            if (a == "--") { onlyFiles = true; continue; }

            string name = a;
            string? inlineValue = null;
            int eq = a.IndexOf('=');
            if (a.StartsWith("--", StringComparison.Ordinal) && eq > 2)
            {
                name = a[..eq];
                inlineValue = a[(eq + 1)..];
            }
            string? Next() => inlineValue ?? (i + 1 < args.Length ? args[++i] : null);

            switch (name.ToLowerInvariant())
            {
                case "--page" or "-p" or "-page":
                    if (TryPositive(Next(), out int p)) page = p;
                    break;
                case "--synctex-forward":
                    if (Next() is { } spec && TryParseForwardSpec(spec, baseDir, out var fs)) forward = fs;
                    break;
                case "-forward-search" or "--forward-search":
                    {
                        string? tex = i + 1 < args.Length ? args[++i] : null;
                        string? lineText = i + 1 < args.Length ? args[++i] : null;
                        if (tex is not null && TryPositive(lineText, out int ln))
                            forward = new ForwardSearchRequest(MakeAbsolute(tex, baseDir), ln, 0);
                        break;
                    }
                case "--new-window" or "-new-window":
                    newWindow = true;
                    break;
                default:
                    unknown.Add(a);
                    break;
            }
        }

        return new LaunchArguments
        {
            Files = files,
            Page = page,
            ForwardSearch = forward,
            NewWindow = newWindow,
            Unrecognized = unknown,
        };

        void AddFile(string raw)
        {
            string path = raw;
            int hash = raw.LastIndexOf("#page=", StringComparison.OrdinalIgnoreCase);
            if (hash > 0 && TryPositive(raw[(hash + 6)..], out int p))
            {
                path = raw[..hash];
                if (files.Count == 0 && page is null) page = p;
            }
            files.Add(MakeAbsolute(path, baseDir));
        }
    }

    /// <summary>Serialises back to arguments that <see cref="Parse"/> reads into an equivalent object (for handing off to another instance).</summary>
    public string[] ToArguments()
    {
        var list = new List<string>();
        if (NewWindow) list.Add("--new-window");
        if (Page is int p) { list.Add("--page"); list.Add(p.ToString(CultureInfo.InvariantCulture)); }
        if (ForwardSearch is { } f)
        {
            list.Add("--synctex-forward");
            list.Add(string.Create(CultureInfo.InvariantCulture, $"{f.Line}:{f.Column}:{f.TexPath}"));
        }
        if (Files.Count > 0)
        {
            list.Add("--");
            list.AddRange(Files);
        }
        return [.. list];
    }

    /// <summary>Parses <c>line:col:path</c> (path may contain a drive colon); <c>line:path</c> is also accepted.</summary>
    public static bool TryParseForwardSpec(string spec, string baseDirectory, out ForwardSearchRequest request)
    {
        request = null!;
        if (string.IsNullOrWhiteSpace(spec)) return false;
        spec = spec.Trim().Trim('"');
        int c1 = spec.IndexOf(':');
        if (c1 <= 0 || !TryPositive(spec[..c1], out int line)) return false;
        string rest = spec[(c1 + 1)..];
        int col = 0;
        int c2 = rest.IndexOf(':');
        if (c2 > 0 && int.TryParse(rest.AsSpan(0, c2), NumberStyles.None, CultureInfo.InvariantCulture, out int parsedCol))
        {
            col = parsedCol;
            rest = rest[(c2 + 1)..];
        }
        if (rest.Length == 0) return false;
        request = new ForwardSearchRequest(MakeAbsolute(rest, baseDirectory), line, col);
        return true;
    }

    private static bool TryPositive(string? s, out int value) =>
        int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= 1;

    private static string MakeAbsolute(string path, string baseDir)
    {
        try { return Path.GetFullPath(path.Trim('"'), baseDir); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return path; }
    }
}
