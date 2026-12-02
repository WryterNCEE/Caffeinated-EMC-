using Caffeinated.Core;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>A calibration binds its correction tables and switch paths by their contents: the program finds the same name with different numbers before RF.</summary>
public class CalDependencyTests
{
    private static CorrectionTable Corr(string name, double db) => new() { Name = name, Points = { new CorrectionPoint(80e6, db), new CorrectionPoint(1e9, db) } };

    [Fact]
    public void Hashes_follow_contents_not_names()
    {
        Assert.Equal(CalDependencies.HashOf(Corr("a", 60)), CalDependencies.HashOf(Corr("b", 60)));
        Assert.NotEqual(CalDependencies.HashOf(Corr("a", 60)), CalDependencies.HashOf(Corr("a", 60.1)));
        var p1 = new SwitchPath { Name = "low", States = { ["K1"] = "NO", ["K2"] = "NC" } };
        var p2 = new SwitchPath { Name = "low", States = { ["k2"] = "nc", ["k1"] = "no" } };   // order and case are not important
        var p3 = new SwitchPath { Name = "low", States = { ["K1"] = "NC", ["K2"] = "NC" } };
        Assert.Equal(CalDependencies.HashOf(p1), CalDependencies.HashOf(p2));
        Assert.NotEqual(CalDependencies.HashOf(p1), CalDependencies.HashOf(p3));
    }

    [Fact]
    public void A_setup_names_its_dependencies_and_a_change_is_said_in_words()
    {
        var unit = new DeviceProfile { Name = "TS-RSP", Class = DeviceClass.SwitchUnit, SwitchMap = new SwitchUnitMap { Paths = { new SwitchPath { Name = "low", States = { ["K1"] = "NO" } } } } };
        var setup = new HardwareSetup { Name = "low band", ForwardCorrectionName = "DC6180", SwitchUnitProfileId = unit.Id, SwitchPaths = { "low" } };
        var corrections = new Dictionary<string, CorrectionTable> { ["DC6180"] = Corr("DC6180", 60) };
        var profiles = new Dictionary<string, DeviceProfile> { [unit.Id] = unit };

        var recorded = CalDependencies.Of(setup, corrections, profiles);
        Assert.Equal(new[] { "correction:DC6180", "path:low" }, recorded.Keys);
        Assert.Empty(CalDependencies.Changed(recorded, CalDependencies.Of(setup, corrections, profiles)));

        // the coupler table imported again with different numbers, and the relay of the path edited
        corrections["DC6180"] = Corr("DC6180", 59.5);
        unit.SwitchMap!.Paths[0].States["K1"] = "NC";
        var changes = CalDependencies.Changed(recorded, CalDependencies.Of(setup, corrections, profiles));
        Assert.Contains("correction table 'DC6180' has different contents under the same name", changes);
        Assert.Contains("switch path 'low' has different contents under the same name", changes);

        // a table that is not loaded now, and a table that the calibration never had
        corrections.Remove("DC6180");
        setup.ReflectedCorrectionName = "DC7154";
        corrections["DC7154"] = Corr("DC7154", 50);
        var later = CalDependencies.Changed(recorded, CalDependencies.Of(setup, corrections, profiles));
        Assert.Contains("correction table 'DC6180' is no longer named by the setup (or not loaded)", later);
        Assert.Contains("correction table 'DC7154' was not part of the calibration", later);
    }

    [Fact]
    public async Task A_calibration_records_them_and_the_plan_refuses_the_table_once_a_correction_changed()
    {
        var world = new TestWorld();
        var freqs = FrequencyList.LogSteps("cal", 80e6, 100e6, 5);
        var corrections = new Dictionary<string, CorrectionTable> { ["COUPLER"] = Corr("COUPLER", 0) };
        world.Setup.ForwardCorrectionName = "COUPLER";
        var deps = CalDependencies.Of(world.Setup, corrections, world.Profiles);
        var runner = new CalibrationRunner(world.NewGenerator(), world.NewMeter(), world.NewProbe(), world.Setup, maxDriveDbm: 15,
            new CalibrationOptions { Dependencies = deps }, PathCorrections.Resolve(world.Setup, corrections));
        var cal = await runner.RunAsync(freqs, targetFieldVm: TestWorld.CalLevelVm, calName: "DEP-CAL", probeSerial: "000003");
        Assert.True(cal.Complete, string.Join("; ", cal.Issues));
        Assert.Equal(deps, cal.Table.Dependencies);

        var template = world.Template;
        template.Segments[0].CalTableName = "DEP-CAL";
        var cals = new Dictionary<string, CalTable> { ["DEP-CAL"] = cal.Table };

        var clean = SweepPlanBuilder.Build(template, world.Setups, cals, world.Profiles, corrections);
        Assert.DoesNotContain(clean.Issues, i => i.Message.Contains("longer describes this path"));

        corrections["COUPLER"] = Corr("COUPLER", 0.5);   // same name, different numbers
        var changed = SweepPlanBuilder.Build(template, world.Setups, cals, world.Profiles, corrections);
        var issue = Assert.Single(changed.Issues, i => i.Message.Contains("longer describes this path"));
        Assert.Equal(IssueSeverity.Error, issue.Severity);
        Assert.Contains("correction table 'COUPLER' has different contents", issue.Message);

        // a table from before the tracking: the plan says so one time, as information, and never refuses the table for that reason
        cal.Table.Dependencies.Clear();
        var older = SweepPlanBuilder.Build(template, world.Setups, cals, world.Profiles, corrections);
        Assert.Contains(older.Issues, i => i.Severity == IssueSeverity.Info && i.Message.Contains("is older than the dependency record"));
    }
}
