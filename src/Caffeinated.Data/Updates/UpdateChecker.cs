using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Caffeinated.Data.Updates;

public sealed class UpdateException : Exception
{
    public UpdateException(string message, Exception? inner = null) : base(message, inner) { }
}

public sealed record ReleaseAsset(string Name, long Size, string DownloadUrl, string? Digest);

/// <summary>One published GitHub release: only the data that is important for an update.</summary>
public sealed record ReleaseInfo(
    string Tag,
    ReleaseVersion Version,
    string Title,
    string Notes,
    string PageUrl,
    bool MarkedPrerelease,
    DateTimeOffset? PublishedAt,
    IReadOnlyList<ReleaseAsset> Assets)
{
    /// <summary>A pre-release by one or the other signal: the flag of GitHub or a SemVer "-suffix".</summary>
    public bool IsPrerelease => MarkedPrerelease || Version.IsPrerelease;

    /// <summary>The portable build that publish.ps1 makes: CaffeinatedEMC-&lt;version&gt;.zip.</summary>
    public ReleaseAsset? PortableZip =>
        Assets.FirstOrDefault(a => a.Name.Equals($"CaffeinatedEMC-{Version}.zip", StringComparison.OrdinalIgnoreCase));

    public ReleaseAsset? ChecksumFor(ReleaseAsset zip) =>
        Assets.FirstOrDefault(a => a.Name.Equals(zip.Name + ".sha256", StringComparison.OrdinalIgnoreCase));
}

public sealed record UpdateCheckResult(ReleaseVersion Current, ReleaseInfo? Available, string Message)
{
    public bool UpdateAvailable => Available is not null;
}

/// <summary>
/// Checks the releases of a GitHub repository for a newer Caffeinated EMC and downloads it with
/// verification (design-plan §14 as amended 2026-09-15). The operator starts the update, the program
/// checks the SHA-256, and <see cref="SideBySideInstaller"/> installs it side-by-side. Never silent,
/// never in place.
/// </summary>
public sealed class UpdateChecker
{
    /// <summary>The location where official releases are published. Forks point to a different location through ui.update.json.</summary>
    public const string DefaultRepository = "WryterNCEE/Caffeinated-EMC-";

    private static readonly Regex RepoSlug = new(@"^[A-Za-z0-9-]+/[A-Za-z0-9._-]+$", RegexOptions.CultureInvariant);
    private static readonly Regex Sha256Hex = new(@"\b[0-9a-fA-F]{64}\b", RegexOptions.CultureInvariant);

    private readonly HttpClient _http;

    public UpdateChecker(HttpClient http) => _http = http;

