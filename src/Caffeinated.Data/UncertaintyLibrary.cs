using Caffeinated.Core;

namespace Caffeinated.Data;

/// <summary>
/// Uncertainty budgets on disk: the example that is shipped beside the app (uncertainty/, read-only,
/// BuiltIn) and the lab's own budgets in CaffeinatedData/Uncertainty. A lab file with the same id as a
/// shipped file replaces it. That is how the example becomes the budget of the lab.
/// </summary>
public static class UncertaintyLibrary
{
    public static string ShippedDirectory => Path.Combine(AppContext.BaseDirectory, "uncertainty");
    public static string UserDirectory(CaffeinatedDataLayout data) => Path.Combine(data.Root, "Uncertainty");

    public const string Pattern = "*.uncertainty.json";

    /// <summary>
    /// Loads every *.uncertainty.json under <paramref name="directory"/>. The list does not include a file
    /// that cannot be read. <paramref name="problems"/> reports that file, and also reports a budget that
    /// breaks the rules. That budget stays in the list: the plan refuses a run with it and says why.
    /// </summary>
    public static List<UncertaintyBudget> LoadFrom(string directory, bool builtIn, List<LabStore.Problem>? problems = null)
    {
        var budgets = JsonLibrary.LoadFrom<UncertaintyBudget>(directory, Pattern, "uncertainty budget", b => b.Id, (b, id) => b.Id = id,
            (b, v) => b.BuiltIn = v, builtIn, problems);
        if (problems is not null)
            foreach (var (file, b) in budgets)
                if (b.Problems() is { Count: > 0 } wrong)
                    problems.Add(new LabStore.Problem(file, $"uncertainty budget '{b.Name}' cannot be used until it is corrected: {string.Join(" ", wrong)}"));
        return budgets.Select(x => x.Item).ToList();
    }

    /// <summary>The shipped budgets, then the lab's own budgets. A lab file with a shipped id has priority.</summary>
    public static List<UncertaintyBudget> All(CaffeinatedDataLayout data, List<LabStore.Problem>? problems = null)
    {
        var shipped = LoadFrom(ShippedDirectory, builtIn: true, problems);
        var own = LoadFrom(UserDirectory(data), builtIn: false, problems);
        var ownIds = new HashSet<string>(own.Select(b => b.Id), StringComparer.OrdinalIgnoreCase);
        return shipped.Where(b => !ownIds.Contains(b.Id)).Concat(own).ToList();
    }

    /// <summary>
    /// The lab's own copy of the shipped example (A-7). It has the same id, so every setup that names the
    /// example now uses the file of the lab. Its name gets " — lab copy". The figures are still those of
    /// the example until the lab puts in the figures of its certificates. The program refuses the copy if
    /// the lab already has that id.
    /// </summary>
    public static string CopyPreset(CaffeinatedDataLayout data, UncertaintyBudget preset, AuditLog audit)
    {
        if (!preset.BuiltIn) throw new InvalidOperationException($"'{preset.Name}' is already the lab's own budget.");
        var copy = preset.Clone();
        copy.BuiltIn = false;
        if (File.Exists(PathFor(data, copy)))
            throw new InvalidOperationException($"CaffeinatedData\\Uncertainty already contains a budget with id '{copy.Id}' ({Path.GetFileName(PathFor(data, copy))}). Open the folder. Then edit that file.");
        copy.Name = $"{preset.Name} — lab copy";
        return Save(data, copy, audit);
    }

    public static string PathFor(CaffeinatedDataLayout data, UncertaintyBudget budget) =>
        Path.Combine(UserDirectory(data), $"{CaffeinatedDataLayout.SafeFile(budget.Id)}.uncertainty.json");

    public static string Save(CaffeinatedDataLayout data, UncertaintyBudget budget, AuditLog? audit = null)
    {
        Directory.CreateDirectory(UserDirectory(data));
        var path = PathFor(data, budget);
        budget.BuiltIn = false;
        (audit ?? new AuditLog(data)).Write(path, "uncertainty-budget", budget.Name, () => JsonStore.Save(path, budget));
        return path;
    }
}
