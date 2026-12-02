using System.Text.Json;
using System.Text.Json.Serialization;

namespace Caffeinated.Data;

/// <summary>
/// Local-first, human-readable persistence (design-plan §1.3): atomic writes
/// (temp + rename, §8.1 crash safety) and schema-version awareness (§11.1.2).
/// </summary>
public static class JsonStore
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>
    /// The file is written fully or not at all, and it is on the disk when this method returns
    /// (<see cref="DurableFile"/>). Every file tells which Caffeinated EMC wrote it ("SavedBy", roadmap R-5): a reader
    /// that finds a file from a later version knows where the file came from. A load ignores the field.
    /// </summary>
    public static void Save<T>(string path, T value)
    {
        var node = JsonSerializer.SerializeToNode(value, Options);
        if (node is System.Text.Json.Nodes.JsonObject obj && !obj.ContainsKey(SavedByField))
            obj[SavedByField] = Caffeinated.Core.SoftwareIdentity.Version;
        DurableFile.WriteAllText(path, node?.ToJsonString(Options) ?? "null");
    }

    public const string SavedByField = "SavedBy";

    /// <summary>
    /// Loads a file. It refuses a file from a newer Caffeinated EMC than this one (its Schema is more than the
    /// CurrentSchema of the type). If an older version read the file, the file would lose the data that the newer
    /// version added, and a save would write that loss back. Older files load as they are. The migration hook for a
    /// schema 2, when one exists, goes here.
    /// </summary>
    public static T Load<T>(string path)
    {
        var text = File.ReadAllText(path);
        if (CurrentSchemaOf(typeof(T)) is { } current)
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("Schema", out var s) &&
                s.TryGetInt32(out var schema) && schema > current)
            {
                var by = doc.RootElement.TryGetProperty(SavedByField, out var sb) && sb.ValueKind == JsonValueKind.String ? $" (saved by Caffeinated EMC {sb.GetString()})" : "";
                throw new SchemaTooNewException(
                    $"'{Path.GetFileName(path)}' is schema {schema}{by}. This Caffeinated EMC reads {typeof(T).Name} up to schema {current}. " +
                    "Open the file with the version that wrote it, or update this version. The program did not change the file.");
            }
        }
        var value = JsonSerializer.Deserialize<T>(text, Options);
        return value ?? throw new InvalidDataException($"'{path}' contains no object (null)");
    }

    private static int? CurrentSchemaOf(Type t) =>
        t.GetField("CurrentSchema", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)?.GetValue(null) as int?;

    /// <summary>Serializes to a string (the same options as the store). It is used for deep-clone.</summary>
    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T Deserialize<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, Options) ?? throw new InvalidDataException("the text contains no object (null)");

    /// <summary>
    /// Reads the Schema field and does not deserialize the full document. This is the
    /// entry point for migrate-on-load when schema v2 of any type exists.
    /// </summary>
    public static int? PeekSchema(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.TryGetProperty("Schema", out var s) && s.TryGetInt32(out var v) ? v : null;
    }
}

/// <summary>A file from a newer Caffeinated EMC than the one that reads it.</summary>
public sealed class SchemaTooNewException(string message) : IOException(message);

/// <summary>The standard layout of the CaffeinatedData directory (design-plan §3).</summary>
public sealed class CaffeinatedDataLayout
{
    public string Root { get; }
    public string Devices => Path.Combine(Root, "Devices");
    public string HardwareSetups => Path.Combine(Root, "HardwareSetups");
    public string Tables => Path.Combine(Root, "Tables");
    public string Templates => Path.Combine(Root, "Templates");
    public string Results => Path.Combine(Root, "Results");
    /// <summary>The equipment register: signal-paths.json (made by hand, or the export of the Toolbox).</summary>
    public string Equipment => Path.Combine(Root, "Equipment");
    public string EquipmentRegisterFile => Path.Combine(Equipment, Caffeinated.Core.EquipmentRegister.FileName);

    /// <summary>The name of an object as a file name (invalid characters → '_').</summary>
    public static string SafeFile(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name;
    }

    public CaffeinatedDataLayout(string root)
    {
        Root = root;
        foreach (var d in new[] { Devices, HardwareSetups, Tables, Templates, Results, Equipment })
            Directory.CreateDirectory(d);
    }