    /// <summary>A client with the configuration that the API of GitHub expects (it rejects requests without a User-Agent).</summary>
    public static HttpClient CreateHttpClient(string currentVersion)
    {
        var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan }; // callers put a limit on each call with a token
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("CaffeinatedEMC-updater", SafeToken(currentVersion)));
        return http;
    }

    public async Task<UpdateCheckResult> CheckAsync(string repository, ReleaseVersion current, CancellationToken ct)
    {
        if (!RepoSlug.IsMatch(repository))
            throw new UpdateException($"'{repository}' is not an owner/repo name.");

        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"https://api.github.com/repos/{repository}/releases?per_page=30");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

        HttpResponseMessage response;
        try { response = await _http.SendAsync(request, ct); }
        catch (HttpRequestException ex)
        {
            throw new UpdateException($"The program could not connect to GitHub ({ex.Message}). A bench without a network connection is not a problem: Caffeinated EMC operates without GitHub.", ex);
        }

        using (response)
        {
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                throw new UpdateException($"GitHub has no public repository '{repository}' (or the repository has no releases at this time).");
            if (!response.IsSuccessStatusCode)
                throw new UpdateException($"GitHub gave the answer {(int)response.StatusCode} {response.ReasonPhrase} for {repository}.");
            var json = await response.Content.ReadAsStringAsync(ct);
            return Evaluate(current, ParseReleases(json));
        }
    }

    /// <summary>Parses the GitHub releases list. It skips drafts, and tags that are not versions.</summary>
    public static IReadOnlyList<ReleaseInfo> ParseReleases(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            throw new UpdateException("GitHub gave an answer that is not a release list.");

        var list = new List<ReleaseInfo>();
        foreach (var r in doc.RootElement.EnumerateArray())
        {
            if (Bool(r, "draft")) continue;
            var tag = Str(r, "tag_name");
            if (!ReleaseVersion.TryParse(tag, out var version)) continue;

            var assets = new List<ReleaseAsset>();
            if (r.TryGetProperty("assets", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var a in arr.EnumerateArray())
                    assets.Add(new ReleaseAsset(
                        Str(a, "name"),
                        a.TryGetProperty("size", out var size) && size.TryGetInt64(out var n) ? n : 0,
                        Str(a, "browser_download_url"),
                        a.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null));

            list.Add(new ReleaseInfo(
                tag, version,
                Str(r, "name") is { Length: > 0 } title ? title : tag,
                Str(r, "body"),
                Str(r, "html_url"),
                Bool(r, "prerelease"),
                r.TryGetProperty("published_at", out var p) && p.ValueKind == JsonValueKind.String
                    && DateTimeOffset.TryParse(p.GetString(), out var when) ? when : null,
                assets));
        }
        return list;
    }

    /// <summary>
    /// The update rule: the highest version that is higher than the running version and has a portable
    /// zip. Stable builds see only stable releases. A pre-release (-dev) build also sees
    /// pre-releases, so a bench that runs 0.3.0-dev gets the offer of 0.3.0-rc.1 and then 0.3.0.
    /// </summary>
    public static UpdateCheckResult Evaluate(ReleaseVersion current, IEnumerable<ReleaseInfo> releases)
    {
        var newest = releases
            .Where(r => r.Version > current)
            .Where(r => !r.IsPrerelease || current.IsPrerelease)
            .Where(r => r.PortableZip is not null)
            .OrderByDescending(r => r.Version)
            .FirstOrDefault();

        return newest is null
            ? new UpdateCheckResult(current, null, $"Caffeinated EMC {current} is the latest version.")
            : new UpdateCheckResult(current, newest, $"Caffeinated EMC {newest.Version} is available (this version is {current}).");
    }

    /// <summary>
    /// Downloads the portable zip of the release into <paramref name="directory"/> and verifies it
    /// against the published SHA-256 (the .sha256 asset, and GitHub's own asset digest if it is
    /// there: the two must agree). The program refuses a release without a checksum: an unverified
    /// download never becomes an installed version. Returns the path of the verified zip.
    /// </summary>
    public async Task<string> DownloadVerifiedAsync(ReleaseInfo release, string directory,
        IProgress<double>? progress, CancellationToken ct)
    {
        var zip = release.PortableZip ?? throw new UpdateException($"Release {release.Tag} has no CaffeinatedEMC-{release.Version}.zip.");

        var expected = new List<string>();
        if (zip.Digest is { } digest && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            expected.Add(digest["sha256:".Length..].Trim());
        if (release.ChecksumFor(zip) is { } sumAsset)
        {
            var text = await _http.GetStringAsync(sumAsset.DownloadUrl, ct);
            expected.Add(ParseSha256(text) ?? throw new UpdateException($"{sumAsset.Name} does not contain a SHA-256."));
        }
        if (expected.Count == 0)
            throw new UpdateException($"Release {release.Tag} has no published checksum for {zip.Name}. The program refuses to install a download that it cannot verify.");
        if (expected.Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
            throw new UpdateException($"The published checksums for {zip.Name} are not the same. The program refuses to install the download.");

        Directory.CreateDirectory(directory);
        var final = Path.Combine(directory, zip.Name);
        var partial = final + ".partial";

        using (var response = await _http.GetAsync(zip.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            if (!response.IsSuccessStatusCode)
                throw new UpdateException($"The download of {zip.Name} was not successful: {(int)response.StatusCode} {response.ReasonPhrase}.");
            var total = response.Content.Headers.ContentLength ?? (zip.Size > 0 ? zip.Size : (long?)null);

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var source = await response.Content.ReadAsStreamAsync(ct))
            await using (var target = File.Create(partial))
            {
                var buffer = new byte[81920];
                long read = 0;
                int n;
                while ((n = await source.ReadAsync(buffer, ct)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, n), ct);
                    hash.AppendData(buffer, 0, n);
                    read += n;
                    if (total is > 0) progress?.Report((double)read / total.Value);
                }
            }

            var actual = Convert.ToHexString(hash.GetHashAndReset());
            if (!actual.Equals(expected[0], StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(partial);
                throw new UpdateException($"The SHA-256 of {zip.Name} is not the published SHA-256. The program deleted the file. Download it again. If the result is the same, do not install it.");
            }
        }

        File.Move(partial, final, overwrite: true);
        return final;
    }

    /// <summary>Accepts "hex", "hex  filename" (sha256sum) or Get-FileHash-style output.</summary>
    public static string? ParseSha256(string text) => Sha256Hex.Match(text) is { Success: true } m ? m.Value : null;

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static string SafeToken(string s)
    {
        var t = new string(s.Where(c => char.IsLetterOrDigit(c) || c is '.' or '-').ToArray());
        return t.Length == 0 ? "0" : t;
    }
}
