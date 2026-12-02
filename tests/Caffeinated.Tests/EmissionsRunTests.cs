using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Keysight;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

public partial class EmissionsRunTests
{
    // ---- a small lab: flat factors, the FCC class B 3 m limit, one band ----

    private static EmissionsFactor Flat(string name, EmissionsFactorKind kind, double db) => new()
    {
        Name = name, Kind = kind, Points = { new CorrectionPoint(20e6, db), new CorrectionPoint(1.1e9, db) }
    };

    private static readonly Dictionary<string, EmissionsFactor> Factors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AF (H)"] = Flat("AF (H)", EmissionsFactorKind.AntennaFactor, 15),
        ["AF (V)"] = Flat("AF (V)", EmissionsFactorKind.AntennaFactor, 16),
        ["Cable"] = Flat("Cable", EmissionsFactorKind.CableLoss, 2),
        ["Preamp"] = Flat("Preamp", EmissionsFactorKind.PreampGain, 24),
    };

    private static readonly Dictionary<string, LimitLine> Limits = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Class B"] = new LimitLine
        {
            Name = "Class B",
            Points = { new(30e6, 40), new(88e6, 40), new(88e6, 43.52), new(216e6, 43.52), new(216e6, 46.02), new(960e6, 46.02), new(960e6, 53.98), new(1e9, 53.98) }
        }
    };

    private static EmissionsTemplate Template(Action<EmissionsBand>? edit = null)
    {
        var band = new EmissionsBand
        {
            Name = "30-1000", StartHz = 30e6, StopHz = 1e9, RbwHz = 120e3, StepHz = 60e3, DwellS = 0.001, AttenuationDb = 10,
            AntennaFactor = "AF", Factors = { "Cable", "Preamp" }, ScanLimitName = "Class B",
            Finals = { new EmissionsFinal { Detector = EmissionsDetector.QuasiPeak, LimitName = "Class B", DwellS = 1 } },
        };
        edit?.Invoke(band);
        return new EmissionsTemplate { Name = "test", Bands = { band } };
    }

    private sealed class Operator(VirtualMxe? mxe = null, int stopAt = int.MaxValue) : IEmissionsOperator
    {
        public List<string> Asked { get; } = new();
        public bool ConfirmPosition(EmissionsBand band, string polarization)
        {
            Asked.Add(polarization);
            if (mxe is not null) mxe.AntennaPolarization = polarization;
            return Asked.Count <= stopAt;
        }
        /// <summary>The run moved the mast of the twin and turned its antenna: the receiver twin sees the polarisation that the run set.</summary>
        public void Positioned(EmissionsBand band, string polarization, EmissionsScanPosition position, int index, int count)
        {
            if (mxe is not null) mxe.AntennaPolarization = polarization;
        }
        public void Progress(string message) { }
    }

    private static (VirtualBench Bench, MxeScanner Rx) Twin()
    {
        var bench = new VirtualBench();
        var profile = new DeviceProfile { Name = "MXE", Class = DeviceClass.EmiReceiver, TransportUri = "virtual://mxe", Quirks = { ["settleMs"] = "0" } };
        var rx = new MxeScanner(profile, TransportFactory.Create("virtual://mxe", bench));
        rx.Connect();
        return (bench, rx);
    }

    /// <summary>The reading at the receiver that corrects to <paramref name="level"/> through AF + 2 − 24.</summary>
    private static double Reading(double level, string pol) => level - (pol == "V" ? 16 : 15) - 2 + 24;

    // ---- the plan ----

    [Fact]
    public void A_good_template_passes_the_plan_and_resolves_the_antenna_factor_per_polarisation()
    {
        var plan = EmissionsPlan.Check(Template(), Factors, Limits);
        Assert.True(plan.Ok, string.Join("; ", plan.Problems));
        Assert.Equal("AF (V)", EmissionsPlan.Resolve(Template().Bands[0], "V", Factors, Limits)!.AntennaFactor!.Name);
    }

    [Theory]
    [InlineData("missing factor")]
    [InlineData("low attenuation")]
    [InlineData("no coverage")]
    [InlineData("three EMI detectors")]
    [InlineData("af among losses")]
    public void The_plan_refuses_what_would_make_a_wrong_or_unsafe_run(string what)
    {
        var t = Template(b =>
        {
            switch (what)
            {
                case "missing factor": b.Factors.Add("No such cable"); break;
                case "low attenuation": b.AttenuationDb = 0; break;
                case "no coverage": b.StopHz = 1.2e9; break;
                case "three EMI detectors":
                    b.Finals.Add(new EmissionsFinal { Detector = EmissionsDetector.CisprAverage, LimitName = "Class B" });
                    b.Finals.Add(new EmissionsFinal { Detector = EmissionsDetector.CisprRms, LimitName = "Class B" });
                    break;
                case "af among losses": b.Factors.Add("AF (H)"); break;
            }
        });
        Assert.False(EmissionsPlan.Check(t, Factors, Limits).Ok);
    }

    [Fact]
    public void Low_attenuation_runs_only_when_the_template_says_so_on_purpose()
    {
        var t = Template(b => b.AttenuationDb = 6);
        Assert.False(EmissionsPlan.Check(t, Factors, Limits).Ok);
        t.AllowLowAttenuation = true;
        Assert.True(EmissionsPlan.Check(t, Factors, Limits).Ok);
    }

    [Fact]
    public void A_step_wider_than_half_the_bandwidth_is_warned()
    {
        var plan = EmissionsPlan.Check(Template(b => b.StepHz = 100e3), Factors, Limits);
        Assert.True(plan.Ok);
        Assert.Contains(plan.Warnings, w => w.Contains("half the"));
    }

    // ---- peaks ----

    [Fact]
    public void Peaks_are_the_emissions_closest_to_the_limit_not_noise_and_not_two_of_one()
    {
        var trace = new List<EmissionsPoint>();
        for (var i = 0; i < 1000; i++)
        {
            var hz = 30e6 + i * 100e3;
            var level = 10 + 0.5 * Math.Sin(i); // ripple
            if (i is 200 or 201) level = 35;      // one emission, two points wide
            if (i == 205) level = 33;             // its skirt, inside the spacing
            if (i == 600) level = 38;
            if (i == 900) level = 15;             // far less than the limit: outside the threshold
            trace.Add(new EmissionsPoint(hz, level, level, 40));
        }

        var peaks = EmissionsPeaks.Find(trace, max: 10, spacingHz: 1.2e6, excursionDb: 6, thresholdDb: 20);

        Assert.Equal(new[] { 30e6 + 200 * 100e3, 30e6 + 600 * 100e3 }, peaks.Select(p => p.Hz));
    }

    // ---- the driver against the twin ----

    [Fact]
    public void PrepareScan_sets_up_EMI_mode_and_reads_every_setting_back()
    {
        var (bench, rx) = Twin();
        bench.Mxe.Mode = "SA";

        var rb = rx.PrepareScan(EmiScanSettings.Of(Template().Bands[0]));

        Assert.Equal("EMI", rb.Mode);
        Assert.Equal(120e3, rb.RbwHz);
        Assert.Equal(60e3, rb.StepHz);
        Assert.Equal(10, rb.AttenuationDb);
        Assert.Equal("POS", rb.Detector);
        Assert.Single(bench.Mxe.Ranges, r => r.On);
    }

    [Fact]
    public void The_scan_the_preset_starts_is_stopped_before_any_scan_setting_is_sent()
    {
        // the lab's MXE, 2026-10-20: "-221, Settings conflict; Function not available while measurement is running",
        // three times — after the preset the scan still runs, and single alone lets it continue (manual p.573)
        var (bench, rx) = Twin();
        rx.PrepareScan(EmiScanSettings.Of(Template().Bands[0]));

        Assert.Equal(0, bench.Mxe.RefusedWhileRunning);
        Assert.False(bench.Mxe.ScanRunning);
        var log = bench.GetInstrument("mxe").CommandLog.ToList();
        int At(string c) => log.FindIndex(x => x.Equals(c, StringComparison.Ordinal));
        Assert.True(At(":CONFigure:FSCan") < At(":INITiate2:CONTinuous OFF"));
        Assert.True(At(":INITiate2:CONTinuous OFF") < At(":SENSe:FSCan:SCAN:ABORt")); // single first: when no scan runs, it would start one
        Assert.True(At(":SENSe:FSCan:SCAN:ABORt") < At(":SENSe:EMC:STANdard CISPr"));
        Assert.True(At(":SENSe:FSCan:SCAN:ABORt") < At(":SENSe:FSCan:SEQuence SCAN"));
    }

    [Fact]
    public void While_a_scan_runs_the_twin_refuses_scan_settings_as_the_MXE_does()
    {
        var (bench, _) = Twin();
        var mxe = bench.GetInstrument("mxe");
        mxe.Handle(":CONFigure:FSCan");
        mxe.Handle(":SENSe:FSCan:SEQuence SCAN");
        mxe.Handle(":SENSe:EMC:STANdard CISPr");
        Assert.Equal("-221,\"Settings conflict; Function not available while measurement is running;:SENSe:FSCan:SEQuence SCAN\"", mxe.Handle("SYST:ERR?"));
        Assert.StartsWith("-221", mxe.Handle("SYST:ERR?")); // that of the EMC standard
        Assert.Equal("+0,\"No error\"", mxe.Handle("SYST:ERR?"));
        Assert.Equal(2, bench.Mxe.RefusedWhileRunning);

        // when no scan runs, single STARTS one (p.573); Stop stops it, and the settings are accepted
        mxe.Handle(":SENSe:FSCan:SCAN:ABORt");
        mxe.Handle(":INITiate2:CONTinuous ON");
        mxe.Handle(":INITiate2:CONTinuous OFF");
        Assert.True(bench.Mxe.ScanRunning);
        mxe.Handle(":ABORt");
        mxe.Handle(":SENSe:FSCan:SEQuence SCAN");
        Assert.False(bench.Mxe.ScanRunning);
        Assert.Equal(2, bench.Mxe.RefusedWhileRunning);
    }

    [Fact]
    public void A_bandwidth_the_receiver_rounds_is_refused_not_recorded_as_asked()
    {
        var (_, rx) = Twin();
        var ex = Assert.Throws<ScpiException>(() => rx.PrepareScan(EmiScanSettings.Of(Template(b => b.RbwHz = 100e3).Bands[0])));
        Assert.Contains("resolution bandwidth reads back 120000", ex.Message);
    }

    [Fact]
    public void A_setting_the_receiver_refuses_stops_the_setup()
    {
        var (_, rx) = Twin();
        var ex = Assert.Throws<ScpiException>(() => rx.PrepareScan(EmiScanSettings.Of(Template(b => b.AttenuationDb = 80).Bands[0])));
        Assert.Contains("-222", ex.Message);
    }

    [Fact]
    public void An_aligning_receiver_is_not_taken_over()
    {
        var (bench, rx) = Twin();
        bench.Mxe.Aligning = true;
        Assert.Throws<ScpiException>(() => rx.EnsureIdle());
    }

    [Fact]
    public void A_scan_returns_one_reading_per_step_and_the_meters_read_each_detector()
    {
        var (bench, rx) = Twin();
        bench.Mxe.Emissions.Add(new VirtualEmission(300e6, 50, QpBelowPeakDb: 6, AvgBelowPeakDb: 20));
        var s = EmiScanSettings.Of(Template().Bands[0]);
        rx.PrepareScan(s);

        var trace = rx.RunScan(s);
        Assert.Equal(s.Points, trace.Count);
        Assert.InRange(trace.Single(p => Math.Abs(p.Hz - 300e6) < 1).Dbuv, 49.4, 50.6); // the trace ripple of the twin is ±0.5 dB

        var m = rx.Measure(300e6, s, 1);
        Assert.Equal((50.0, 44.0, 30.0), (m.PeakDbuv, m.QuasiPeakDbuv, m.CisprAverageDbuv));
    }

    // ---- the receiver's own amplitude corrections ----

    [Fact]
    public void Receiver_corrections_left_on_are_switched_off_for_the_scan_and_put_back_at_the_end()
    {
        var (bench, rx) = Twin();
        bench.Mxe.CorrectionSetDb[1] = 10;          // set 2 adds 10 dB: an antenna factor that a person loaded into the MXE
        bench.Mxe.CorrectionSetOn[1] = true;
        bench.Mxe.CorrectionsApplied = true;
        bench.Mxe.Emissions.Add(new VirtualEmission(300e6, 50));
        var s = EmiScanSettings.Of(Template().Bands[0]);

        var rb = rx.PrepareScan(s);
        Assert.True(rb.CorrectionsWereOn);
        Assert.Contains("set(s) 2 on", rb.Corrections);
        Assert.False(bench.Mxe.CorrectionsApplied);

        var trace = rx.RunScan(s);
        Assert.InRange(trace.Single(p => Math.Abs(p.Hz - 300e6) < 1).Dbuv, 49.4, 50.6); // not 60: the factors of Caffeinated EMC are the only factors
        Assert.Equal(50, rx.Measure(300e6, s, 1).PeakDbuv, 6);

        var note = rx.Release();
        Assert.True(bench.Mxe.CorrectionsApplied); // back as TDK left it
        Assert.Contains("back to on", note);
    }

    [Fact]
    public void A_run_on_a_receiver_with_corrections_on_reads_the_same_and_says_what_it_did()
    {
        Assert.Equal(-1.98, RunWithCorrections(on: false).Finals.Single(f => !f.Pass).MarginDb, 2);

        var run = RunWithCorrections(on: true);

        Assert.Equal(-1.98, run.Finals.Single(f => !f.Pass).MarginDb, 2); // the same level: no double counting
        Assert.Contains(run.Warnings, w => w.Contains("amplitude corrections of its own on"));
        Assert.Contains(run.Warnings, w => w.Contains("back to on at the end of the run"));
        Assert.All(run.Scans, s => Assert.Contains("switched off for the scan", s.Settings["receiver_corrections"]));
    }

    private EmissionsRun RunWithCorrections(bool on)
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.Emissions.Add(new VirtualEmission(500.04e6, Reading(48, "V"), Polarization: "V"));
        bench.Mxe.CorrectionSetDb[0] = 7;
        bench.Mxe.CorrectionSetOn[0] = on;
        bench.Mxe.CorrectionsApplied = on;
        return new EmissionsRunner(Factors, Limits).Run(Template(), rx, new Operator(bench.Mxe), new EmissionsRun());
    }

    [Fact]
    public void Corrections_that_are_off_stay_off_and_nothing_is_restored()
    {
        var (bench, rx) = Twin();
        var rb = rx.PrepareScan(EmiScanSettings.Of(Template().Bands[0]));
        Assert.Equal("off", rb.Corrections);
        Assert.Equal("", rx.Release());
        Assert.False(bench.Mxe.CorrectionsApplied);
    }

    [Fact]
    public void Firmware_with_four_correction_sets_is_read_without_failing()
    {
        var (bench, rx) = Twin();
        bench.Mxe.CorrectionSetCount = 4;
        bench.Mxe.CorrectionSetOn[3] = true;
        bench.Mxe.CorrectionsApplied = true;

        var rb = rx.PrepareScan(EmiScanSettings.Of(Template().Bands[0]));
        Assert.Contains("set(s) 4 on", rb.Corrections);
    }

    // ---- a trace that is provably this scan's ----

    [Fact]
    public void A_receiver_whose_OPC_answers_before_the_trace_is_written_is_waited_for()
    {
        var (bench, rx) = Twin();
        bench.Mxe.ScanLagFetches = 3;
        bench.Mxe.Emissions.Add(new VirtualEmission(300e6, 50));
        var s = EmiScanSettings.Of(Template().Bands[0]);
        rx.PrepareScan(s);

        var trace = rx.RunScan(s);

        Assert.Equal(2, rx.LastScanRefetches);
        Assert.DoesNotContain(trace, p => p.Dbuv < -100);
        Assert.InRange(trace.Single(p => Math.Abs(p.Hz - 300e6) < 1).Dbuv, 49.4, 50.6);
    }

    [Fact]
    public void The_previous_polarisations_trace_can_never_be_fetched_as_this_one()
    {
        var (bench, rx) = Twin();
        bench.Mxe.Emissions.Add(new VirtualEmission(300e6, 50, Polarization: "H"));
        var s = EmiScanSettings.Of(Template().Bands[0]);
        rx.PrepareScan(s);
        rx.RunScan(s); // H: a complete, good trace is now in trace 1

        // V: the scan does not run. The frequencies and the point count are the same — without the mark, the H trace would be accepted as the V trace
        bench.Mxe.AntennaPolarization = "V";
        bench.Mxe.ScanNeverWritesTrace = true;
        rx.FreshTraceTimeout = TimeSpan.FromMilliseconds(300);

        // every point still holds the mark: the scan is not complete — it is waited for, then refused
        var ex = Assert.Throws<ScpiException>(() => rx.RunScan(s));
        Assert.Contains("the scan never wrote", ex.Message);
        Assert.Contains($"{s.Points} of {s.Points}", ex.Message);
    }

    [Fact]
    public void A_range_of_more_than_40001_points_is_refused_by_the_plan_and_caught_at_the_receiver_when_it_slips_through()
    {
        // the lab's MXE, 2026-10-21: 1.8–8 GHz at a 60 kHz step (103,334 points) was accepted setting by setting, the
        // receiver set range 1 to off without an error, and the scan ran 96 s and wrote nothing
        var wide = Template(b => { b.StartHz = 1.8e9; b.StopHz = 8e9; b.RbwHz = 1e6; b.StepHz = 60e3; });
        var plan = EmissionsPlan.Check(wide, Factors, Limits);
        Assert.Contains(plan.Problems, p => p.Contains("103,334 scan points") && p.Contains("a maximum of 40,001") && p.Contains("a minimum step of 155 kHz"));
        Assert.True(EmissionsPlan.Check(Template(b => { b.StartHz = 1.8e9; b.StopHz = 8e9; b.RbwHz = 1e6; b.StepHz = 155e3; }), Factors, Limits)
            .Problems.All(p => !p.Contains("scan points")));

        var (bench, rx) = Twin();
        var s = new EmiScanSettings(1.8e9, 8e9, 1e6, 60e3, 0.001, 10, EmissionsDetector.Peak);
        var ex = Assert.Throws<ScpiException>(() => rx.PrepareScan(s));
        Assert.Contains("range 1 reads back OFF", ex.Message);
        Assert.Contains("103,334", ex.Message);
        Assert.False(bench.Mxe.Ranges[0].On);
        Assert.Equal(1.8e9, bench.Mxe.Ranges[0].StartHz); // the settings themselves read back as set, as on the real unit
    }

    [Fact]
    public void A_trace_the_scan_never_wrote_is_known_at_once_by_its_frequencies_or_its_no_data_values()
    {
        // the trace of the previous scan, and a "scan" with no range on: every point becomes the "no data" of the receiver
        var (bench, rx) = Twin();
        var s = EmiScanSettings.Of(Template().Bands[0]);
        rx.PrepareScan(s);
        rx.RunScan(s);
        bench.Mxe.Ranges[0].On = false;
        rx.FreshTraceTimeout = TimeSpan.FromSeconds(30); // not waited for
        var ex = Assert.Throws<ScpiException>(() => rx.RunScan(s));
        Assert.Contains("wrote nothing", ex.Message);
        Assert.Contains("no data", ex.Message);
        Assert.Equal(0, rx.LastScanRefetches);

        // the frequencies of the previous scan under a scan of a different band: said at the first fetch
        var (bench2, rx2) = Twin();
        rx2.PrepareScan(s);
        rx2.RunScan(s);
        var other = new EmiScanSettings(1e9, 6e9, 1e6, 500e3, 0.001, 10, EmissionsDetector.Peak);
        bench2.Mxe.ScanNeverWritesTrace = true; // the trace keeps 30–1000 MHz
        rx2.PrepareScan(other);
        var ex2 = Assert.Throws<ScpiException>(() => rx2.RunScan(other));
        Assert.Contains("the trace is for 30–", ex2.Message);
        Assert.Contains("not the 1000–6000 MHz", ex2.Message);
        Assert.Contains("the trace of the previous scan", ex2.Message);

        // −893.01 dBµV (−1000 dBm) is "no data", counted separately from the 9.91e37 points
        var pairs = MxeScanner.ParsePairs("3.0E+07,-8.930103000E+02,3.1E+07,9.91E+37,3.2E+07,12.5", out var unwritten, out var noData);
        Assert.Equal((1, 1), (unwritten, noData));
        Assert.Equal((3.2e7, 12.5), pairs.Single());
        Assert.Equal(2, MxeScanner.ParsePairs("3.0E+07,-8.930103000E+02,3.1E+07,9.91E+37", out var both).Count == 0 ? both : -1);

        // range 1 is set up while off and set to on last: the step of the previous scan never meets the span of this scan
        var log = bench2.GetInstrument("mxe").CommandLog;
        var off = log.LastIndexOf(":SENSe:FSCan:SCAN1:STATe OFF");
        var on = log.LastIndexOf(":SENSe:FSCan:SCAN1:STATe ON");
        var step = log.LastIndexOf(":SENSe:FSCan:SCAN1:STEP 500000");
        Assert.True(off < step && step < on, string.Join(" | ", log.Where(c => c.Contains("SCAN1"))));
    }

    [Fact]
    public void A_receiver_that_refuses_the_trace_mark_stops_the_scan_before_it_starts()
    {
        var (bench, rx) = Twin();
        var s = EmiScanSettings.Of(Template().Bands[0]);
        rx.PrepareScan(s);
        bench.Mxe.RefusesTraceWrite = true;

        var ex = Assert.Throws<ScpiException>(() => rx.RunScan(s));
        Assert.Contains("the marks on trace 1", ex.Message);
        Assert.Equal(0, bench.Mxe.ScansRun);
    }

    [Fact]
    public void The_mark_fits_the_trace_as_it_is_and_a_scan_of_another_length_is_still_refused()
    {
        var (bench, rx) = Twin();
        var s = EmiScanSettings.Of(Template().Bands[0]);
        rx.PrepareScan(s);
        // the aborted scan of the preset left its own trace: the mark is written to ITS length (the lab's MXE refused the
        // length of this scan with -222 "Invalid list data", 2026-10-20)
        var left = bench.Mxe.Trace1.Count;
        Assert.NotEqual(s.Points, left);
        var log = bench.GetInstrument("mxe").CommandLog;
        rx.RunScan(s);
        var mark = Assert.Single(log, c => c.StartsWith(":TRACe:FSCan:DATA TRACE1,", StringComparison.Ordinal));
        Assert.Equal(left, mark.Split(',').Length - 1);
        Assert.Contains(":TRACe:FSCan:DATA? TRACE1", log);

        // a step changed without the knowledge of Caffeinated EMC: the scan runs, and its trace is refused because of its length
        bench.Mxe.Ranges[0].StepHz = 120e3;
        var ex = Assert.Throws<ScpiException>(() => rx.RunScan(s));
        Assert.Contains("points, but the scan has", ex.Message);
    }

    [Fact]
    public void A_trace_that_is_not_pairs_of_numbers_is_refused()
    {
        Assert.Throws<ScpiException>(() => MxeScanner.ParsePairs("+3.0E+07,+1.0E+01,+3.006E+07"));
        Assert.Throws<ScpiException>(() => MxeScanner.ParsePairs("+3.0E+07,+9.91E+37"));
        Assert.Equal(2, MxeScanner.ParsePairs("+3.0E+07,+1.0E+01,+3.006E+07,+1.1E+01").Count);
    }

    [Fact]
    public void The_twin_reads_long_and_short_SCPI_forms_alike()
    {
        Assert.Equal(("FSC:SCAN:BAND?", ""), VirtualMxe.Normalize(":SENSe:FSCan:SCAN1:BANDwidth:RESolution?"));
        Assert.Equal(("FSC:SCAN:BAND?", ""), VirtualMxe.Normalize("FSC:SCAN:BAND?"));
        Assert.Equal(("MET2:DET", "QPE"), VirtualMxe.Normalize(":SENSe:METer2:DETector QPE"));
        Assert.Equal(("POW:ATT", "10"), VirtualMxe.Normalize(":SENSe:POWer:RF:ATTenuation 10"));
        Assert.Equal(("CALC:MET:POW?", ""), VirtualMxe.Normalize(":CALCulate:METer:POWer:CURRent?"));
    }

    // ---- the whole run ----

    [Fact]
    public void A_run_finds_the_emissions_measures_them_and_judges_each_against_its_limit()
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.Emissions.Add(new VirtualEmission(100.02e6, Reading(40, "H"), Polarization: "H"));  // 3.5 dB less than 43.52
        bench.Mxe.Emissions.Add(new VirtualEmission(500.04e6, Reading(48, "V"), Polarization: "V"));  // 2 dB more than 46.02

        var run = new EmissionsRunner(Factors, Limits).Run(Template(), rx, new Operator(bench.Mxe), new EmissionsRun());

        Assert.Equal("complete", run.Outcome);
        Assert.Equal("FAIL", run.Verdict);
        Assert.Equal(2, run.Scans.Count);
        var h = Assert.Single(run.Finals, f => f.Polarization == "H");
        Assert.Equal(100.02e6, h.Hz);
        Assert.Equal(3.52, h.MarginDb, 2);
        Assert.True(h.Pass);
        var v = Assert.Single(run.Finals, f => f.Polarization == "V");
        Assert.Equal(-1.98, v.MarginDb, 2);
        Assert.False(v.Pass);
        Assert.Equal(5, run.Tables.Count); // AF (H), AF (V), cable, preamp and the limit
        Assert.True(bench.Mxe.MetersContinuous); // released: the meters run again
    }

    [Fact]
    public void A_refused_plan_never_touches_the_receiver_and_is_still_a_record()
    {
        var (bench, rx) = Twin();
        var run = new EmissionsRunner(Factors, Limits).Run(Template(b => b.Factors.Add("missing")), rx, new Operator(), new EmissionsRun());

        Assert.Equal("refused", run.Outcome);
        Assert.Contains("missing", run.OutcomeDetail);
        Assert.Empty(bench.GetInstrument("mxe").CommandLog);
    }

    [Fact]
    public void The_operator_can_stop_at_a_position_prompt()
    {
        var (bench, rx) = Twin();
        var run = new EmissionsRunner(Factors, Limits).Run(Template(), rx, new Operator(bench.Mxe, stopAt: 1), new EmissionsRun());

        Assert.Equal("aborted", run.Outcome);
        Assert.Single(run.Scans);
    }

    [Fact]
    public void A_receiver_that_stops_answering_ends_the_run_as_a_bus_fault_on_the_record()
    {
        var (bench, rx) = Twin();
        var op = new Operator(bench.Mxe);
        var mxe = bench.GetInstrument("mxe");
        var run = new EmissionsRunner(Factors, Limits).Run(Template(), rx, new BreakingOperator(op, () => mxe.Unresponsive = true), new EmissionsRun());

        Assert.Equal("bus-fault", run.Outcome);
        Assert.Equal("BUS-FAULT", run.Verdict);
    }

    private sealed class BreakingOperator(IEmissionsOperator inner, Action breakIt) : IEmissionsOperator
    {
        public bool ConfirmPosition(EmissionsBand band, string polarization) { breakIt(); return inner.ConfirmPosition(band, polarization); }
        public void Progress(string message) => inner.Progress(message);
    }

    [Fact]
    public void A_run_leaves_the_receiver_in_the_analyzer_application_sweeping_and_a_refused_run_leaves_it_alone()
    {
        // the lab's MXE, 2026-10-20: Caffeinated EMC left it in the EMI receiver application; TDK completes every run in SA
        var (bench, rx) = Twin();
        var run = new EmissionsRunner(Factors, Limits).Run(Template(), rx, new Operator(bench.Mxe), new EmissionsRun { Simulated = true, Eut = "box" });
        Assert.Equal("complete", run.Outcome);
        Assert.Equal("SA", bench.Mxe.Mode);
        Assert.True(bench.Mxe.Continuous);
        Assert.DoesNotContain(run.Warnings, w => w.Contains("Spectrum Analyzer"));

        // a run refused before it touched the receiver changes nothing — this includes the application
        var (bench2, rx2) = Twin();
        var refused = new EmissionsRunner(Factors, Limits).Run(Template(b => b.AttenuationDb = 0), rx2, new Operator(bench2.Mxe), new EmissionsRun { Simulated = true });
        Assert.Equal("refused", refused.Outcome);
        Assert.Equal("EMI", bench2.Mxe.Mode);
        Assert.DoesNotContain(":INSTrument:SELect SA", bench2.GetInstrument("mxe").CommandLog);
    }

    [Fact]
    public void The_record_folder_holds_the_run_every_scan_the_finals_a_report_and_a_manifest()
    {
        var (bench, rx) = Twin();
        bench.Mxe.Emissions.Add(new VirtualEmission(100.02e6, Reading(40, "H")));
        var run = new EmissionsRunner(Factors, Limits).Run(Template(), rx, new Operator(bench.Mxe), new EmissionsRun { Simulated = true, Eut = "box" });

        var root = Path.Combine(Path.GetTempPath(), "caffeinated-emi-" + Guid.NewGuid().ToString("n"));
        try
        {
            var data = new CaffeinatedDataLayout(root);
            var dir = EmissionsRecords.Save(data, run, new AuditLog(data));

            Assert.EndsWith("REHEARSAL", dir);
            foreach (var f in new[] { "run.json", "finals.csv", "report.html", SessionIntegrity.ManifestName, "scan 30-1000 H.csv", "scan 30-1000 V.csv" })
                Assert.True(File.Exists(Path.Combine(dir, f)), f);
            var back = JsonStore.Load<EmissionsRun>(Path.Combine(dir, "run.json"));
            Assert.Equal(run.Scans[0].Points.Count, back.Scans[0].PointCount);
            Assert.Contains("REHEARSAL", File.ReadAllText(Path.Combine(dir, "report.html")));
            // closed the same as any other record: the audit line has the folder as its key, and Verify passes it fully
            Assert.Contains(new AuditLog(data).Read(), e => e.Action == "session.closed" && e.Subject == Path.GetFileName(dir) && e.Detail.Contains("REHEARSAL"));
            var verified = SessionIntegrity.Verify(dir, new AuditLog(data));
            Assert.True(verified.Ok, verified.Describe());
            Assert.False(verified.NotInAuditLog);
            // caffeinated-selftest --verify on the Results root finds it one level down (Results\Emissions\<record>), and
            // does not count the Emissions folder itself as a record without a manifest
            var output = new StringWriter();
            var console = Console.Out;
            Console.SetOut(output);
            try { Assert.Equal(0, Caffeinated.SelfTest.SessionVerifyCommand.Run(data.Results, new AuditLog(data))); }
            finally { Console.SetOut(console); }
            Assert.Contains("[ OK ] " + Path.Combine(EmissionsRecords.FolderName, Path.GetFileName(dir)), output.ToString());
            Assert.Contains("1 record(s) verified.", output.ToString());
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void An_emissions_record_takes_a_note_as_an_amended_report_and_archives_whole_under_the_anchor()
    {
        var (bench, rx) = Twin();
        bench.Mxe.Emissions.Add(new VirtualEmission(100.02e6, Reading(40, "H")));
        var run = new EmissionsRunner(Factors, Limits).Run(Template(), rx, new Operator(bench.Mxe), new EmissionsRun { Simulated = true, Eut = "box" });

        var root = Path.Combine(Path.GetTempPath(), "caffeinated-emi-" + Guid.NewGuid().ToString("n"));
        try
        {
            var data = new CaffeinatedDataLayout(root);
            var audit = new AuditLog(data);
            var anchor = Path.Combine(root, "anchor");
            var dir = EmissionsRecords.Save(data, run, audit, anchor);
            var issued = File.ReadAllText(Path.Combine(dir, "report.html"));

            // read back in full: the points come from the scan CSVs (run.json keeps their count)
            var back = EmissionsRecords.Load(dir);
            Assert.Equal(run.Scans[0].Points.Count, back.Scans[0].Points.Count);
            Assert.Equal(run.Scans[0].Points[10].CorrectedDb, back.Scans[0].Points[10].CorrectedDb, 2);

            SessionAmendments.AddNote(dir, "kb", "antenna cable re-seated before the V scan", audit, anchor);
            var amended = Path.Combine(dir, SessionReport.AmendmentName(1));
            Assert.Equal(amended, SessionReport.LatestIn(dir));
            var html = File.ReadAllText(amended);
            Assert.Contains("amendment 1", html);
            Assert.Contains("antenna cable re-seated", html);
            Assert.Contains("<polyline", html); // the chart drawn again from the CSVs
            Assert.Equal(issued, File.ReadAllText(Path.Combine(dir, "report.html"))); // the issued report is kept as it was
            var verified = SessionIntegrity.Verify(dir, audit, anchor);
            Assert.True(verified.Ok, verified.Describe());
            Assert.False(verified.NotInAuditLog);

            // anchored and in place: not reported missing
            Assert.Empty(SessionIntegrity.AnchoredButMissing(anchor, data.Results, SessionArchive.ArchiveRoot(data)));

            var moved = SessionArchive.Archive(data, dir, audit);
            Assert.Equal(Path.Combine(SessionArchive.ArchiveRoot(data), EmissionsRecords.FolderName, Path.GetFileName(dir)), moved);
            Assert.Empty(SessionIntegrity.AnchoredButMissing(anchor, data.Results, SessionArchive.ArchiveRoot(data)));
            Assert.Equal(new[] { moved }, SessionIntegrity.RecordFoldersIn(SessionArchive.ArchiveRoot(data)));
            Assert.True(SessionIntegrity.Verify(moved, audit, anchor).Ok);
        }
        finally { Directory.Delete(root, true); }
    }
}
