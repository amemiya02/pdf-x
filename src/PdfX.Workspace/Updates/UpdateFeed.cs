using System.Text.Json;
using System.Text.Json.Serialization;
using PdfX.Workspace.Serialization;

namespace PdfX.Workspace.Updates;

/// <summary>A published version of pdf-x.</summary>
/// <param name="Version">The version, parsed from the release tag.</param>
/// <param name="Notes">Release notes as written (Markdown), possibly empty.</param>
/// <param name="PageUrl">The release page, for reading the notes or downloading by hand.</param>
/// <param name="Package">The download for this machine, or null when the release has none that can be verified.</param>
public sealed record UpdateInfo(Version Version, string Notes, Uri PageUrl, UpdatePackage? Package);

/// <summary>A downloadable build, with what is needed to check that the download is the published file.</summary>
/// <param name="Url">HTTPS download address on github.com.</param>
/// <param name="Size">Exact size in bytes.</param>
/// <param name="Sha256">Lower-case hex SHA-256 of the file.</param>
public sealed record UpdatePackage(Uri Url, long Size, string Sha256);

/// <summary>Reads the project's GitHub releases feed.</summary>
public static class UpdateFeed
{
    /// <summary>The newest non-draft, non-prerelease release.</summary>
    public const string LatestReleaseUrl = "https://api.github.com/repos/amemiya02/pdf-x/releases/latest";

    // Downloads are only ever taken from the project's own release assets.
    private const string PackageHost = "github.com";
    private const string PackagePathPrefix = "/amemiya02/pdf-x/releases/download/";

    /// <summary>Largest package the updater will accept (a build is about 35 MB).</summary>
    public const long MaxPackageSize = 400L * 1024 * 1024;

    /// <summary>Asks GitHub for the latest release. Returns null when the answer is not a usable release.</summary>
    /// <param name="http">Client to use; it must send a User-Agent, which the GitHub API requires.</param>
    /// <param name="architecture">"x64" or "arm64": which package to pick.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public static async Task<UpdateInfo?> FetchLatestAsync(HttpClient http, string architecture, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        using var response = await http.GetAsync(LatestReleaseUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > 4 * 1024 * 1024) return null; // not a release document
        byte[] json = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        return Parse(json, architecture);
    }

    /// <summary>Parses a GitHub "release" document. Returns null for drafts, prereleases and anything malformed.</summary>
    public static UpdateInfo? Parse(ReadOnlySpan<byte> json, string architecture)
    {
        GitHubRelease? release;
        try
        {
            release = JsonSerializer.Deserialize(json, WorkspaceJsonContext.Default.GitHubRelease);
        }
        catch (JsonException)
        {
            return null;
        }

        if (release is null || release.Draft || release.Prerelease) return null;
        if (!TryParseVersion(release.TagName, out var version)) return null;
        if (!Uri.TryCreate(release.HtmlUrl, UriKind.Absolute, out var page) || page.Scheme != Uri.UriSchemeHttps || page.Host != PackageHost)
            return null;

        string wanted = $"pdf-x-{version.ToString(3)}-win-{architecture}.zip";
        UpdatePackage? package = null;
        foreach (var asset in release.Assets ?? [])
        {
            if (!string.Equals(asset.Name, wanted, StringComparison.OrdinalIgnoreCase)) continue;
            package = ToPackage(asset);
            break;
        }
        return new UpdateInfo(version, release.Body ?? "", page, package);
    }

    // An asset is only offered for automatic installation when its address, size and digest all
    // check out; otherwise the release is still reported and the reader is sent to its page.
    private static UpdatePackage? ToPackage(GitHubAsset asset)
    {
        if (!Uri.TryCreate(asset.BrowserDownloadUrl, UriKind.Absolute, out var url)) return null;
        if (url.Scheme != Uri.UriSchemeHttps || url.Host != PackageHost) return null;
        if (!url.AbsolutePath.StartsWith(PackagePathPrefix, StringComparison.Ordinal)) return null;
        if (asset.Size <= 0 || asset.Size > MaxPackageSize) return null;

        const string prefix = "sha256:";
        string? digest = asset.Digest;
        if (digest is null || !digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        string hex = digest[prefix.Length..].Trim().ToLowerInvariant();
        if (hex.Length != 64) return null;
        foreach (char c in hex)
            if (!char.IsAsciiHexDigit(c)) return null;

        return new UpdatePackage(url, asset.Size, hex);
    }

    /// <summary>
    /// Parses a release tag such as <c>v0.2.0</c> or <c>1.4</c>. Tags with a suffix
    /// (<c>v1.0.0-beta</c>) are not releases the updater offers.
    /// </summary>
    public static bool TryParseVersion(string? tag, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(tag)) return false;
        var text = tag.AsSpan().Trim();
        if (text.Length > 0 && (text[0] == 'v' || text[0] == 'V')) text = text[1..];
        foreach (char c in text)
            if (!char.IsAsciiDigit(c) && c != '.') return false;
        if (!Version.TryParse(text, out var parsed) || parsed.Revision > 0) return false;
        version = Normalize(parsed);
        return true;
    }

    /// <summary>Three-part form, so that 1.2 and 1.2.0 compare equal.</summary>
    public static Version Normalize(Version version) =>
        new(version.Major, version.Minor, Math.Max(version.Build, 0));

    /// <summary>True when <paramref name="candidate"/> is a later version than <paramref name="current"/>.</summary>
    public static bool IsNewer(Version candidate, Version current) => Normalize(candidate) > Normalize(current);
}

/// <summary>The fields of a GitHub release that the updater reads.</summary>
public sealed class GitHubRelease
{
    /// <summary>Git tag, e.g. <c>v0.2.0</c>.</summary>
    [JsonPropertyName("tag_name")] public string? TagName { get; set; }
    /// <summary>Release notes (Markdown).</summary>
    [JsonPropertyName("body")] public string? Body { get; set; }
    /// <summary>Release page.</summary>
    [JsonPropertyName("html_url")] public string? HtmlUrl { get; set; }
    /// <summary>Unpublished.</summary>
    [JsonPropertyName("draft")] public bool Draft { get; set; }
    /// <summary>Marked as a prerelease.</summary>
    [JsonPropertyName("prerelease")] public bool Prerelease { get; set; }
    /// <summary>Attached files.</summary>
    [JsonPropertyName("assets")] public List<GitHubAsset>? Assets { get; set; }
}

/// <summary>A file attached to a GitHub release.</summary>
public sealed class GitHubAsset
{
    /// <summary>File name.</summary>
    [JsonPropertyName("name")] public string? Name { get; set; }
    /// <summary>Size in bytes.</summary>
    [JsonPropertyName("size")] public long Size { get; set; }
    /// <summary>Download address.</summary>
    [JsonPropertyName("browser_download_url")] public string? BrowserDownloadUrl { get; set; }
    /// <summary>Content digest as <c>sha256:&lt;hex&gt;</c>, computed by GitHub when the file was uploaded.</summary>
    [JsonPropertyName("digest")] public string? Digest { get; set; }
}
