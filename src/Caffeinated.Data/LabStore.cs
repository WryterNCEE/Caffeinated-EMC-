using System.Text.Json;
using Caffeinated.Core;

namespace Caffeinated.Data;

/// <summary>
/// The lab's objects on disk, with their identity kept (roadmap R-3), and with a startup that one
/// bad file never stops (A-1). Every object is one JSON file with the name of the object, so the folder stays
/// readable and safe to back up. The id in the file is the thing that binds. A load reads each file independently.
/// A file that cannot be read is reported and not changed. The same applies to a second file that contains an id
/// (or, for tables, a name) that a different file already contains: the newer file is used. A save keeps one file
/// per id. A rename writes the new file and removes the file that it replaces, and this is logged as the rename.
/// A name that a different object already uses is refused, and the save does not overwrite that object.
/// </summary>
public static class LabStore
{
    public sealed record Problem(string File, string Reason)
    {
        public override string ToString() => $"{Path.GetFileName(File)}: {Reason}";
    }

    public sealed class Contents
    {
        public List<DeviceProfile> Devices { get; init; } = new();
        public List<HardwareSetup> Setups { get; init; } = new();
        public List<CalTable> Cals { get; init; } = new();
        public List<CorrectionTable> Corrections { get; init; } = new();
        public List<GainReference> GainReferences { get; init; } = new();
        public List<TestTemplate> Templates { get; init; } = new();
        public List<LinearityRecord> LinearityRecords { get; init; } = new();
        public List<PreCheckRecord> PreChecks { get; init; } = new();
        /// <summary>Radiated-emissions corrections (antenna factor, cable loss, preamp gain): *.factor.json.</summary>
        public List<EmissionsFactor> EmissionsFactors { get; init; } = new();
        /// <summary>Emissions limit lines: *.limit.json.</summary>
        public List<LimitLine> LimitLines { get; init; } = new();
        /// <summary>The equipment register (Equipment\signal-paths.json): signal paths, their calibrations and equipment. Null if the lab does not have one yet.</summary>
        public EquipmentRegister? Equipment { get; init; }
        public List<Problem> Problems { get; init; } = new();
    }

    /// <summary>
    /// The equipment register. It comes from the source that the record settings name (a signal-paths.json in a
    /// different location, or the folder that contains one). It is copied to the local file if it is different, so the
    /// station works from the copy when the source is not available, and says so. If no source is named, it comes from
    /// the local file alone. Null if there is no register. A file that cannot be read gives a problem and null.
    /// </summary>
    public static EquipmentRegister? LoadEquipment(CaffeinatedDataLayout data, List<Problem>? problems = null)
    {
        var local = data.EquipmentRegisterFile;
        var source = RecordSettings.Load(data).EquipmentRegisterSource.Trim();
        if (source.Length > 0)
        {
            var sourceFile = EquipmentRegisters.SourceFile(source);
            try
            {
                if (!File.Exists(sourceFile)) throw new FileNotFoundException("the file was not found", sourceFile);
                var fetched = JsonStore.Load<EquipmentRegister>(sourceFile) ?? throw new InvalidDataException("the file is empty");
                EquipmentRegisters.KeepLocalCopy(data, fetched, sourceFile);
                return fetched;
            }
            catch (Exception ex)
            {
                problems?.Add(new Problem(sourceFile, $"the equipment register at {sourceFile} could not be read ({ex.Message}) — " +
                                                      (File.Exists(local) ? "the program uses the local copy" : "there is no local copy: no signal path is available")));
            }
        }
        if (!File.Exists(local)) return null;
        try { return JsonStore.Load<EquipmentRegister>(local); }
        catch (Exception ex)
        {
            problems?.Add(new Problem(local, $"the equipment register cannot be read ({ex.GetType().Name}: {ex.Message}) — no signal path is available until you correct the file"));
            return null;
        }
    }

    public static Contents Load(CaffeinatedDataLayout data)
    {
        var problems = new List<Problem>();
        return new Contents
        {
            Devices = LoadAll<DeviceProfile>(data.Devices, "*.device.json", p => p.Id, p => p.Name, "device profile", "id", problems),
            Setups = LoadAll<HardwareSetup>(data.HardwareSetups, "*.setup.json", s => s.Id, s => s.Name, "hardware setup", "id", problems),
            Templates = LoadAll<TestTemplate>(data.Templates, "*.template.json", t => t.Id, t => t.Name, "template", "id", problems),
            // tables are bound by name: if two files had one name, the binding would be random
            Cals = LoadAll<CalTable>(data.Tables, "*.cal.json", c => c.Name, c => c.Name, "cal table", "name", problems),
            Corrections = LoadAll<CorrectionTable>(data.Tables, "*.corr.json", c => c.Name, c => c.Name, "correction table", "name", problems),
            GainReferences = LoadAll<GainReference>(data.Tables, "*.gain.json", g => g.Name, g => g.Name, "gain reference", "name", problems),
            LinearityRecords = LoadAll<LinearityRecord>(data.Tables, "*.linearity.json", r => r.Name, r => r.Name, "linearity record", "name", problems),
            PreChecks = LoadAll<PreCheckRecord>(data.Tables, "*.precheck.json", r => r.Name, r => r.Name, "pre-test check", "name", problems),
            EmissionsFactors = LoadAll<EmissionsFactor>(data.Tables, "*.factor.json", f => f.Name, f => f.Name, "emissions factor", "name", problems),
            LimitLines = LoadAll<LimitLine>(data.Tables, "*.limit.json", l => l.Name, l => l.Name, "limit line", "name", problems),
            Equipment = LoadEquipment(data, problems),
            Problems = problems
        };
    }

