using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>The uncertainty budget as data: GUM arithmetic, the shipped example, the tolerance of the run that goes into it, the record that contains it.</summary>
public class UncertaintyTests
{
    private static string? ShippedDir()
    {
        if (Directory.Exists(UncertaintyLibrary.ShippedDirectory)) return UncertaintyLibrary.ShippedDirectory;
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 7 && dir is not null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "uncertainty");
            if (Directory.Exists(candidate) && Directory.EnumerateFiles(candidate, "*.uncertainty.json").Any()) return candidate;
        }
        return null;
    }

    [Fact]
    public void Standard_uncertainties_follow_the_distribution_and_combine_by_root_sum_square()
    {
        Assert.Equal(0.5, new UncertaintyContribution { ValueDb = 1.0, Distribution = UncertaintyDistribution.NormalK2 }.StandardDb(), 6);
        Assert.Equal(1.0, new UncertaintyContribution { ValueDb = 1.0, Distribution = UncertaintyDistribution.NormalK1 }.StandardDb(), 6);
        Assert.Equal(1.0 / Math.Sqrt(3), new UncertaintyContribution { ValueDb = 1.0, Distribution = UncertaintyDistribution.Rectangular }.StandardDb(), 6);
        Assert.Equal(0.2 / Math.Sqrt(2), new UncertaintyContribution { ValueDb = 0.2, Distribution = UncertaintyDistribution.UShaped }.StandardDb(), 6);
        Assert.Equal(0.6 / Math.Sqrt(6), new UncertaintyContribution { ValueDb = 0.6, Distribution = UncertaintyDistribution.Triangular }.StandardDb(), 6);
        Assert.Equal(0.25, new UncertaintyContribution { ValueDb = 1.0, Distribution = UncertaintyDistribution.NormalK2, Sensitivity = 0.5 }.StandardDb(), 6);

        var b = new UncertaintyBudget
        {
            Name = "two lines",
            Contributions =
            {
                new UncertaintyContribution { Name = "a", ValueDb = 0.6, Distribution = UncertaintyDistribution.NormalK2 },   // u = 0.3
                new UncertaintyContribution { Name = "b", ValueDb = 0.4, Distribution = UncertaintyDistribution.NormalK1 }    // u = 0.4
            }
        };
        Assert.Equal(0.5, b.CombinedDb(), 9);          // sqrt(0.09 + 0.16)
        Assert.Equal(1.0, b.ExpandedDb(), 9);          // k = 2
        Assert.Empty(b.Problems());
        Assert.Contains("U = ±1.00 dB", b.Summary());
        Assert.Equal("+12.2 % / −10.9 %", UncertaintyBudget.AsPercent(1.0));

        Assert.Contains(new UncertaintyBudget().Problems(), p => p.Contains("no contributions"));
        Assert.Contains(new UncertaintyBudget { Name = "x", Contributions = { new UncertaintyContribution { Name = "n", ValueDb = -1 } } }.Problems(), p => p.Contains("positive"));
    }

    [Fact]
    public void The_runs_forward_tolerance_feeds_the_automatic_line()
    {
        var auto = new UncertaintyContribution { Name = "held", ValueDb = 9.9, Distribution = UncertaintyDistribution.Rectangular, Auto = UncertaintyContribution.AutoForwardTolerance };
        Assert.Equal(9.9, auto.EffectiveValueDb(), 9);                     // no run: the figure from the file
        Assert.Equal(1.0, auto.EffectiveValueDb(1.0), 9);                  // a run that was held to ±1 dB
        Assert.Equal(1.0 / Math.Sqrt(3), auto.StandardDb(1.0), 9);
    }

    [Fact]
    public void The_shipped_example_loads_and_gives_a_credible_figure()
    {
        var dir = ShippedDir();
        Assert.NotNull(dir);
        var budgets = UncertaintyLibrary.LoadFrom(dir!, builtIn: true);
        var example = budgets.Single();
        Assert.Equal("radiated-field-example", example.Id);
        Assert.True(example.BuiltIn);
        Assert.Empty(example.Problems());
        Assert.True(example.IsTwoStage);                                   // Annex J: level setting, then the test (S-11)
        Assert.Equal(7, example.LevelSettingLines.Count());
        Assert.Contains(example.Contributions, c => c.Auto == UncertaintyContribution.AutoForwardTolerance && c.Stage == UncertaintyStage.Test);
        // level setting: 0.25 + 0.0833 + 0.0833 + 0.03 + 3 × 0.01333 = 0.4867 → u 0.6976, U_CAL 1.395
        Assert.Equal(1.395, example.CalExpandedDb()!.Value, 3);
        // test, levelled on forward power: CAL 0.4867 + AL 0.16 + PMt 0.0133 + PAt 0.0133 + held 0.3333 + SG 0.0033 = 1.01 → U 2.01
        Assert.Equal(2.010, example.ExpandedDb(1.0, levelledOnForwardPower: true), 3);
        // replayed: PMt out, the drift line in (0.0833) → 1.08 → U 2.078
        Assert.Equal(2.078, example.ExpandedDb(1.0, levelledOnForwardPower: false), 3);
        Assert.Equal("radiated-field-example", JsonStore.Deserialize<UncertaintyBudget>(JsonStore.Serialize(example)).Id);
    }

    // A-8: the plan only warns about a budget that breaks its rules; the record must not print a U from it
    [Fact]
    public async Task A_budget_that_breaks_its_rules_gives_no_figure_in_the_report()
    {
        var world = new TestWorld();
        var broken = new UncertaintyBudget
        {
            Id = "lab-bad", Name = "Half-filled budget", CoverageFactor = 2,
            Contributions = { new UncertaintyContribution { Name = "Probe cal", Source = "cert", ValueDb = -1.0, Distribution = UncertaintyDistribution.NormalK2 } }
        };
        Assert.NotEmpty(broken.Problems());
        world.Setup.UncertaintyBudgetId = broken.Id;
        var plan = SweepPlanBuilder.Build(world.Template, world.Setups, world.Cals, world.Profiles,
            budgets: new Dictionary<string, UncertaintyBudget> { [broken.Id] = broken });
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("Half-filled budget"));

        var session = await new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20))
            .RunAsync(plan, new TestSession { Operator = "t" });
        var html = SessionReport.Html(session, plan.Snapshot);
        Assert.Contains("breaks its rules, so no uncertainty is stated from it", html);
        Assert.DoesNotContain("Expanded uncertainty U", html);
    }

    [Fact]
    public async Task A_bound_budget_travels_with_the_record_and_the_report_shows_the_arithmetic()
    {
        var world = new TestWorld();
        var budget = new UncertaintyBudget
        {
            Id = "lab-1", Name = "Lab budget 1",
            Contributions =
            {
                new UncertaintyContribution { Name = "Probe cal", Source = "cert", ValueDb = 1.0, Distribution = UncertaintyDistribution.NormalK2 },
                new UncertaintyContribution { Name = "Held", Source = "margin", ValueDb = 0, Distribution = UncertaintyDistribution.Rectangular, Auto = UncertaintyContribution.AutoForwardTolerance }
            }
        };
        world.Setup.UncertaintyBudgetId = budget.Id;
        var plan = SweepPlanBuilder.Build(world.Template, world.Setups, world.Cals, world.Profiles,
            budgets: new Dictionary<string, UncertaintyBudget> { [budget.Id] = budget });
        Assert.True(plan.IsRunnable, string.Join("; ", plan.Issues.Select(i => i.Message)));
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Info && i.Message.Contains("U = ±") && i.Message.Contains("Lab budget 1"));
        Assert.Single(plan.Snapshot.UncertaintyBudgets);

        var session = await new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20))
            .RunAsync(plan, new TestSession { Operator = "t" });
        var html = SessionReport.Html(session, plan.Snapshot);
        Assert.Contains("Measurement uncertainty", html);
        Assert.Contains("Probe cal", html);
        // ±1 dB tolerance held → u = 0.577; with the probe's 0.5: u_c = 0.764, U = 1.53
        Assert.Contains("±1.53 dB", html);
        Assert.Contains("from the template", html);

        var root = Path.Combine(Path.GetTempPath(), "caffeinated-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var dir = SessionExport.Write(session, root, plan.Snapshot);
            Assert.True(File.Exists(Path.Combine(dir, "snapshot", "uncertainty-Lab budget 1.json")));
            var back = SessionSnapshotFiles.Load(Path.Combine(dir, "snapshot"));
            Assert.Equal("lab-1", Assert.Single(back!.UncertaintyBudgets).Id);
        }
        finally { Directory.Delete(root, true); }

        // for a physical setup without a budget, the plan says so; for a virtual setup, the plan says nothing
        world.Setup.UncertaintyBudgetId = null;
        Assert.DoesNotContain(world.BuildPlan().Issues, i => i.Message.Contains("uncertainty budget"));
        world.GenProfile.Mode = DeviceMode.Physical;
        Assert.Contains(world.BuildPlan().Issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("uncertainty budget"));
    }

    private static UncertaintyBudget TwoStage() => new()
    {
        Id = "annex-j", Name = "Annex J shape",
        Contributions =
        {
            // level setting: u = 0.6 / 2 = 0.3 and 0.4 → U_CAL = 2 · 0.5 = 1.0
            new UncertaintyContribution { Name = "FP", ValueDb = 0.6, Distribution = UncertaintyDistribution.NormalK2, Stage = UncertaintyStage.LevelSetting },
            new UncertaintyContribution { Name = "SWc", ValueDb = 0.4, Distribution = UncertaintyDistribution.NormalK1, Stage = UncertaintyStage.LevelSetting },
            // test: CAL (u 0.5), AL u 0.5, PMt u 0.5 when levelled, drift u 1.0 when replayed
            new UncertaintyContribution { Name = "AL", ValueDb = 0.5, Distribution = UncertaintyDistribution.NormalK1 },
            new UncertaintyContribution { Name = "PMt", ValueDb = 0.5, Distribution = UncertaintyDistribution.NormalK1, AppliesWhen = UncertaintyCondition.LevelledOnForwardPower },
            new UncertaintyContribution { Name = "drift", ValueDb = 1.0, Distribution = UncertaintyDistribution.NormalK1, AppliesWhen = UncertaintyCondition.LevelReplayed }
        }
    };

    [Fact]
    public void A_two_stage_budget_combines_level_setting_into_CAL_then_the_test()
    {
        var b = TwoStage();
        Assert.True(b.IsTwoStage);
        Assert.Equal(1.0, b.CalExpandedDb()!.Value, 9);
        // levelled: sqrt(0.25 + 0.25 + 0.25) = 0.866 → U 1.732
        Assert.Equal(Math.Sqrt(0.75), b.CombinedDb(levelledOnForwardPower: true), 9);
        // replayed: sqrt(0.25 + 0.25 + 1.0) = 1.225 → U 2.449
        Assert.Equal(2 * Math.Sqrt(1.5), b.ExpandedDb(levelledOnForwardPower: false), 9);
        Assert.Empty(b.Problems());
        Assert.Contains("U_CAL = ±1.00 dB", b.Summary());

        // the stages do not change a one-stage budget
        var flat = new UncertaintyBudget { Name = "flat", Contributions = { new UncertaintyContribution { Name = "a", ValueDb = 0.6, Distribution = UncertaintyDistribution.NormalK2 } } };
        Assert.False(flat.IsTwoStage);
        Assert.Null(flat.CalExpandedDb());
        Assert.Equal(0.3, flat.CombinedDb(), 9);
    }

    [Fact]
    public void Stage_rules_are_checked()
    {
        var auto = TwoStage();
        auto.Contributions[0].Auto = UncertaintyContribution.AutoForwardTolerance;
        Assert.Contains(auto.Problems(), p => p.Contains("belongs to the test stage"));

        var conditional = TwoStage();
        conditional.Contributions[1].AppliesWhen = UncertaintyCondition.LevelReplayed;
        Assert.Contains(conditional.Problems(), p => p.Contains("a level-setting line always counts"));

        var onlyCal = new UncertaintyBudget { Name = "cal only", Contributions = { new UncertaintyContribution { Name = "FP", ValueDb = 1, Stage = UncertaintyStage.LevelSetting } } };
        Assert.Contains(onlyCal.Problems(), p => p.Contains("must also have test-stage lines"));
    }

    [Fact]
    public void The_report_shows_both_stages_and_what_did_not_count()
    {
        var world = new TestWorld();
        var budget = TwoStage();
        world.Setup.UncertaintyBudgetId = budget.Id;
        var plan = SweepPlanBuilder.Build(world.Template, world.Setups, world.Cals, world.Profiles,
            budgets: new Dictionary<string, UncertaintyBudget> { [budget.Id] = budget });
        Assert.Contains(plan.Issues, i => i.Message.Contains("level setting U_CAL = ±1.00 dB") && i.Message.Contains("levelled on forward power"));

        var html = SessionReport.Html(new TestSession { Id = "S-J", Outcome = "completed" }, plan.Snapshot);
        Assert.Contains("Level setting process (IEC 61000-4-3 Annex J, Table J.1 shape)", html);
        Assert.Contains("Test process (Table J.2 shape)", html);
        Assert.Contains("CAL — the level setting process", html);
        Assert.Contains("Not counted for this run: drift (only when the calibrated level is replayed)", html);
        Assert.Contains("levelled on the power meter", html);
    }
}
