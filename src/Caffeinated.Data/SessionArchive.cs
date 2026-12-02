namespace Caffeinated.Data;

/// <summary>
/// A record goes out of the Results list by a move, never by deletion (roadmap decision 6): the full
/// session folder goes to CaffeinatedData\Archive\&lt;id&gt;, unchanged, and the audit log records the move
/// with the hash of the manifest. ISO/IEC 17025 7.5 asks the lab to retain records. An operator
/// who cleans the list must not be able to destroy a record. A folder move puts the record back.
/// </summary>
public static class SessionArchive
{
    public static string ArchiveRoot(CaffeinatedDataLayout data) => Path.Combine(data.Root, "Archive");

    /// <summary>Moves one session (a folder, or a *.session.json file from before the folder layout) into the archive. Returns the new location.</summary>
    public static string Archive(CaffeinatedDataLayout data, string sessionPath, AuditLog audit)
    {
        var archive = ArchiveRoot(data);
        // an emissions record keeps its position one level down, the same as in Results (Archive\Emissions\<record>, Archive\Conducted\<record>)
        if (Directory.Exists(sessionPath) && EmissionsRecords.IsRecord(sessionPath)) archive = Path.Combine(archive, EmissionsRecords.FolderName);
        else if (Directory.Exists(sessionPath) && ConductedRecords.IsRecord(sessionPath)) archive = Path.Combine(archive, ConductedRecords.FolderName);
        Directory.CreateDirectory(archive);
        var name = Path.GetFileName(sessionPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var target = Path.Combine(archive, name);
        // an id that was archived before keeps its folder: the second copy gets a number, and the program merges or replaces nothing
        for (var i = 2; Directory.Exists(target) || File.Exists(target); i++)
            target = Path.Combine(archive, $"{Path.GetFileNameWithoutExtension(name)}-{i}{Path.GetExtension(name)}");

        if (Directory.Exists(sessionPath))
        {
            var manifest = Path.Combine(sessionPath, SessionIntegrity.ManifestName);
            var before = AuditLog.HashOf(manifest);
            DurableFile.MoveDirectory(sessionPath, target);
            audit.Record("session.archived", name, Path.Combine(target, SessionIntegrity.ManifestName), before,
                $"moved from Results to {Path.GetRelativePath(data.Root, target)}; nothing deleted");
        }
        else if (File.Exists(sessionPath))
        {
            var before = AuditLog.HashOf(sessionPath);
            File.Move(sessionPath, target);
            audit.Record("session.archived", name, target, before, $"moved from Results to {Path.GetRelativePath(data.Root, target)}; nothing deleted");
        }
        else throw new FileNotFoundException($"There is no session at {sessionPath}");
        return target;
    }
}
