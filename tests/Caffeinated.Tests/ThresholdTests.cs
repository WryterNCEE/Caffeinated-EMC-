using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

public class ThresholdTests
{
    /// <summary>An EUT that fails each time the simulated field is more than its trip level.</summary>
    private sealed class FieldTripChannel : IMonitorChannel
    {
        private readonly VirtualBench _bench;
        private readonly double _tripVm;
        public string Name => "eut";
        public MonitorPolicy Policy => MonitorPolicy.FailPoint;

        public FieldTripChannel(VirtualBench bench, double tripVm)
        {
            _bench = bench;
            _tripVm = tripVm;
        }

        public void Start() { }
        public ChannelSample Sample() => _bench.FieldVm > _tripVm
            ? new ChannelSample(EutVerdict.Fail, $"upset at {_bench.FieldVm:F2} V/m")
            : new ChannelSample(EutVerdict.Ok, $"fine at {_bench.FieldVm:F2} V/m");
        public void Dispose() { }
    }

    private static async Task<TestSession> Run(TestWorld world)
    {
        var runner = new PlaybackRunner(
            world.NewGenerator(), world.NewMeter(), world.Setup,
            new Watchdog(maxReflectedW: 20),
            new PlaybackOptions { Monitors = new[] { (IMonitorChannel)new FieldTripChannel(world.Bench, 8.0) } });
        return await runner.RunAsync(world.BuildPlan(), new TestSession());
    }

    [Fact]
    public async Task Search_finds_the_susceptibility_threshold_at_every_failing_point()
    {
        var world = new TestWorld();
        world.Template.ThresholdSearchEnabled = true;
        world.Template.ThresholdStepDb = 1.0;
        world.Template.ThresholdFloorDb = 10.0;

        var session = await Run(world);

        // 10 V/m target, the EUT trips at more than 8 V/m → every point fails, and the run searches every point
        Assert.All(session.Points, p => Assert.Equal(PointVerdict.Fail, p.Verdict));
        Assert.Equal(session.Points.Count, session.Thresholds.Count);

        foreach (var t in session.Thresholds)
        {
            // the field behaves as an amplitude: −2 dB ⇒ 10 × 10^(−2/20) ≈ 7.94 V/m — a small amount less than the trip level
            Assert.Equal(2.0, t.SeverityDb, 1);
            Assert.InRange(t.EstimatedValue, 7.8, 8.05);
        }

        Assert.Contains(session.Events, e => e.Type == "threshold.search");
        Assert.Contains(session.Events, e => e.Type == "threshold.found");
        Assert.Equal("completed", session.Outcome);
        Assert.False(world.Bench.RfOn);
    }

    [Fact]
    public async Task Threshold_below_the_floor_is_reported_as_floor_not_invented()
    {
        var world = new TestWorld();
        world.Template.ThresholdSearchEnabled = true;
        world.Template.ThresholdStepDb = 1.0;
        world.Template.ThresholdFloorDb = 1.0; // one step of headroom: −2 dB is necessary for the EUT, the floor is −1

        var session = await Run(world);

        Assert.Equal(session.Points.Count, session.Thresholds.Count);
        Assert.All(session.Thresholds, t => Assert.Equal(1.0, t.SeverityDb, 6));
        Assert.Contains(session.Events, e => e.Type == "threshold.floor");
        Assert.DoesNotContain(session.Events, e => e.Type == "threshold.found");
    }

    [Fact]
    public async Task Search_disabled_records_failures_but_no_thresholds()
    {
        var world = new TestWorld(); // the default of ThresholdSearchEnabled is false
        var session = await Run(world);

        Assert.All(session.Points, p => Assert.Equal(PointVerdict.Fail, p.Verdict));
        Assert.Empty(session.Thresholds);
        Assert.DoesNotContain(session.Events, e => e.Type == "threshold.search");
    }

    /// <summary>Fails at the test level. Below that level the camera "glitches", and the monitor cannot tell now.</summary>
    private sealed class GoesBlindBelowChannel(VirtualBench bench, double blindBelowVm) : IMonitorChannel
    {
        public string Name => "camera";
        public MonitorPolicy Policy => MonitorPolicy.FailPoint;
        public void Start() { }
        public ChannelSample Sample() => bench.FieldVm >= blindBelowVm
            ? new ChannelSample(EutVerdict.Fail, "display frozen")
            : new ChannelSample(EutVerdict.Inconclusive, "no frames this dwell");
        public void Dispose() { }
    }

    [Fact]
    public async Task A_search_whose_monitor_goes_inconclusive_records_no_threshold_not_the_floor()
    {
        var world = new TestWorld();
        world.Template.ThresholdSearchEnabled = true;
        world.Template.ThresholdStepDb = 1.0;
        world.Template.ThresholdFloorDb = 6.0;
        var runner = new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(maxReflectedW: 20),
            new PlaybackOptions { Monitors = new[] { (IMonitorChannel)new GoesBlindBelowChannel(world.Bench, 9.5) } });

        var session = await runner.RunAsync(world.BuildPlan(), new TestSession());

        Assert.All(session.Points, p => Assert.Equal(PointVerdict.Fail, p.Verdict));
        Assert.Contains(session.Events, e => e.Type == "threshold.inconclusive");
        // before the correction, every point also got "still failing at the -6 dB floor" and a threshold there
        Assert.DoesNotContain(session.Events, e => e.Type == "threshold.floor");
        Assert.Empty(session.Thresholds);
        Assert.False(world.Bench.RfOn);
    }
}
