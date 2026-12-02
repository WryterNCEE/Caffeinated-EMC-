using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Caffeinated.Data.Updates;

namespace Caffeinated.Tests;

/// <summary>
/// The updater (design-plan §14, amended): SemVer precedence, the which-release rule,
/// verified downloads, and side-by-side installs. All tests are offline: a fake HTTP handler
/// replaces GitHub.
/// </summary>
public sealed class UpdateTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "caffeinated-update-tests-" + Guid.NewGuid().ToString("n")[..8]);

    public UpdateTests() => Directory.CreateDirectory(_temp);
    public void Dispose() { try { Directory.Delete(_temp, recursive: true); } catch { } }

    // ── versions ──────────────────────────────────────────────────────────────

    [Fact]
    public void Semver_precedence_matches_the_spec()
    {
        var ordered = new[]
        {
            "0.1.0", "0.2.0-alpha", "0.2.0-alpha.1", "0.2.0-alpha.beta", "0.2.0-beta.2", "0.2.0-beta.11",
            "0.2.0-dev", "0.2.0-rc.1", "0.2.0", "0.2.1", "0.10.0", "1.0.0"
        }.Select(ReleaseVersion.Parse).ToList();

        Assert.Equal(ordered, ordered.OrderBy(v => v).ToList());
        Assert.True(ReleaseVersion.Parse("0.2.0-dev") < ReleaseVersion.Parse("0.2.0"));
    }

    [Fact]
    public void Tags_and_build_metadata_parse_to_the_same_release()
    {
        // what the SDK stamps, compared with the form of git tags
        Assert.Equal(ReleaseVersion.Parse("0.2.0-dev"), ReleaseVersion.Parse("0.2.0-dev+532b6266ea1c"));
        Assert.Equal(ReleaseVersion.Parse("0.3.0"), ReleaseVersion.Parse("v0.3.0"));
        Assert.Equal("0.3.0-rc.1", ReleaseVersion.Parse("v0.3.0-rc.1+abc").ToString());

        foreach (var bad in new[] { "", "0.2", "x.y.z", "1.2.3-", "1.2.3-a..b", "1.-2.3", "latest" })
            Assert.False(ReleaseVersion.TryParse(bad, out _), bad);
    }

    // ── which release ─────────────────────────────────────────────────────────

    [Fact]
    public void Stable_builds_ignore_prereleases_and_dev_builds_see_them()
    {
        var releases = UpdateChecker.ParseReleases(ReleasesJson(
            Release("v0.3.0", assets: Zip("0.3.0")),
            Release("v0.4.0-rc.1", prerelease: true, assets: Zip("0.4.0-rc.1")),
            Release("v0.5.0", draft: true, assets: Zip("0.5.0"))));

        var stable = UpdateChecker.Evaluate(ReleaseVersion.Parse("0.2.0"), releases);
        Assert.Equal("0.3.0", stable.Available!.Version.ToString()); // the draft is not visible, the rc is ignored

        var dev = UpdateChecker.Evaluate(ReleaseVersion.Parse("0.3.0-dev"), releases);
        Assert.Equal("0.4.0-rc.1", dev.Available!.Version.ToString());

        Assert.False(UpdateChecker.Evaluate(ReleaseVersion.Parse("0.3.0"), releases).UpdateAvailable);
        Assert.True(UpdateChecker.Evaluate(ReleaseVersion.Parse("0.3.0-dev"), releases
            .Where(r => !r.IsPrerelease)).UpdateAvailable); // 0.3.0 has precedence over the 0.3.0-dev that is running
    }

    [Fact]
    public void A_release_without_the_portable_zip_is_not_offered()
    {
        var releases = UpdateChecker.ParseReleases(ReleasesJson(
            Release("v0.3.0", assets: Zip("0.3.0")),
            Release("v0.4.0", assets: new[] { Asset("source.tar.gz") })));

        Assert.Equal("0.3.0", UpdateChecker.Evaluate(ReleaseVersion.Parse("0.2.0"), releases).Available!.Version.ToString());
    }

    [Fact]
    public async Task Check_reports_a_missing_repository_clearly_and_validates_the_slug_first()
    {
        var handler = new FakeHandler();
        var checker = new UpdateChecker(new HttpClient(handler));

        var ex = await Assert.ThrowsAsync<UpdateException>(() =>
            checker.CheckAsync("someone/nothing-here", ReleaseVersion.Parse("0.2.0"), CancellationToken.None));
        Assert.Contains("no public repository", ex.Message);

        await Assert.ThrowsAsync<UpdateException>(() =>
            checker.CheckAsync("https://evil.example/x", ReleaseVersion.Parse("0.2.0"), CancellationToken.None));
        Assert.Single(handler.Requests); // the bad slug never produced a request
    }

    [Fact]
    public async Task Check_finds_an_update_through_the_github_api_shape()
    {
        var handler = new FakeHandler();
        handler.Json("https://api.github.com/repos/WryterNCEE/Caffeinated-EMC-/releases?per_page=30",
            ReleasesJson(Release("v0.3.0", assets: Zip("0.3.0"))));

        var result = await new UpdateChecker(new HttpClient(handler))
            .CheckAsync(UpdateChecker.DefaultRepository, ReleaseVersion.Parse("0.2.0-dev+abc"), CancellationToken.None);

        Assert.True(result.UpdateAvailable);
        Assert.Contains("0.3.0 is available", result.Message);
    }

    // ── verified download ─────────────────────────────────────────────────────

    [Fact]
    public async Task Download_is_verified_against_the_published_sha256()
    {
        var zipBytes = BuildPortableZipBytes(nested: false);
        var handler = new FakeHandler();
        handler.Bytes(ZipUrl("0.3.0"), zipBytes);
        handler.Text(ZipUrl("0.3.0") + ".sha256", $"{Sha(zipBytes)}  CaffeinatedEMC-0.3.0.zip\n");
        var release = OneRelease("0.3.0", Zip("0.3.0", withChecksum: true));

        var path = await new UpdateChecker(new HttpClient(handler))
            .DownloadVerifiedAsync(release, Path.Combine(_temp, "dl"), null, CancellationToken.None);

        Assert.Equal(zipBytes, await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task A_tampered_download_is_deleted_and_refused()
    {
        var handler = new FakeHandler();
        handler.Bytes(ZipUrl("0.3.0"), BuildPortableZipBytes(nested: false));
        handler.Text(ZipUrl("0.3.0") + ".sha256", new string('a', 64));
        var release = OneRelease("0.3.0", Zip("0.3.0", withChecksum: true));
        var dir = Path.Combine(_temp, "dl");

        var ex = await Assert.ThrowsAsync<UpdateException>(() =>
            new UpdateChecker(new HttpClient(handler)).DownloadVerifiedAsync(release, dir, null, CancellationToken.None));
        Assert.Contains("is not the published SHA-256", ex.Message);
        Assert.Empty(Directory.GetFiles(dir)); // nothing that is only partly trusted stays
    }

    [Fact]
    public async Task A_release_with_no_checksum_is_refused_before_downloading()
    {
        var handler = new FakeHandler();
        var release = OneRelease("0.3.0", Zip("0.3.0", withChecksum: false));

        var ex = await Assert.ThrowsAsync<UpdateException>(() =>
            new UpdateChecker(new HttpClient(handler)).DownloadVerifiedAsync(release, _temp, null, CancellationToken.None));
        Assert.Contains("cannot verify", ex.Message);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Disagreeing_checksums_are_refused()
    {
        var zipBytes = BuildPortableZipBytes(nested: false);
        var handler = new FakeHandler();
        handler.Text(ZipUrl("0.3.0") + ".sha256", Sha(zipBytes));
        var assets = Zip("0.3.0", withChecksum: true, digest: "sha256:" + new string('b', 64));

        var ex = await Assert.ThrowsAsync<UpdateException>(() =>
            new UpdateChecker(new HttpClient(handler)).DownloadVerifiedAsync(OneRelease("0.3.0", assets), _temp, null, CancellationToken.None));
        Assert.Contains("are not the same", ex.Message);
    }

    [Fact]
    public void Sha256_files_parse_in_the_common_formats()
    {
        var hex = new string('c', 64);
        Assert.Equal(hex, UpdateChecker.ParseSha256(hex));
        Assert.Equal(hex, UpdateChecker.ParseSha256($"{hex}  CaffeinatedEMC-0.3.0.zip"));
        Assert.Equal(hex, UpdateChecker.ParseSha256($"SHA256 {hex.ToUpperInvariant()} C:\\x\\CaffeinatedEMC-0.3.0.zip")?.ToLowerInvariant());
        Assert.Null(UpdateChecker.ParseSha256("not a hash"));
    }

    // ── side-by-side install ──────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Install_lands_beside_the_running_version_and_never_touches_it(bool nested)
    {
        var current = MakeCurrentInstall("CaffeinatedEMC-0.2.0");
        var zip = WriteZip(nested);

        var result = SideBySideInstaller.Install(zip, current, ReleaseVersion.Parse("0.3.0"), carryDataFrom: null);

        Assert.Equal(Path.Combine(_temp, "CaffeinatedEMC-0.3.0"), result.Folder);
        Assert.True(File.Exists(result.ExePath));
        Assert.True(File.Exists(Path.Combine(result.Folder, "packs", "x.pack.json")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(current, "caffeinated.exe"))); // rollback intact
        Assert.False(result.DataCopied);
        Assert.Empty(Directory.GetDirectories(_temp, "*.partial-*"));
    }

    [Fact]
    public void Install_refuses_to_overwrite_an_existing_version_folder()
    {
        var current = MakeCurrentInstall("CaffeinatedEMC-0.2.0");
        var existing = Directory.CreateDirectory(Path.Combine(_temp, "CaffeinatedEMC-0.3.0")).FullName;
        File.WriteAllText(Path.Combine(existing, "caffeinated.exe"), "someone's 0.3.0");

        var ex = Assert.Throws<UpdateException>(() =>
            SideBySideInstaller.Install(WriteZip(false), current, ReleaseVersion.Parse("0.3.0"), null));
        Assert.Contains("never overwrites", ex.Message);
        Assert.Equal("someone's 0.3.0", File.ReadAllText(Path.Combine(existing, "caffeinated.exe")));
    }

    [Fact]
    public void A_zip_that_is_not_a_caffeinated_build_leaves_nothing_behind()
    {
        var current = MakeCurrentInstall("CaffeinatedEMC-0.2.0");
        var junk = Path.Combine(_temp, "junk.zip");
        using (var z = ZipFile.Open(junk, ZipArchiveMode.Create))
            using (var w = new StreamWriter(z.CreateEntry("readme.txt").Open())) w.Write("hi");

        Assert.Throws<UpdateException>(() => SideBySideInstaller.Install(junk, current, ReleaseVersion.Parse("0.3.0"), null));
        Assert.False(Directory.Exists(Path.Combine(_temp, "CaffeinatedEMC-0.3.0")));
        Assert.Empty(Directory.GetDirectories(_temp, "*.partial-*"));
    }

    [Fact]
    public void Beside_exe_data_is_copied_forward_without_traces_and_the_original_stays()
    {
        var current = MakeCurrentInstall("CaffeinatedEMC-0.2.0");
        var data = Path.Combine(current, "CaffeinatedData");
        Directory.CreateDirectory(Path.Combine(data, "Devices"));
        Directory.CreateDirectory(Path.Combine(data, "diagnostics"));
        File.WriteAllText(Path.Combine(data, "Devices", "gen.device.json"), "{}");
        File.WriteAllText(Path.Combine(data, "diagnostics", "session-1.txt"), "trace");

        Assert.Equal(2, SideBySideInstaller.DataSize(data)); // "{}" only — traces are not included
        var result = SideBySideInstaller.Install(WriteZip(false), current, ReleaseVersion.Parse("0.3.0"), data);

        Assert.True(result.DataCopied);
        Assert.True(File.Exists(Path.Combine(result.Folder, "CaffeinatedData", "Devices", "gen.device.json")));
        Assert.False(Directory.Exists(Path.Combine(result.Folder, "CaffeinatedData", "diagnostics")));
        Assert.True(File.Exists(Path.Combine(data, "Devices", "gen.device.json"))); // still here for rollback
    }

    [Fact]
    public void Update_settings_default_to_no_outbound_calls_and_survive_a_broken_file()
    {
        var defaults = new UpdateSettings();
        Assert.False(defaults.CheckAtStartup);
        Assert.Equal(UpdateChecker.DefaultRepository, defaults.Repository);

        File.WriteAllText(UpdateSettings.PathIn(_temp), "{ not json");
        Assert.False(UpdateSettings.LoadOrDefault(_temp).CheckAtStartup);
    }

    // ── fixtures ──────────────────────────────────────────────────────────────

    private static string ZipUrl(string version) => $"https://github.com/o/r/releases/download/v{version}/CaffeinatedEMC-{version}.zip";

    private static object Asset(string name, string? digest = null, string? url = null) => new Dictionary<string, object?>
    {
        ["name"] = name, ["size"] = 123, ["browser_download_url"] = url ?? $"https://example.invalid/{name}", ["digest"] = digest
    };

    private static object[] Zip(string version, bool withChecksum = true, string? digest = null)
    {
        var list = new List<object> { Asset($"CaffeinatedEMC-{version}.zip", digest, ZipUrl(version)) };
        if (withChecksum) list.Add(Asset($"CaffeinatedEMC-{version}.zip.sha256", url: ZipUrl(version) + ".sha256"));
        return list.ToArray();
    }

    private static object Release(string tag, bool prerelease = false, bool draft = false, object[]? assets = null) =>
        new Dictionary<string, object?>
        {
            ["tag_name"] = tag, ["name"] = $"Caffeinated EMC {tag}", ["body"] = "notes", ["html_url"] = $"https://github.com/o/r/releases/tag/{tag}",
            ["draft"] = draft, ["prerelease"] = prerelease, ["published_at"] = "2026-09-15T12:00:00Z",
            ["assets"] = assets ?? Array.Empty<object>()
        };

    private static string ReleasesJson(params object[] releases) => JsonSerializer.Serialize(releases);

    private static ReleaseInfo OneRelease(string version, object[] assets) =>
        UpdateChecker.ParseReleases(ReleasesJson(Release("v" + version, assets: assets))).Single();

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private string MakeCurrentInstall(string name)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_temp, name)).FullName;
        File.WriteAllText(Path.Combine(dir, "caffeinated.exe"), "old");
        return dir;
    }

    private string WriteZip(bool nested)
    {
        var path = Path.Combine(_temp, $"build-{Guid.NewGuid():n}.zip");
        File.WriteAllBytes(path, BuildPortableZipBytes(nested));
        return path;
    }

    private static byte[] BuildPortableZipBytes(bool nested)
    {
        var prefix = nested ? "CaffeinatedEMC-0.3.0/" : "";
        using var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in new[] { ("caffeinated.exe", "new"), ("packs/x.pack.json", "{}") })
                using (var w = new StreamWriter(z.CreateEntry(prefix + name).Open())) w.Write(content);
        }
        return ms.ToArray();
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, Func<HttpResponseMessage>> _routes = new();
        public List<string> Requests { get; } = new();

        public void Json(string url, string json) => _routes[url] = () => new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        public void Text(string url, string text) => _routes[url] = () => new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent(text) };
        public void Bytes(string url, byte[] bytes) => _routes[url] = () => new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new ByteArrayContent(bytes) };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.ToString();
            Requests.Add(url);
            return Task.FromResult(_routes.TryGetValue(url, out var respond) ? respond() : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
