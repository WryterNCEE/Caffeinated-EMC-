using Caffeinated.Core;

namespace Caffeinated.Data;

/// <summary>
/// The rules that the two JSON-only libraries (calibration methods, uncertainty budgets) share (roadmap A-7).
/// A file that cannot be read is reported, not silently ignored. A lab folder that contains two files for
/// one id keeps the newest and reports the other. Caffeinated EMC makes the lab's copy of a shipped preset,
/// logs it, and never writes it over a file that the lab already has.
/// </summary>
internal static class JsonLibrary
{
    public static List<(string File, T Item)> LoadFrom<T>(string directory, string pattern, string what, Func<T, string> getId, Action<T, string> setId,
                                      Action<T, bool> setBuiltIn, bool builtIn, List<LabStore.Problem>? problems)
    {
        var loaded = new List<(string File, DateTime At, T Item)>();
        if (!Directory.Exists(directory)) return new List<(string, T)>();
        foreach (var f in Directory.EnumerateFiles(directory, pattern).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var item = JsonStore.Load<T>(f);
                if (string.IsNullOrWhiteSpace(getId(item))) setId(item, Path.GetFileName(f)[..^(pattern.Length - 1)]);
                setBuiltIn(item, builtIn);
                loaded.Add((f, File.GetLastWriteTimeUtc(f), item));
            }
            // one bad file must not cause a tab to fail — but it is reported, with the file and the reason
            catch (Exception ex)
            {
                problems?.Add(new LabStore.Problem(f, $"{what} cannot be read ({ex.GetType().Name}: {ex.Message}) — the program did not load it, but it loaded the other files"));
            }
        }
        var result = new List<(string File, DateTime At, T Item)>();
        foreach (var group in loaded.GroupBy(x => getId(x.Item), StringComparer.OrdinalIgnoreCase))
        {
            var ordered = group.OrderByDescending(x => x.At).ToList();
            result.Add(ordered[0]);
            foreach (var other in ordered.Skip(1))
                problems?.Add(new LabStore.Problem(other.File,
                    $"{what} id '{group.Key}' is also in {Path.GetFileName(ordered[0].File)}. That file is newer and the program uses it. The program does not change this file."));
        }
        return result.OrderBy(x => x.File, StringComparer.OrdinalIgnoreCase).Select(x => (x.File, x.Item)).ToList();
    }
}
