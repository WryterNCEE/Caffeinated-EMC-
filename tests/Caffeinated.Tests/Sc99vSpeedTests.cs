using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Sunol;
using Caffeinated.Drivers.Virtual;

namespace Caffeinated.Tests;

/// <summary>
/// The speed setting of the controller (SP 0–3, set-up p.9). The mover writes it and reads it back before a move when
/// the template or the Positioner tab sets one — the lab's list of 2026-10-23, item 14 ("template and positioner settings
/// for moving speed of mast and TT"). Not seen yet on the SC110V of the lab: the first move with a speed set is the rack
/// check of SP.
/// </summary>
public class Sc99vSpeedTests
{
    private static string UriOf(Sc99vAxis axis) => axis == Sc99vAxis.Tower ? "virtual://sc99v-tower" : "virtual://sc99v-turntable";
    private static string NameOf(Sc99vAxis axis) => axis == Sc99vAxis.Tower ? "sc99v-tower" : "sc99v-turntable";

    /// <summary>A mover on a twin with a clock that only moves forward when the mover sleeps, with a speed set (or none).</summary>
    private static (VirtualBench Bench, Sc99vMover Mover) Mover(Sc99vAxis axis, int? speed)
    {
        var bench = new VirtualBench();
        var t = 0.0;
        bench.Sc99v.Clock = () => t;
        var timing = PositionerTiming.For(axis) with { Sleep = d => t += d.TotalSeconds };
        var limits = new EmissionsPositionerLimits { TurntableMinDeg = 0, TurntableMaxDeg = 359 };
        var m = new Sc99vMover(Sc99vPositioner.ProfileFor(axis, UriOf(axis)), TransportFactory.Create(UriOf(axis), bench), axis, PositionerRange.For(axis, limits), timing) { Speed = speed };
        m.Connect();
        return (bench, m);
    }

    [Fact]
    public void A_speed_set_is_written_and_read_back_before_the_move_and_a_lower_one_takes_longer()
    {
        // none set: the mover does not change the controller (3 on the twin), and nothing with SP goes out
        var (fast, mf) = Mover(Sc99vAxis.Tower, null);
        mf.MoveTo(400);
        var fastLog = fast.GetInstrument(NameOf(Sc99vAxis.Tower)).CommandLog;
        Assert.DoesNotContain(fastLog, c => c.StartsWith("SP", StringComparison.Ordinal));
        Assert.Equal(3, fast.Sc99v.Tower.Speed);
        var fastPolls = fastLog.Count(c => c == "CP");

        // speed 1: SP 1 before the GOTO, read back, and the move watched for longer (see below)
        var (slow, ms) = Mover(Sc99vAxis.Tower, 1);
        var move = ms.MoveTo(400);
        Assert.Equal(400, move.Reached, 2);
        var slowLog = slow.GetInstrument(NameOf(Sc99vAxis.Tower)).CommandLog;
        var at = slowLog.IndexOf("SP 1");
        Assert.True(at >= 0 && at < slowLog.IndexOf("GOTO 400"), "SP 1 goes before the GOTO");
        Assert.Contains("SP", slowLog.Skip(at + 1).Take(4)); // read back immediately after
        Assert.Equal(1, slow.Sc99v.Tower.Speed);
        // speed 1 of the twin is 5 cm/s and speed 3 is 10: the mover watches the 3 m climb for approximately twice as long
        Assert.True(slowLog.Count(c => c == "CP") > fastPolls * 1.6, $"speed 1 polled {slowLog.Count(c => c == "CP")} times, speed 3 {fastPolls}");
        Assert.All(slowLog, c => Assert.Contains(c.Split(' ', 2)[0], Sc99vMover.Commands));
        // the turntable the same
        var (table, mt) = Mover(Sc99vAxis.Turntable, 2);
        Assert.Equal(90, mt.MoveTo(90).Reached, 2);
        Assert.Equal(2, table.Sc99v.Turntable.Speed);
    }

