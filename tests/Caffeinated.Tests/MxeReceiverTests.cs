using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Keysight;
using Caffeinated.Drivers.Virtual;

namespace Caffeinated.Tests;

public class MxeReceiverTests
{
    private static DeviceProfile Profile(params (string Key, string Value)[] quirks)
    {
        var p = new DeviceProfile { Name = "MXE", Class = DeviceClass.EmiReceiver, Model = "Keysight N9038A MXE", TransportUri = "virtual://mxe" };
        foreach (var (k, v) in quirks) p.Quirks[k] = v;
        return p;
    }

    private static (VirtualBench Bench, MxeReceiver Receiver) Connected(DeviceProfile? profile = null)
    {
        var bench = new VirtualBench();
        var receiver = new MxeReceiver(profile ?? Profile(), TransportFactory.Create("virtual://mxe", bench));
        receiver.Connect();
        return (bench, receiver);
    }

    [Fact]
    public void A_snapshot_in_EMI_mode_reads_scan_detector_and_the_meter_at_the_marker()
    {
        var (bench, rx) = Connected();
        bench.Mxe.ScanStartHz = 30e6;
        bench.Mxe.ScanStopHz = 1e9;
        bench.Mxe.ScanRbwHz = 120e3;
        bench.Mxe.FinalDetector = "QPE";
        bench.Mxe.FinalDwellS = 5;
        bench.Mxe.Emissions.Add(new VirtualEmission(106.26e6, 46.27));
        bench.Mxe.MarkerHz = 106.26e6; // on the emission: the resolution filter of the twin reads lower away from it, as a real filter does

        var s = rx.ReadSnapshot();

        Assert.StartsWith("Keysight Technologies,N9038A", s.Idn);
        Assert.True(s.InEmiMode);
        Assert.Equal(new ScanSetup(30e6, 1e9, 120e3), s.Scan);
        Assert.Equal("QPE", s.FinalDetector);
        Assert.Equal(5, s.FinalDwellS);
        Assert.Equal(106.26e6, s.Marker!.FrequencyHz);
        Assert.Equal(46.27, s.Marker.Level.ToDbuv(), 2);
    }

    [Fact]
    public void It_only_ever_sends_its_declared_queries()
    {
        var (bench, rx) = Connected();
        rx.ReadSnapshot();
        bench.Mxe.Mode = "SA";
        rx.ReadSnapshot();

        var sent = bench.GetInstrument("mxe").CommandLog;
        Assert.NotEmpty(sent);
        Assert.All(sent, c => Assert.Contains(c, MxeReceiver.Queries));
        Assert.All(sent, c => Assert.EndsWith("?", c)); // a query, never a setting
    }

    [Fact]
    public void In_SA_mode_the_scan_table_is_refused_by_the_driver_before_the_receiver_is_asked()
    {
        var (bench, rx) = Connected();
        bench.Mxe.Mode = "SA";

        var ex = Assert.Throws<ScpiException>(() => rx.ReadScan());
        Assert.Contains("SA mode", ex.Message);
        Assert.DoesNotContain(bench.GetInstrument("mxe").CommandLog, c => c.Contains("FSCAN"));

        // the analyzer marker still reads, and the snapshot has no scan table
        bench.Mxe.MarkerHz = 2.4e9;
        bench.Mxe.Emissions.Add(new VirtualEmission(2.4e9, 60));
        var s = rx.ReadSnapshot();
        Assert.Null(s.Scan);
        Assert.Equal(60, s.Marker!.Level.ToDbuv(), 2);
    }

    [Fact]
    public void A_reading_in_dBm_converts_across_50_ohm_and_an_unknown_unit_is_refused()
    {
        Assert.Equal(-50 + 106.9897, new ReceiverLevel(-50, "DBM").ToDbuv(), 4);
        Assert.Throws<ScpiException>(() => new ReceiverLevel(30, "DBUA").ToDbuv());

        var (bench, rx) = Connected();
        bench.Mxe.Unit = "DBM";
        bench.Mxe.Emissions.Add(new VirtualEmission(100e6, 40));
        bench.Mxe.MarkerHz = 100e6;
        var marker = rx.ReadMarker();
        Assert.Equal("DBM", marker.Level.Unit);
        Assert.Equal(40, marker.Level.ToDbuv(), 2);
    }

