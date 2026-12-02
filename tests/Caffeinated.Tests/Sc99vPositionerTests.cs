using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Sunol;
using Caffeinated.Drivers.Virtual;

namespace Caffeinated.Tests;

public partial class Sc99vPositionerTests
{
    private const string TowerUri = "virtual://sc99v-tower";
    private const string TurntableUri = "virtual://sc99v-turntable";

    private static string UriOf(Sc99vAxis axis) => axis == Sc99vAxis.Tower ? TowerUri : TurntableUri;
    private static string NameOf(Sc99vAxis axis) => axis == Sc99vAxis.Tower ? "sc99v-tower" : "sc99v-turntable";

    private static (VirtualBench Bench, Sc99vPositioner Positioner) Connected(Sc99vAxis axis = Sc99vAxis.Tower)
    {
        var bench = new VirtualBench();
        var p = new Sc99vPositioner(Sc99vPositioner.ProfileFor(axis, UriOf(axis)), TransportFactory.Create(UriOf(axis), bench), axis);
        p.Connect();
        return (bench, p);
    }

    /// <summary>A mover on a twin with a clock that only moves forward when the mover sleeps.</summary>
    private static (VirtualBench Bench, Sc99vMover Mover) Mover(Sc99vAxis axis = Sc99vAxis.Tower, EmissionsPositionerLimits? limits = null)
    {
        var bench = new VirtualBench();
        var t = 0.0;
        bench.Sc99v.Clock = () => t;
        var timing = PositionerTiming.For(axis) with { Sleep = d => t += d.TotalSeconds };
        limits ??= new EmissionsPositionerLimits { TurntableMinDeg = 0, TurntableMaxDeg = 359 };
        var m = new Sc99vMover(Sc99vPositioner.ProfileFor(axis, UriOf(axis)), TransportFactory.Create(UriOf(axis), bench), axis,
                               PositionerRange.For(axis, limits), timing);
        m.Connect();
        return (bench, m);
    }

    private static string Mnemonic(string command) => command.Split(' ', 2)[0];

    // ---- read-only ----

    [Fact]
    public void The_tower_status_reads_height_polarisation_motion_and_limits()
    {
        var (bench, p) = Connected();
        bench.Sc99v.Tower.Position = 155.91;
        bench.Sc99v.Tower.Polarization = "V";

        var s = p.ReadStatus();

        Assert.Equal("SC,99V,0,SIM", s.Idn);
        Assert.Equal(155.91, s.Position, 2);
        Assert.Equal(1.5591, s.HeightM!.Value, 4);
        Assert.Equal("V", s.Polarization);
        Assert.False(s.Moving);
        Assert.Equal((100.0, 400.0), (s.LowerLimit, s.UpperLimit));
        Assert.True(s.Events.HasFlag(Sc99vEvents.PowerOn)); // the twin was switched on a moment ago: the status says so, and it is not an error
        Assert.Contains("height 1.56 m, antenna V, stopped", s.ToString());
    }

    [Fact]
    public void The_turntable_status_reads_the_angle_and_never_asks_for_a_polarisation()
    {
        var (bench, p) = Connected(Sc99vAxis.Turntable);
        bench.Sc99v.Turntable.Position = 309.25;

        var s = p.ReadStatus();

        Assert.Equal(309.25, s.Position, 2);
        Assert.Null(s.HeightM);
        Assert.Equal("", s.Polarization);
        Assert.DoesNotContain("P?", bench.GetInstrument("sc99v-turntable").CommandLog);
        Assert.Throws<ScpiException>(() => p.ReadPolarization());
    }

    [Theory]
    [InlineData(Sc99vAxis.Tower)]
    [InlineData(Sc99vAxis.Turntable)]
    public void Read_only_sends_only_its_declared_queries_and_never_a_value(Sc99vAxis axis)
    {
        var (bench, p) = Connected(axis);
        p.ReadStatus();
        p.ReadStatus();

        var sent = bench.GetInstrument(NameOf(axis)).CommandLog;
        Assert.NotEmpty(sent);
        // exactly the declared strings: on this controller a mnemonic with a number is a WRITE (manual p.14)
        Assert.All(sent, c => Assert.Contains(c, Sc99vPositioner.Queries));
        Assert.False(bench.Sc99v.Tower.PositionRedefined);
    }

