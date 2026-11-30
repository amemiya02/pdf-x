using System.IO.Compression;
using System.Text;
using PdfX.Workspace.Updates;

namespace PdfX.Workspace.Tests;

internal static class UpdateTests
{
    private const string Digest = "6bca281cad37dd686b47e05fcfa5c114837ff502584e063ee42e8976b6a5c8b6";

    private static byte[] Release(string tag = "v0.2.0", string asset = "pdf-x-0.2.0-win-x64.zip",
        string url = "https://github.com/amemiya02/pdf-x/releases/download/v0.2.0/pdf-x-0.2.0-win-x64.zip",
        string? digest = "sha256:" + Digest, long size = 1000, bool draft = false, bool prerelease = false) =>
        Encoding.UTF8.GetBytes($$"""
        {
          "tag_name": "{{tag}}",
          "html_url": "https://github.com/amemiya02/pdf-x/releases/tag/{{tag}}",
          "body": "Notes",
          "draft": {{(draft ? "true" : "false")}},
          "prerelease": {{(prerelease ? "true" : "false")}},
          "unknown_field": { "nested": [1, 2, 3] },
          "assets": [
            { "name": "other.txt", "size": 5, "browser_download_url": "https://github.com/amemiya02/pdf-x/releases/download/v0.2.0/other.txt", "digest": "sha256:{{Digest}}" },
            { "name": "{{asset}}", "size": {{size}}, "browser_download_url": "{{url}}", "digest": {{(digest is null ? "null" : $"\"{digest}\"")}} }
          ]
        }
        """);