    [Fact]
    public void A_scan_table_whose_stop_is_below_its_start_is_said_not_tidied()
    {
        // TDK left this receiver in that condition in 2020: stop 18 MHz, start 3.6 GHz
        var (bench, rx) = Connected();
        bench.Mxe.ScanStartHz = 3.6e9;
        bench.Mxe.ScanStopHz = 18e6;

        var ex = Assert.Throws<ScpiException>(() => rx.ReadScan());
        Assert.Contains("stop is not above its start", ex.Message);
    }

    [Fact]
    public void A_reply_the_error_queue_disowns_is_not_a_reading()
    {
        var (bench, rx) = Connected();
        bench.InjectError("mxe", "-221,\"Settings conflict\"");

        var ex = Assert.Throws<ScpiException>(() => rx.ReadMode());
        Assert.Contains("Settings conflict", ex.Message);
    }

    [Fact]
    public void A_profile_that_asks_for_init_commands_or_a_drain_is_refused_at_connect()
    {
        var bench = new VirtualBench();
        var withInit = new MxeReceiver(Profile(("init1", "*RST")), TransportFactory.Create("virtual://mxe", bench));
        Assert.Throws<SafetyException>(() => withInit.Connect());
        var withDrain = new MxeReceiver(Profile(("drainErrorQueueOnConnect", "true")), TransportFactory.Create("virtual://mxe", bench));
        Assert.Throws<SafetyException>(() => withDrain.Connect());
        Assert.Empty(bench.GetInstrument("mxe").CommandLog);
    }

    // ---- the twin itself ----

    [Fact]
    public void The_twin_answers_in_the_receivers_style_and_keeps_TDKs_setters()
    {
        var bench = new VirtualBench();
        var mxe = bench.GetInstrument("mxe");

        Assert.Equal("+1.200000000E+05", mxe.Handle(":SENSE:FSCAN:SCAN1:BANDWIDTH:RESOLUTION?"));
        mxe.Handle(":SENSE:FSCAN:FINAL:DETECTOR1 POSITIVE");
        Assert.Equal("POS", mxe.Handle(":SENSE:FSCAN:FINAL:DETECTOR1?"));
        mxe.Handle(":CALC:FSCAN:MARKER:X 7320.1620000 MHZ");
        Assert.Equal(7320.162e6, double.Parse(mxe.Handle(":CALC:FSCAN:MARKER:X?")!, System.Globalization.CultureInfo.InvariantCulture), 3);

        mxe.Handle(":INSTRUMENT:SELECT SA");
        mxe.Handle(":SENSE:FSCAN:SCAN1:START 30 MHZ");
        Assert.StartsWith("-113", mxe.NextError());
        Assert.Equal("+0,\"No error\"", mxe.Handle("SYST:ERR?"));
    }

    [Fact]
    public void The_twin_is_not_on_the_simulated_bus()
    {
        Assert.DoesNotContain("mxe", new VirtualBench().InstrumentNames);
    }

    [Fact]
    public void The_shipped_pack_matches_the_receiver_and_carries_no_init_commands()
    {
        var pack = Caffeinated.Data.PackLibrary.LoadFrom(Caffeinated.Data.PackLibrary.ShippedDirectory)
            .Single(p => p.Class == DeviceClass.EmiReceiver);
        Assert.True(pack.Matches("Keysight Technologies,N9038A,MY00000000,A.26.10"));
        var profile = Profile();
        profile.Quirks.Clear();
        pack.ApplyTo(profile);
        Assert.Empty(profile.InitCommands());
    }
}
