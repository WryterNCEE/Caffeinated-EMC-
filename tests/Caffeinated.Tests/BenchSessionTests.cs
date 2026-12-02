using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// Roadmap E-14: one start sequence for every run that keys RF — the playback, the calibration, the
/// gain survey and the linearity check all use <see cref="BenchSession"/>.
/// </summary>
public class BenchSessionTests
{
    [Fact]
    public void Start_identifies_then_switches_RF_off_parks_and_arms_the_signal_before_anything_else()
    {
        var world = new TestWorld();
        var gen = world.Bench.GetInstrument("gen");
        gen.Handle("POW 5");                                     // the state that a different program left
        gen.Handle("AM:STAT ON");
        gen.CommandLog.Clear();
        var events = new List<(string Type, string Detail)>();

        using var bench = new BenchSession(world.NewGenerator(), world.NewMeter(), (t, d) => events.Add((t, d)), "the test");
        bench.Start(Modulation.Cw());

        Assert.Equal(2, bench.Identities.Count);                  // generator, meter
        var log = gen.CommandLog;
        var off = log.IndexOf("OUTP OFF");
        var park = log.IndexOf("POW -60");
        var am = log.IndexOf("AM:STAT OFF");
        Assert.True(off >= 0 && off < park && park < am, string.Join(" | ", log));
        Assert.False(world.Bench.AmOn);
        Assert.Equal(-60, world.Bench.LevelDbm);
    }

    [Fact]
    public void A_routed_setup_without_a_switch_unit_is_refused_before_RF_and_units_are_checked_on_the_path()
    {
        var world = new TestWorld();
        using var bench = new BenchSession(world.NewGenerator(), world.NewMeter(), (_, _) => { }, "the test");
        bench.Start(Modulation.Cw());

        world.Setup.SwitchUnitProfileId = "panel";
        world.Setup.SwitchPaths = new List<string> { "SRC-LOW" };
        var ex = Assert.Throws<SafetyException>(() => bench.EnterSetup(world.Setup, runStart: true));
        Assert.Contains("the test did not get a switch unit", ex.Message);
        Assert.False(world.Bench.RfOn);

        world.Setup.SwitchUnitProfileId = null;
        world.Setup.SwitchPaths = new List<string>();
        Assert.Equal("", bench.EnterSetup(world.Setup, runStart: true)); // not routed: no message, and the units are checked
        Assert.Contains("MEAS1?", world.Bench.GetInstrument("meter").CommandLog);
    }

    [Fact]
    public void An_identify_that_left_an_error_is_logged_and_every_subscription_is_released()
    {
        var world = new TestWorld();
        // the profile of the meter does not drain on connect (the profile of the NRVD): the error shows at the read after *IDN?
        world.Bench.InjectError("meter", "-400,\"Query error\"");
        var generator = world.NewGenerator();
        var events = new List<(string Type, string Detail)>();

        using (var bench = new BenchSession(generator, world.NewMeter(), (t, d) => events.Add((t, d)), "the test"))
        {
            bench.Start(Modulation.Cw());
        }
        Assert.Contains(events, e => e.Type == "identify.error" && e.Detail.Contains("-400"));

        // released: a bus-recovery rung after the session does not go to its log now
        var before = events.Count;
        world.Bench.GetInstrument("gen").LateReplies = 1;
        try { generator.Identify(); } catch (Exception) { /* the outcome of the ladder is not important here */ }
        Assert.Equal(before, events.Count);
    }

    [Fact]
    public async Task A_calibration_now_records_the_instruments_it_used()
    {
        var world = new TestWorld();
        var events = new List<string>();
        var result = await new CalibrationRunner(world.NewGenerator(), world.NewMeter(), world.NewProbe(), world.Setup, maxDriveDbm: 15,
                new CalibrationOptions { EventSink = (t, d) => events.Add($"{t}|{d}") })
            .RunAsync(FrequencyList.LogSteps("cal", 80e6, 100e6, 5), 10.0, "X", "probe");

        Assert.True(result.Complete);
        Assert.Contains(events, e => e.StartsWith("cal.instrument|") && e.Contains("SML03-SIM"));
        Assert.Contains(events, e => e.StartsWith("cal.instrument|") && e.Contains("PROBE-SIM"));
    }
}
