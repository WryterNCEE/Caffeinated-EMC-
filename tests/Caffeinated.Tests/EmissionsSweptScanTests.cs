using System.Globalization;
using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>A swept (Smooth) prescan: one sweep across the band, and not a dwell at every step.</summary>
public partial class EmissionsRunTests
{
    /// <summary>The swept test band: a 50 kHz step, so the swept grid (span / (points − 1)) is the stepped grid and the staged emissions are on it.</summary>
    private static EmissionsTemplate Swept(double sweepTimeS = 0, Action<EmissionsBand>? edit = null) =>
        Template(b => { b.ScanType = EmissionsScanType.Swept; b.StepHz = 50e3; b.SweepTimeS = sweepTimeS; edit?.Invoke(b); });

    private static double Num(string reply) => double.Parse(reply.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture);

    private static double Sent(VirtualBench bench, string prefix) =>
        Num(bench.GetInstrument("mxe").CommandLog.Last(c => c.StartsWith(prefix, StringComparison.Ordinal))[prefix.Length..]);

    [Fact]
    public void A_swept_scan_is_set_up_by_points_and_sweep_time_and_asks_at_least_CISPR_16_2_3_Table_1()
    {
        var (bench, rx) = Twin();
        var s = EmiScanSettings.Of(Swept().Bands[0]);
        Assert.True(s.Swept);
        Assert.Equal(0.97, s.SweepTimeS, 6); // 1 ms for each MHz across 970 MHz: the 0.97 s of Table 1 for band C/D, the reference for estimates
        Assert.True(s.SweepTimeAuto);        // no sweep time in the band: the time is that of the receiver
        Assert.Equal("a sweep at the receiver's own sweep time (auto)", s.ExpectedText);
        Assert.Equal("approximately 16 s of dwell", EmiScanSettings.Of(Template().Bands[0]).ExpectedText);

        var rb = rx.PrepareScan(s);

        var log = bench.GetInstrument("mxe").CommandLog;
        Assert.Contains(":SENSe:FSCan:SCAN:TYPE SMOoth", log);
        Assert.Contains(":SENSe:FSCan:SCAN:CONTrol STPoints", log);
        Assert.Contains(":SENSe:FSCan:SCAN1:POINts 19401", log);
        Assert.Contains(":SENSe:FSCan:SCAN1:STIMe:AUTO ON", log);
        Assert.Contains(":SENSe:FSCan:SCAN1:TIME:AUTO ON", log);
        // the receiver sets the time: Scan Time Auto stays on and no time is written after it (item 1 of the lab's list, 2026-10-23); the time of the twin is 0.13 s
        Assert.DoesNotContain(log, c => c.StartsWith(":SENSe:FSCan:SCAN1:STIMe ", StringComparison.Ordinal));
        Assert.DoesNotContain(log, c => c.StartsWith(":SENSe:FSCan:SCAN1:STEP ") || c.StartsWith(":SENSe:FSCan:SCAN1:TIME "));
        Assert.Equal("SMO", rb.ScanType);
        Assert.True(rb.Swept);
        Assert.True(rb.SweepTimeAuto);
        Assert.True(rb.DwellAuto);
        Assert.InRange(rb.ScanTimeS, 0.13, 0.14);
        Assert.InRange(rb.AutoScanTimeS, 0.13, 0.14);
        Assert.Equal(50e3, rb.StepHz, 1);
        Assert.Equal(rb.ScanTimeS / 19400, rb.DwellS, 9); // the dwell for each point follows the sweep time (p.457)
        Assert.False(bench.Mxe.MeasUncal);
        Assert.Equal("+0,\"No error\"", bench.GetInstrument("mxe").Handle("SYST:ERR?"));
        // the stepped set-up still sends the step and the dwell, and never the points or a sweep time
        var (bench2, rx2) = Twin();
        var rb2 = rx2.PrepareScan(EmiScanSettings.Of(Template().Bands[0]));
        var log2 = bench2.GetInstrument("mxe").CommandLog;
        Assert.Contains(":SENSe:FSCan:SCAN:TYPE DISCrete", log2);
        Assert.Contains(":SENSe:FSCan:SCAN1:STEP 60000", log2);
        Assert.DoesNotContain(log2, c => c.Contains("POINts") || c.Contains("STIMe"));
        Assert.False(rb2.Swept);
        Assert.Equal(16.166, rb2.ScanTimeS, 3); // 1 ms × 16,166 steps
        Assert.Equal(0, rb2.AutoScanTimeS);
    }

