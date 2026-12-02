using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Sunol;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// The positioner of the run gives each mover its speed: the speed of the template for that axis, or if there is
/// none, the speed of the station. A speed that is set nowhere does not change the controller (the lab's list of
/// 2026-10-23, item 14).
/// </summary>
public class Sc99vRunSpeedTests
{
    /// <summary>A twin with a clock that moves forward only while a move waits, and the timings of the run on it.</summary>
    private static (VirtualBench Bench, PositionerTiming Mast, PositionerTiming Turntable) Stepped()
    {
        var bench = new VirtualBench();
        var t = 0.0;
        bench.Sc99v.Clock = () => t;
        PositionerTiming Timing(Sc99vAxis axis) => PositionerTiming.For(axis) with { Sleep = d => t += d.TotalSeconds };
        return (bench, Timing(Sc99vAxis.Tower), Timing(Sc99vAxis.Turntable));
    }

    private static EmissionsTemplate Template(int? mastSpeed = null, int? turntableSpeed = null) => new()
    {
        Positioner = new EmissionsPositionerLimits { TurntableMinDeg = 0, TurntableMaxDeg = 359, MastSpeed = mastSpeed, TurntableSpeed = turntableSpeed },
    };

    private static Sc99vRunPositioner Open(VirtualBench bench, PositionerTiming mast, PositionerTiming turntable, EmissionsTemplate template, int? mastSpeed = null, int? turntableSpeed = null) =>
        Sc99vRunPositioner.Open(template, (VirtualSc99v.TowerUris[0], "3 m"), (VirtualSc99v.TurntableUri, "turntable"), bench, mast, turntable, mastSpeed, turntableSpeed);

    /// <summary>The SP writes before the first GOTO (the bare SP read-back is not one).</summary>
    private static string[] SpeedsBeforeGoto(IEnumerable<string> log) =>
        log.TakeWhile(c => !c.StartsWith("GOTO", StringComparison.Ordinal)).Where(c => c.StartsWith("SP ", StringComparison.Ordinal)).ToArray();

    [Fact]
    public void The_stations_speed_goes_to_each_mover_the_templates_own_wins_and_none_leaves_the_controller_as_it_is()
    {
        // the speeds of the station: mast 2, turntable 1
        var (bench, mt, tt) = Stepped();
        using (var p = Open(bench, mt, tt, Template(), mastSpeed: 2, turntableSpeed: 1))
        {
            p.MoveMast(2.0, default);
            p.MoveTurntable(90, default);
        }
        Assert.Equal(new[] { "SP 2" }, SpeedsBeforeGoto(bench.GetInstrument("sc99v-tower").CommandLog));
        Assert.Equal(new[] { "SP 1" }, SpeedsBeforeGoto(bench.GetInstrument("sc99v-turntable").CommandLog));
        Assert.Equal((2, 1), (bench.Sc99v.Tower.Speed, bench.Sc99v.Turntable.Speed));

        // the speed of the template has priority for the axis that it names; the other axis keeps the speed of the station
        var (bench2, mt2, tt2) = Stepped();
        using (var p = Open(bench2, mt2, tt2, Template(mastSpeed: 0), mastSpeed: 2, turntableSpeed: 1))
        {
            p.MoveMast(1.5, default);
            p.MoveTurntable(45, default);
        }
        Assert.Equal(new[] { "SP 0" }, SpeedsBeforeGoto(bench2.GetInstrument("sc99v-tower").CommandLog));
        Assert.Equal(new[] { "SP 1" }, SpeedsBeforeGoto(bench2.GetInstrument("sc99v-turntable").CommandLog));

        // nothing is set anywhere: no SP goes out, and the controller stays on its own setting (3 on the twin)
        var (bench3, mt3, tt3) = Stepped();
        using (var p = Open(bench3, mt3, tt3, Template()))
            p.MoveMast(2.0, default);
        Assert.DoesNotContain(bench3.GetInstrument("sc99v-tower").CommandLog, c => c.StartsWith("SP", StringComparison.Ordinal));
        Assert.Equal(3, bench3.Sc99v.Tower.Speed);
    }
}
