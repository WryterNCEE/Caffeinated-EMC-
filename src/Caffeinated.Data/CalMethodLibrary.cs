using Caffeinated.Core;

namespace Caffeinated.Data;

/// <summary>
/// The calibration methods on disk: the presets that come with the app (calmethods/, read-only,
/// BuiltIn) and the lab's own methods in CaffeinatedData/CalMethods. A file of the lab with the same id as a
/// preset replaces the preset in the list. That is the procedure to customise a preset.
/// </summary>
public static class CalMethodLibrary
{
    public static string ShippedDirectory => Path.Combine(AppContext.BaseDirectory, "calmethods");
    public static string UserDirectory(CaffeinatedDataLayout data) => Path.Combine(data.Root, "CalMethods");

    public const string Pattern = "*.calmethod.json";

    /// <summary>
    /// Loads every *.calmethod.json under <paramref name="directory"/>. A file that cannot be read is
    /// not included and is reported in <paramref name="problems"/>. A method that does not obey the rules is
    /// also reported (it stays in the list: the Calibrate tab refuses to run it and gives the reason).
    /// </summary>
    public static List<CalibrationMethod> LoadFrom(string directory, bool builtIn, List<LabStore.Problem>? problems = null)
    {
        var methods = JsonLibrary.LoadFrom<CalibrationMethod>(directory, Pattern, "calibration method", m => m.Id, (m, id) => m.Id = id,
            (m, b) => m.BuiltIn = b, builtIn, problems);
        if (problems is not null)
            foreach (var (file, m) in methods)
                if (m.Problems() is { Count: > 0 } wrong)
                    problems.Add(new LabStore.Problem(file, $"calibration method '{m.Name}' cannot be used until it is corrected: {string.Join(" ", wrong)}"));
        return methods.Select(x => x.Item).ToList();
    }

    /// <summary>The shipped presets, then the lab's own methods. A lab file with the id of a preset replaces the preset.</summary>
    public static List<CalibrationMethod> All(CaffeinatedDataLayout data, List<LabStore.Problem>? problems = null)
    {
        var shipped = LoadFrom(ShippedDirectory, builtIn: true, problems);
        var own = LoadFrom(UserDirectory(data), builtIn: false, problems);
        var ownIds = new HashSet<string>(own.Select(m => m.Id), StringComparer.OrdinalIgnoreCase);
        return shipped.Where(m => !ownIds.Contains(m.Id)).Concat(own).ToList();
    }

    /// <summary>
    /// The lab's own copy of a shipped preset (A-7). It has the same id, so it replaces the preset in the
    /// list. Its name gets " — lab copy", so a record made with it shows that it was the lab's file. The
    /// program refuses the copy if the lab already has a file for that id.
    /// </summary>
    public static string CopyPreset(CaffeinatedDataLayout data, CalibrationMethod preset, AuditLog audit)
    {
        if (!preset.BuiltIn) throw new InvalidOperationException($"'{preset.Name}' is already the lab's own method.");
        var copy = preset.Clone();
        if (File.Exists(PathFor(data, copy)))
            throw new InvalidOperationException($"CaffeinatedData\\CalMethods already contains a method with id '{copy.Id}' ({Path.GetFileName(PathFor(data, copy))}). Open the folder. Then edit that file.");
        copy.Name = $"{preset.Name} — lab copy";
        return Save(data, copy, audit);
    }

    public static string PathFor(CaffeinatedDataLayout data, CalibrationMethod method) =>
        Path.Combine(UserDirectory(data), $"{CaffeinatedDataLayout.SafeFile(method.Id)}.calmethod.json");

    public static string Save(CaffeinatedDataLayout data, CalibrationMethod method, AuditLog? audit = null)
    {
        Directory.CreateDirectory(UserDirectory(data));
        var path = PathFor(data, method);
        method.BuiltIn = false;
        (audit ?? new AuditLog(data)).Write(path, "calmethod", method.Name, () => JsonStore.Save(path, method));
        return path;
    }

    public static void Delete(CaffeinatedDataLayout data, CalibrationMethod method, AuditLog? audit = null) =>
        (audit ?? new AuditLog(data)).Delete(PathFor(data, method), "calmethod", method.Name);
}