    [Fact]
    public void The_receivers_own_sweep_time_wins_when_longer_and_a_templates_sweep_time_is_honoured_and_warned()
    {
        // the calibrated time of the receiver is 40× the usual time of the twin: 5.4 s — with auto, that is the time, read back; nothing is written over it
        var (bench, rx) = Twin();
        bench.Mxe.AutoScanTimeFactor = 40;
        var rb = rx.PrepareScan(EmiScanSettings.Of(Swept().Bands[0]));
        Assert.InRange(rb.AutoScanTimeS, 5.3, 5.5);
        Assert.Equal(rb.AutoScanTimeS, rb.ScanTimeS, 6);
        Assert.True(rb.SweepTimeAuto);
        Assert.DoesNotContain(bench.GetInstrument("mxe").CommandLog, c => c.StartsWith(":SENSe:FSCan:SCAN1:STIMe ", StringComparison.Ordinal));
        // a sweep time in the template: the longer of that time and the time of the receiver is written, and auto then reads back OFF
        var (benchT, rxT) = Twin();
        benchT.Mxe.AutoScanTimeFactor = 40;
        var rbT = rxT.PrepareScan(EmiScanSettings.Of(Swept(sweepTimeS: 2).Bands[0]));
        Assert.Equal(rbT.AutoScanTimeS, Sent(benchT, ":SENSe:FSCan:SCAN1:STIMe "), 6);
        Assert.False(rbT.SweepTimeAuto);
        Assert.False(rbT.DwellAuto); // p.461: "Auto Scan Time and Auto Dwell Time are always coupled"

        // a sweep time in the template that is less than the minimum of Table 1: a warning is given, and the time is asked for as the template says (never less than the time of the receiver)
        var fast = Swept(sweepTimeS: 0.5);
        var plan = EmissionsPlan.Check(fast, Factors, Limits);
        Assert.True(plan.Ok);
        Assert.Contains(plan.Warnings, w => w.Contains("a sweep of 0.5 s across the band is faster than CISPR 16-2-3 Table 1 allows") && w.Contains("a minimum of 0.97 s"));
        Assert.Contains(plan.Warnings, w => w.Contains("sees an emission only while the sweep passes its frequency"));
        var (bench2, rx2) = Twin();
        rx2.PrepareScan(EmiScanSettings.Of(fast.Bands[0]));
        Assert.Equal(0.5, Sent(bench2, ":SENSe:FSCan:SCAN1:STIMe "), 6);
        Assert.False(bench2.Mxe.MeasUncal);
        var (bench3, rx3) = Twin();
        rx3.PrepareScan(EmiScanSettings.Of(Swept(sweepTimeS: 0.05).Bands[0]));
        Assert.InRange(Sent(bench3, ":SENSe:FSCan:SCAN1:STIMe "), 0.13, 0.14); // the time of the receiver, not the 50 ms
        Assert.False(bench3.Mxe.MeasUncal);

        // no sweep time at all is the default; a negative sweep time is a problem, and an absurd sweep time is also a problem
        Assert.DoesNotContain(EmissionsPlan.Check(Swept(), Factors, Limits).Warnings, w => w.Contains("faster than CISPR 16-2-3 Table 1 allows"));
        Assert.Contains(EmissionsPlan.Check(Swept(sweepTimeS: -1), Factors, Limits).Problems, p => p.Contains("sweep time must be 0"));
        Assert.Contains(EmissionsPlan.Check(Swept(sweepTimeS: 5000), Factors, Limits).Problems, p => p.Contains("longer than the MXE's 4000 s"));
        // a stepped band gets neither the sweep warnings nor the caveat
        Assert.DoesNotContain(EmissionsPlan.Check(Template(), Factors, Limits).Warnings, w => w.Contains("sweep"));
    }