    [Fact]
    public void A_speed_outside_0_to_3_or_one_the_controller_refuses_moves_nothing()
    {
        var (bench, m) = Mover(Sc99vAxis.Turntable, 7);
        var ex = Assert.Throws<SafetyException>(() => m.MoveTo(90));
        Assert.Contains("not one of the controller's 0–3", ex.Message);
        Assert.DoesNotContain(bench.GetInstrument(NameOf(Sc99vAxis.Turntable)).CommandLog, c => c.StartsWith("GOTO", StringComparison.Ordinal) || c.StartsWith("SP", StringComparison.Ordinal));

        // an older controller without the mnemonic answers with a command error: the mover refuses the move with that error, and nothing moves
        var (bench2, m2) = Mover(Sc99vAxis.Turntable, 2);
        bench2.Sc99v.Turntable.Unsupported.Add("SP");
        Assert.Throws<ScpiException>(() => m2.MoveTo(90));
        Assert.DoesNotContain(bench2.GetInstrument(NameOf(Sc99vAxis.Turntable)).CommandLog, c => c.StartsWith("GOTO", StringComparison.Ordinal));
        Assert.Equal(0, bench2.Sc99v.Turntable.Position, 2);
    }

    [Fact]
    public void The_templates_speeds_are_checked_scale_the_time_estimate_and_Check_positioner_reads_the_speed()
    {
        var limits = new EmissionsPositionerLimits { TurntableMinDeg = 0, TurntableMaxDeg = 359, MastSpeed = 4 };
        Assert.Contains(limits.Problems(), p => p.Contains("mast speed 4 is not one of the controller's 0–3"));
        Assert.Throws<SafetyException>(() => PositionerRange.For(Sc99vAxis.Tower, limits));
        limits.MastSpeed = 1;
        Assert.Empty(limits.Problems());
        var t = new EmissionsTemplate { PrescanHeightsM = { 1, 4 }, PrescanAnglesDeg = { 0, 359 }, Positioner = limits };
        var atOne = t.EstimatedMotionS();
        t.Positioner.MastSpeed = null;
        var atFull = t.EstimatedMotionS();
        Assert.True(atOne > atFull, $"{atOne} vs {atFull}");
        Assert.Equal(1.0, EmissionsPositionerLimits.RateFactor(3), 9);
        Assert.Equal(0.25, EmissionsPositionerLimits.RateFactor(0), 9);
        Assert.Equal(1.0, EmissionsPositionerLimits.RateFactor(null), 9);
        // a template from before the fields: no speed, nothing sent
        Assert.Null(System.Text.Json.JsonSerializer.Deserialize<EmissionsPositionerLimits>("{\"MastMinM\":1,\"MastMaxM\":4}")!.MastSpeed);

        // Check positioner reads the speed with the other set-up values, and for an older controller without SP it only says so
        var bench = new VirtualBench();
        bench.Sc99v.Tower.Speed = 2;
        var p = new Sc99vPositioner(Sc99vPositioner.ProfileFor(Sc99vAxis.Tower, UriOf(Sc99vAxis.Tower)), TransportFactory.Create(UriOf(Sc99vAxis.Tower), bench), Sc99vAxis.Tower);
        p.Connect();
        var s = p.ReadStatus();
        Assert.Equal(2, s.Setup!.Speed);
        Assert.Contains("speed 2 of 0–3", s.ToString());
        Assert.All(bench.GetInstrument(NameOf(Sc99vAxis.Tower)).CommandLog, c => Assert.Contains(c, Sc99vPositioner.Queries));
        var bench2 = new VirtualBench();
        bench2.Sc99v.Tower.Unsupported.Add("SP");
        var p2 = new Sc99vPositioner(Sc99vPositioner.ProfileFor(Sc99vAxis.Tower, UriOf(Sc99vAxis.Tower)), TransportFactory.Create(UriOf(Sc99vAxis.Tower), bench2), Sc99vAxis.Tower);
        p2.Connect();
        var s2 = p2.ReadStatus();
        Assert.Null(s2.Setup!.Speed);
        Assert.Contains("SP", s2.Setup.NotAnswered);
    }
}