    [Fact]
    public void A_reply_followed_by_a_command_error_in_ESR_is_rejected_not_read()
    {
        var (bench, p) = Connected();
        bench.Sc99v.Tower.Esr = 32; // the next *ESR? says that the last command was invalid

        var ex = Assert.Throws<ScpiException>(() => p.ReadPosition());
        Assert.Contains("command error", ex.Message);
    }

    [Fact]
    public void Positioner_events_in_ESR_are_kept_without_failing_the_read()
    {
        var (bench, p) = Connected();
        p.TakeEvents();
        bench.Sc99v.Tower.Esr = 8 | 16;

        Assert.Equal(100, p.ReadPosition());
        Assert.Equal(Sc99vEvents.HardLimitOrNoResponse | Sc99vEvents.StoppedBySoftLimit, p.Events);
        Assert.Contains("hard limit", Sc99vPositioner.Describe(p.TakeEvents()));
        Assert.Equal(Sc99vEvents.None, p.Events);
    }

    [Fact]
    public void Connect_reads_away_a_stale_command_error_so_it_is_not_blamed_on_the_first_query()
    {
        var bench = new VirtualBench();
        bench.Sc99v.Tower.Esr = 32 | 128; // a bad command of another program, and the power-on
        var p = new Sc99vPositioner(Sc99vPositioner.ProfileFor(Sc99vAxis.Tower, TowerUri), TransportFactory.Create(TowerUri, bench), Sc99vAxis.Tower);
        p.Connect();

        Assert.Equal(100, p.ReadPosition());
        Assert.Equal(Sc99vEvents.PowerOn, p.Events);
    }

    [Fact]
    public void A_profile_with_init_commands_or_an_error_queue_drain_is_refused()
    {
        var bench = new VirtualBench();
        var profile = Sc99vPositioner.ProfileFor(Sc99vAxis.Tower, TowerUri);
        profile.Quirks["init1"] = "SP 3";
        Assert.Throws<SafetyException>(() => new Sc99vPositioner(profile, TransportFactory.Create(TowerUri, bench), Sc99vAxis.Tower).Connect());
        Assert.Empty(bench.GetInstrument("sc99v-tower").CommandLog);
    }

    [Fact]
    public void A_controller_that_never_answers_is_a_bus_fault_not_a_position()
    {
        var (bench, p) = Connected();
        bench.GetInstrument("sc99v-tower").Unresponsive = true;
        Assert.Throws<BusFaultException>(() => p.ReadPosition());
    }

    [Fact]
    public void Channels_parse_from_the_command_line()
    {
        var both = Sc99vPositioner.ParseChannels("tower=visa://GPIB0::22::INSTR, turntable=visa://GPIB0::9::INSTR");
        Assert.Equal(new[] { (Sc99vAxis.Tower, "visa://GPIB0::22::INSTR", "tower"), (Sc99vAxis.Turntable, "visa://GPIB0::9::INSTR", "turntable") }, both);
        Assert.Equal(3, Sc99vPositioner.ParseChannels("virtual://sc99v").Count); // two masts and a turntable, the same as the controller of the lab
        Assert.Single(Sc99vPositioner.ParseChannels("turntable=visa://GPIB0::9::INSTR"));
        Assert.Throws<ArgumentException>(() => Sc99vPositioner.ParseChannels("visa://GPIB0::22::INSTR"));
        Assert.Throws<ArgumentException>(() => Sc99vPositioner.ParseChannels("tower=a,tower=b"));
        Assert.Throws<ArgumentException>(() => Sc99vPositioner.ParseChannels("tower="));

        // several masts, each with the name that the station gives it
        var masts = Sc99vPositioner.ParseChannels("mast 3 m=visa://GPIB0::22::INSTR,mast 10 m=visa://GPIB0::30::INSTR,turntable=visa://GPIB0::9::INSTR");
        Assert.Equal(new[] { "3 m", "10 m", "turntable" }, masts.Select(c => c.Name));
        Assert.Equal(2, masts.Count(c => c.Axis == Sc99vAxis.Tower));
        Assert.Throws<ArgumentException>(() => Sc99vPositioner.ParseChannels("mast 3 m=a,mast 3 M=b"));
    }

    // ---- the twin ----

