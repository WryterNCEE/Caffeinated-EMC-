using Caffeinated.Core;
using Caffeinated.Data;

namespace Caffeinated.Tests;

/// <summary>
/// Roadmap A-7: the JSON-only libraries (calibration methods, uncertainty budgets) report every file
/// that they cannot use: a file that cannot be read, a second file for one id, a method or budget that
/// breaks the rules. They also make the lab's copy of a shipped preset and never overwrite the lab's own file.
/// </summary>
public class LibraryFilesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "caffeinated-lib-" + Guid.NewGuid().ToString("N"));
    private readonly CaffeinatedDataLayout _data;
    private readonly AuditLog _audit;

    public LibraryFilesTests()
    {
        _data = new CaffeinatedDataLayout(_root);
        _audit = new AuditLog(_data);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private static CalibrationMethod Preset(string id) =>
        CalMethodLibrary.LoadFrom(CalMethodLibrary.ShippedDirectory, builtIn: true).Single(m => m.Id == id);

    [Fact]
    public void An_unreadable_method_file_is_reported_with_its_reason_and_the_rest_load()
    {
        var own = Directory.CreateDirectory(CalMethodLibrary.UserDirectory(_data)).FullName;
        File.WriteAllText(Path.Combine(own, "broken.calmethod.json"), "{ \"Id\": \"broken\", ");
        var good = Preset("iso-11452-2-reference-point").Clone();
        good.Id = "lab-ref";
        JsonStore.Save(Path.Combine(own, "lab-ref.calmethod.json"), good);

        var problems = new List<LabStore.Problem>();
        var all = CalMethodLibrary.All(_data, problems);

        Assert.Contains(all, m => m.Id == "lab-ref" && !m.BuiltIn);
        Assert.Equal(6 + 1, all.Count);                                // the shipped six are not changed
        var p = Assert.Single(problems);
        Assert.EndsWith("broken.calmethod.json", p.File);
        Assert.Contains("cannot be read", p.Reason);
    }

    [Fact]
    public void Two_lab_files_for_one_id_keep_the_newest_and_a_method_that_breaks_the_rules_is_named()
    {
        var own = Directory.CreateDirectory(CalMethodLibrary.UserDirectory(_data)).FullName;
        var older = Preset("iso-11452-2-reference-point").Clone();
        older.Id = "lab"; older.Name = "older";
        JsonStore.Save(Path.Combine(own, "a.calmethod.json"), older);
        File.SetLastWriteTimeUtc(Path.Combine(own, "a.calmethod.json"), DateTime.UtcNow.AddHours(-1));
        var newer = older.Clone(); newer.Name = "newer"; newer.LevelFactor = 0.5;   // breaks a rule
        JsonStore.Save(Path.Combine(own, "b.calmethod.json"), newer);

        var problems = new List<LabStore.Problem>();
        var lab = CalMethodLibrary.LoadFrom(own, builtIn: false, problems);

        Assert.Equal("newer", Assert.Single(lab).Name);
        Assert.Contains(problems, p => p.File.EndsWith("a.calmethod.json") && p.Reason.Contains("b.calmethod.json"));
        Assert.Contains(problems, p => p.File.EndsWith("b.calmethod.json") && p.Reason.Contains("cannot be used until it is corrected"));
    }

    [Fact]
    public void A_preset_copy_takes_the_presets_place_says_it_is_the_labs_and_is_never_made_twice()
    {
        var preset = Preset("iec-61000-4-3-ufa-16");
        var path = CalMethodLibrary.CopyPreset(_data, preset, _audit);

        Assert.StartsWith(CalMethodLibrary.UserDirectory(_data), path);
        var all = CalMethodLibrary.All(_data);
        var mine = Assert.Single(all, m => m.Id == preset.Id);
        Assert.False(mine.BuiltIn);
        Assert.Equal($"{preset.Name} — lab copy", mine.Name);
        Assert.Equal(preset.Positions.Count, mine.Positions.Count);
        Assert.Equal(preset.Name, Preset("iec-61000-4-3-ufa-16").Name);   // the shipped file is unchanged
        Assert.Contains(_audit.ReadChecked().Entries, e => e.Action == "calmethod.created");

        var hash = AuditLog.HashOf(path);
        var again = Assert.Throws<InvalidOperationException>(() => CalMethodLibrary.CopyPreset(_data, preset, _audit));
        Assert.Contains("already contains", again.Message);
        Assert.Equal(hash, AuditLog.HashOf(path));
        Assert.Throws<InvalidOperationException>(() => CalMethodLibrary.CopyPreset(_data, mine, _audit));   // not a preset
    }

    [Fact]
    public void Budgets_report_the_same_way_and_the_example_copy_keeps_its_id_for_the_setups_that_name_it()
    {
        var own = Directory.CreateDirectory(UncertaintyLibrary.UserDirectory(_data)).FullName;
        File.WriteAllText(Path.Combine(own, "half.uncertainty.json"), "not json");
        var example = UncertaintyLibrary.LoadFrom(UncertaintyLibrary.ShippedDirectory, builtIn: true).Single(b => b.Id == "radiated-field-example");

        var path = UncertaintyLibrary.CopyPreset(_data, example, _audit);
        var problems = new List<LabStore.Problem>();
        var all = UncertaintyLibrary.All(_data, problems);

        var mine = all.Single(b => b.Id == example.Id);
        Assert.Single(all);
        Assert.Equal(example.Id, mine.Id);
        Assert.False(mine.BuiltIn);
        Assert.EndsWith("— lab copy", mine.Name);
        Assert.Equal(example.ExpandedDb(), mine.ExpandedDb(), 9);
        Assert.Contains(problems, p => p.File.EndsWith("half.uncertainty.json"));
        Assert.Contains(_audit.ReadChecked().Entries, e => e.Action == "uncertainty-budget.created" && AuditLog.SameHash(e.After, AuditLog.HashOf(path)));
    }
}
