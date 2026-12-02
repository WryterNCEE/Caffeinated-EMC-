using System.IO.Compression;

namespace Caffeinated.Data.Updates;

public sealed record InstallResult(string Folder, string ExePath, bool DataCopied, long DataBytes);

/// <summary>
/// Installs a verified portable zip as a NEW versioned folder beside the running folder
/// (design-plan §14). CaffeinatedEMC-0.2.0\ stays exactly as it was: it is the instant rollback, and
/// it is still the version that made its sessions. The installer puts CaffeinatedEMC-0.3.0\ adjacent
/// to it. The installer never overwrites an installed version and never touches the running folder.
/// </summary>
public static class SideBySideInstaller
{
    public const string ExeName = "caffeinated.exe";

    /// <summary>The sibling of the running app folder: &lt;parent&gt;\CaffeinatedEMC-&lt;version&gt;.</summary>
    public static string TargetFolderFor(string currentAppDirectory, ReleaseVersion version)
    {
        var current = Path.GetFullPath(currentAppDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var parent = Path.GetDirectoryName(current) ?? throw new UpdateException($"'{current}' has no parent folder. The program cannot install the new version beside it.");
        return Path.Combine(parent, $"CaffeinatedEMC-{version}");
    }

    /// <summary>
    /// Extracts <paramref name="verifiedZip"/> into the sibling folder. If the running
    /// version keeps its CaffeinatedData beside the exe (no CAFFEINATED_DATA), pass that folder as
    /// <paramref name="carryDataFrom"/>. The installer then COPIES it into the new version. The original
    /// stays where it is, so a rollback loses nothing. The installer does not copy the diagnostic
    /// traces of each launch.
    /// </summary>
    public static InstallResult Install(string verifiedZip, string currentAppDirectory, ReleaseVersion version,
        string? carryDataFrom)
    {
        var target = TargetFolderFor(currentAppDirectory, version);
        if (Path.GetFullPath(target).Equals(Path.GetFullPath(currentAppDirectory).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            throw new UpdateException($"Caffeinated EMC {version} is the version that is open now, from {target}.");
        if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
            throw new UpdateException($"{target} already exists. Caffeinated EMC never overwrites an installed version. " +
                                      "Start that version. Or rename or delete the folder, then install again.");

        var staging = target + ".partial-" + Guid.NewGuid().ToString("n")[..8];
        try
        {
            // .NET refuses entries with a path that goes out of the destination (zip-slip), so a hostile
            // archive cannot write outside the staging folder
            ZipFile.ExtractToDirectory(verifiedZip, staging);

            var root = staging;
            if (!File.Exists(Path.Combine(root, ExeName)))
            {
                // accept a zip that has everything in one top-level folder
                var dirs = Directory.GetDirectories(root);
                if (dirs.Length == 1 && Directory.GetFiles(root).Length == 0 && File.Exists(Path.Combine(dirs[0], ExeName)))
                    root = dirs[0];
                else
                    throw new UpdateException($"{Path.GetFileName(verifiedZip)} is not a portable build of Caffeinated EMC (it does not contain {ExeName}).");
            }

            if (Directory.Exists(target)) Directory.Delete(target); // empty (checked above)
            // A virus scanner that examines the newly extracted files holds them for a short time, and
            // the move is refused (access denied). Wait for the scanner, for a short time, and do not fail the install
            DurableFile.MoveDirectory(root, target);
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }

        var copied = false;
        long bytes = 0;
        var newData = Path.Combine(target, "CaffeinatedData");
        if (carryDataFrom is not null && Directory.Exists(carryDataFrom) && !Directory.Exists(newData))
        {
            bytes = CopyTree(carryDataFrom, newData);
            copied = true;
        }

        return new InstallResult(target, Path.Combine(target, ExeName), copied, bytes);
    }

    /// <summary>The size of what <see cref="Install"/> will copy (the operator sees it before the operator agrees).</summary>
    public static long DataSize(string? dataFolder) =>
        dataFolder is null || !Directory.Exists(dataFolder) ? 0
            : EnumerateCopyable(dataFolder).Sum(f => new FileInfo(f).Length);

    private static long CopyTree(string from, string to)
    {
        long bytes = 0;
        foreach (var file in EnumerateCopyable(from))
        {
            var dest = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest);
            bytes += new FileInfo(dest).Length;
        }
        Directory.CreateDirectory(to);
        return bytes;
    }

    private static IEnumerable<string> EnumerateCopyable(string root)
    {
        var diagnostics = Path.Combine(root, "diagnostics") + Path.DirectorySeparatorChar;
        var lockFile = Path.Combine(root, CaffeinatedDataLock.FileName);
        // not the lock of the running version (it is held open; it names this process, not the process of the new copy)
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(f => !f.StartsWith(diagnostics, StringComparison.OrdinalIgnoreCase) &&
                        !f.Equals(lockFile, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>The updater preferences, saved as CaffeinatedData/ui.update.json.</summary>
public sealed class UpdateSettings
{
    public const int CurrentSchema = 1;
    public int Schema { get; set; } = CurrentSchema;

    /// <summary>Off by default (§14): an accredited or air-gapped bench PC makes no outbound calls unless someone asks for them.</summary>
    public bool CheckAtStartup { get; set; }

    /// <summary>The owner/repo whose GitHub releases the program checks. Forks set their own.</summary>
    public string Repository { get; set; } = UpdateChecker.DefaultRepository;

    /// <summary>A version that the operator chose to skip: the startup check says nothing about it.</summary>
    public string? SkippedVersion { get; set; }

    public DateTimeOffset? LastCheckedUtc { get; set; }

    public static string PathIn(string dataRoot) => Path.Combine(dataRoot, "ui.update.json");

    /// <summary>Never throws: if the settings file is missing or broken, the result is the defaults.</summary>
    public static UpdateSettings LoadOrDefault(string dataRoot)
    {
        try
        {
            var path = PathIn(dataRoot);
            return File.Exists(path) ? JsonStore.Load<UpdateSettings>(path) : new UpdateSettings();
        }
        catch { return new UpdateSettings(); }
    }
}