    [Fact]
    public void The_twin_moves_at_its_speed_and_refuses_a_target_beyond_a_soft_limit()
    {
        var twin = new VirtualSc99vChannel(tower: true);
        var t = 0.0;
        twin.Clock = () => t;
        var self = new VirtualInstrument("t", twin.Handle);

        self.Handle("GOTO 200");
        Assert.Equal(" 0", self.Handle("*OPC?")); // padded, the same as the real controller pads it
        t = 4; // 10 cm/s at speed 3
        Assert.Equal(" 140.00  ", self.Handle("CP"));
        Assert.Equal("9", self.Handle("*STB?")); // B0 moving, B3 increasing
        t = 20;
        Assert.Equal(" 200.00  ", self.Handle("CP"));
        Assert.Equal(" 1", self.Handle("*OPC?"));

        self.Handle("*ESR?");
        self.Handle("GOTO 450");
        Assert.Equal("16", self.Handle("*ESR?")); // E5: beyond the soft limit, nothing moved
        Assert.Equal(" 1", self.Handle("*OPC?"));

        self.Handle("XYZ");
        Assert.Equal("32", self.Handle("*ESR?"));
        Assert.Equal("0", self.Handle("*ESR?")); // a read clears it (manual p.15)

        self.Handle("LL 95 UL 405 SP 1"); // several commands on one string (p.14)
        Assert.Equal("405", self.Handle("UL"));
        Assert.Equal("1", self.Handle("SP"));
    }

    [Fact]
    public void The_twin_is_not_on_the_simulated_bus()
    {
        var names = new VirtualBench().InstrumentNames;
        Assert.DoesNotContain("sc99v-tower", names);
        Assert.DoesNotContain("sc99v-turntable", names);
    }

    [Fact]
    public void The_shipped_pack_matches_the_twin_and_carries_no_init_commands()
    {
        var pack = Caffeinated.Data.PackLibrary.LoadFrom(Caffeinated.Data.PackLibrary.ShippedDirectory).Single(p => p.Class == DeviceClass.Positioner);
        Assert.True(pack.Matches("SC,99V,0,SIM"));
        var profile = Sc99vPositioner.ProfileFor(Sc99vAxis.Tower, TowerUri);
        profile.Quirks.Clear();
        pack.ApplyTo(profile);
        Assert.Empty(profile.InitCommands());
        Assert.NotEmpty(pack.VerifyAtBench);
    }

    // ---- moves ----

    [Fact]
    public void The_mast_moves_to_a_height_and_every_command_sent_is_declared()
    {
        var (bench, m) = Mover();
        m.SetPolarization("V");
        var move = m.MoveTo(250);

        Assert.Equal(250, move.Reached, 2);
        Assert.Equal(100, move.From);
        Assert.Equal("V", bench.Sc99v.Tower.Polarization);
        var sent = bench.GetInstrument("sc99v-tower").CommandLog;
        Assert.Contains("GOTO 250", sent);
        Assert.All(sent, c => Assert.Contains(Mnemonic(c), Sc99vMover.Commands));
        // the mover never sends a read-only mnemonic with a value: that would be a write (CP n redefines the position)
        Assert.All(sent.Where(c => Sc99vPositioner.Queries.Contains(Mnemonic(c))), c => Assert.DoesNotContain(" ", c));
        Assert.DoesNotContain(sent, c => Mnemonic(c) is "UP" or "DN" or "CW" or "CC" or "UL" or "LL" or "SP" or "CP" && c.Contains(' '));
        Assert.False(bench.Sc99v.Tower.PositionRedefined);
    }

    [Theory]
    [InlineData(97.0)]   // outside the range by more than the 2 cm tolerance (in the tolerance, the target is the edge of the range)
    [InlineData(403.0)]
    [InlineData(double.NaN)]
    public void A_target_outside_the_range_is_refused_before_anything_is_sent(double target)
    {
        var (bench, m) = Mover();
        Assert.Throws<SafetyException>(() => m.MoveTo(target));
        Assert.DoesNotContain(bench.GetInstrument("sc99v-tower").CommandLog, c => c.StartsWith("GOTO"));
    }

    [Fact]
    public void The_template_narrows_the_mast_and_nothing_widens_it_past_1_to_4_m()
    {
        var (_, m) = Mover(limits: new EmissionsPositionerLimits { MastMinM = 1.5, MastMaxM = 3 });
        Assert.Throws<SafetyException>(() => m.MoveTo(320));

        Assert.Throws<SafetyException>(() => PositionerRange.For(Sc99vAxis.Tower, new EmissionsPositionerLimits { MastMaxM = 4.5 }));
        var bench = new VirtualBench();
        Assert.Throws<SafetyException>(() => new Sc99vMover(Sc99vPositioner.ProfileFor(Sc99vAxis.Tower, TowerUri),
            TransportFactory.Create(TowerUri, bench), Sc99vAxis.Tower, new PositionerRange(50, 400, 2)));
    }

