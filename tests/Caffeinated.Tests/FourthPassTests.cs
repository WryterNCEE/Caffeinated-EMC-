using System.Globalization;
using Caffeinated.Core;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// The fourth desk pass (2026-10-28) was a review of the window pass of 10-27. The "EUT failed" mark of the operator
/// fails its own point at test level and starts no threshold search. (The search uses the monitors as its judge, and
/// the monitors saw no failure.) If the operator pushes the mark after the run judged its point, the run records a
/// note, and the record of that point stays.
/// </summary>
public class FourthPassTests
{
    private sealed class Sync<T>(Action<T> action) : IProgress<T> { public void Report(T value) => action(value); }

    private static TestWorld WorldWithSearch()
    {
        var world = new TestWorld();
        world.Template.ThresholdSearchEnabled = true;
        world.Template.ThresholdStepDb = 1.0;
        world.Template.ThresholdFloorDb = 10.0;
        return world;
    }

    [Fact]
    public async Task An_operator_EUT_failed_mark_fails_its_point_without_a_threshold_search()
    {
        var world = WorldWithSearch();
        PlaybackRunner runner = null!;
        runner = new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20), new PlaybackOptions
        {
            // The operator pushes the mark during the dwell of the second point: the EUT clearly shows a disturbance.
            Where = new Sync<PlaybackWhere>(w => { if (w.Index == 2 && w.Stage == PlaybackStage.Dwelling) runner.MarkFail("display froze"); })
        });

        var session = await runner.RunAsync(world.BuildPlan(), new TestSession());

        Assert.Equal("completed", session.Outcome);
        Assert.Equal(PointVerdict.Fail, session.Points[1].Verdict);
        Assert.Equal(EutVerdict.Fail, session.Points[1].Eut);
        Assert.All(session.Points.Where((_, i) => i != 1), p => Assert.Equal(PointVerdict.Pass, p.Verdict));
        // There was no search: nobody judged the EUT again step by step, thus no "threshold" is in the record.
        Assert.Empty(session.Thresholds);
        Assert.DoesNotContain(session.Events, e => e.Type == "threshold.search" || e.Type == "threshold.found");
        Assert.Contains(session.Events, e => e.Type == "threshold.skipped" && e.Detail.Contains("operator's word"));
        Assert.Contains(session.Events, e => e.Type == "eut.fail.operator" && e.Detail.Contains("display froze"));
        // The log tells whose failure it was: it was not the failure of a monitor.
        var fail = Assert.Single(session.Events, e => e.Type == "point.fail");
        Assert.Contains("operator's mark", fail.Detail);
        Assert.DoesNotContain("monitor", fail.Detail);
    }

    [Fact]
    public async Task A_mark_pressed_after_its_point_was_judged_is_noted_and_fails_nothing()
    {
        var world = WorldWithSearch();
        PlaybackRunner runner = null!;
        runner = new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20), new PlaybackOptions
        {
            // The Progress report comes after the point is in the record. The mark has the stamp of point 2 but
            // arrives while the run does point 3. It must not fail point 3, and it must not change the record of point 2.
            Progress = new Sync<PlaybackProgress>(p => { if (p.Index == 2) runner.MarkFail("late"); })
        });

        var session = await runner.RunAsync(world.BuildPlan(), new TestSession());

        Assert.All(session.Points, p => Assert.Equal(PointVerdict.Pass, p.Verdict));
        Assert.Empty(session.Thresholds);
        var late = Assert.Single(session.Events, e => e.Type == "eut.fail.operator");
        Assert.Contains("after that point was judged; its record stands", late.Detail);
        Assert.Contains($"at {(session.Points[1].FrequencyHz / 1e6).ToString("F3", CultureInfo.InvariantCulture)} MHz", late.Detail);
    }

    [Fact]
    public async Task A_mark_pressed_before_the_first_point_says_so()
    {
        var world = new TestWorld();
        var runner = new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20));
        runner.MarkFail("pressed early");

        var session = await runner.RunAsync(world.BuildPlan(), new TestSession());

        Assert.All(session.Points, p => Assert.Equal(PointVerdict.Pass, p.Verdict));
        var early = Assert.Single(session.Events, e => e.Type == "eut.fail.operator");
        Assert.Contains("before the first point", early.Detail);
    }
}
