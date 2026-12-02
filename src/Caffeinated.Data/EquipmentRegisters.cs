using Caffeinated.Core;

namespace Caffeinated.Data;

/// <summary>
/// The location of the equipment register and how it gets there. The station always works from
/// <c>CaffeinatedData\Equipment\signal-paths.json</c>. That file is written by hand, imported one time from a file that
/// the lab keeps in a different location, or refreshed at each load from a source that the record settings name (a share,
/// the export folder of the equipment database). A database is not necessary at any time. A database would only be one more thing
/// that writes the source.
/// </summary>
public static class EquipmentRegisters
{
    /// <summary>The file to read for a source as typed (a signal-paths.json, or the folder that contains one).</summary>
    public static string SourceFile(string source) =>
        Directory.Exists(source) || source.EndsWith(Path.DirectorySeparatorChar) || source.EndsWith(Path.AltDirectorySeparatorChar)
            ? Path.Combine(source, EquipmentRegister.FileName)
            : source;

    /// <summary>
    /// The local copy of a register that was read from <paramref name="sourceFile"/>. It is written if it is different
    /// from the copy that is there (the same content a second time writes nothing, so a shared file is not copied on
    /// every load). It is stamped with the source and the time. A run records the copy, and the station reads the copy
    /// when the source is not available.
    /// </summary>
    public static bool KeepLocalCopy(CaffeinatedDataLayout data, EquipmentRegister fetched, string sourceFile)
    {
        fetched.FetchedFrom = Path.GetFullPath(sourceFile);
        var local = data.EquipmentRegisterFile;
        if (File.Exists(local))
        {
            try
            {
                var have = JsonStore.Load<EquipmentRegister>(local);
                if (have is not null && have.FetchedFrom == fetched.FetchedFrom && SameContent(have, fetched)) { fetched.FetchedAt = have.FetchedAt; return false; }
            }
            catch { /* an unreadable copy is replaced */ }
        }
        fetched.FetchedAt = DateTimeOffset.Now;
        Directory.CreateDirectory(data.Equipment);
        JsonStore.Save(local, fetched);
        return true;
    }

    /// <summary>
    /// Imports a register one time: the file at <paramref name="source"/> (or the signal-paths.json of the folder)
    /// becomes the local file, through the audit log with the hashes before and after. The source in the record settings
    /// is not changed: an import is a copy that is made one time, but a source is followed.
    /// </summary>
    public static string Import(CaffeinatedDataLayout data, string source, AuditLog audit)
    {
        var file = SourceFile(source);
        if (!File.Exists(file)) throw new FileNotFoundException($"there is no equipment register at {file}", file);
        var fetched = JsonStore.Load<EquipmentRegister>(file) ?? throw new InvalidDataException($"{file} is empty");
        var local = data.EquipmentRegisterFile;
        var before = AuditLog.HashOf(local);
        fetched.FetchedFrom = Path.GetFullPath(file);
        fetched.FetchedAt = DateTimeOffset.Now;
        Directory.CreateDirectory(data.Equipment);
        JsonStore.Save(local, fetched);
        audit.Record("equipment-register.imported", EquipmentRegister.FileName, local, before,
            $"from {fetched.FetchedFrom}: {fetched.Paths.Count} signal path(s), {fetched.Instruments.Count} instrument(s), source '{fetched.Source}'");
        return $"The program imported {fetched.Paths.Count} signal path(s) and {fetched.Instruments.Count} instrument(s) from {fetched.FetchedFrom}";
    }

    /// <summary>The same paths, calibrations and instruments: the comparison uses their JSON, without the stamps.</summary>
    private static bool SameContent(EquipmentRegister a, EquipmentRegister b)
    {
        static string Body(EquipmentRegister r) => System.Text.Json.JsonSerializer.Serialize(new { r.Schema, r.Source, r.Instruments, r.Paths }, JsonStore.Options);
        return Body(a) == Body(b);
    }
}