    [Fact]
    public void The_turntable_does_not_turn_without_a_range_from_the_template()
    {
        Assert.Throws<SafetyException>(() => PositionerRange.For(Sc99vAxis.Turntable, null));
        Assert.Throws<SafetyException>(() => PositionerRange.For(Sc99vAxis.Turntable, new EmissionsPositionerLimits()));

        var (bench, m) = Mover(Sc99vAxis.Turntable, new EmissionsPositionerLimits { TurntableMinDeg = 0, TurntableMaxDeg = 180 });
        Assert.Throws<SafetyException>(() => m.MoveTo(270));
        Assert.Equal(90, m.MoveTo(90).Reached, 2);
        Assert.Throws<SafetyException>(() => m.SetPolarization("H"));
        Assert.All(bench.GetInstrument("sc99v-turntable").CommandLog, c => Assert.Contains(Mnemonic(c), Sc99vMover.Commands));
    }

    [Fact]
    public void A_target_outside_the_controllers_own_soft_limits_is_refused()
    {
        var (bench, m) = Mover();
        bench.Sc99v.Tower.UpperLimit = 300;
        var ex = Assert.Throws<SafetyException>(() => m.MoveTo(350));
        Assert.Contains("soft limits", ex.Message);
        Assert.DoesNotContain(bench.GetInstrument("sc99v-tower").CommandLog, c => c.StartsWith("GOTO"));
    }

    [Fact]
    public void A_controller_that_reads_stalled_before_the_mast_gets_going_is_waited_for_and_one_that_never_moves_is_not()
    {
        // the SC110V of the lab, 2026-10-21: GOTO 400, and the first poll read "stalled" at 100.08 cm. The mast continued
        // to 400.02, but Caffeinated EMC abandoned the move before that ("stopped at 100.08 cm, not at 400 cm")
        var (bench, m) = Mover();
        bench.Sc99v.Tower.StartDelayS = 1.5;
        var move = m.MoveTo(400);
        Assert.Equal(400, move.Reached, 2);
        Assert.False(bench.Sc99v.Tower.Moving);

        // a stall before the target continues to fail, after the stall time of the controller, with the same words
        var (bench2, m2) = Mover();
        bench2.Sc99v.Tower.StopsShortBy = 5;
        var ex = Assert.Throws<ScpiException>(() => m2.MoveTo(300));
        Assert.Contains("stopped at 295 cm, not at 300 cm", ex.Message);
        Assert.Contains("no motion for 6 s", ex.Message);

        // *OPC? answers "stalled" at random during the move (the turntable of the lab, 2026-10-21: the program took it as arrived
        // at 358.25° while it still turned, and it ran on to 380). The position decides, and the move ends only at rest on the target.
        var (bench3, m3) = Mover(Sc99vAxis.Turntable);
        bench3.Sc99v.Turntable.OpcUnreliable = true;
        var seen = new List<double>();
        m3.PositionRead += seen.Add;
        var turn = m3.MoveTo(359);
        Assert.Equal(359, turn.Reached, 2);
        Assert.False(bench3.Sc99v.Turntable.Moving);
        Assert.True(seen.Count > 100, $"{seen.Count} polls: the move was not watched to its end"); // 359° at 6°/s, a poll every 250 ms
        // and the mover reads the antenna turn from P?, not *OPC?
        var (bench4, m4) = Mover();
        bench4.Sc99v.Tower.OpcUnreliable = true;
        m4.SetPolarization("V");
        Assert.Equal("V", bench4.Sc99v.Tower.Polarization);
    }

    [Fact]
    public void A_positioner_already_moving_is_not_given_a_second_target()
    {
        var (bench, m) = Mover();
        bench.GetInstrument("sc99v-tower").Handle("GOTO 300"); // the front panel, or TDK
        Assert.Throws<SafetyException>(() => m.MoveTo(200));
        Assert.Single(bench.GetInstrument("sc99v-tower").CommandLog, c => c.StartsWith("GOTO"));
    }

