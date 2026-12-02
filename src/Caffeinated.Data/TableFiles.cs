using System.Globalization;
using System.Text.Json;

namespace Caffeinated.Data;

/// <summary>
/// The tables of the lab on the disk (roadmap A-4). Tables are bound by name, and the program finds the file
/// of a table by the name inside it — the file name of an imported table can be different. The program does
/// not destroy a table that is taken out of use: a calibration table is a calibration record (ISO/IEC 17025
/// 7.5). The table moves to <c>CaffeinatedData\Tables\Deleted</c>, where nothing loads it, and the audit log
/// records the move with the hash of the file at the two ends. A move of the file back into Tables makes the
/// table available again.
/// </summary>
public static class TableFiles
{
    public const string DeletedFolderName = "Deleted";

    public static string DeletedRoot(CaffeinatedDataLayout data) => Path.Combine(data.Tables, DeletedFolderName);

    /// <summary>The files in <paramref name="folder"/> that match <paramref name="pattern"/> and have the "Name" <paramref name="name"/> (case ignored, as the loader does).</summary>
    public static IReadOnlyList<string> Named(string folder, string pattern, string name) =>
        !Directory.Exists(folder) ? Array.Empty<string>()
        : Directory.EnumerateFiles(folder, pattern)
            .Where(f => NameOf(f) is { } n && n.Equals(name, StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>The "Name" inside a JSON file, or null if there is none or the program cannot read it.</summary>
    public static string? NameOf(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            using var doc = JsonDocument.Parse(stream);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("Name", out var v) &&
                   v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }
        catch { return null; }
    }

    /// <summary>
    /// Moves one table file to Tables\Deleted with a UTC time stamp and logs "&lt;kind&gt;.deleted" (the
    /// hash it had, at its old path) and "&lt;kind&gt;.kept" (the same hash, at its new path).
    /// Returns the new path.
    /// </summary>
    public static string MoveToDeleted(CaffeinatedDataLayout data, string file, string kind, string name, AuditLog audit, string detail = "")
    {
        var before = AuditLog.HashOf(file) ?? throw new FileNotFoundException($"'{file}' was not found, thus the program cannot delete it", file);
        var dir = DeletedRoot(data);
        Directory.CreateDirectory(dir);
        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var target = Path.Combine(dir, $"{stamp} {Path.GetFileName(file)}");
        for (var i = 2; File.Exists(target); i++) target = Path.Combine(dir, $"{stamp}-{i} {Path.GetFileName(file)}");

        DurableFile.MoveFile(file, target);
        var where = $"moved to Tables\\{DeletedFolderName}\\{Path.GetFileName(target)}";
        audit.Record($"{kind}.deleted", name, file, before, detail.Length > 0 ? $"{where}; {detail}" : where);
        audit.Record($"{kind}.kept", name, target, null, $"deleted from Tables\\{Path.GetFileName(file)}");
        return target;
    }
}
