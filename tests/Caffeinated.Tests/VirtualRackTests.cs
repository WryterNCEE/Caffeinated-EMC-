using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// The morning of 2026-09-21, reproduced without hardware. The last full sweep of EMC32 left the
/// TS-RSP on the 1–3 GHz path. The drivers of Caffeinated EMC keyed RF into a rack that nobody routed. The 150 W
/// amplifier was in Operate with nothing at its input, and the low band measured dead for hours.
/// During that time, nothing in the software objected. The simulated rack now contains the relay panel of
/// the lab (the captured TS-RSP dialect and relay map), so that the two halves stay fixed in CI:
///  • a routed setup sets its own path, moves relays only with RF off, and runs clean;
///  • an unrouted setup does NOT sweep a dead band and record "EUT ok" against no field. The
///    under-exposure halt stops it at the first point and says where to look.
/// </summary>
public class VirtualRackTests
{
    private static readonly (string Name, string Cmd)[] LabPaths =
    {
        ("SMLnew-150W1000M3", "K1_NC K2_NO"),
        ("150W1000M3-ANT", "K11_1 K12_1 K13_1"),
        ("DC6180-NRVDA", "K3_NC K4_NO"),
        ("DC6180-NRVDB", "K5_NC K6_NO K7_NO"),
        ("SMLnew-30S1G3M3", "K2_NC"),
        ("30S1G3M3-ANT", "K12_2 K13_1"),
        ("DC7154-NRVDA", "K4_NC"),
        ("DC7154-NRVDB", "K6_NC K7_NO"),
    };

    private static readonly string[] LowBand = { "SMLnew-150W1000M3", "DC6180-NRVDA", "DC6180-NRVDB", "150W1000M3-ANT" };

