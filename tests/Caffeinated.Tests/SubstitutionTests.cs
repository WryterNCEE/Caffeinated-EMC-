using System.Globalization;
using Caffeinated.Core;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// Roadmap S-1: the run levels the test on forward power to the value that the calibration recorded
/// (IEC 61000-4-3 8.3 "should", ISO 11452-2 8.3.1 "shall"). A replay of the generator level is a
/// recorded choice, or the fallback when the forward power of a cal table was computed.
/// </summary>
public class SubstitutionTests
{
    private static double PowOf(string command) => double.Parse(command[4..], CultureInfo.InvariantCulture);

    [Fact]
    public async Task A_chain_that_drifted_since_calibration_is_levelled_back_and_the_drive_used_is_recorded()
    {
        var world = new TestWorld();
        world.Bench.AmpGainDb += 1.5; // the amplifier runs 1.5 dB hotter than on cal day

        var session = await new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20))
            .RunAsync(world.BuildPlan(), new TestSession { Operator = "test" });

        Assert.Equal("completed", session.Outcome);
        Assert.All(session.Points, p =>
        {
            Assert.Equal(PointVerdict.Pass, p.Verdict);
            Assert.InRange(10 * Math.Log10(p.MeasuredForwardW / world.TargetForwardW), -0.2, 0.2);  // the calibrated power
            Assert.InRange(p.SetLevelDbm - world.GenLevelDbm, -1.7, -1.3);                            // 1.5 dB less drive
        });
        Assert.Contains(session.Events, e => e.Type == "run.levelling" && e.Detail.Contains("substitution"));
        Assert.Contains(session.Events, e => e.Type == "level.adjusted");
    }

    [Fact]
    public async Task Replaying_the_generator_level_is_a_choice_the_record_shows_and_the_drift_shows_as_degraded()
    {
        var world = new TestWorld();
        world.Bench.AmpGainDb += 1.5;
        world.Template.Levelling = PlaybackLevelling.GeneratorLevel;
        var plan = world.BuildPlan();
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("REPLAYS"));

        var session = await new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20))
            .RunAsync(plan, new TestSession { Operator = "test" });

        Assert.All(session.Points, p => Assert.Equal(PointVerdict.Degraded, p.Verdict));
        Assert.All(session.Points, p => Assert.Equal(world.GenLevelDbm, p.SetLevelDbm, 6));
        Assert.Contains(session.Events, e => e.Type == "run.levelling" && e.Detail.Contains("replayed"));
    }

    [Fact]
    public async Task A_chain_that_lost_more_than_the_trip_margin_is_not_chased_the_drive_stops_at_the_margin()
    {
        var world = new TestWorld();
        world.Bench.AmpGainDb -= 4.5; // weaker than the 3 dB by which the run is permitted to increase the drive, not sufficiently weak to halt (6 dB)

        var session = await new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20))
            .RunAsync(world.BuildPlan(), new TestSession { Operator = "test" });

        Assert.Equal("completed", session.Outcome);
        Assert.All(session.Points, p => Assert.Equal(PointVerdict.Degraded, p.Verdict)); // 1.5 dB short
        Assert.Contains(session.Events, e => e.Type == "level.unreached");
        var pows = world.Bench.GetInstrument("gen").CommandLog.Where(c => c.StartsWith("POW ")).Select(PowOf);
        Assert.All(pows, dbm => Assert.True(dbm <= world.GenLevelDbm + 3.0 + 1e-9, $"drive {dbm} dBm above calibrated + 3 dB"));
    }

    [Fact]
    public void A_cal_table_with_a_computed_forward_column_falls_back_to_replay_and_says_why()
    {
        var world = new TestWorld();
        world.Cal.ForwardPowerIsNominal = true;
        var plan = world.BuildPlan();
        Assert.All(plan.Points, p => Assert.Null(p.LevelToForwardW));
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("COMPUTED forward-power column"));

        world = new TestWorld();
        Assert.All(world.BuildPlan().Points, p => Assert.Equal(world.TargetForwardW, p.LevelToForwardW!.Value, 6));
    }

    [Fact]
    public async Task Levelling_scales_with_the_test_level()
    {
        var world = new TestWorld();
        world.Template.TargetValue = 3.0; // a 3 V/m test on the 10 V/m cal: 9 % of the recorded power
        world.Bench.AmpGainDb += 1.0;
        var plan = world.BuildPlan();
        Assert.All(plan.Points, p => Assert.Equal(world.TargetForwardW * 0.09, p.LevelToForwardW!.Value, 6));

        var session = await new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20))
            .RunAsync(plan, new TestSession { Operator = "test" });
        Assert.All(session.Points, p => Assert.InRange(10 * Math.Log10(p.MeasuredForwardW / (world.TargetForwardW * 0.09)), -0.2, 0.2));
    }
}