    [Fact]
    public void A_target_past_the_range_by_no_more_than_the_tolerance_is_the_ranges_edge()
    {
        // the prescan position of a final is the reading of the mast at the limit: 400.02 cm at the 400 cm range (chamber 2026-10-22, three runs were refused)
        var (bench, m) = Mover();
        var move = m.MoveTo(400.02);
        Assert.Equal(400, move.Target);
        Assert.InRange(move.Reached, 398, 402);
        Assert.Contains("GOTO 400", bench.GetInstrument("sc99v-tower").CommandLog);
        var ex = Assert.Throws<SafetyException>(() => m.MoveTo(402.5)); // outside the tolerance: refused as before, nothing sent
        Assert.Contains("outside the permitted range", ex.Message);
        Assert.DoesNotContain(bench.GetInstrument("sc99v-tower").CommandLog, c => c.StartsWith("GOTO 402"));
    }

    [Fact]
    public void The_antenna_turn_waits_the_booms_time_after_the_controller_says_it_has_turned()
    {
        // the P? of the twin says V 4 s after PV; the SC110V of the lab says so immediately, while the boom still rolls (2026-10-22): the mover waits the time of the boom in addition
        var bench = new VirtualBench();
        var t = 0.0;
        bench.Sc99v.Clock = () => t;
        var m = new Sc99vMover(Sc99vPositioner.ProfileFor(Sc99vAxis.Tower, UriOf(Sc99vAxis.Tower)), TransportFactory.Create(UriOf(Sc99vAxis.Tower), bench), Sc99vAxis.Tower,
                               PositionerRange.For(Sc99vAxis.Tower, null), PositionerTiming.For(Sc99vAxis.Tower) with { Sleep = d => t += d.TotalSeconds });
        m.Connect();
        m.SetPolarization("V");
        Assert.Equal("V", bench.Sc99v.Tower.Polarization);
        Assert.InRange(t, 4 + 10, 4 + 10 + 2);
    }

    [Fact]
    public void A_mast_that_runs_past_the_allowed_range_is_stopped()
    {
        var (bench, m) = Mover(limits: new EmissionsPositionerLimits { MastMaxM = 3 });
        bench.Sc99v.Tower.OverrunsTarget = true; // continues in the direction of the 400 cm limit of the controller

        var ex = Assert.Throws<SafetyException>(() => m.MoveTo(290));
        Assert.Contains("outside the permitted range", ex.Message);
        Assert.Contains("read back the stop", ex.Message);
        Assert.Contains("ST", bench.GetInstrument("sc99v-tower").CommandLog);
        Assert.False(bench.Sc99v.Tower.Moving);
        Assert.InRange(bench.Sc99v.Tower.Position, 300, 316); // outside the range by more than the 10 cm overshoot allowance of the mast
    }

    [Fact]
    public void A_controller_that_overshoots_is_brought_back_to_its_target_and_a_start_outside_the_range_is_brought_in()
    {
        // the turntable of the lab, 2026-10-21: GOTO 0 stopped at −1.25° (a runaway? no: the overshoot of the controller at speed 3)
        var (bench, m) = Mover(Sc99vAxis.Turntable);
        bench.Sc99v.Turntable.Position = 20;
        bench.Sc99v.Turntable.OvershootBy = 1.25;
        var move = m.MoveTo(0);
        Assert.Equal(0, move.Reached, 2);
        Assert.Equal(1, move.Corrections);
        var sent = bench.GetInstrument("sc99v-turntable").CommandLog;
        Assert.Equal(2, sent.Count(c => c == "GOTO 0"));
        Assert.DoesNotContain("ST", sent);

        // jogged to −20.75 manually (14:54 in the trace): the mover stopped GOTO 0 at its first poll because the position was outside 0–359 — now the mover brings it in
        var (bench2, m2) = Mover(Sc99vAxis.Turntable);
        bench2.Sc99v.Turntable.Position = -20.75;
        Assert.Equal(0, m2.MoveTo(0).Reached, 2);
        Assert.DoesNotContain("ST", bench2.GetInstrument("sc99v-turntable").CommandLog);

        // an overshoot of more than the allowance is still a runaway
        var (bench3, m3) = Mover(Sc99vAxis.Turntable);
        bench3.Sc99v.Turntable.Position = 100;
        bench3.Sc99v.Turntable.UpperLimit = 420;
        bench3.Sc99v.Turntable.HardUpper = 420;
        bench3.Sc99v.Turntable.OvershootBy = 40;
        var ex = Assert.Throws<SafetyException>(() => m3.MoveTo(359));
        Assert.Contains("by more than the permitted overshoot of 25 °", ex.Message);
        Assert.Contains("ST", bench3.GetInstrument("sc99v-turntable").CommandLog);
    }

