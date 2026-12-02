using Caffeinated.Core;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// The run compares the measured CW forward power with the AM-peak rating a moment before it sets modulation to on.
/// The plan judged the expected power. The live run judges the power that the chain supplies.
/// </summary>
public class AmPeakLiveTests
{
    [Fact]
    public async Task A_chain_delivering_more_than_its_calibration_said_trips_before_modulation()
    {
        // 80 % AM at ~123 W CW has a peak of 400 W: the plan accepts a 450 W amplifier. The chain then supplies +1 dB
        // (155 W CW → 503 W peak). That is in the over-expectation margin but, with modulation, it is more than the rating
        var world = new TestWorld(ampMaxForwardW: 450);
        world.Template.Levelling = PlaybackLevelling.GeneratorLevel;   // play back the recorded drive with no change: no levelling removes the excess
        var plan = world.BuildPlan();
        Assert.DoesNotContain(plan.Issues, i => i.Severity == IssueSeverity.Error);
        world.Bench.AmpGainDb += 1.0;

        var session = await new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup,
            SetupContext.Resolve(world.Setup, world.Profiles, null).NewWatchdog()).RunAsync(plan, new TestSession());

        Assert.Equal("halted-by-watchdog", session.Outcome);
        Assert.False(world.Bench.RfOn);
        var trip = Assert.Single(session.Events, e => e.Type == "watchdog.RfOff");
        Assert.Contains("Modulation peak", trip.Detail);
        Assert.Contains("exceeds the amplifier rating", trip.Detail);
        Assert.All(session.Points, p => Assert.Equal(PointVerdict.Inconclusive, p.Verdict));
        Assert.False(world.Bench.AmOn);   // the run never set modulation to on
    }

    [Fact]
    public async Task The_same_chain_at_its_calibrated_power_runs()
    {
        var world = new TestWorld(ampMaxForwardW: 450);
        world.Template.Levelling = PlaybackLevelling.GeneratorLevel;
        var plan = world.BuildPlan();
        var session = await new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup,
            SetupContext.Resolve(world.Setup, world.Profiles, null).NewWatchdog()).RunAsync(plan, new TestSession());
        Assert.Equal("completed", session.Outcome);
    }

    [Fact]
    public void The_watchdog_judges_the_peak_from_the_cw_reading()
    {
        var w = new Watchdog(maxReflectedW: 20);
        w.SetLimits(20, 450);
        w.FeedModulatedPeak(123, 3.24);     // 398 W: fine
        Assert.True(w.State < TripLevel.RfOff);
        w.FeedModulatedPeak(155, 3.24);     // 502 W: trips
        Assert.Equal(TripLevel.RfOff, w.State);
        Assert.Contains("× 3.24", w.TripReason);

        var cw = new Watchdog(maxReflectedW: 20);
        cw.SetLimits(20, 450);
        cw.FeedModulatedPeak(440, 1.0);     // CW or peak-conserving AM: there is no peak above the carrier, thus there is nothing to judge here
        Assert.True(cw.State < TripLevel.RfOff);
    }
}
