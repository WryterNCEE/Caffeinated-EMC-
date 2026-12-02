using System.IO;
using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// The fifth desk pass (2026-11-02, docs/fifth-pass-2026-11-02.md): seven reviews against the scope of the lab and the
/// standards on the QMS share. These tests pin on the virtual bench what the reviews found and what was changed.
/// </summary>
public sealed class FifthPassTests
{
    // ---- the method a product standard runs (IEC 61000-4-3 8.3 / 8.4 bind IEC 60601-1-2, CISPR 35, IEC 61326 templates too) ----

    [Fact]
    public void A_product_standard_on_the_scope_inherits_the_61000_4_3_method()
    {
        Assert.Equal(StandardFamily.None, StandardRules.FamilyOf("IEC 60601-1-2 (IEC 61000-4-3 method)"));
        Assert.Equal(StandardFamily.Iec61000_4_3, StandardRules.MethodFamilyOf("IEC 60601-1-2 (IEC 61000-4-3 method)"));
        Assert.Equal(StandardFamily.Iec61000_4_3, StandardRules.MethodFamilyOf("EN 55035:2017 Table 1"));
        Assert.Equal(StandardFamily.Iec61000_4_3, StandardRules.MethodFamilyOf("IEC 61326-1 Table 2"));
        Assert.Equal(StandardFamily.Iec61000_4_3, StandardRules.MethodFamilyOf("IEC 61000-4-3")); // the basic standard itself
        Assert.Equal(StandardFamily.Iso11452, StandardRules.MethodFamilyOf("ISO 11452-2"));
        Assert.Equal(StandardFamily.None, StandardRules.MethodFamilyOf("Caffeinated EMC simulation (not a standard test)"));
        Assert.Equal(StandardFamily.None, StandardRules.MethodFamilyOf("IEC 60945 10.4")); // its own 400 Hz signal: not inherited
        Assert.True(StandardRules.IsProductStandard("CISPR 35"));
        Assert.False(StandardRules.IsProductStandard("IEC 61000-4-3"));
        Assert.True(StandardRules.IsCispr35("EN 55035"));
        Assert.False(StandardRules.IsCispr35("CISPR 24"));
    }

    [Fact]
    public void The_test_signal_of_the_IEC_family_is_80_percent_AM_at_1_kHz_within_Table_2()
    {
        var iec = new Modulation { Enabled = true, DepthPercent = 80, RateHz = 1000 };
        Assert.Empty(StandardRules.AmProblems(StandardFamily.Iec61000_4_3, iec));
        Assert.Empty(StandardRules.AmProblems(StandardFamily.Iec61000_4_3, new Modulation { Enabled = true, DepthPercent = 72, RateHz = 1100 })); // the edge of the tolerance
        var wrong = new Modulation { Enabled = true, DepthPercent = 50, RateHz = 400 };
        var problems = StandardRules.AmProblems(StandardFamily.Iec61000_4_3, wrong);
        Assert.Equal(2, problems.Count);
        Assert.Contains(problems, p => p.Contains("AM depth") && p.Contains("Table 2"));
        Assert.Contains(problems, p => p.Contains("AM rate"));
        Assert.Empty(StandardRules.AmProblems(StandardFamily.None, wrong)); // a lab procedure decides this itself
        Assert.Empty(StandardRules.AmProblems(StandardFamily.Iec61000_4_3, new Modulation { Enabled = false }));
    }