    [Fact]
    public void A_stuck_motor_ends_in_E1_and_the_move_stops()
    {
        var (bench, m) = Mover();
        bench.Sc99v.Tower.Stuck = true;

        var ex = Assert.Throws<SafetyException>(() => m.MoveTo(200));
        Assert.Contains("hard limit", ex.Message);
        Assert.Contains("ST", bench.GetInstrument("sc99v-tower").CommandLog);
    }

    [Fact]
    public void A_cancelled_move_is_stopped_and_read_back()
    {
        var bench = new VirtualBench();
        var t = 0.0;
        bench.Sc99v.Clock = () => t;
        using var cts = new CancellationTokenSource();
        var timing = PositionerTiming.For(Sc99vAxis.Tower) with
        {
            Sleep = d => { t += d.TotalSeconds; if (t > 3) cts.Cancel(); }
        };
        var m = new Sc99vMover(Sc99vPositioner.ProfileFor(Sc99vAxis.Tower, TowerUri), TransportFactory.Create(TowerUri, bench),
                               Sc99vAxis.Tower, PositionerRange.For(Sc99vAxis.Tower, null), timing);
        m.Connect();

        var ex = Assert.Throws<OperationCanceledException>(() => m.MoveTo(400, cts.Token));
        Assert.Contains("read back the stop", ex.Message);
        Assert.False(bench.Sc99v.Tower.Moving);
        Assert.InRange(bench.Sc99v.Tower.Position, 120, 150);
    }

    [Fact]
    public void A_bus_fault_mid_move_still_sends_stop()
    {
        var (bench, m) = Mover();
        var tower = bench.GetInstrument("sc99v-tower");
        var t = 0.0;
        bench.Sc99v.Clock = () => t;
        var timing = m.Timing with { Sleep = d => { t += d.TotalSeconds; if (t > 2) tower.LateReplies = 2; } };
        var m2 = new Sc99vMover(m.Profile, TransportFactory.Create(TowerUri, bench), Sc99vAxis.Tower, m.Range, timing);
        m2.Connect();

        // late replies go up the ladder (clear, retry) and then recover or fault; in the two cases the move ends stopped
        try { m2.MoveTo(400); } catch (Exception ex) when (ex is BusFaultException or ScpiException or SafetyException) { }
        Assert.Contains("ST", tower.CommandLog);
    }

    [Fact]
    public void Turning_to_vertical_above_the_vertical_limit_is_refused_and_stopped()
    {
        var (bench, m) = Mover();
        bench.Sc99v.Tower.Position = 380;
        bench.Sc99v.Tower.VerticalUpper = 300;

        var ex = Assert.Throws<SafetyException>(() => m.SetPolarization("V"));
        Assert.Contains("soft or vertical limit", ex.Message);
        Assert.Equal("H", bench.Sc99v.Tower.Polarization);
    }

    // ---- jog: a held button, as a bounded GOTO ----

    [Fact]
    public void A_released_jog_stops_where_it_is_and_never_sends_UP_or_DN()
    {
        var bench = new VirtualBench();
        var t = 0.0;
        bench.Sc99v.Clock = () => t;
        using var release = new CancellationTokenSource();
        var timing = PositionerTiming.For(Sc99vAxis.Tower) with { Poll = TimeSpan.FromMilliseconds(100), Sleep = d => { t += d.TotalSeconds; if (t > 2) release.Cancel(); } };
        var m = new Sc99vMover(Sc99vPositioner.ProfileFor(Sc99vAxis.Tower, TowerUri), TransportFactory.Create(TowerUri, bench),
                               Sc99vAxis.Tower, PositionerRange.For(Sc99vAxis.Tower, null), timing);
        m.Connect();
        var seen = new List<double>();
        m.PositionRead += seen.Add;

        var move = m.Jog(400, release.Token);

        Assert.True(move.Released);
        Assert.InRange(move.Reached, 115, 130); // 10 cm/s for approximately two seconds
        Assert.False(bench.Sc99v.Tower.Moving);
        Assert.NotEmpty(seen);
        var sent = bench.GetInstrument("sc99v-tower").CommandLog;
        Assert.Contains("GOTO 400", sent);
        Assert.Contains("ST", sent);
        Assert.DoesNotContain(sent, c => Mnemonic(c) is "UP" or "DN" or "CW" or "CC");
    }

