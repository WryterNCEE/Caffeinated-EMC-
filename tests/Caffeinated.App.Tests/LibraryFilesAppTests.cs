using System.IO;
using System.Windows;
using Caffeinated.App;
using Caffeinated.Core;
using Caffeinated.Data;

namespace Caffeinated.App.Tests;

/// <summary>
/// Roadmap A-7 in the app: the Calibrate tab gives the name of a method file that the lab made incorrectly, and
/// does not calibrate with it. Reload reads a file that was corrected in the folder. A preset copy is one click.
/// </summary>
[Collection(RunSafetyCollection.Name)]
public sealed class LibraryFilesAppTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "caffeinated-app-a7-" + Guid.NewGuid().ToString("n"));
    private readonly CaffeinatedDataLayout _data;

    public LibraryFilesAppTests()
    {
        _data = new CaffeinatedDataLayout(_root);
        SampleData.Seed(_data, new AuditLog(_data));
    }

    public void Dispose()
    {
        Dialogs.Handler = null;
        Caffeinated.Drivers.TransportTrace.Current?.Dispose();
        Caffeinated.Drivers.TransportTrace.Current = null;
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch (IOException) { }
    }

    private string WriteLabMethod(double levelFactor)
    {
        var dir = Directory.CreateDirectory(CalMethodLibrary.UserDirectory(_data)).FullName;
        var method = new CalibrationMethod
        {
            Id = "lab-single", Name = "Lab single point", LevelSetting = LevelSettingMethod.ConstantField,
            Positions = CalibrationLayouts.Grid(1, 1, 50, GridNumbering.TopRight), LevelFactor = levelFactor
        };
        method.Uniformity = UniformityRule.None(CombineReference.SinglePoint);
        var path = Path.Combine(dir, "lab-single.calmethod.json");
        JsonStore.Save(path, method);
        return path;
    }

    [Fact]
    public async Task A_method_that_breaks_the_rules_is_named_and_refused_and_Reload_picks_up_the_fix()
    {
        WriteLabMethod(levelFactor: 0.5);
        File.WriteAllText(Path.Combine(CalMethodLibrary.UserDirectory(_data), "typo.calmethod.json"), "{ nope");
        var vm = new MainViewModel(_data, new AppSettings());

        Assert.True(vm.Calibrate.HasMethodFileProblems);
        Assert.Contains("typo.calmethod.json", vm.Calibrate.MethodFileProblems);
        Assert.Contains("lab-single.calmethod.json", vm.Calibrate.MethodFileProblems);

        vm.Calibrate.SelectedMethod = vm.Calibrate.Methods.Single(m => m.Id == "lab-single");
        vm.Calibrate.CalName = "A7-new";
        vm.Calibrate.RunCalCommand.Execute(null);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!vm.Calibrate.Status.StartsWith("REFUSED") && DateTime.UtcNow < deadline) await Task.Delay(20);
        Assert.StartsWith("REFUSED: you cannot use the method 'Lab single point'", vm.Calibrate.Status);
        Assert.False(vm.Bench.RfOn);

        // corrected in the folder, then Reload: the problem is gone and the selection is kept
        WriteLabMethod(levelFactor: 1.0);
        File.Delete(Path.Combine(CalMethodLibrary.UserDirectory(_data), "typo.calmethod.json"));
        vm.Calibrate.ReloadMethodsCommand.Execute(null);
        Assert.False(vm.Calibrate.HasMethodFileProblems);
        Assert.Equal("lab-single", vm.Calibrate.SelectedMethod!.Id);
        Assert.Equal(1.0, vm.Calibrate.SelectedMethod.LevelFactor);
    }

    [Fact]
    public void Copy_preset_makes_the_labs_file_and_selects_it()
    {
        var vm = new MainViewModel(_data, new AppSettings());
        var preset = vm.Calibrate.Methods.FirstOrDefault(m => m.BuiltIn);
        if (preset is null) return;                           // presets are not beside this test build
        vm.Calibrate.SelectedMethod = preset;

        Assert.True(vm.Calibrate.CopyMethodPresetCommand.CanExecute(null));
        vm.Calibrate.CopyMethodPresetCommand.Execute(null);

        Assert.StartsWith("Copied to", vm.Calibrate.Status);
        Assert.False(vm.Calibrate.SelectedMethod!.BuiltIn);
        Assert.Equal(preset.Id, vm.Calibrate.SelectedMethod.Id);
        Assert.EndsWith("— lab copy", vm.Calibrate.SelectedMethod.Name);
        Assert.False(vm.Calibrate.CopyMethodPresetCommand.CanExecute(null));
    }

    [Fact]
    public void The_setup_editor_copies_the_example_budget_and_keeps_the_setup_on_it()
    {
        var vm = new MainViewModel(_data, new AppSettings());
        var example = vm.Budgets.FirstOrDefault(b => b.BuiltIn);
        if (example is null) return;                          // the example is not beside this test build
        vm.SetupsTab.Selected = vm.Setups.First();
        var edit = vm.SetupsTab.Edit!;
        edit.UncertaintyBudgetId = example.Id;

        Assert.True(edit.CopyBudgetPresetCommand.CanExecute(null));
        edit.CopyBudgetPresetCommand.Execute(null);

        Assert.StartsWith("Copied to", edit.BudgetStatus);
        var mine = Assert.Single(vm.Budgets, b => b.Id == example.Id);
        Assert.False(mine.BuiltIn);
        Assert.Equal(example.Id, edit.UncertaintyBudgetId);
        Assert.EndsWith("— lab copy", mine.Name);
        Assert.False(edit.CopyBudgetPresetCommand.CanExecute(null));
    }
}