    private static string Write(string directory, string relative, string content)
    {
        string path = Path.Combine(directory, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public static void Register()
    {
        T.Add("update: version tags", () =>
        {
            T.True(UpdateFeed.TryParseVersion("v0.2.0", out var a));
            T.Eq(new Version(0, 2, 0), a);
            T.True(UpdateFeed.TryParseVersion("1.4", out var b));
            T.Eq(new Version(1, 4, 0), b);
            T.True(!UpdateFeed.TryParseVersion("v1.0.0-beta", out _), "suffix is not a release");
            T.True(!UpdateFeed.TryParseVersion("1.2.3.4", out _), "four parts");
            T.True(!UpdateFeed.TryParseVersion("latest", out _));
            T.True(!UpdateFeed.TryParseVersion("", out _));
            T.True(!UpdateFeed.TryParseVersion(null, out _));

            T.True(UpdateFeed.IsNewer(new Version(0, 2, 0), new Version(0, 1, 9)));
            T.True(UpdateFeed.IsNewer(new Version(0, 10, 0), new Version(0, 9, 0)), "numeric, not lexical");
            T.True(!UpdateFeed.IsNewer(new Version(0, 1), new Version(0, 1, 0)), "0.1 equals 0.1.0");
            T.True(!UpdateFeed.IsNewer(new Version(0, 1, 0), new Version(0, 1, 0, 0)), "revision is ignored");
            T.True(!UpdateFeed.IsNewer(new Version(0, 1, 0), new Version(0, 2, 0)));
        });

        T.Add("update: feed picks the package for this machine", () =>
        {
            var info = UpdateFeed.Parse(Release(), "x64");
            T.True(info is not null);
            T.Eq(new Version(0, 2, 0), info!.Version);
            T.Eq("Notes", info.Notes);
            T.Eq("https://github.com/amemiya02/pdf-x/releases/tag/v0.2.0", info.PageUrl.ToString());
            T.True(info.Package is not null);
            T.Eq(1000L, info.Package!.Size);
            T.Eq(Digest, info.Package.Sha256);

            T.True(UpdateFeed.Parse(Release(), "arm64")!.Package is null, "no arm64 asset: reported, not installable");
        });

        T.Add("update: feed refuses what it cannot verify", () =>
        {
            T.True(UpdateFeed.Parse(Release(draft: true), "x64") is null, "draft");
            T.True(UpdateFeed.Parse(Release(prerelease: true), "x64") is null, "prerelease");
            T.True(UpdateFeed.Parse(Release(tag: "nightly"), "x64") is null, "tag is not a version");
            T.True(UpdateFeed.Parse("not json"u8, "x64") is null);
            T.True(UpdateFeed.Parse("null"u8, "x64") is null);

            T.True(UpdateFeed.Parse(Release(digest: null), "x64")!.Package is null, "no digest");
            T.True(UpdateFeed.Parse(Release(digest: "md5:abcd"), "x64")!.Package is null, "wrong algorithm");
            T.True(UpdateFeed.Parse(Release(digest: "sha256:1234"), "x64")!.Package is null, "short digest");
            T.True(UpdateFeed.Parse(Release(url: "http://github.com/amemiya02/pdf-x/releases/download/v0.2.0/pdf-x-0.2.0-win-x64.zip"), "x64")!.Package is null, "not https");
            T.True(UpdateFeed.Parse(Release(url: "https://example.com/amemiya02/pdf-x/releases/download/v0.2.0/pdf-x-0.2.0-win-x64.zip"), "x64")!.Package is null, "other host");
            T.True(UpdateFeed.Parse(Release(url: "https://github.com/someone/else/releases/download/v0.2.0/pdf-x-0.2.0-win-x64.zip"), "x64")!.Package is null, "other repository");
            T.True(UpdateFeed.Parse(Release(size: 0), "x64")!.Package is null, "empty");
            T.True(UpdateFeed.Parse(Release(size: UpdateFeed.MaxPackageSize + 1), "x64")!.Package is null, "too large");
            T.True(UpdateFeed.Parse(Release(asset: "pdf-x-0.3.0-win-x64.zip"), "x64")!.Package is null, "asset for another version");
        });

        T.Add("update: extract finds the build and refuses paths that escape", () =>
        {
            string app = T.TempDir();
            string zip = Path.Combine(T.TempDir(), "p.zip");
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                Add(archive, "pdf-x/pdf-x.exe", "new exe");
                Add(archive, "pdf-x/Assets/icon.png", "new icon");
            }
            string root = Extract(zip, app);
            T.Eq("new exe", File.ReadAllText(Path.Combine(root, "pdf-x.exe")));
            T.Eq("new icon", File.ReadAllText(Path.Combine(root, "Assets", "icon.png")));
            T.True(Path.GetFullPath(root).StartsWith(Path.GetFullPath(UpdateInstaller.WorkFolder(app)), StringComparison.OrdinalIgnoreCase));

            string flat = Path.Combine(T.TempDir(), "flat.zip");
            using (var archive = ZipFile.Open(flat, ZipArchiveMode.Create)) Add(archive, "pdf-x.exe", "x");
            T.True(File.Exists(Path.Combine(Extract(flat, app), "pdf-x.exe")), "exe at the archive root");

            string evil = Path.Combine(T.TempDir(), "evil.zip");
            using (var archive = ZipFile.Open(evil, ZipArchiveMode.Create))
            {
                Add(archive, "pdf-x.exe", "x");
                Add(archive, "../../outside.txt", "escaped");
            }
            Throws(() => Extract(evil, app), "zip slip");
            T.True(!File.Exists(Path.Combine(app, "outside.txt")) && !File.Exists(Path.Combine(Path.GetDirectoryName(app)!, "outside.txt")));

            string empty = Path.Combine(T.TempDir(), "empty.zip");
            using (var archive = ZipFile.Open(empty, ZipArchiveMode.Create)) Add(archive, "readme.txt", "x");
            Throws(() => Extract(empty, app), "no executable");

            string garbage = Path.Combine(T.TempDir(), "garbage.zip");
            File.WriteAllText(garbage, "this is not a zip");
            Throws(() => Extract(garbage, app), "not an archive");

            foreach (string name in new[] { @"C:\Windows\evil.dll", "/abs/evil.dll", "lib.dll:stream", "C:evil.dll" })
            {
                string bad = Path.Combine(T.TempDir(), "bad.zip");
                using (var archive = ZipFile.Open(bad, ZipArchiveMode.Create))
                {
                    Add(archive, "pdf-x.exe", "x");
                    Add(archive, name, "bad");
                }
                Throws(() => Extract(bad, app), "entry " + name);
            }

            string twice = Path.Combine(T.TempDir(), "twice.zip");
            using (var archive = ZipFile.Open(twice, ZipArchiveMode.Create))
            {
                Add(archive, "pdf-x.exe", "x");
                Add(archive, "LIB.dll", "one");
                Add(archive, "lib.dll", "two");
            }
            Throws(() => Extract(twice, app), "two entries for one file");
        });

        T.Add("update: apply swaps package files and leaves everything else", () =>
        {
            string app = T.TempDir();
            Write(app, "pdf-x.exe", "old exe");
            Write(app, "lib.dll", "old lib");
            Write(app, @"Assets\icon.png", "old icon");
            Write(app, @"data\settings.json", "mine");
            Write(app, "gone-in-new-version.dll", "stays");

            string package = Path.Combine(UpdateInstaller.WorkFolder(app), "new");
            Write(package, "pdf-x.exe", "new exe");
            Write(package, "lib.dll", "new lib");
            Write(package, @"Assets\icon.png", "new icon");
            Write(package, @"Assets\extra.png", "added");

            // The running build keeps its files open; a rename must still go through.
            using (var inUse = new FileStream(Path.Combine(app, "lib.dll"), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                UpdateInstaller.Apply(package, app);

            T.Eq("new exe", File.ReadAllText(Path.Combine(app, "pdf-x.exe")));
            T.Eq("new lib", File.ReadAllText(Path.Combine(app, "lib.dll")));
            T.Eq("new icon", File.ReadAllText(Path.Combine(app, "Assets", "icon.png")));
            T.Eq("added", File.ReadAllText(Path.Combine(app, "Assets", "extra.png")));
            T.Eq("mine", File.ReadAllText(Path.Combine(app, "data", "settings.json")), "user data untouched");
            T.Eq("stays", File.ReadAllText(Path.Combine(app, "gone-in-new-version.dll")));
            T.Eq("old exe", File.ReadAllText(Path.Combine(UpdateInstaller.WorkFolder(app), "old", "pdf-x.exe")), "previous build kept until next start");
            T.True(!File.Exists(Path.Combine(UpdateInstaller.WorkFolder(app), "swap-in-progress")), "a finished swap leaves no marker");
            T.True(!UpdateInstaller.Recover(app), "a finished swap is not undone");
            T.Eq("new exe", File.ReadAllText(Path.Combine(app, "pdf-x.exe")));

            UpdateInstaller.CleanUp(app);
            T.True(!Directory.Exists(UpdateInstaller.WorkFolder(app)), "work folder removed");
            T.Eq("new exe", File.ReadAllText(Path.Combine(app, "pdf-x.exe")));
            UpdateInstaller.CleanUp(app); // nothing left: must not throw
        });

        T.Add("update: a failed apply puts everything back", () =>
        {
            string app = T.TempDir();
            Write(app, "a.dll", "old a");
            Write(app, "pdf-x.exe", "old exe");
            Write(app, "z.dll", "old z");

            string package = Path.Combine(UpdateInstaller.WorkFolder(app), "new");
            Write(package, "a.dll", "new a");
            Write(package, "pdf-x.exe", "new exe");
            Write(package, "z.dll", "new z");

            // A file held without delete sharing cannot be renamed: the swap fails part-way.
            using (new FileStream(Path.Combine(app, "z.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
                Throws(() => UpdateInstaller.Apply(package, app), "locked file");

            T.Eq("old a", File.ReadAllText(Path.Combine(app, "a.dll")));
            T.Eq("old exe", File.ReadAllText(Path.Combine(app, "pdf-x.exe")));
            T.Eq("old z", File.ReadAllText(Path.Combine(app, "z.dll")));
            T.Eq("new a", File.ReadAllText(Path.Combine(package, "a.dll")), "package restored too");
            T.True(!File.Exists(Path.Combine(UpdateInstaller.WorkFolder(app), "swap-in-progress")), "a complete undo leaves no marker");

            Throws(() => UpdateInstaller.Apply(T.TempDir(), app), "package without the executable");
        });

        T.Add("update: download is checked against the published size and digest", async () =>
        {
            byte[] content = Encoding.UTF8.GetBytes("the published package");
            string sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(content)).ToLowerInvariant();
            var url = new Uri("https://github.com/amemiya02/pdf-x/releases/download/v0.2.0/pdf-x-0.2.0-win-x64.zip");

            string app = T.TempDir();
            var reported = new List<double>();
            using (var http = new HttpClient(new FixedResponse(content)))
            await using (var file = await UpdateInstaller.DownloadAsync(http, new UpdatePackage(url, content.Length, sha), app, new Collect(reported)))
            {
                T.Eq(0L, file.Position);
                T.Eq((long)content.Length, file.Length);
                T.True(reported.Count > 0 && Math.Abs(reported[^1] - 1.0) < 1e-9, "progress reaches 1");
                // Locked while open: nothing can swap the file between the check and the unpacking.
                try
                {
                    File.OpenRead(Path.Combine(UpdateInstaller.WorkFolder(app), "package.zip")).Dispose();
                    throw new TestFailure("package should be locked while it is held");
                }
                catch (IOException) { }
            }

            async Task Rejects(byte[] served, long size, string digest, string what)
            {
                string dir = T.TempDir();
                using var http = new HttpClient(new FixedResponse(served));
                try
                {
                    (await UpdateInstaller.DownloadAsync(http, new UpdatePackage(url, size, digest), dir)).Dispose();
                }
                catch (UpdateException)
                {
                    T.True(!File.Exists(Path.Combine(UpdateInstaller.WorkFolder(dir), "package.zip")), what + ": rejected file is removed");
                    return;
                }
                throw new TestFailure("expected UpdateException: " + what);
            }

            await Rejects(Encoding.UTF8.GetBytes("the tampered package!"), content.Length, sha, "same size, different bytes");
            await Rejects(content, content.Length, new string('0', 64), "wrong digest");
            await Rejects(content, content.Length - 1, sha, "longer than published");
            await Rejects(content, content.Length + 1, sha, "shorter than published");
        });

        T.Add("update: an interrupted swap is undone at the next start", () =>
        {
            // The state a process leaves when it is killed half-way: marker present, some files
            // already replaced, their previous versions in the backup.
            string app = T.TempDir();
            string work = UpdateInstaller.WorkFolder(app);
            Write(app, "pdf-x.exe", "new exe");            // replaced
            Write(app, @"Assets\icon.png", "new icon");    // replaced
            Write(app, "z.dll", "old z");                  // not reached yet
            Write(app, "added.dll", "new file");           // new in this build, nothing to restore
            Write(work, @"old\pdf-x.exe", "old exe");
            Write(work, @"old\Assets\icon.png", "old icon");
            Write(work, "swap-in-progress", "");

            UpdateInstaller.CleanUp(app);
            T.Eq("old exe", File.ReadAllText(Path.Combine(work, "old", "pdf-x.exe")), "backup survives clean-up while the swap is unfinished");

            string package = Path.Combine(T.TempDir(), "pkg");
            Write(package, "pdf-x.exe", "newer");
            Throws(() => UpdateInstaller.Apply(package, app), "no new swap over an unfinished one");

            // The replaced executable may be the one that is running: it can be renamed, not deleted.
            using (new FileStream(Path.Combine(app, "pdf-x.exe"), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                T.True(UpdateInstaller.Recover(app), "previous build restored: caller restarts");

            T.Eq("old exe", File.ReadAllText(Path.Combine(app, "pdf-x.exe")));
            T.Eq("old icon", File.ReadAllText(Path.Combine(app, "Assets", "icon.png")));
            T.Eq("old z", File.ReadAllText(Path.Combine(app, "z.dll")));
            T.True(!File.Exists(Path.Combine(work, "swap-in-progress")), "marker cleared");
            T.True(!UpdateInstaller.Recover(app), "nothing left to recover: no restart loop");

            UpdateInstaller.CleanUp(app);
            T.True(!Directory.Exists(work));
            T.True(!UpdateInstaller.Recover(T.TempDir()), "a folder that never updated");
        });

        T.Add("update: a recovery that cannot finish keeps the backup and tries again", () =>
        {
            string app = T.TempDir();
            string work = UpdateInstaller.WorkFolder(app);
            Write(app, "pdf-x.exe", "new exe");
            Write(app, "lib.dll", "new lib");
            Write(work, @"old\pdf-x.exe", "old exe");
            Write(work, @"old\lib.dll", "old lib");
            Write(work, "swap-in-progress", "");

            using (new FileStream(Path.Combine(app, "lib.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
                T.True(!UpdateInstaller.Recover(app), "incomplete: do not restart");

            T.True(File.Exists(Path.Combine(work, "swap-in-progress")), "marker kept");
            T.Eq("old lib", File.ReadAllText(Path.Combine(work, "old", "lib.dll")), "backup kept");

            T.True(UpdateInstaller.Recover(app), "second attempt completes");
            T.Eq("old exe", File.ReadAllText(Path.Combine(app, "pdf-x.exe")));
            T.Eq("old lib", File.ReadAllText(Path.Combine(app, "lib.dll")));
        });

        T.Add("update: writable folder probe", () =>
        {
            string app = T.TempDir();
            T.True(UpdateInstaller.CanUpdateInPlace(app));
            T.Eq(0, Directory.GetFileSystemEntries(app).Length, "probe leaves nothing behind");
            T.True(!UpdateInstaller.CanUpdateInPlace(Path.Combine(app, "does-not-exist")));
        });
    }

    private static string Extract(string zipPath, string app)
    {
        using var stream = File.OpenRead(zipPath);
        return UpdateInstaller.Extract(stream, app);
    }

    private sealed class FixedResponse(byte[] body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
    }

    private sealed class Collect(List<double> values) : IProgress<double>
    {
        public void Report(double value) => values.Add(value);
    }

    private static void Add(ZipArchive archive, string name, string content)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name).Open());
        writer.Write(content);
    }

    private static void Throws(Action action, string what)
    {
        try { action(); }
        catch (UpdateException) { return; }
        throw new TestFailure($"expected UpdateException: {what}");
    }
}