    [Fact]
    public void A_jog_held_to_the_end_stops_at_the_edge_and_one_let_go_at_once_sends_nothing()
    {
        var (bench, m) = Mover();
        var whole = m.Jog(250, CancellationToken.None);
        Assert.False(whole.Released);
        Assert.Equal(250, whole.Reached, 2);

        using var gone = new CancellationTokenSource();
        gone.Cancel(); // released before the GOTO went out
        var none = m.Jog(400, gone.Token);
        Assert.True(none.Released);
        Assert.Equal(250, none.Reached, 2);
        Assert.Single(bench.GetInstrument("sc99v-tower").CommandLog, c => c.StartsWith("GOTO"));
    }

    [Fact]
    public void STOP_with_no_move_of_ours_still_stops_a_moving_channel()
    {
        var bench = new VirtualBench();
        bench.GetInstrument("sc99v-turntable").Handle("GOTO 300"); // the front panel, or another program

        Assert.True(Sc99vMover.StopChannel(TurntableUri, Sc99vAxis.Turntable, bench));
        Assert.False(bench.Sc99v.Turntable.Moving);
        // ST, then only position reads (CP): the read-back of the stop is a position that does not change, not *OPC? (random on the rack)
        Assert.Equal(new[] { "ST" }, bench.GetInstrument("sc99v-turntable").CommandLog.Where(c => !c.StartsWith('*') && c != "GOTO 300" && c != "CP"));
        Assert.Contains("CP", bench.GetInstrument("sc99v-turntable").CommandLog);
    }

    // ---- the set-up reads (CR, TOL, OSC, VU, VL): optional ----

    [Fact]
    public void The_status_carries_the_set_up_each_axis_has()
    {
        var (bench, tower) = Connected();
        bench.Sc99v.Tower.VerticalLower = 120;
        bench.Sc99v.Tower.VerticalUpper = 350;
        var t = tower.ReadStatus();
        Assert.Equal((120.0, 350.0), t.Setup!.VerticalLimits);
        Assert.Equal(1, t.Setup.Tolerance);
        Assert.True(t.Setup.OvershootCorrection);
        Assert.Null(t.Setup.ContinuousRotation); // §3.4: a tower does not have it — and the driver does not ask for it
        Assert.Empty(t.Setup.NotAnswered);
        Assert.Contains("vertical antenna 120 to 350 cm, tolerance 1 cm, over-shoot correction on", t.ToString());
        Assert.DoesNotContain("CR", bench.GetInstrument("sc99v-tower").CommandLog);

        var (bench2, turntable) = Connected(Sc99vAxis.Turntable);
        var s = turntable.ReadStatus();
        Assert.False(s.Setup!.ContinuousRotation);
        Assert.Null(s.Setup.VerticalLimits);
        Assert.Contains("soft limits -180 to 360°, continuous rotation off, tolerance 1°", s.ToString());
        Assert.DoesNotContain(bench2.GetInstrument("sc99v-turntable").CommandLog, c => c is "VU" or "VL");

        bench2.Sc99v.Turntable.ContinuousRotation = true;
        Assert.Contains("CONTINUOUS ROTATION ON — soft limits -180 to 360° NOT enforced", turntable.ReadStatus().ToString());
    }

    [Fact]
    public void A_controller_without_the_set_up_mnemonics_still_checks_clean_and_is_asked_once()
    {
        var (bench, p) = Connected();
        foreach (var m in new[] { "TOL", "OSC", "VU", "VL" }) bench.Sc99v.Tower.Unsupported.Add(m);

        var s = p.ReadStatus();
        Assert.Equal(new[] { "TOL", "OSC", "VL", "VU" }, s.Setup!.NotAnswered);
        Assert.Null(s.Setup.Tolerance);
        Assert.Null(s.Setup.VerticalLimits);
        Assert.Contains("not answered: TOL, OSC, VL, VU", s.ToString());
        Assert.Equal(Sc99vEvents.None, p.Events & (Sc99vEvents.CommandError | Sc99vEvents.QueryError));

        p.ReadStatus(); // the driver asks for a missing mnemonic one time, not one time for each look
        Assert.Single(bench.GetInstrument("sc99v-tower").CommandLog, c => c == "TOL");
        Assert.Equal(100, p.ReadPosition()); // and the driver continues to read as before
    }

