using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// The plan gate and the run, from the 2026-10-05 review. What the plan must refuse before RF:
/// two bands with one name, a band with no cal table, a step that is a typo. What a run is
/// permitted to tell a person: RF is off only after the run read it back. What a run records:
/// the level that it commanded, and a threshold in the level of the band itself.
/// </summary>
public class PlanReviewTests
{
    private static string Errors(SweepPlan plan) =>
        string.Join(" | ", plan.Issues.Where(i => i.Severity == IssueSeverity.Error).Select(i => i.Message));

    [Fact]
    public void Two_bands_under_one_name_are_refused()
    {
        var world = new TestWorld();
        var first = world.Template.Segments[0];
        // The editor made this in the past: every new band had the same name.
        first.Name = "New segment";
        world.Template.Segments.Add(new BandSegment
        {
            Name = "new SEGMENT ", StartHz = 90e6, StopHz = 100e6, StepPercent = 5,
            HardwareSetupId = first.HardwareSetupId, CalTableName = first.CalTableName
        });

        var plan = world.BuildPlan();
        Assert.False(plan.IsRunnable);
        Assert.Contains("2 bands have the name 'New segment'", Errors(plan));
        Assert.Contains("each band must have a different name", Errors(plan));

        world.Template.Segments[1].Name = "upper";
        var renamed = world.BuildPlan();
        Assert.DoesNotContain("a different name", Errors(renamed));
    }

    [Fact]
    public void The_second_band_of_a_name_no_longer_rides_on_the_firsts_amplifier_check()
    {
        // The case that caused the rule: the amplifier covers the first band and not the second. The
        // calibration covers both, thus only the band of the amplifier prevents the second band.
        var world = new TestWorld();
        world.AmpProfile.Limits.MinFrequencyHz = 80e6;
        world.AmpProfile.Limits.MaxFrequencyHz = 90e6;
        var first = world.Template.Segments[0];
        first.StopHz = 88.2e6;
        world.Template.Segments.Add(new BandSegment
        {
            Name = first.Name, StartHz = 92.61e6, StopHz = 100e6, StepPercent = 5,
            HardwareSetupId = first.HardwareSetupId, CalTableName = first.CalTableName
        });

        // With one name, the amplifier check of the second band was never made: only the name rule refuses the plan.
        var shared = world.BuildPlan();
        Assert.False(shared.IsRunnable);
        Assert.Contains("a different name", Errors(shared));
        Assert.DoesNotContain("outside", Errors(shared).Replace("a different name", ""), StringComparison.OrdinalIgnoreCase);

        // With its own name, the band is checked, and the band of the amplifier refuses it.
        world.Template.Segments[1].Name = "above the amplifier";
        var plan = world.BuildPlan();
        Assert.False(plan.IsRunnable);
        Assert.DoesNotContain("a different name", Errors(plan));
        Assert.Contains("Segment 'above the amplifier' on setup", Errors(plan));
    }

    [Fact]
    public void A_band_with_no_cal_table_never_finds_a_table_that_has_no_name()
    {
        var world = new TestWorld();
        world.Template.Segments[0].CalTableName = "";
        // A table that has no name went into the store (an EMC32 file with only the name ".ReferenceCalib").
        var cals = world.Cals;
        cals[""] = world.Cal;

        var plan = SweepPlanBuilder.Build(world.Template, world.Setups, cals, world.Profiles);
        Assert.False(plan.IsRunnable);
        Assert.Contains("no cal table is bound", Errors(plan));
        Assert.Empty(plan.Points);
    }

