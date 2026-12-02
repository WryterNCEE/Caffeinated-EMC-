using Caffeinated.Data;

namespace Caffeinated.SelfTest;

/// <summary>
/// caffeinated-selftest --verify [folder]: re-hash session records against their manifest.sha256.
/// The folder is one session, or a records root: every session below it, and below the other
/// roots given (the Archive also holds records, and the program verifies them the same as the
/// others). Read-only.
/// Exit code 0 = every record with a manifest verified, 1 = at least one failed, 2 = no folder.
/// </summary>
public static class SessionVerifyCommand
{
    /// <param name="recordRoots">The locations of the records (Results, Archive): the program verifies each of them, and lists an anchored record that is in none of them.</param>
    /// <param name="settingsError">The cause, if the program could not read records.settings.json: the anchor folder is then unknown, and the run reports this and fails.</param>
    public static int Run(string path, AuditLog? audit = null, string? anchorDir = null, IReadOnlyList<string>? recordRoots = null,
                          string? settingsError = null)
    {
        if (!Directory.Exists(path))
        {
            Console.WriteLine($"not a folder: {path}");
            return 2;
        }
        var isSession = File.Exists(Path.Combine(path, SessionIntegrity.ManifestName)) ||
                        File.Exists(Path.Combine(path, "session.json"));
        // The program verifies Results and Archive together if the requested folder is one of them. It verifies a
        // different folder (a copy of some Results, a backup) alone
        static string Full(string p) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p));
        var known = (recordRoots ?? Array.Empty<string>()).Select(Full).ToList();
        var roots = isSession ? Array.Empty<string>()
            : (known.Contains(Full(path), StringComparer.OrdinalIgnoreCase) ? new[] { Full(path) }.Concat(known) : new[] { Full(path) })
                .Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        // radiated emissions keep their records one level down (Results\Emissions\<record>): each of those is a
        // record, and the Emissions folder itself is not a record
        var targets = isSession ? new[] { path } : roots.SelectMany(SessionIntegrity.RecordFoldersIn).ToArray();
        Console.WriteLine($"The program verifies {targets.Length} record(s) in {(isSession ? path : string.Join(" and ", roots))}" +
                          (string.IsNullOrWhiteSpace(anchorDir) ? "" : $" against the anchor folder {anchorDir}"));
        Console.WriteLine();

        if (targets.Length == 0)
        {
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine("[WARN] The program verified NOTHING: there is no record folder here. Is this the correct Results folder?");
            Console.ResetColor();
        }

        var failed = 0;
        var unverifiable = 0;
        var unknown = 0;
        foreach (var dir in targets)
        {
            var r = SessionIntegrity.Verify(dir, audit, anchorDir);
            var notLogged = r.Ok && r.NotInAuditLog;
            Console.ForegroundColor = r.NoManifest ? ConsoleColor.DarkGray : notLogged ? ConsoleColor.Yellow : r.Ok ? ConsoleColor.Green : ConsoleColor.Red;
            Console.Write(r.NoManifest ? "[ -- ] " : notLogged ? "[ ?? ] " : r.Ok ? "[ OK ] " : "[FAIL] ");
            Console.ResetColor();
            // the name starts from the requested folder (Emissions\<record>); a record below a different root (the Archive) also has the name of that root
            var root = isSession ? null : roots.FirstOrDefault(r => Path.GetFullPath(dir).StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
            var name = root is null ? Path.GetFileName(dir)
                : root.Equals(roots[0], StringComparison.OrdinalIgnoreCase) ? Path.GetRelativePath(root, dir)
                : Path.GetRelativePath(Path.GetDirectoryName(root)!, dir);
            Console.WriteLine($"{name,-24} {r.Describe()}");
            if (r.NoManifest) unverifiable++;
            else if (!r.Ok) failed++;
            else if (notLogged) unknown++;
        }

        // a deleted record, or a record that was moved away: the anchor folder continues to hold its hash (the program
        // reports it and does not fail: an anchor folder that several bench PCs share also holds the records of the others)
        if (!isSession && !string.IsNullOrWhiteSpace(anchorDir) && Directory.Exists(anchorDir))
        {
            var gone = SessionIntegrity.AnchoredButMissing(anchorDir, roots);
            if (gone.Count > 0)
            {
                Console.WriteLine();
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine($"[WARN] {gone.Count} anchored record(s) are not in Results and not in Archive:{string.Join(", ", gone.Take(20))}" +
                                  (gone.Count > 20 ? ", ..." : ""));
                Console.ResetColor();
                Console.WriteLine("       If only this PC uses this anchor folder, those records were deleted or moved.");
            }
        }

        if (unknown > 0)
        {
            Console.WriteLine();
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine($"[WARN] {unknown} record(s) match their own manifest, but the audit log has no evidence for them from the time of their close ([ ?? ] above):");
            Console.ResetColor();
            Console.WriteLine("       the audit log contains nothing for them, or it first recorded them later (at a first note, or at an archive operation).");
            Console.WriteLine("       Records that are older than the audit log, or that come from a different PC, show in this way. A folder that");
            Console.WriteLine("       a person wrote again together with its manifest, with a different id, also shows in this way.");
        }

        if (settingsError is not null)
        {
            Console.WriteLine();
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"[FAIL] the program cannot read records.settings.json ({settingsError}): the anchor folder is not known.");
            Console.ResetColor();
            Console.WriteLine("       Thus the program compared no record with its anchor. Set the anchor folder again in File → Settings.");
        }

        Console.WriteLine();
        Console.WriteLine(failed == 0
            ? $"{targets.Length - unverifiable - unknown} record(s) verified" +
              (unknown > 0 ? $", {unknown} not in the audit log" : "") + (unverifiable > 0 ? $", {unverifiable} without a manifest." : ".")
            : $"{failed} record(s) FAILED verification.");
        return failed == 0 && settingsError is null ? 0 : 1;
    }
}