    [Fact]
    public void A_turntable_with_continuous_rotation_on_is_not_turned()
    {
        var (bench, m) = Mover(Sc99vAxis.Turntable);
        bench.Sc99v.Turntable.ContinuousRotation = true;

        var ex = Assert.Throws<SafetyException>(() => m.MoveTo(90));
        Assert.Contains("continuous rotation is ON", ex.Message);
        Assert.Contains("nothing was sent", ex.Message);
        Assert.DoesNotContain(bench.GetInstrument("sc99v-turntable").CommandLog, c => c.StartsWith("GOTO"));
        Assert.Equal(0, bench.Sc99v.Turntable.Position);
    }

    [Fact]
    public void A_turntable_that_cannot_say_whether_continuous_rotation_is_off_is_not_turned()
    {
        var (bench, m) = Mover(Sc99vAxis.Turntable);
        bench.Sc99v.Turntable.Unsupported.Add("CR");

        var ex = Assert.Throws<SafetyException>(() => m.MoveTo(90));
        Assert.Contains("does not answer CR", ex.Message);
        Assert.DoesNotContain(bench.GetInstrument("sc99v-turntable").CommandLog, c => c.StartsWith("GOTO"));
    }

    [Fact]
    public void The_controllers_TOL_widens_the_arrival_tolerance_and_never_narrows_it()
    {
        // TOL 2: the controller stops 2° before the target and calls the move complete — Caffeinated EMC does the same (its own tolerance is 1° on the turntable)
        var (bench, m) = Mover(Sc99vAxis.Turntable);
        bench.Sc99v.Turntable.Tolerance = 2;
        bench.Sc99v.Turntable.StopsShortBy = 2;
        var move = m.MoveTo(90);
        Assert.Equal(88, move.Reached, 2);
        Assert.Equal(2, move.Tolerance);

        // TOL 0 does not make the 1° of Caffeinated EMC smaller: 2° before the target is still a failed move, and the message says whose tolerance it was
        var (bench2, m2) = Mover(Sc99vAxis.Turntable);
        bench2.Sc99v.Turntable.Tolerance = 0;
        bench2.Sc99v.Turntable.StopsShortBy = 2;
        var ex = Assert.Throws<ScpiException>(() => m2.MoveTo(90));
        Assert.Contains("Caffeinated EMC's 1, the controller's TOL 0", ex.Message);

        // no TOL on this controller: Caffeinated EMC's own 2 cm on the mast
        var (bench3, m3) = Mover();
        bench3.Sc99v.Tower.Unsupported.Add("TOL");
        bench3.Sc99v.Tower.StopsShortBy = 1.5;
        Assert.Equal(2, m3.MoveTo(250).Tolerance);
        bench3.Sc99v.Tower.StopsShortBy = 3;
        Assert.Contains("does not answer TOL", Assert.Throws<ScpiException>(() => m3.MoveTo(150)).Message);
    }

    [Fact]
    public void A_vertical_antenna_is_not_sent_past_the_vertical_limits()
    {
        var (bench, m) = Mover();
        m.SetPolarization("V");
        bench.Sc99v.Tower.VerticalUpper = 300;

        var ex = Assert.Throws<SafetyException>(() => m.MoveTo(350));
        Assert.Contains("soft or vertical limit", ex.Message);
        Assert.Equal(100, bench.Sc99v.Tower.Position, 2);
    }

    [Fact]
    public void The_plan_refuses_unusable_positioner_limits()
    {
        // a mast minimum that is more than its maximum (0.5–4 m is a range now: the travel of the station is its limit, not 1 m), and half a turntable range
        var template = new EmissionsTemplate { Positioner = new EmissionsPositionerLimits { MastMinM = 5, TurntableMinDeg = 10 } };
        var plan = EmissionsPlan.Check(template, new Dictionary<string, EmissionsFactor>(), new Dictionary<string, LimitLine>());
        Assert.Contains(plan.Problems, p => p.Contains("mast range"));
        Assert.Contains(plan.Problems, p => p.Contains("TurntableMinDeg"));
    }
}
