using System.Reflection;

namespace Caffeinated.Core;

/// <summary>
/// The build that made a record: the first question of an assessor (§12.1; ISO/IEC 17025 6.4.13
/// and 7.11). The version is the informational version of the assembly: X.Y.Z-dev+commit between
/// tags, X.Y.Z+commit from a tag. The build adds ".dirty" if it came from a working tree
/// with uncommitted changes (Directory.Build.props asks git at build time). A RELEASE build is a
/// tagged version from a clean tree. Only such a build should make an accredited record, and
/// the report and the readiness card say so if the build is not such a build.
/// </summary>
public static class SoftwareIdentity
{
    public const string DirtyMarker = ".dirty";

    /// <summary>"clean", "dirty" or "unknown" (built outside git).</summary>
    public static string BuildState { get; } = ReadBuildState();

    public static string Version { get; } = Resolve();

    private static string ReadBuildState() =>
        typeof(SoftwareIdentity).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "BuildState")?.Value ?? "unknown";

    private static string Resolve()
    {
        var asm = typeof(SoftwareIdentity).Assembly;
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                   ?? asm.GetName().Version?.ToString() ?? "0.0.0-dev";
        return ReadBuildState() == "dirty" ? info + DirtyMarker : info;
    }

    /// <summary>A tagged version (no pre-release label before the build metadata) built from a clean tree.</summary>
    public static bool IsRelease(string version)
    {
        if (string.IsNullOrWhiteSpace(version)) return false;
        if (version.Contains(DirtyMarker, StringComparison.OrdinalIgnoreCase)) return false;
        var core = version.Split('+')[0];
        return !core.Contains('-');
    }

    /// <summary>Empty for a release build; if not, the sentence that the report banner and the readiness card show.</summary>
    public static string ReleaseNote(string version) => IsRelease(version) ? "" :
        $"Unreleased build {version}: fine for bench work, but an accredited record needs a tagged release built " +
        "from a clean tree (build\\publish.ps1 -Zip from the tag; the zip's SHA-256 goes in the equipment record).";
}
