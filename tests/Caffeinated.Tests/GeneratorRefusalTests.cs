using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// A generator that refuses a setting stops the run before the run keys RF on that setting. (A refusal is a negative
/// SCPI code after FREQ / POW / the modulation arm.) The point would radiate the setting that the generator holds,
/// whatever that setting is. The notes of the generator (a positive code) stay evidence and the run continues, as before.
/// </summary>
public class GeneratorRefusalTests
{
    private sealed class SyncProgress<T> : IProgress<T>
    {
        private readonly Action<T> _action;
        public SyncProgress(Action<T> action) => _action = action;
        public void Report(T value) => _action(value);
    }

    [Fact]
    public async Task A_refused_setting_records_the_point_inconclusive_with_rf_never_keyed_and_halts_the_run()
    {
        var world = new TestWorld();
        var plan = world.BuildPlan();
        // The range of the generator stops below the calibrated drive: the generator refuses every POW on the wire (-222).
        world.Bench.GeneratorMaxDbm = world.GenLevelDbm - 3;
        var runner = new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(maxReflectedW: 20));

        var session = await runner.RunAsync(plan, new TestSession());

        Assert.Equal("halted-generator-refused", session.Outcome);
        Assert.False(world.Bench.RfOn);
        var refused = Assert.Single(session.Points);                 // the first point, and nothing after it
        Assert.Equal(PointVerdict.Inconclusive, refused.Verdict);
        Assert.Equal(0, refused.MeasuredForwardW);
        Assert.DoesNotContain("OUTP ON", world.Bench.GetInstrument("gen").CommandLog);   // the run never keyed RF
        Assert.Contains(session.Events, e => e.Type == "gen.rejected" && e.Detail.Contains("Data out of range") && e.Detail.Contains("RF was not keyed"));
        Assert.Contains(session.Events, e => e.Type == "run.halted");
        Assert.DoesNotContain(session.Events, e => e.Type == "gen.error" && e.Detail.Contains("Data out of range")); // a refusal, not a note
    }

    [Fact]
    public async Task A_refusal_during_the_dwell_cuts_rf_and_halts_after_the_point()
    {
        var world = new TestWorld();
        var plan = world.BuildPlan();
        var runner = new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(maxReflectedW: 20),
            new PlaybackOptions
            {
                // The error arrives in the queue after the record of point 1 and before the poll after its dwell.
                Progress = new SyncProgress<PlaybackProgress>(p => { if (p.Index == 2) world.Bench.InjectError("gen", "-222,\"Data out of range;AM:DEPT\""); })
            });
        var session = await runner.RunAsync(plan, new TestSession());

        Assert.Equal("halted-generator-refused", session.Outcome);
        Assert.False(world.Bench.RfOn);
        Assert.Equal(2, session.Points.Count);
        Assert.Contains(session.Events, e => e.Type == "gen.rejected" && e.Detail.Contains("during the dwell"));
    }

    [Fact]
    public async Task The_instruments_own_note_is_still_evidence_and_the_run_goes_on()
    {
        var world = new TestWorld();
        var plan = world.BuildPlan();
        var runner = new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(maxReflectedW: 20),
            new PlaybackOptions
            {
                Progress = new SyncProgress<PlaybackProgress>(p => { if (p.Index == 1) world.Bench.InjectError("gen", "110,\"Output unleveled; OPU3\""); })
            });
        var session = await runner.RunAsync(plan, new TestSession());
        Assert.Equal("completed", session.Outcome);
        Assert.Contains(session.Events, e => e.Type == "gen.error" && e.Detail.Contains("Output unleveled"));
        Assert.DoesNotContain(session.Events, e => e.Type == "gen.rejected");
    }

    [Fact]
    public async Task A_calibration_halts_at_a_refused_setting_with_the_points_before_it_valid()
    {
        var world = new TestWorld();
        var freqs = FrequencyList.LogSteps("cal", 80e6, 100e6, 5);
        // The band of the generator stops between the second and third point: the generator refuses that FREQ on the wire.
        world.Bench.GeneratorMaxHz = 86e6;
        var runner = new CalibrationRunner(world.NewGenerator(), world.NewMeter(), world.NewProbe(), world.Setup, maxDriveDbm: 15);
        var cal = await runner.RunAsync(freqs, targetFieldVm: TestWorld.CalLevelVm, calName: "CaffeinatedEMC-CAL", probeSerial: "000003");

        Assert.False(cal.Complete);
        Assert.True(cal.Halted);
        Assert.Contains("refused a setting", cal.HaltReason);
        Assert.Equal(2, cal.Table.Points.Count);   // the two points before it are valid; no invented point comes after
        Assert.False(world.Bench.RfOn);
        Assert.Contains(cal.Issues, i => i.StartsWith("HALTED") && i.Contains("RF was not keyed"));
    }

    [Fact]
    public void A_refused_modulation_arm_is_an_error_not_a_band_run_CW()
    {
        var world = new TestWorld();
        using var gen = world.NewGenerator();
        gen.Connect();
        world.Bench.InjectError("gen", "-222,\"Data out of range;AM:DEPT\"");
        var ex = Assert.Throws<ScpiException>(() => gen.ConfigureModulation(new Modulation { Kind = "AM", DepthPercent = 80, RateHz = 1000 }));
        Assert.Contains("refused the modulation", ex.Message);
        Assert.Contains("Data out of range", ex.Message);
        // With a clean queue, the modulation arms and there is no message.
        gen.ConfigureModulation(new Modulation { Kind = "AM", DepthPercent = 80, RateHz = 1000 });
    }

    [Fact]
    public void Rejections_are_the_negative_codes()
    {
        Assert.True(ScpiGenerator.IsRejection("-222,\"Data out of range;POW\""));
        Assert.True(ScpiGenerator.IsRejection(" -241,\"Hardware missing\""));
        Assert.False(ScpiGenerator.IsRejection("110,\"Output unleveled; OPU3\""));
        Assert.False(ScpiGenerator.IsRejection("+0,\"No error\""));
    }
}