    [Fact]
    public void The_plan_holds_a_60601_template_to_the_dwell_floor_and_the_test_signal_and_warns_CISPR_35_about_its_4_percent_step()
    {
        var world = new TestWorld();
        world.Template.Standard = "IEC 60601-1-2:2014 Table 4 (IEC 61000-4-3 method)";
        world.Template.DwellSeconds = 0.2;
        var plan = world.BuildPlan();
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("shorter than the 0.5 s that IEC 61000-4-3 8.3") && i.Message.Contains("product standard"));
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("larger than IEC 61000-4-3 8.4"));

        world.Template.DwellSeconds = 1;
        world.Template.Segments[0].StepPercent = 1;
        world.Template.Modulation = new Modulation { Enabled = true, DepthPercent = 50, RateHz = 1000 };
        plan = world.BuildPlan();
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("AM depth 50 %"));
        Assert.DoesNotContain(plan.Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("shorter than"));

        // CISPR 35 names its own alternative (4.2.2.1: 4 % at twice the level): a warning that the record keeps, not a refusal
        world.Template.Standard = "EN 55035:2017 Table 1";
        world.Template.Segments[0].StepPercent = 4;
        world.Template.Modulation = new Modulation { Enabled = true, DepthPercent = 80, RateHz = 1000 };
        plan = world.BuildPlan();
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("4.2.2.1"));
        Assert.DoesNotContain(plan.Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("larger than"));

        // a lab procedure: none of it
        world.Template.Standard = "Caffeinated EMC simulation (not a standard test)";
        world.Template.DwellSeconds = 0.01;
        world.Template.Segments[0].StepPercent = 5;
        Assert.DoesNotContain(world.BuildPlan().Issues, i => i.Message.Contains("8.3") || i.Message.Contains("8.4") || i.Message.Contains("Table 2"));
    }

    // ---- a non-uniform frequency is refused, not used (IEC 61000-4-3 6.3.1) ----

    private static CalTable Position(string name, double[] freqsHz, Func<int, double> forwardW) => new()
    {
        Name = name, SetupHash = "h1", CalLevel = 10, ProbeSerial = "935",
        Points = freqsHz.Select((f, i) => new CalPoint(f, Rf.WToDbm(forwardW(i)) - 56.0, forwardW(i), 5.0)).ToList()
    };

    [Fact]
    public void The_combined_table_names_the_frequencies_where_the_uniformity_was_not_met()
    {
        var grid = new[] { 80e6, 100e6, 150e6, 200e6 };
        // at 100 MHz four times the power is necessary for six of sixteen positions: ten inside the 6 dB window is less than twelve
        var positions = Enumerable.Range(0, 16).Select(p => Position($"P{p + 1:00}", grid, i => i == 1 && p < 6 ? 40.0 : 10.0)).ToList();

        var result = UniformFieldCombiner.Combine(positions, 10, "ufa", UniformityRule.Iec61000_4_3(16));

        Assert.False(result.Rows.Single(r => r.FrequencyHz == 100e6).IsUniform);
        Assert.Equal(new[] { 100e6 }, result.Table.NonUniformHz);
        Assert.Equal(4, result.Table.Points.Count); // the point is kept so that the picture is complete; the plan refuses it
        Assert.Equal(new[] { 100e6 }, result.Table.NonUniformIn(90e6, 110e6));
        Assert.Empty(result.Table.NonUniformIn(120e6, 200e6));
    }

    [Fact]
    public void The_plan_refuses_a_band_that_crosses_a_non_uniform_frequency()
    {
        var world = new TestWorld();
        Assert.True(world.BuildPlan().IsRunnable);
        world.Cal.NonUniformHz.Add(90e6);

        var plan = world.BuildPlan();

        Assert.False(plan.IsRunnable);
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("did NOT meet the uniformity criterion") && i.Message.Contains("90 MHz") && i.Message.Contains("6.3.1"));

        world.Cal.NonUniformHz.Clear();
        world.Cal.NonUniformHz.Add(150e6); // outside the 80-100 MHz band: not a problem of this run
        Assert.True(world.BuildPlan().IsRunnable);
    }

    // ---- recovery of a run that finished but whose close did not ----

    [Fact]
    public void A_journal_that_ends_in_run_end_recovers_with_the_runs_own_outcome_and_no_doubled_snapshot()
    {
        var root = Path.Combine(Path.GetTempPath(), "caffeinated-fifth-journal-" + Guid.NewGuid().ToString("N"));
        try
        {
            var session = new TestSession { Operator = "t", Outcome = "running" };
            using (var journal = new SessionJournal(root, session))
            {
                journal.OnHeader(session);
                journal.OnEvent(new SessionEvent(DateTimeOffset.UtcNow, "run.end", "outcome: completed, points recorded: 0"));
            } // no Complete(): the close failed after this
            // …half-way through its snapshot
            var partial = Path.Combine(root, session.Id, "snapshot");
            Directory.CreateDirectory(partial);
            File.WriteAllText(Path.Combine(partial, "setup-x.json"), "{}");

            var recovered = SessionJournal.RecoverAll(root).Recovered.Single();

            var back = JsonStore.Load<TestSession>(Path.Combine(recovered, "session.json"));
            Assert.Equal("completed", back.Outcome);
            Assert.Contains(back.Events, e => e.Type == "session.recovered-close" && e.Detail.Contains("its close did not"));
            Assert.DoesNotContain(back.Events, e => e.Type == "session.recovered");
            Assert.False(Directory.Exists(partial) && Directory.GetFiles(partial).Any(f => f.EndsWith("-2.json"))); // nothing doubled
            Assert.True(File.Exists(Path.Combine(recovered, SessionIntegrity.ManifestName)));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void A_journal_without_run_end_still_recovers_as_not_finished_cleanly()
    {
        var root = Path.Combine(Path.GetTempPath(), "caffeinated-fifth-journal2-" + Guid.NewGuid().ToString("N"));
        try
        {
            var session = new TestSession { Operator = "t", Outcome = "running" };
            using (var journal = new SessionJournal(root, session)) { journal.OnHeader(session); }
            var recovered = SessionJournal.RecoverAll(root).Recovered.Single();
            var back = JsonStore.Load<TestSession>(Path.Combine(recovered, "session.json"));
            Assert.StartsWith("recovered from write-ahead journal", back.Outcome);
            Assert.Contains(back.Events, e => e.Type == "session.recovered" && e.Detail.Contains("check the RF state"));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    // ---- the watchdog watches the dwell ----

    // The dwell runs on a clock the test moves (PlaybackOptions.Time), so "second 2 of a 4 s dwell" is the dwell's own
    // second 2 however loaded the PC is: the run can reach the dwell's end only if the test moves the clock there, and
    // it never does. The wall clock only guards against a hang.
    [Fact]
    public async Task A_fault_in_the_middle_of_a_long_dwell_trips_before_the_dwell_ends()
    {
        var world = new TestWorld(); // 80 % AM: the watched dwell is a modulated one
        world.Template.DwellSeconds = 4;
        var clock = new ManualTime();
        var where = new LastStage();
        var watchdog = new Watchdog(20);
        PlaybackStage? stageAtTrip = null;
        watchdog.Tripped += (level, _) => { if (level >= TripLevel.RfOff) stageAtTrip ??= where.Stage; };
        var runner = new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, watchdog,
                                        new PlaybackOptions { Time = clock, Where = where });
        var run = runner.RunAsync(world.BuildPlan(), new TestSession { Operator = "test" });

        await clock.WhenWaiting().WaitAsync(HangGuard);   // the first point's dwell has begun, RF on and modulated
        clock.Advance(TimeSpan.FromSeconds(1));           // second 1: a sample, the amplifier well
        await clock.WhenWaiting().WaitAsync(HangGuard);   // …taken, and the dwell waits out its second second
        Assert.Null(stageAtTrip);
        world.Bench.AmpGainDb = 0;                        // the amplifier dies (or a cable comes off) a second into the dwell
        clock.Advance(TimeSpan.FromSeconds(1));           // second 2: the next sample

        var ended = await Task.WhenAny(run, Task.Delay(HangGuard));
        Assert.True(ended == run, $"the run was still waiting {clock.Elapsed.TotalSeconds:F0} s into the 4 s dwell after the fault — the watchdog only looks at the end of the dwell");
        var session = await run;

        Assert.Equal(PlaybackStage.Dwelling, stageAtTrip);       // a sample inside the dwell tripped, not the read that closes it
        Assert.Equal(TimeSpan.FromSeconds(2), clock.Elapsed);    // 2 s into the 4 s dwell: the dwell's end never came
        Assert.Equal("halted-by-watchdog", session.Outcome);
        var gen = world.Bench.GetInstrument("gen").CommandLog;
        Assert.Equal("OUTP OFF", gen[gen.IndexOf("AM:STAT ON") + 1]); // the next thing the generator heard after the dwell began
        Assert.Contains(session.Events, e => e.Type == "rf.off" && e.Detail.Contains("watchdog trip"));
        Assert.False(world.Bench.RfOn);
    }

    /// <summary>Only for a run that never ends: nothing in the dwell test is timed by the wall clock.</summary>
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(30);

    /// <summary>The stage the run last reported, as it reports it (on the runner's own flow, not posted).</summary>
    private sealed class LastStage : IProgress<PlaybackWhere>
    {
        public PlaybackStage? Stage { get; private set; }
        public void Report(PlaybackWhere value) => Stage = value.Stage;
    }

    // ---- records say the conditions and the rehearsal ----

    [Fact]
    public void A_radiated_rehearsal_on_the_simulated_bench_says_so_on_its_report()
    {
        var real = SessionReport.Html(new TestSession { Id = "S-REAL", Outcome = "completed" }, new SessionSnapshot());
        var rehearsal = SessionReport.Html(new TestSession { Id = "S-SIM", Outcome = "completed", Simulated = true }, new SessionSnapshot());
        Assert.DoesNotContain("REHEARSAL", real);
        Assert.Contains("REHEARSAL on the simulated bench", rehearsal);
    }
}