    /// <summary>The shipped TS-RSP pack and the EMC32 path names of the lab, on the simulated panel.</summary>
    private static DeviceProfile PanelProfile()
    {
        var repoPacks = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "packs"));
        var pack = PackLibrary.LoadFrom(repoPacks).Single(p => p.Model == "R&S TS-RSP");
        var map = pack.SwitchMap!.Clone();
        map.InterWriteDelayMs = 0;
        map.Paths.AddRange(LabPaths.Select(p => SwitchPath.Parse(p.Name, p.Cmd)));
        return new DeviceProfile
        {
            Name = "SIM-TS-RSP", Class = DeviceClass.SwitchUnit, Model = "R&S TS-RSP", Mode = DeviceMode.Virtual,
            TransportUri = "virtual://tsrsp?termchar=lf", SwitchMap = map,
            Quirks = { ["expectIdn"] = "IEC-TTL-INTERFACE" }
        };
    }

    private static RegisterSwitchUnit Panel(TestWorld world, DeviceProfile profile) =>
        new(profile, new VirtualTransport(world.Bench.GetInstrument("tsrsp"), lineFeedEndsReads: true)) { Delay = _ => { } };

    private static TestWorld SwitchedWorld()
    {
        var world = new TestWorld();
        world.Bench.SwitchedRack = true;
        world.Bench.LeaveRackOnHighBand();      // where EMC32's full sweep leaves it
        world.AmpProfile.Limits.MaxReflectedPowerW = 30;
        return world;
    }

    [Fact]
    public async Task A_rack_left_on_the_other_band_halts_at_the_first_point_instead_of_sweeping_dead()
    {
        var world = SwitchedWorld();            // the setup names no route: Caffeinated EMC as it was that morning
        var plan = world.BuildPlan();
        var context = SetupContext.Resolve(world.Setup, world.Profiles, null);
        var runner = new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup,
            context.NewWatchdog(), new PlaybackOptions());

        var session = await runner.RunAsync(plan, new TestSession { Operator = "test" });

        Assert.Equal("halted-by-watchdog", session.Outcome);
        var only = Assert.Single(session.Points);                   // not 255 points of nothing
        Assert.Equal(PointVerdict.Inconclusive, only.Verdict);      // and never "EUT ok"
        Assert.False(world.Bench.RfOn);
        var trip = session.Events.Single(e => e.Type == "watchdog.RfOff").Detail;
        Assert.Contains("not being exposed", trip);
        Assert.Contains("signal path", trip);                        // the first thing to check, named first
        Assert.Contains("Standby", trip);
    }

    [Fact]
    public async Task A_routed_setup_sets_its_own_path_with_RF_off_and_runs_clean()
    {
        var world = SwitchedWorld();
        var panel = PanelProfile();
        world.Setup.SwitchUnitProfileId = panel.Id;
        world.Setup.SwitchPaths.AddRange(LowBand);
        world.Cal.SetupHash = world.Setup.ContentHash();
        var profiles = world.Profiles; profiles[panel.Id] = panel;
        var plan = SweepPlanBuilder.Build(world.Template, world.Setups, world.Cals, profiles);
        Assert.True(plan.IsRunnable, string.Join("; ", plan.Issues.Select(i => i.Message)));
        var context = SetupContext.Resolve(world.Setup, profiles, null);

        var runner = new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup,
            context.NewWatchdog(), new PlaybackOptions { SwitchUnit = Panel(world, panel) });
        var session = await runner.RunAsync(plan, new TestSession { Operator = "test" });

        Assert.Equal("completed", session.Outcome);
        Assert.All(session.Points, p => Assert.Equal(PointVerdict.Pass, p.Verdict));
        // init, then exactly the bytes that EMC32 sent for the low band on the real rack
        Assert.Equal(
            new[] { "WD039810", "WD009210", "WD009310", "WD009410", "WD009510", "WD008D10", "WD008E10",
                    "WD009210", "WD009310", "WD009410", "WD029510", "WD0A9510", "WD6A9510" },
            world.Bench.SwitchWrites.Select(w => w.Command));
        Assert.All(world.Bench.SwitchWrites, w => Assert.False(w.RfWasOn, $"{w.Command} moved a relay under RF"));
        Assert.Equal(0x6A, world.Bench.SwitchRegisters["95"]);
        Assert.Equal(0x00, world.Bench.SwitchRegisters["94"]);
    }

    [Fact]
    public async Task A_route_that_forgets_the_meter_path_halts_too_because_a_blind_meter_is_not_a_quiet_amplifier()
    {
        // RF reaches the antenna — the field is REAL — but the input relay of the meter still points to
        // the coupler of the other band and reads noise. If nothing stops it, this is the dangerous case: every
        // limit is evaluated against a reading that has no relation to the amplifier.
        var world = SwitchedWorld();
        var panel = PanelProfile();
        world.Setup.SwitchUnitProfileId = panel.Id;
        world.Setup.SwitchPaths.AddRange(new[] { "SMLnew-150W1000M3", "150W1000M3-ANT" });
        world.Cal.SetupHash = world.Setup.ContentHash();
        var profiles = world.Profiles; profiles[panel.Id] = panel;
        var plan = SweepPlanBuilder.Build(world.Template, world.Setups, world.Cals, profiles);
        var context = SetupContext.Resolve(world.Setup, profiles, null);

        var runner = new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup,
            context.NewWatchdog(), new PlaybackOptions { SwitchUnit = Panel(world, panel) });
        var session = await runner.RunAsync(plan, new TestSession { Operator = "test" });

        Assert.Equal("halted-by-watchdog", session.Outcome);
        Assert.Single(session.Points);
        Assert.False(world.Bench.RfOn);
        Assert.Contains("forward coupler port", session.Events.Single(e => e.Type == "watchdog.RfOff").Detail);
    }

    [Fact]
    public async Task Every_exit_path_leaves_the_generator_parked_at_the_floor_not_at_the_last_level()
    {
        // bench, 2026-09-22: RF was off after BENCH 1 but the SML03 still showed −23.5 dBm, and the
        // operator read that as output. The run sets RF to off, THEN sets the level to −60 dBm, on every exit path.
        var clean = new TestWorld();
        var context = SetupContext.Resolve(clean.Setup, clean.Profiles, null);
        var session = await new PlaybackRunner(clean.NewGenerator(), clean.NewMeter(), clean.Setup, context.NewWatchdog())
            .RunAsync(clean.BuildPlan(), new TestSession { Operator = "test" });
        Assert.Equal("completed", session.Outcome);
        Assert.False(clean.Bench.RfOn);
        Assert.Equal(RfSafety.ParkLevelDbm, clean.Bench.LevelDbm, 6);
        var offIdx = session.Events.FindIndex(e => e.Type == "rf.off");
        var parkIdx = session.Events.FindIndex(e => e.Type == "rf.parked");
        Assert.True(offIdx >= 0 && parkIdx > offIdx, "RF off must come before the level is moved");

        var halted = SwitchedWorld();                                  // the dead-rack halt path
        var ctx2 = SetupContext.Resolve(halted.Setup, halted.Profiles, null);
        var s2 = await new PlaybackRunner(halted.NewGenerator(), halted.NewMeter(), halted.Setup, ctx2.NewWatchdog())
            .RunAsync(halted.BuildPlan(), new TestSession { Operator = "test" });
        Assert.Equal("halted-by-watchdog", s2.Outcome);
        Assert.Equal(RfSafety.ParkLevelDbm, halted.Bench.LevelDbm, 6);
    }

    [Fact]
    public void The_simulated_panel_speaks_the_captured_dialect()
    {
        var bench = new VirtualBench();
        using var t = new VirtualTransport(bench.GetInstrument("tsrsp"), lineFeedEndsReads: true);
        t.Open();

        Assert.Equal("  R&S,IEC-TTL-INTERFACE,2.2,29.09.99", t.Query("*IDN?", 100));  // two leading spaces, as on the wire
        Assert.Equal("255", t.Query("RO8310", 100));
        t.Write("WD6A9510");
        Assert.Equal(0x6A, bench.SwitchRegisters["95"]);
        t.Write("SYST:ERR?");                                       // not a SCPI instrument: no answer at all
        Assert.Throws<TimeoutException>(() => t.ReadLine(10));
    }

    [Fact]
    public void An_amplifier_whose_output_relay_points_the_other_way_sees_its_power_come_back()
    {
        var bench = new VirtualBench { SwitchedRack = true };
        using var gen = new VirtualTransport(bench.GetInstrument("gen"));
        using var panel = new VirtualTransport(bench.GetInstrument("tsrsp"), lineFeedEndsReads: true);
        gen.Open(); panel.Open();
        panel.Write("WD0A9510");            // generator → 150 W amplifier, forward meter path
        panel.Write("WD049410");            // …but K12 sends the HIGH-band amplifier to the antenna
        gen.Write("FREQ 100e6"); gen.Write("POW 0"); gen.Write("OUTP ON");

        Assert.True(bench.SourceReachesAmplifier);
        Assert.False(bench.AmplifierReachesAntenna);
        Assert.True(bench.ReflectedW > 0.8 * bench.ForwardW);        // into an open relay
        Assert.True(bench.FieldVm < 1e-3);                           // and nothing in the chamber
    }

    // ── the margin itself: tight by default, adjustable on purpose, bounded ──

    [Theory]
    [InlineData(-5.9, false)]
    [InlineData(-6.1, true)]
    [InlineData(-60.0, true)]
    public void The_halt_sits_at_minus_6_dB_by_default(double offsetDb, bool halts)
    {
        var dog = new Watchdog(maxReflectedW: 25, maxForwardW: 150);
        dog.FeedAgainstExpectation(100 * Math.Pow(10, offsetDb / 10), 0, 100);
        Assert.Equal(halts, dog.State >= TripLevel.RfOff);
    }

    [Fact]
    public void A_zeroed_sensor_on_a_dead_line_halts_rather_than_being_skipped()
    {
        var dog = new Watchdog(25, 150);
        dog.FeedAgainstExpectation(-2e-9, 0, 100);   // slightly negative: a real NRVD at its noise floor
        Assert.Equal(TripLevel.RfOff, dog.State);
        Assert.Contains("nothing at all", dog.TripReason);
    }

    [Fact]
    public void A_template_may_move_the_halt_inside_its_bounds_and_the_watchdog_obeys_it()
    {
        var world = new TestWorld();
        var context = SetupContext.Resolve(world.Setup, world.Profiles, null);
        var dog = context.NewWatchdog(new SafetyMargins { UnderExpectationHaltDb = 12 });

        dog.FeedAgainstExpectation(100 * Math.Pow(10, -10.0 / 10), 0, 100);
        Assert.Equal(TripLevel.None, dog.State);
        dog.FeedAgainstExpectation(100 * Math.Pow(10, -12.5 / 10), 0, 100);
        Assert.Equal(TripLevel.RfOff, dog.State);
    }

    [Fact]
    public void A_wider_halt_counts_as_loosened_and_out_of_range_is_refused_never_clamped()
    {
        Assert.False(new SafetyMargins().IsLoosened);
        Assert.False(new SafetyMargins { UnderExpectationHaltDb = 4 }.IsLoosened);       // tighter is not loosened
        Assert.True(new SafetyMargins { UnderExpectationHaltDb = 10 }.IsLoosened);
        Assert.Contains("under-expectation halt", new SafetyMargins { UnderExpectationHaltDb = 10 }.Describe());

        Assert.NotEmpty(new SafetyMargins { UnderExpectationHaltDb = 25 }.Problems());
        Assert.NotEmpty(new SafetyMargins { UnderExpectationHaltDb = 2 }.Problems());
        Assert.NotEmpty(new SafetyMargins { UnderExpectationHaltDb = double.NaN }.Problems());
        Assert.NotEmpty(new SafetyMargins { UnderExpectationHaltDb = 4, ForwardToleranceDb = 5, OverExpectationTripDb = 8 }.Problems());
        Assert.Throws<ArgumentOutOfRangeException>(() => new Watchdog(25, 150, underExpectationHaltDb: 40));

        var world = new TestWorld();
        world.Template.Margins.UnderExpectationHaltDb = 40;
        var plan = world.BuildPlan();
        Assert.False(plan.IsRunnable);
        Assert.Contains(plan.Issues, i => i.Message.Contains("under-expectation halt"));
    }
}
