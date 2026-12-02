using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// Roadmap T-6: the simulated bench behaves the same as the rack in the ways that are important to the drivers.
/// The generator refuses what it cannot do. The unit of the meter changes its replies. A strict 488.2
/// instrument discards an unread reply and says so. The TS-RSP answers without EOI. The LSProbe answers NAN
/// until it has a frequency and a ready laser.
/// </summary>
public class VirtualBenchFidelityTests
{
    [Fact]
    public void The_generator_refuses_a_frequency_or_level_it_cannot_make_and_keeps_the_last_one()
    {
        var bench = new VirtualBench();
        var gen = bench.GetInstrument("gen");
        gen.Handle("FREQ 100E6");
        gen.Handle("POW -20");

        gen.Handle("FREQ 5E9");                                   // more than 3.3 GHz
        gen.Handle("POW 20");                                     // more than +13 dBm
        gen.Handle("POW -150");                                   // less than −140 dBm

        Assert.Equal(100e6, bench.FrequencyHz);
        Assert.Equal(-20, bench.LevelDbm);
        Assert.StartsWith("-222", gen.NextError());
        Assert.StartsWith("-222", gen.NextError());
        Assert.StartsWith("-222", gen.NextError());
    }

    private static DeviceProfile Meter(string unit) => new()
    {
        Name = "NRVD", Class = DeviceClass.PowerMeter, TransportUri = "virtual://meter",
        Quirks = { ["meterCh1Read"] = "MEAS1?", ["meterCh1Unit"] = unit, ["settleMs"] = "0" }
    };

    [Fact]
    public void AMPL_UNIT_changes_the_meters_replies_and_a_profile_that_disagrees_is_caught_at_rest()
    {
        var bench = new VirtualBench();
        bench.GetInstrument("meter").Handle("AMPL:UNIT DBM");     // the state in which EMC32 leaves the NRVD

        // the profile says watts, the meter answers dBm: the noise floor at rest shows the disagreement
        using (var wrong = new ScpiPowerMeter(Meter("W"), new VirtualTransport(bench.GetInstrument("meter"))))
        {
            wrong.Connect();
            Assert.Throws<SafetyException>(() => wrong.VerifyUnitAtRest(1));
        }

        // declared as dBm: the reading converts back to the same watts that the bench makes
        using var right = new ScpiPowerMeter(Meter("dBm"), new VirtualTransport(bench.GetInstrument("meter")));
        right.Connect();
        right.VerifyUnitAtRest(1);
        bench.GetInstrument("gen").Handle("POW -20");
        bench.GetInstrument("gen").Handle("OUTP ON");
        Assert.Equal(bench.MeterForwardW, right.ReadChannelW(1), bench.MeterForwardW * 1e-5);
        Assert.Equal("DBM", bench.GetInstrument("meter").Handle("AMPL:UNIT?"));
    }

    [Fact]
    public void A_strict_4882_instrument_discards_an_unread_reply_and_says_so()
    {
        var bench = new VirtualBench();
        var gen = bench.GetInstrument("gen");
        gen.InterruptsUnreadReplies = true;
        using var t = new VirtualTransport(gen);
        t.Open();

        t.Write("*IDN?");                                         // the reply is never read
        t.Write("SYST:ERR?");
        Assert.Equal("-410,\"Query INTERRUPTED\"", t.ReadLine(100));
    }

    [Fact]
    public async Task The_drivers_read_every_reply_a_whole_run_on_strict_instruments_raises_no_410()
    {
        var world = new TestWorld();
        world.Bench.GetInstrument("gen").InterruptsUnreadReplies = true;
        world.Bench.GetInstrument("meter").InterruptsUnreadReplies = true;

        var session = await new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20))
            .RunAsync(world.BuildPlan(), new TestSession { Operator = "t" });

        Assert.Equal("completed", session.Outcome);
        Assert.DoesNotContain(session.Events, e => e.Detail.Contains("-410"));
        Assert.Empty(world.Bench.GetInstrument("gen").Errors);
        Assert.Empty(world.Bench.GetInstrument("meter").Errors);
    }

    [Fact]
    public void The_TS_RSP_answers_without_EOI_so_only_a_line_feed_ended_read_sees_it()
    {
        var bench = new VirtualBench();
        using (var plain = TransportFactory.Create("virtual://tsrsp", bench))
        {
            plain.Open();
            var ex = Assert.Throws<TimeoutException>(() => plain.Query("*IDN?", 100));
            Assert.Contains("termchar=lf", ex.Message);
        }
        using var lf = TransportFactory.Create("virtual://tsrsp?termchar=lf", bench);
        lf.Open();
        Assert.Contains("IEC-TTL-INTERFACE", lf.Query("*IDN?", 100));
        Assert.Throws<TransportException>(() => TransportFactory.Create("virtual://tsrsp?termchar=cr", bench));
    }

    private static DeviceProfile LsProbe()
    {
        var profile = new DeviceProfile { Name = "LSProbe 935", Class = DeviceClass.FieldProbe, TransportUri = "virtual://lsprobe" };
        var packs = PackLibrary.LoadFrom(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "packs")));
        packs.Single(p => p.Name.StartsWith("LUMILOOP")).ApplyTo(profile);
        return profile;
    }

    [Fact]
    public void The_LSProbe_twin_answers_NAN_until_it_has_a_frequency_and_a_ready_laser()
    {
        var bench = new VirtualBench();
        bench.GetInstrument("gen").Handle("POW -20");
        bench.GetInstrument("gen").Handle("OUTP ON");
        using var probe = new ScpiFieldProbe(LsProbe(), TransportFactory.Create("virtual://lsprobe", bench));
        probe.Connect();

        Assert.True(probe.IsReady);
        Assert.True(double.IsNaN(probe.ReadVm()));                // no frequency was told yet: there is no compensated reading
        probe.SetFrequencyHz(100e6);
        Assert.Equal(bench.FieldVm, probe.ReadVm(), 1e-4);

        probe.SetFrequencyHz(10e9);                               // outside the calibrated 30 MHz to 8.2 GHz
        Assert.True(double.IsNaN(probe.ReadVm()));
        probe.SetFrequencyHz(100e6);

        bench.LsLaserEnabled = false;                             // the operator set the laser to off
        Assert.False(probe.IsReady);
        Assert.True(double.IsNaN(probe.ReadVm()));

        bench.LsLaserEnabled = true;
        bench.LsCalibrationInstalled = false;                     // the server has no data for this serial
        Assert.False(probe.IsReady);
        // the error queue of the server names the missing set, and the guard of the driver says it and does not read NAN as quiet
        var ex = Assert.Throws<ScpiException>(() => probe.ReadVm());
        Assert.Contains("No calibration data for FP935", ex.Message);
    }
}
