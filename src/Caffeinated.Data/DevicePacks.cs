using Caffeinated.Core;

namespace Caffeinated.Data;

/// <summary>
/// A device pack: the *personality* of one instrument model as data that can ship. It contains dialects,
/// init commands, settle times and unit metadata. (It is the bootstrap of a new system, and the
/// Caffeinated EMC equivalent of the factory .DeviceConfiguration files of EMC32.) Packs never contain
/// safety limits: ceilings are specific to the bench and entered by a person, always.
/// </summary>
public sealed class DevicePack
{
    public const int CurrentSchema = 1;
    public int Schema { get; set; } = CurrentSchema;

    public string Name { get; set; } = "";
    public string Description { get; set; } = "";

    /// <summary>Case-insensitive substrings that are compared with the *IDN? reply of a scan.</summary>
    public List<string> Match { get; set; } = new();

    public DeviceClass Class { get; set; }
    public string Model { get; set; } = "";
    public Dictionary<string, string> Quirks { get; set; } = new();

    /// <summary>For switch units only: the register map, the wire template and the named paths.</summary>
    public SwitchUnitMap? SwitchMap { get; set; }

    /// <summary>Honesty list: the pack entries that came from documentation and not from a live bench.</summary>
    public List<string> VerifyAtBench { get; set; } = new();

    public bool Matches(string? idn) =>
        idn is not null && Match.Any(m => idn.Contains(m, StringComparison.OrdinalIgnoreCase));

    /// <summary>Applies the personality to a profile. The quirks merge (existing keys have priority:
    /// facts found on the bench have priority over shipped defaults). The class is set. The model is
    /// filled if it is empty. Returns the changes that were made, so a person can see them before the save.</summary>
    public PackApplyReport ApplyTo(DeviceProfile profile)
    {
        var report = new PackApplyReport { PackName = Name };
        if (profile.Class != Class) report.ClassChange = $"{profile.Class} → {Class}";
        profile.Class = Class;
        if (profile.Model.Length == 0 && Model.Length > 0)
        {
            profile.Model = Model;
            report.ModelFilled = Model;
        }
        foreach (var (k, v) in Quirks)
        {
            if (!profile.Quirks.TryGetValue(k, out var existing)) { profile.Quirks[k] = v; report.QuirksAdded.Add($"{k}={v}"); }
            else if (existing != v) report.QuirksKept.Add($"{k}={existing} (the pack gives {v})");
        }
        // the same rule as for quirks: a map that is already on the profile is a bench fact and has priority
        if (SwitchMap is not null && profile.SwitchMap is null)
        {
            profile.SwitchMap = SwitchMap.Clone();
            report.SwitchMapApplied = $"{SwitchMap.Relays.Count} relays, {SwitchMap.Paths.Count} paths";
        }
        else if (SwitchMap is not null && profile.SwitchMap is { CommandTemplate.Length: 0, Relays.Count: 0 } pathsOnly)
        {
            // a switch unit that was imported from EMC32 has its named paths (rack wiring, from the
            // Device List) and has no data about the wire. The pack is the other half: the protocol and
            // the relay map. Neither overwrites the other.
            var keep = pathsOnly.Paths;
            profile.SwitchMap = SwitchMap.Clone();
            foreach (var path in keep)
            {
                profile.SwitchMap.Paths.RemoveAll(p => p.Name.Equals(path.Name, StringComparison.OrdinalIgnoreCase));
                profile.SwitchMap.Paths.Add(path);
            }
            report.SwitchMapApplied = $"the program added the protocol and {SwitchMap.Relays.Count} relays, and kept {keep.Count} imported path(s)";
        }
        return report;
    }
}

/// <summary>The changes that a pack made on a profile. They are shown to the operator, never silent.</summary>
public sealed class PackApplyReport
{
    public string PackName { get; init; } = "";
    public string? ClassChange { get; set; }
    public string? ModelFilled { get; set; }
    public List<string> QuirksAdded { get; } = new();

    /// <summary>The keys that the profile already had with a different value: bench facts have priority.</summary>
    public List<string> QuirksKept { get; } = new();

    public string? SwitchMapApplied { get; set; }

    public bool ChangedAnything =>
        ClassChange is not null || ModelFilled is not null || QuirksAdded.Count > 0 || SwitchMapApplied is not null;
}

public static class PackLibrary
{
    /// <summary>The location of the shipped packs: packs/ beside the executable.</summary>
    public static string ShippedDirectory => Path.Combine(AppContext.BaseDirectory, "packs");

    /// <summary>Loads every *.pack.json under <paramref name="directory"/>. It does not load packs that it cannot read.</summary>
    public static List<DevicePack> LoadFrom(string directory)
    {
        var packs = new List<DevicePack>();
        if (!Directory.Exists(directory)) return packs;
        foreach (var f in Directory.EnumerateFiles(directory, "*.pack.json"))
        {
            try { packs.Add(JsonStore.Load<DevicePack>(f)); }
            catch { /* a malformed pack must never cause the scan to fail */ }
        }
        return packs;
    }
}