    [Fact]
    public void In_a_smooth_scan_a_step_given_directly_is_snapped_with_a_221_and_the_other_pairs_commands_are_refused()
    {
        // the manual (p.459): a step in a smooth scan snaps to a whole number of sweep points, with a -221 in the queue. Caffeinated EMC
        // sets the points as an alternative; the twin shows why
        var bench = new VirtualBench();
        var mxe = bench.GetInstrument("mxe");
        mxe.Handle(":SENSe:FSCan:SCAN:TYPE SMOoth");
        mxe.Handle(":SENSe:FSCan:SCAN:CONTrol SDWell");
        mxe.Handle(":SENSe:FSCan:SCAN1:STARt 30000000");
        mxe.Handle(":SENSe:FSCan:SCAN1:STOP 1000000000");
        mxe.Handle(":SENSe:FSCan:SCAN1:STEP 60000");
        Assert.StartsWith("-221", mxe.Handle("SYST:ERR?"));
        Assert.Equal(970e6 / 16167, Num(mxe.Handle(":SENSe:FSCan:SCAN1:STEP?")!), 1);
        mxe.Handle(":SENSe:FSCan:SCAN1:STEP 50000"); // 19,400 intervals exactly: no snap, no error
        Assert.Equal("+0,\"No error\"", mxe.Handle("SYST:ERR?"));

        // discrete: the step as given
        mxe.Handle(":SENSe:FSCan:SCAN:TYPE DISCrete");
        mxe.Handle(":SENSe:FSCan:SCAN1:STEP 60000");
        Assert.Equal("+0,\"No error\"", mxe.Handle("SYST:ERR?"));
        Assert.Equal(60e3, Num(mxe.Handle(":SENSe:FSCan:SCAN1:STEP?")!), 3);
        Assert.Equal("DISC", mxe.Handle(":SENSe:FSCan:SCAN:TYPE?"));

        // with Scan Time & Points the step and dwell are refused, and with Step Size & Dwell Time the points and scan time (p.451)
        mxe.Handle(":SENSe:FSCan:SCAN:CONTrol STPoints");
        mxe.Handle(":SENSe:FSCan:SCAN1:STEP 60000");
        Assert.StartsWith("-221", mxe.Handle("SYST:ERR?"));
        mxe.Handle(":SENSe:FSCan:SCAN1:TIME 0.001");
        Assert.StartsWith("-221", mxe.Handle("SYST:ERR?"));
        mxe.Handle(":SENSe:FSCan:SCAN1:POINts 19401");
        Assert.Equal("+0,\"No error\"", mxe.Handle("SYST:ERR?"));
        Assert.Equal(50e3, Num(mxe.Handle(":SENSe:FSCan:SCAN1:STEP?")!), 3);
        Assert.Equal("19401", mxe.Handle(":SENSe:FSCan:SCAN1:POINts?"));
        mxe.Handle(":SENSe:FSCan:SCAN:CONTrol SDWell");
        mxe.Handle(":SENSe:FSCan:SCAN1:POINts 1001");
        Assert.StartsWith("-221", mxe.Handle("SYST:ERR?"));
        mxe.Handle(":SENSe:FSCan:SCAN1:STIMe 1");
        Assert.StartsWith("-221", mxe.Handle("SYST:ERR?"));
        // no auto scan time in a discrete scan (p.461)
        mxe.Handle(":SENSe:FSCan:SCAN:CONTrol STPoints");
        mxe.Handle(":SENSe:FSCan:SCAN1:STIMe:AUTO ON");
        Assert.StartsWith("-221", mxe.Handle("SYST:ERR?"));
        // a smooth scan set faster than the time of the receiver is "Meas Uncal"
        mxe.Handle(":SENSe:FSCan:SCAN:TYPE SMOoth");
        mxe.Handle(":SENSe:FSCan:SCAN1:STIMe 0.01");
        Assert.Equal("+0,\"No error\"", mxe.Handle("SYST:ERR?"));
        Assert.True(bench.Mxe.MeasUncal);
    }