    private static List<T> LoadAll<T>(string dir, string pattern, Func<T, string?> key, Func<T, string?> name, string what, string keyWord,
                                      List<Problem> problems) where T : class
    {
        var loaded = new List<(string File, DateTime At, T Item)>();
        if (!Directory.Exists(dir)) return new List<T>();
        foreach (var file in Directory.EnumerateFiles(dir, pattern).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var item = JsonStore.Load<T>(file);
                if (item is null) { problems.Add(new Problem(file, $"{what} file is empty")); continue; }
                // bound by name: only a binding that names nothing can find an object with no name —
                // that is, every band or setup where no table was selected
                if (keyWord == "name" && string.IsNullOrWhiteSpace(key(item)))
                {
                    problems.Add(new Problem(file, $"{what} has no name — a selection cannot bind to it, thus the program did not load it. Give it a Name in the file, or delete the file."));
                    continue;
                }
                loaded.Add((file, File.GetLastWriteTimeUtc(file), item));
            }
            catch (Exception ex) { problems.Add(new Problem(file, $"{what} cannot be read ({ex.GetType().Name}: {ex.Message}) — the program did not load it, but it loaded the other files")); }
        }
        // one object per key: the newest file is used, the others are reported and never loaded. An
        // empty key identifies nothing, so all objects with an empty key are kept.
        var winners = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in loaded.Where(x => !string.IsNullOrEmpty(key(x.Item))).GroupBy(x => key(x.Item)!, StringComparer.OrdinalIgnoreCase))
        {
            var ordered = group.OrderByDescending(x => x.At).ToList();
            winners.Add(ordered[0].File);
            foreach (var other in ordered.Skip(1))
                problems.Add(new Problem(other.File,
                    $"{what} '{name(other.Item)}' has the same {keyWord} as {Path.GetFileName(ordered[0].File)}. That file is newer and the program uses it. " +
                    "The program does not change this file: find which file is correct and delete the other file (a rename in an older Caffeinated EMC kept the two files)."));
        }
        return loaded.Where(x => string.IsNullOrEmpty(key(x.Item)) || winners.Contains(x.File)).Select(x => x.Item).ToList();
    }

    /// <summary>A name that a different object of this kind already uses (the save would overwrite its file).</summary>
    public sealed class NameTakenException(string message) : InvalidOperationException(message);

    /// <summary>
    /// Saves one object as &lt;folder&gt;/&lt;name&gt;&lt;extension&gt; and logs it. A file with that name that
    /// contains a different id is a different object: the save is refused, and the file is never overwritten.
    /// Any other file in the folder that contains this id is the file that the object had before a rename:
    /// it is removed, and logged as "&lt;kind&gt;.renamed".
    /// </summary>
    public static string SaveNamed<T>(string folder, string extension, string kind, string id, string name, T value,
                                      AuditLog audit, string detail = "")
    {
        if (string.IsNullOrWhiteSpace(name)) throw new NameTakenException($"A {kind} must have a name.");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, CaffeinatedDataLayout.SafeFile(name.Trim()) + extension);
        if (File.Exists(path) && IdOf(path) is { } there && !there.Equals(id, StringComparison.OrdinalIgnoreCase))
            throw new NameTakenException(
                $"Another {kind} is already called '{name}' ({Path.GetFileName(path)}). Give this one a different name, because a save with this name would overwrite that file.");

        var previous = Directory.EnumerateFiles(folder, "*" + extension)
            .Where(f => !Path.GetFullPath(f).Equals(Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
            .Where(f => IdOf(f) is { } other && other.Equals(id, StringComparison.OrdinalIgnoreCase))
            .ToList();

        audit.Write(path, kind, name, () => JsonStore.Save(path, value), detail);
        foreach (var old in previous)
        {
            var before = AuditLog.HashOf(old);
            File.Delete(old);
            audit.Record($"{kind}.renamed", name, path, before, $"was {Path.GetFileName(old)}");
        }
        return path;
    }

    /// <summary>Every file in the folder that contains this id. The files are found by their contents, not by the name, which was possibly edited since then.</summary>
    public static IReadOnlyList<string> FilesOf(string folder, string extension, string id) =>
        !Directory.Exists(folder) ? Array.Empty<string>()
        : Directory.EnumerateFiles(folder, "*" + extension)
            .Where(f => IdOf(f) is { } x && x.Equals(id, StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>The "Id" inside a JSON file, or null if there is none or the file cannot be read.</summary>
    public static string? IdOf(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            using var doc = JsonDocument.Parse(stream);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("Id", out var v) &&
                   v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }
        catch { return null; }
    }

    /// <summary>A name that is not in <paramref name="taken"/> yet: the name itself, or, if that is taken, "name 2", "name 3"…</summary>
    public static string UniqueName(string name, IEnumerable<string> taken)
    {
        var set = taken.Select(CaffeinatedDataLayout.SafeFile).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidate = name;
        for (var i = 2; set.Contains(CaffeinatedDataLayout.SafeFile(candidate)); i++) candidate = $"{name} {i}";
        return candidate;
    }
}
