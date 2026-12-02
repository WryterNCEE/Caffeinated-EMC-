using System.Security.Cryptography;
using System.Text;

namespace Caffeinated.Core;

/// <summary>
/// The things on which a calibration depends in addition to the hash of the setup: the correction tables and
/// the switch paths that the setup names. The setup hash binds a table to those by NAME. A correction table
/// that was imported again with different numbers, or a switch path with edited relay states, keeps its name
/// and its binding. The calibration then describes a path that does not exist now. Thus a calibration records
/// a content hash of each (<see cref="CalTable.Dependencies"/>), and the plan compares them before RF. Older
/// tables record none; the plan says so one time.
/// </summary>
public static class CalDependencies
{
    public static string HashOf(CorrectionTable t) =>
        Hash(string.Join("|", t.Points.OrderBy(p => p.FrequencyHz)
            .Select(p => $"{p.FrequencyHz.ToString("G17", System.Globalization.CultureInfo.InvariantCulture)}:{p.ValueDb.ToString("G17", System.Globalization.CultureInfo.InvariantCulture)}")));

    public static string HashOf(SwitchPath p) =>
        Hash(string.Join("|", p.States.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).Select(kv => $"{kv.Key.ToUpperInvariant()}={kv.Value.ToUpperInvariant()}")));

    /// <summary>The dependencies as the setup names them now: "correction:&lt;name&gt;" and "path:&lt;name&gt;" to a content hash. Names that are not found are not included (the plan refuses those separately).</summary>
    public static SortedDictionary<string, string> Of(HardwareSetup setup, IReadOnlyDictionary<string, CorrectionTable>? corrections,
                                                     IReadOnlyDictionary<string, DeviceProfile>? profiles)
    {
        var deps = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in new[] { setup.ForwardCorrectionName, setup.ReflectedCorrectionName })
            if (name.Length > 0 && corrections is not null && corrections.TryGetValue(name, out var table))
                deps["correction:" + name] = HashOf(table);
        if (setup.SwitchUnitProfileId is { Length: > 0 } id && profiles is not null && profiles.TryGetValue(id, out var unit) && unit.SwitchMap is { } map)
            foreach (var pathName in setup.SwitchPaths)
            {
                var path = map.Paths.FirstOrDefault(p => p.Name.Equals(pathName, StringComparison.OrdinalIgnoreCase));
                if (path is not null) deps["path:" + pathName] = HashOf(path);
            }
        return deps;
    }

    /// <summary>The differences between the data that a calibration recorded and the data that the setup names now, in words; empty = no difference.</summary>
    public static List<string> Changed(IReadOnlyDictionary<string, string> recorded, IReadOnlyDictionary<string, string> now)
    {
        var changes = new List<string>();
        foreach (var (key, hash) in recorded)
        {
            var (kind, name) = key.StartsWith("correction:", StringComparison.Ordinal) ? ("correction table", key[11..])
                             : key.StartsWith("path:", StringComparison.Ordinal) ? ("switch path", key[5..]) : ("dependency", key);
            if (!now.TryGetValue(key, out var current)) changes.Add($"{kind} '{name}' is no longer named by the setup (or not loaded)");
            else if (current != hash) changes.Add($"{kind} '{name}' has different contents under the same name");
        }
        foreach (var key in now.Keys.Where(k => !recorded.ContainsKey(k)))
            changes.Add($"{(key.StartsWith("path:", StringComparison.Ordinal) ? "switch path" : "correction table")} '{key[(key.IndexOf(':') + 1)..]}' was not part of the calibration");
        return changes;
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16].ToLowerInvariant();
}