    /// <summary>How this folder was selected: named in CAFFEINATED_DATA, beside caffeinated.exe, or the per-user fallback.</summary>
    public DataOrigin Origin { get; private init; } = DataOrigin.BesideApp;

    /// <summary>The reason why the per-user fallback was used and not CaffeinatedData beside caffeinated.exe; null if the fallback was not used.</summary>
    public string? FallbackReason { get; private init; }

    /// <summary>
    /// True if CaffeinatedData beside caffeinated.exe contains the data of a lab that this Caffeinated EMC cannot write. The
    /// records are then in two locations, and the program tells the operator at every start until this is corrected — not only one time.
    /// </summary>
    public bool FallbackHidesData { get; private init; }

    /// <summary>The per-user fallback: %LOCALAPPDATA%\CaffeinatedEMC\CaffeinatedData.</summary>
    public static string FallbackRoot(string? localAppData = null) =>
        Path.Combine(localAppData ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CaffeinatedEMC", "CaffeinatedData");

    /// <summary>
    /// CaffeinatedData must be OUTSIDE the versioned app folder, so that updates never leave it without an owner
    /// (design-plan §14). Resolution: first the CAFFEINATED_DATA environment variable, used as named (a folder that the
    /// lab selected is never silently replaced with a different folder). If that is not set: CaffeinatedData beside
    /// caffeinated.exe, if this Windows account can write there. If it cannot (an install under Program Files, a read-only
    /// share): the per-user %LOCALAPPDATA%\CaffeinatedEMC\CaffeinatedData, and the reason is kept for the one-time notice (roadmap A-2).
    /// </summary>
    public static CaffeinatedDataLayout Resolve(string appBaseDirectory) => Resolve(appBaseDirectory, null, CanWrite);

    /// <summary>The resolution with its environment given as parameters (tests).</summary>
    public static CaffeinatedDataLayout Resolve(string appBaseDirectory, string? localAppData, Func<string, bool> canWrite)
    {
        var env = Environment.GetEnvironmentVariable("CAFFEINATED_DATA");
        if (!string.IsNullOrWhiteSpace(env)) return new CaffeinatedDataLayout(env) { Origin = DataOrigin.Environment };

        var beside = Path.Combine(appBaseDirectory, "CaffeinatedData");
        string reason;
        var hides = false;
        if (Directory.Exists(beside))
        {
            if (canWrite(beside)) return new CaffeinatedDataLayout(beside);
            hides = HoldsData(beside);
            reason = hides
                ? $"The data folder beside caffeinated.exe ({beside}) contains lab data, but this Windows account cannot write to it. " +
                  "The devices, setups, tables and records in that folder are NOT shown here, and the program adds nothing new to them."
                : $"This Windows account cannot write to the data folder beside caffeinated.exe ({beside}).";
        }
        else
        {
            if (canWrite(appBaseDirectory)) return new CaffeinatedDataLayout(beside);
            reason = $"Caffeinated EMC is installed in a folder that this Windows account cannot write to ({appBaseDirectory}).";
        }

        return new CaffeinatedDataLayout(FallbackRoot(localAppData))
        {
            Origin = DataOrigin.LocalAppData,
            FallbackReason = reason,
            FallbackHidesData = hides
        };
    }

    /// <summary>Tells if a file can be created in the folder (the folder is created first if it is missing).</summary>
    public static bool CanWrite(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var probe = Path.Combine(folder, $".caffeinated-write-test-{Environment.ProcessId}-{Guid.NewGuid():n}");
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch (UnauthorizedAccessException) { return false; }
        catch (IOException) { return false; }
    }

    private static bool HoldsData(string folder)
    {
        try { return Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Any(); }
        catch (UnauthorizedAccessException) { return true; }   // it is not possible to look into the folder: assume that it is important
        catch (IOException) { return true; }
    }
}

/// <summary>The origin of the data folder (roadmap A-2).</summary>
public enum DataOrigin
{
    /// <summary>CaffeinatedData beside caffeinated.exe — the portable default.</summary>
    BesideApp,
    /// <summary>The folder named in the CAFFEINATED_DATA environment variable.</summary>
    Environment,
    /// <summary>%LOCALAPPDATA%\CaffeinatedEMC\CaffeinatedData, because the program could not write to the install folder.</summary>
    LocalAppData
}