    [Fact]
    public void The_shipped_example_budget_never_reaches_a_record()
    {
        UncertaintyBudget Budget(bool builtIn) => new()
        {
            Id = "radiated-field-example", Name = builtIn ? "Radiated field (EXAMPLE)" : "Radiated field — lab copy", BuiltIn = builtIn,
            Contributions = { new UncertaintyContribution { Name = "Probe cal", Source = "cert", ValueDb = 1.0, Distribution = UncertaintyDistribution.NormalK2 } }
        };
        var world = new TestWorld();
        world.Setup.UncertaintyBudgetId = "radiated-field-example";

        // bound directly to the example that ships with the app: its figures are placeholders
        var shipped = Budget(builtIn: true);
        var plan = SweepPlanBuilder.Build(world.Template, world.Setups, world.Cals, world.Profiles,
            budgets: new Dictionary<string, UncertaintyBudget> { [shipped.Id] = shipped });
        Assert.True(plan.IsRunnable, Errors(plan));
        Assert.Empty(plan.Snapshot.UncertaintyBudgets);            // the report has nothing from which to print "U = ±"
        Assert.DoesNotContain(plan.Issues, i => i.Message.Contains("U = ±"));
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("is the EXAMPLE shipped with Caffeinated EMC"));

        // the lab's own copy, with the same id, is the lab's budget
        var own = Budget(builtIn: false);
        var withOwn = SweepPlanBuilder.Build(world.Template, world.Setups, world.Cals, world.Profiles,
            budgets: new Dictionary<string, UncertaintyBudget> { [own.Id] = own });
        Assert.Single(withOwn.Snapshot.UncertaintyBudgets);
        Assert.Contains(withOwn.Issues, i => i.Message.Contains("U = ±"));
    }

    [Fact]
    public void A_log_step_that_is_a_typo_is_refused_not_computed()
    {
        var ex = Assert.Throws<ArgumentException>(() => FrequencyList.LogSteps("typo", 80e6, 1e9, 0.00001));
        Assert.Contains("more than 20000", ex.Message);
        Assert.Equal(255, FrequencyList.LogSteps("iec", 80e6, 1e9, 1).PointsHz.Count);   // the real one is not changed

        var world = new TestWorld();
        world.Template.Segments[0].StepPercent = 0.00001;
        var plan = world.BuildPlan();
        Assert.False(plan.IsRunnable);
        Assert.Contains("more than 20000", Errors(plan));
    }

    [Fact]
    public void Out_of_passes_the_levelling_loop_reports_the_level_it_commanded()
    {
        var world = new TestWorld();
        using var gen = world.NewGenerator();
        gen.Connect();
        // a reading that never settles: 3 dB high, then 3 dB low, and so on
        var high = false;
        double Reading() { high = !high; return high ? 20.0 : 5.0; }
        var loop = new LevelingLoop(gen, Reading, LeveledKind.ForwardPower, maxDriveDbm: 10) { MaxIterations = 5 };

        var result = loop.Run(target: 10.0, startLevelDbm: -20);

        Assert.False(result.Converged);
        Assert.Equal(5, result.Iterations);
        // The reported level is where the generator IS — playback records it as the drive that it used.
        Assert.Equal(world.Bench.LevelDbm, result.FinalLevelDbm, 6);
    }

    [Fact]
    public async Task Nobody_is_prompted_to_the_setup_until_RF_off_was_read_back()
    {
        var world = new TestWorld();
        world.Template.Positions = new List<string> { "front", "left" };
        var plan = world.BuildPlan();
        Assert.True(plan.IsRunnable, Errors(plan));
        var perPosition = plan.Points.Count / 2;

        var done = 0;
        bool? rfOnAtSecondPrompt = null;
        var prompts = 0;
        var gen = world.NewGenerator();
        var runner = new PlaybackRunner(gen, world.NewMeter(), world.Setup, new Watchdog(20), new PlaybackOptions
        {
            // The parser of the generator wedges when the first position stops, with RF on: it takes bytes and
            // acts on none of them.
            PointSink = _ => { if (++done == perPosition) world.Bench.GetInstrument("gen").Wedged = true; },
            PollGeneratorErrors = false,   // thus the first command that the wedged parser gets is the RF OFF at the boundary
            OperatorPrompt = _ =>
            {
                if (++prompts == 2) rfOnAtSecondPrompt = world.Bench.RfOn;
                return Task.CompletedTask;
            }
        });
        var session = await runner.RunAsync(plan, new TestSession());

        // The run wrote the RF OFF before the prompt, and the parser ignored it. The read-back found RF on
        // (after the bus ladder cleared the parser), sent RF OFF again and read 0. Only then did the run ask
        // the operator.
        Assert.Equal(2, prompts);
        Assert.False(rfOnAtSecondPrompt);
        Assert.Contains(session.Events, e => e.Type == "bus.retry");
        Assert.Equal("completed", session.Outcome);
    }

    [Fact]
    public async Task A_generator_that_will_not_switch_off_ends_the_run_with_no_prompt()
    {
        var world = new TestWorld();
        world.Template.Positions = new List<string> { "front", "left" };
        var plan = world.BuildPlan();
        var perPosition = plan.Points.Count / 2;

        var done = 0;
        var prompts = 0;
        var stuck = new StuckOn(world.NewGenerator());
        var runner = new PlaybackRunner(stuck, world.NewMeter(), world.Setup, new Watchdog(20), new PlaybackOptions
        {
            PointSink = _ => { if (++done == perPosition) stuck.Stuck = true; },
            OperatorPrompt = _ => { prompts++; return Task.CompletedTask; }
        });
        var session = await runner.RunAsync(plan, new TestSession());

        Assert.Equal(1, prompts);                                  // the run never offered the second position
        Assert.Equal("refused-by-safety", session.Outcome);
        Assert.Contains(session.Events, e => e.Type == "run.refused" && e.Detail.Contains("still reports RF ON"));
        Assert.Contains(session.Events, e => e.Type == RfSafety.StateUnknownEvent);   // and the exit path says: front panel
        Assert.Equal(perPosition, session.Points.Count);
    }

    /// <summary>A generator with an RF output that, after <see cref="Stuck"/> is set, reports ON whatever the generator gets.</summary>
    private sealed class StuckOn(ScpiGenerator inner) : IGenerator
    {
        public bool Stuck { get; set; }
        public void Connect() => inner.Connect();
        public string Identify() => inner.Identify();
        public void SetFrequencyHz(double hz) => inner.SetFrequencyHz(hz);
        public void SetLevelDbm(double dbm) => inner.SetLevelDbm(dbm);
        public void SetRf(bool on) { if (!Stuck) inner.SetRf(on); }
        public void ConfigureModulation(Modulation modulation) => inner.ConfigureModulation(modulation);
        public void SetModulation(bool on) => inner.SetModulation(on);
        public List<string> DrainErrors(int max = 10) => inner.DrainErrors(max);
        public bool? QueryRfOn() => Stuck ? true : inner.QueryRfOn();
        public void EmergencyRfOff() => inner.EmergencyRfOff();
        public void Dispose() => inner.Dispose();
    }

    [Fact]
    public void A_later_linearity_check_that_failed_overrules_an_earlier_pass()
    {
        // 3 V/m on the 18 V/m table with the generator level replayed: 15.6 dB below E_L, thus the linearity must be shown
        var world = new TestWorld();
        world.Template.TargetValue = 3.0;
        world.Template.Levelling = PlaybackLevelling.GeneratorLevel;

        var january = world.PassingLinearity(3, 40);
        january.Name = "January check";
        january.PerformedAt = DateTimeOffset.UtcNow.AddDays(-150);
        world.Linearity.Add(january);
        Assert.True(world.BuildPlan().IsRunnable, Errors(world.BuildPlan()));

        // June: the amplifier became soft, and the check shows it
        var june = world.PassingLinearity(3, 40);
        june.Name = "June check";
        june.PerformedAt = DateTimeOffset.UtcNow.AddDays(-2);
        var top = june.Frequencies[1].Steps[^1];
        june.Frequencies[1].Steps[^1] = top with { ForwardW = top.ForwardW / 2 };   // 3 dB of compression at the top
        Assert.False(june.Passed);
        world.Linearity.Add(june);

        var plan = world.BuildPlan();
        Assert.False(plan.IsRunnable);
        Assert.Contains(SweepPlanBuilder.LinearityGapMarker, Errors(plan));
        Assert.Contains("'January check' passed, but the later check 'June check'", Errors(plan));

        // a failed check from BEFORE the pass is history: the pass came after it
        june.PerformedAt = DateTimeOffset.UtcNow.AddDays(-200);
        Assert.True(world.BuildPlan().IsRunnable, Errors(world.BuildPlan()));
    }

    /// <summary>An EUT that fails each time the simulated field is more than its trip level.</summary>
    private sealed class FieldTrip(VirtualBench bench, double tripVm) : IMonitorChannel
    {
        public string Name => "eut";
        public MonitorPolicy Policy => MonitorPolicy.FailPoint;
        public void Start() { }
        public ChannelSample Sample() => bench.FieldVm > tripVm
            ? new ChannelSample(EutVerdict.Fail, "upset")
            : new ChannelSample(EutVerdict.Ok, "fine");
        public void Dispose() { }
    }

    private sealed class NeverStarted : IMonitorChannel
    {
        public string Name => "EUT camera";
        public MonitorPolicy Policy => MonitorPolicy.LogOnly;
        public void Start() => throw new InvalidOperationException("no ROI layout");
        public ChannelSample Sample() => throw new InvalidOperationException("never started");
        public void Dispose() { }
    }

    [Fact]
    public async Task A_monitor_that_is_not_watching_does_not_end_every_threshold_search_empty_handed()
    {
        var world = new TestWorld();
        world.Template.ThresholdSearchEnabled = true;
        world.Template.ThresholdStepDb = 1.0;
        world.Template.ThresholdFloorDb = 10.0;

        var session = await new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20), new PlaybackOptions
        {
            // The EUT fails above 8 V/m and a monitor watches it; the camera has no regions and watches nothing.
            Monitors = new IMonitorChannel[] { new FieldTrip(world.Bench, 8.0), new NeverStarted() }
        }).RunAsync(world.BuildPlan(), new TestSession());

        // The "not monitoring" of the camera is in the verdict of every point; the monitor that does monitor
        // finds the thresholds.
        Assert.Contains(session.Events, e => e.Type == "monitor.inconclusive" && e.Detail.Contains("NOT monitoring"));
        Assert.Equal(session.Points.Count, session.Thresholds.Count);
        Assert.DoesNotContain(session.Events, e => e.Type == "threshold.inconclusive");
    }

    [Fact]
    public async Task A_threshold_is_stated_in_the_bands_own_level()
    {
        // the template gives 10 V/m; this band runs at 8, and the EUT fails above 6.5 V/m
        var world = new TestWorld();
        world.Template.Segments[0].TargetValue = 8.0;
        world.Template.ThresholdSearchEnabled = true;
        world.Template.ThresholdStepDb = 1.0;
        world.Template.ThresholdFloorDb = 10.0;
        var plan = world.BuildPlan();
        Assert.True(plan.IsRunnable, Errors(plan));

        var session = await new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20),
            new PlaybackOptions { Monitors = new IMonitorChannel[] { new FieldTrip(world.Bench, 6.5) } }).RunAsync(plan, new TestSession());

        Assert.NotEmpty(session.Thresholds);
        foreach (var t in session.Thresholds)
        {
            // 8 V/m minus 2 dB is 6.35 V/m, immediately below the trip: that is the threshold — not 10 V/m minus 2 dB (7.94)
            Assert.Equal(2.0, t.SeverityDb, 1);
            Assert.InRange(t.EstimatedValue, 6.2, 6.5);
        }
    }
}