    [Fact]
    public void A_swept_run_finds_measures_and_judges_as_a_stepped_one_does_and_the_record_says_it_swept()
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.Emissions.Add(new VirtualEmission(100.0e6, Reading(40, "H"), Polarization: "H"));  // 3.5 dB less than 43.52
        bench.Mxe.Emissions.Add(new VirtualEmission(500.0e6, Reading(48, "V"), Polarization: "V"));  // 2 dB more than 46.02

        var run = new EmissionsRunner(Factors, Limits).Run(Swept(), rx, new Operator(bench.Mxe), new EmissionsRun());

        Assert.Equal("complete", run.Outcome);
        Assert.Equal("FAIL", run.Verdict);
        Assert.Equal(19401, run.Scans[0].Points.Count);
        Assert.Equal(3.52, Assert.Single(run.Finals, f => f.Polarization == "H").MarginDb, 2);
        Assert.Equal(-1.98, Assert.Single(run.Finals, f => f.Polarization == "V").MarginDb, 2);
        Assert.All(run.Scans, s =>
        {
            Assert.Equal("swept", s.Settings["scan_type"]);
            // the receiver sets the time: its own 0.13 s, recorded with both autos on (item 1 of the lab's list, 2026-10-23)
            Assert.InRange(double.Parse(s.Settings["scan_time_s"], CultureInfo.InvariantCulture), 0.13, 0.14);
            Assert.True(s.Settings.ContainsKey("receiver_calibrated_sweep_time_s"));
            Assert.Equal("on", s.Settings["sweep_time_auto"]);
            Assert.Equal("on", s.Settings["dwell_auto"]);
        });
        Assert.Contains(run.Warnings, w => w.Contains("sees an emission only while the sweep passes"));
        Assert.Single(run.Warnings, w => w.Contains("left to the receiver (auto") && w.Contains("under CISPR 16-2-3 Table 1's 0.97 s")); // one time, for the band
        Assert.Equal("stepped", new EmissionsRunner(Factors, Limits).Run(Template(), Twin().Rx, new Operator(), new EmissionsRun()).Scans[0].Settings["scan_type"]);
    }

    [Fact]
    public void The_minimum_scan_time_follows_Table_1_band_by_band_and_a_swept_moving_prescan_is_minutes_not_an_hour()
    {
        Assert.Equal(0.97, EmissionsPlan.CisprMinimumScanTimeS(30e6, 1e9), 9);
        Assert.Equal(2.985, EmissionsPlan.CisprMinimumScanTimeS(150e3, 30e6), 9);
        Assert.Equal(14.1, EmissionsPlan.CisprMinimumScanTimeS(9e3, 150e3), 9);
        Assert.Equal(6.2, EmissionsPlan.CisprMinimumScanTimeS(1.8e9, 8e9), 9);  // the C/D rate, also used above 1 GHz
        Assert.Equal(5.085, EmissionsPlan.CisprMinimumScanTimeS(100e3, 1e6), 9); // across bands A and B: the parts are added
        Assert.Equal(0, EmissionsPlan.CisprMinimumScanTimeS(1e9, 30e6));

        var stepped = Template().Bands[0];
        Assert.Equal(16167 * 0.006, stepped.EstimatedScanS, 6);
        var swept = Swept().Bands[0];
        Assert.Equal(1.97, swept.EstimatedScanS, 6);

        // 16 positions, both polarisations: stepped is most of an hour and this is said; swept is approximately a minute
        var heights = new[] { 1.0, 2, 3, 4 };
        var angles = new[] { 0.0, 90, 180, 270 };
        Assert.Contains(EmissionsPlan.Check(Moving(heights, angles), Factors, Limits).Warnings, w => w.Contains("min of scan time"));
        var fast = Moving(heights, angles, b => { b.ScanType = EmissionsScanType.Swept; b.StepHz = 50e3; });
        Assert.DoesNotContain(EmissionsPlan.Check(fast, Factors, Limits).Warnings, w => w.Contains("min of scan time"));
    }
}
