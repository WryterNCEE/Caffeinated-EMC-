using System.Globalization;
using System.Text.RegularExpressions;
using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Keysight;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// Conducted emissions on the twin: the plan, the receiver set up the same as the suite of the lab set it up on the real
/// MXE (docs/traces/mxe-conducted-scan-2026-10-30.txt), the two traces read on the grid of the receiver, the finals by
/// Measure at Marker, a full run line by line, and every exit through Release.
/// </summary>
public sealed class ConductedRunTests
{
    private static EmissionsFactor Flat(string name, double db) => new()
    {
        Name = name, Kind = EmissionsFactorKind.CableLoss,
        Points = { new CorrectionPoint(9e3, db), new CorrectionPoint(30e6, db) },
    };

    /// <summary>The loss of a limiter that changes with frequency: a test below compares the table math with a hand calculation.</summary>
    private static EmissionsFactor Limiter() => new()
    {
        Name = "Limiter", Kind = EmissionsFactorKind.CableLoss,
        Points = { new CorrectionPoint(9e3, 10.0), new CorrectionPoint(100e3, 10.0), new CorrectionPoint(500e3, 10.5), new CorrectionPoint(30e6, 10.5) },
    };

    private static readonly Dictionary<string, EmissionsFactor> Factors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["LISN"] = Flat("LISN", 0.2),
        ["Limiter"] = Limiter(),
        ["Cable"] = Flat("Cable", 0.4),
    };

    // invented lines with a step at 600 kHz, the shape of a mains-port limit (the .lim files of the lab contain the numbers of the standards)
    private static readonly Dictionary<string, LimitLine> Limits = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Test QP"] = new LimitLine { Name = "Test QP", Points = { new(150e3, 80), new(600e3, 74), new(600e3, 74), new(30e6, 74) } },
        ["Test AV"] = new LimitLine { Name = "Test AV", Points = { new(150e3, 66), new(600e3, 60), new(600e3, 60), new(30e6, 60) } },
    };

    private static ConductedTemplate Template(Action<ConductedTemplate>? edit = null)
    {
        var t = ConductedPresets.All.First(p => p.Id == "fcc-15-207-class-a").Build();
        foreach (var r in t.Ranges)
        {
            r.ScanLimitName = "Test QP"; r.AverageLimitName = "Test AV";
            foreach (var f in r.Finals) f.LimitName = f.Detector == EmissionsDetector.QuasiPeak ? "Test QP" : "Test AV";
        }
        t.Factors.AddRange(new[] { "LISN", "Limiter", "Cable" });
        t.Name = "test conducted";
        edit?.Invoke(t);
        return t;
    }

    private static (VirtualBench Bench, MxeConducted Rx) Twin()
    {
        var bench = new VirtualBench();
        var profile = new DeviceProfile { Name = "MXE", Class = DeviceClass.EmiReceiver, TransportUri = "virtual://mxe", Quirks = { ["settleMs"] = "0" } };
        var rx = new MxeConducted(profile, TransportFactory.Create("virtual://mxe", bench));
        rx.Connect();
        return (bench, rx);
    }

    private sealed class Operator(int stopAt = int.MaxValue) : IConductedOperator
    {
        public List<string> Lines { get; } = new();
        public List<string> Log { get; } = new();
        public List<ConductedLineResult> Scanned { get; } = new();
        public bool ConfirmLine(string line, int index, int count) { Lines.Add(line); return Lines.Count <= stopAt; }
        public void Progress(string message) => Log.Add(message);
        public void LineScanned(ConductedLineResult line) => Scanned.Add(line);
    }

    // ---- the plan ----

    [Fact]
    public void A_preset_template_with_the_tables_named_passes_the_plan_and_the_blank_one_says_what_to_name()
    {
        var plan = ConductedPlan.Check(Template(), Factors, Limits);
        Assert.True(plan.Ok, string.Join("; ", plan.Problems));
        // no equipment register: the plan says so, so that the reader of the record knows that nothing was checked
        Assert.Contains(plan.Warnings, w => w.Contains("no equipment register"));

        var blank = ConductedPresets.All.First(p => p.Id == "mains-blank").Build();
        var refused = ConductedPlan.Check(blank, Factors, Limits);
        Assert.False(refused.Ok);
        Assert.Contains(refused.Problems, p => p.Contains("no correction table"));
    }

    [Theory]
    [InlineData("missing factor")]
    [InlineData("low attenuation")]
    [InlineData("no line")]
    [InlineData("not a line")]
    [InlineData("overlap")]
    [InlineData("antenna factor")]
    [InlineData("three EMI detectors")]
    [InlineData("below 9 kHz")]
    public void The_plan_refuses_what_would_make_a_wrong_or_unsafe_run(string what)
    {
        var factors = new Dictionary<string, EmissionsFactor>(Factors, StringComparer.OrdinalIgnoreCase)
        {
            ["AF"] = new EmissionsFactor { Name = "AF", Kind = EmissionsFactorKind.AntennaFactor, Points = { new(9e3, 10), new(30e6, 10) } },
        };
        var t = Template(t =>
        {
            var mains = t.Ranges[1];
            switch (what)
            {
                case "missing factor": t.Factors.Add("No such LISN"); break;
                case "low attenuation": mains.AttenuationDb = 0; break;
                case "no line": t.Lines.Clear(); break;
                case "not a line": t.Lines.Add("L4"); break;
                case "overlap": t.Ranges[0].Enabled = true; t.Ranges[0].StopHz = 200e3; break;
                case "antenna factor": t.Factors.Add("AF"); break;
                case "three EMI detectors": mains.Finals.Add(new EmissionsFinal { Detector = EmissionsDetector.CisprRms, LimitName = "Test AV" }); break;
                case "below 9 kHz": mains.StartHz = 5e3; break;
            }
        });
        Assert.False(ConductedPlan.Check(t, factors, Limits).Ok, what);
    }

    [Fact]
    public void The_desk_pass_of_2026_11_05_a_narrower_bandwidth_is_refused_one_line_is_warned_and_a_trailing_space_finds_the_line()
    {
        // ANSI C63.4-2014 4.2.4.1: a peak reading passes a frequency only at the specified bandwidth or wider — the plan refuses a narrower bandwidth and gives a warning for a wider bandwidth
        var narrow = ConductedPlan.Check(Template(t => t.Ranges[1].RbwHz = 1e3), Factors, Limits);
        Assert.Contains(narrow.Problems, p => p.Contains("narrower") && p.Contains("4.2.4.1"));
        var wide = ConductedPlan.Check(Template(t => t.Ranges[1].RbwHz = 120e3), Factors, Limits);
        Assert.True(wide.Ok, string.Join("; ", wide.Problems));
        Assert.Contains(wide.Warnings, w => w.Contains("120 kHz") && w.Contains("CISPR 16-1-1"));
        // every current-carrying conductor (C63.4-2014 7.3.4): the plan reports one line, or no neutral
        Assert.Contains(ConductedPlan.Check(Template(t => t.Lines = new() { "L1" }), Factors, Limits).Warnings, w => w.Contains("one line only"));
        Assert.Contains(ConductedPlan.Check(Template(t => t.Lines = new() { "L1", "L2" }), Factors, Limits).Warnings, w => w.Contains("neutral (N) is not among"));
        Assert.DoesNotContain(ConductedPlan.Check(Template(), Factors, Limits).Warnings, w => w.Contains("one line only") || w.Contains("neutral (N)"));
        // the "… AVG  (non-Class A) " file of the lab: caffeinated-import --tdk trims its name; a template that has the space still finds it
        var trailing = ConductedPlan.Check(Template(t => { t.Ranges[1].AverageLimitName = "Test AV "; t.Ranges[1].Finals[1].LimitName = "Test AV "; }), Factors, Limits);
        Assert.True(trailing.Ok, string.Join("; ", trailing.Problems));
        Assert.All(ConductedPresets.All, p => Assert.All(p.Build().Ranges, r => { Assert.Equal(r.ScanLimitName.Trim(), r.ScanLimitName); Assert.Equal(r.AverageLimitName.Trim(), r.AverageLimitName); }));
        // 47 CFR 15.207 has no classes: the presets cite 15.107
        Assert.Contains("15.107(b)", ConductedPresets.All.First(p => p.Id == "fcc-15-207-class-a").Build().Standard);
        Assert.Contains("15.107(a)", ConductedPresets.All.First(p => p.Id == "fcc-15-207-class-b").Build().Standard);
        Assert.DoesNotContain(ConductedPresets.All, p => p.Build().Standard.Contains("15.207(a) Class"));
    }

    [Fact]
    public void Low_attenuation_runs_only_when_the_template_says_so_on_purpose_and_a_missing_limiter_is_warned()
    {
        var t = Template(t => t.Ranges[1].AttenuationDb = 0);
        Assert.False(ConductedPlan.Check(t, Factors, Limits).Ok);
        t.AllowLowAttenuation = true;
        var plan = ConductedPlan.Check(t, Factors, Limits);
        Assert.True(plan.Ok, string.Join("; ", plan.Problems));
        Assert.DoesNotContain(plan.Warnings, w => w.Contains("no impulse limiter"));
        t.Factors.Remove("Limiter");
        Assert.Contains(ConductedPlan.Check(t, Factors, Limits).Warnings, w => w.Contains("no impulse limiter"));
    }

    [Fact]
    public void A_bandwidth_off_the_CISPR_one_for_the_band_is_warned_not_refused()
    {
        var plan = ConductedPlan.Check(Template(t => t.Ranges[1].RbwHz = 10e3), Factors, Limits);
        Assert.True(plan.Ok);
        Assert.Contains(plan.Warnings, w => w.Contains("CISPR 16-1-1 gives 9 kHz for band B"));
        Assert.Equal("A", Template().Ranges[0].CisprBand);
        Assert.Equal("B", Template().Ranges[1].CisprBand);
    }

    // ---- the table math ----

    [Fact]
    public void A_reading_is_corrected_by_every_factor_at_its_frequency_interpolated_in_dB_over_log_frequency()
    {
        // the loss of the limiter at 235.498 kHz: linear in dB over log f between 100 kHz (10.0) and 500 kHz (10.5)
        var chain = ConductedPlan.Resolve(Template(), Template().Ranges[1], Factors, Limits)!;
        var t = Math.Log(235.498e3 / 100e3) / Math.Log(500e3 / 100e3);
        var expected = 0.2 + (10.0 + t * 0.5) + 0.4;
        Assert.Equal(expected, chain.Corrected(0, 235.498e3), 6);
        Assert.Equal(53.3 + expected, chain.Corrected(53.3, 235.498e3), 6);
        Assert.Equal(3, chain.Contributions(235.498e3).Count);
        // the lowest limit that applies: the average line, 10 dB below the quasi-peak line
        Assert.Equal(60, chain.LowestLimitAt(10e6)!.Value, 6);
    }

    // ---- the receiver set up as the suite set it up ----

    [Fact]
    public void The_receiver_is_set_up_as_the_suite_set_it_up_and_reads_back_a_time_domain_scan_with_both_traces()
    {
        var (bench, rx) = Twin();
        var t = Template(t => t.Ranges[0].Enabled = true);
        var rb = rx.PrepareScan(ConductedScanSettings.Of(t));
        var log = bench.GetInstrument("mxe").CommandLog;
        // the measurement without the preset, the scan that was in progress on the receiver stopped first, every range of the table in frequency order
        Assert.Contains(":CONFigure:FSCan:NDEFault", log);
        Assert.True(log.IndexOf(":SENSe:FSCan:SCAN:ABORt") < log.IndexOf(":CONFigure:FSCan:NDEFault"));
        Assert.Contains(":SENSe:FSCan:SEQuence SCAN", log);
        Assert.Contains(":SENSe:FSCan:SCAN1:STARt 9000", log);
        Assert.Contains(":SENSe:FSCan:SCAN1:BANDwidth 200", log);
        Assert.Contains(":SENSe:FSCan:SCAN2:STARt 150000", log);
        Assert.Contains(":SENSe:FSCan:SCAN2:STOP 30000000", log);
        Assert.Contains(":SENSe:FSCan:SCAN2:BANDwidth 9000", log);
        Assert.Contains(":SENSe:FSCan:SCAN2:FEED:RF:PORT RFIN2", log);
        Assert.Contains(":SENSe:FSCan:SCAN2:INPut:ATTenuation 10", log);
        Assert.Contains(":SENSe:FSCan:SCAN2:TIME 0.1", log);
        Assert.Contains(":SENSe:FSCan:SCAN3:STATe OFF", log);
        // the scan type last, for each range; the two traces; DC coupling; single
        Assert.Contains(":SENSe:FSCan:SCAN1:TYPE TDOMain", log);
        Assert.Contains(":SENSe:FSCan:SCAN2:TYPE TDOMain", log);
        Assert.True(log.IndexOf(":SENSe:FSCan:SCAN2:TYPE TDOMain") > log.IndexOf(":SENSe:FSCan:SCAN2:TIME 0.1"));
        Assert.Contains(":SENSe:FSCan:DETector:TRACe1 POS", log);
        Assert.Contains(":SENSe:FSCan:DETector:TRACe2 AVER", log);
        Assert.Contains(":TRACe2:FSCan:UPDate ON", log);
        Assert.Contains(":INPut:COUPling DC", log);
        Assert.Contains(":INITiate2:CONTinuous OFF", log);
        Assert.Contains(":SENSe:CORRection:CSET:ALL:STATe OFF", log);
        // what the receiver says
        Assert.Equal("EMI", rb.Mode);
        Assert.True(rb.TimeDomain);
        Assert.Equal("", rb.TimeDomainNote);
        Assert.Equal("TDOM", rb.ScanType);
        Assert.Equal("DC", rb.Coupling);
        Assert.Equal("DBUV", rb.Unit);
        Assert.Equal(2, rb.Ranges.Count);
        Assert.Equal(2821, rb.Ranges[0].Points);   // 9–150 kHz at 200 Hz: a quarter of the RBW for each point
        Assert.Equal(13268, rb.Ranges[1].Points);  // 150 kHz–30 MHz at 9 kHz: the count of the receiver of the lab (2026-10-30)
        Assert.Equal("RFIN2", rb.Ranges[1].InputPort);
        Assert.Contains("TDS", rb.Options);
        Assert.Equal("DC", bench.Mxe.Coupling);
        Assert.Equal("RFIN2", bench.Mxe.RfPort);
        Assert.False(bench.Mxe.CorrectionsApplied);
        var d = rb.Describe();
        Assert.Equal("time domain", d["scan_type"]);
        Assert.StartsWith("9–150 kHz: 9000–150000 Hz", d["range1"]);
    }

    [Fact]
    public void A_receiver_without_the_time_domain_option_steps_instead_and_the_record_says_so()
    {
        var (bench, rx) = Twin();
        bench.Mxe.HasTimeDomain = false;
        var rb = rx.PrepareScan(ConductedScanSettings.Of(Template()));
        Assert.False(rb.TimeDomain);
        Assert.Equal("DISC", rb.ScanType);
        Assert.Contains("no time domain scan option", rb.TimeDomainNote);
        // a discrete range steps evenly, by a per cent of the RBW (2015 edition p.519, p.523): set, and read back — with "Log % of Freq" the points of the trace are not where Grid puts them
        Assert.True(bench.Mxe.Ranges[0].StepAuto);
        Assert.Equal("PRBW", bench.Mxe.Ranges[0].Rules);
        Assert.Contains(bench.GetInstrument("mxe").CommandLog, c => c.Contains("SCAN1:RULes PRBW"));
        Assert.DoesNotContain(bench.Mxe.Options.Split(','), o => o == "TDS");
        Assert.DoesNotContain(bench.GetInstrument("mxe").CommandLog, c => c.Contains("TDOMain"));
        Assert.Equal("+0,\"No error\"", bench.GetInstrument("mxe").Handle("SYST:ERR?"));
        // stepped requested on purpose: stepped, no note
        var (_, rx2) = Twin();
        var rb2 = rx2.PrepareScan(ConductedScanSettings.Of(Template(t => t.ScanType = ConductedScanType.Stepped)));
        Assert.False(rb2.TimeDomain);
        Assert.Equal("", rb2.TimeDomainNote);
    }

    [Fact]
    public void The_scan_returns_both_traces_on_the_receivers_own_grid_and_a_trace_the_scan_never_wrote_is_refused()
    {
        var (bench, rx) = Twin();
        ConductedRehearsal.Stage(bench.Mxe, Template(), Factors, Limits);
        var s = ConductedScanSettings.Of(Template());
        rx.PrepareScan(s);
        var traces = rx.RunScan(s);
        var log = bench.GetInstrument("mxe").CommandLog;
        Assert.Contains(":INITiate:FSCan", log);
        Assert.Contains(":TRACe:DATA? TRACE1", log);
        Assert.Contains(":TRACe:DATA? TRACE2", log);
        Assert.Equal(13268, traces.Peak.Count);
        Assert.Equal(13268, traces.Average.Count);
        Assert.Equal(150e3, traces.Peak[0].Hz);
        Assert.Equal(150e3 + 29.85e6 / 13267, traces.Peak[1].Hz, 3); // the grid of the receiver: the span in 13,267 whole steps of 2249.8 Hz
        Assert.Equal(30e6, traces.Peak[^1].Hz, 3);
        // the staged emission at 235.5 kHz: the peak trace reads it, the average trace reads 9 dB less
        var atPeak = traces.Peak.MinBy(p => Math.Abs(p.Hz - 235.5e3));
        var atAvg = traces.Average.MinBy(p => Math.Abs(p.Hz - 235.5e3));
        Assert.InRange(atPeak.Dbuv, 53, 57);
        Assert.InRange(atPeak.Dbuv - atAvg.Dbuv, 8, 10);
        Assert.Equal(1, bench.Mxe.ScansRun);

        // a scan that writes nothing does not change the mark that was set before it: refused, and nothing is recorded
        var (bench2, rx2) = Twin();
        ConductedRehearsal.Stage(bench2.Mxe, Template(), Factors, Limits);
        rx2.PrepareScan(s);
        rx2.RunScan(s);
        bench2.Mxe.ScanNeverWritesTrace = true;
        var ex = Assert.Throws<ScpiException>(() => rx2.RunScan(s));
        Assert.Contains("the scan never wrote", ex.Message);
    }

    [Fact]
    public void A_final_at_a_marker_sets_the_detectors_once_and_reads_them_together_with_the_frequency()
    {
        var (bench, rx) = Twin();
        ConductedRehearsal.Stage(bench.Mxe, Template(), Factors, Limits);
        var s = ConductedScanSettings.Of(Template());
        rx.PrepareScan(s);
        rx.RunScan(s);
        var detectors = new[] { (EmissionsDetector.QuasiPeak, 5.0), (EmissionsDetector.CisprAverage, 5.0) };
        var reading = rx.MeasureAtMarker(235.5e3, detectors);
        var log = bench.GetInstrument("mxe").CommandLog;
        Assert.Contains(":SENSe:FSCan:FINal:DETector1 QPE", log);
        Assert.Contains(":SENSe:FSCan:FINal:DETector1:DWELl 5", log);
        Assert.Contains(":SENSe:FSCan:FINal:DETector2 EAV", log);
        Assert.Contains(":CALCulate:FSCan:MARKer1:STATe ON", log);
        Assert.Contains(":CALCulate:FSCan:MARKer1:TRACe 1", log);
        Assert.Contains(":CALCulate:FSCan:MARKer1:X 235500", log);
        Assert.Contains(":CALCulate:FSCan:MARKer1:FUNCtion:MAMarker?", log);
        Assert.Equal(235.5e3, reading.Hz);
        Assert.Equal(235.5e3, reading.AnsweredHz, 0);
        Assert.InRange(reading.Of(EmissionsDetector.QuasiPeak), 52, 54);        // the staged peak 55, QP 2 dB less
        Assert.InRange(reading.Of(EmissionsDetector.CisprAverage), 45, 47);     // 9 dB less
        Assert.True(double.IsNaN(reading.Of(EmissionsDetector.Peak)));
        // the second final: the detectors are not written again
        var before = log.Count(c => c.StartsWith(":SENSe:FSCan:FINal:DETector", StringComparison.Ordinal));
        rx.MeasureAtMarker(1.997e6, detectors);
        Assert.Equal(before, log.Count(c => c.StartsWith(":SENSe:FSCan:FINal:DETector", StringComparison.Ordinal)));
        Assert.Equal(2, bench.Mxe.MarkerMeasurements);
    }

    // ---- a whole run ----

    [Fact]
    public void A_run_scans_each_line_after_the_operator_switches_the_LISN_measures_the_finals_and_passes()
    {
        var (bench, rx) = Twin();
        bench.Mxe.EmiSetsBit12 = true; // the behaviour of the receiver of the lab: bit 12 after every EMI scan with nothing overloaded
        bench.Mxe.CorrectionsApplied = true; bench.Mxe.CorrectionSetOn[2] = true; // TDK's LISN table left on
        var t = Template();
        ConductedRehearsal.Stage(bench.Mxe, t, Factors, Limits);
        var op = new Operator();
        var run = new ConductedRunner(Factors, Limits).Run(t, rx, op, new ConductedRun { Simulated = true });
        Assert.True(run.Outcome == "complete", $"{run.Outcome}: {run.OutcomeDetail}");
        Assert.Equal(new[] { "L1", "N" }, op.Lines);
        Assert.Equal(2, run.Lines.Count);
        Assert.Equal(2, op.Scanned.Count);
        Assert.Equal(13268, run.Lines[0].PeakPoints.Count);
        Assert.Equal(13268, run.Lines[0].AveragePoints.Count);
        // six peaks per range per line (the suite's rule), two finals each
        Assert.Equal(6, run.Lines[0].Peaks.Count);
        Assert.Equal(24, run.Finals.Count);
        Assert.All(run.Finals, f => Assert.Equal(3, f.Contributions.Count));
        Assert.All(run.Finals, f => Assert.True(f.Pass, $"{f.Line} {f.Hz} {f.DetectorName} {f.MarginDb}"));
        Assert.All(run.Finals, f => Assert.Equal("", f.Integrity));
        Assert.Equal("PASS", run.Verdict);
        Assert.Equal("PASS", run.LineVerdict("N"));
        Assert.Empty(run.Lines[0].Uncovered);
        Assert.Equal("", run.Lines[0].Integrity);
        Assert.Equal("automatic", run.Lines[0].PeaksChosenBy);
        // the run measured the peak nearest the limit: the 235.5 kHz emission is in the finals
        Assert.Contains(run.Finals, f => Math.Abs(f.Hz - 235.5e3) < 2.3e3 && f.Detector == EmissionsDetector.QuasiPeak);
        var qp = run.Finals.First(f => Math.Abs(f.Hz - 235.5e3) < 2.3e3 && f.Detector == EmissionsDetector.QuasiPeak);
        Assert.Equal(qp.ReadingDbuv + qp.FactorsDb, qp.CorrectedDb, 9);
        Assert.Equal("Test QP", qp.LimitName);
        Assert.Equal(9e3, qp.RbwHz);
        // the record: tables with hashes, the settings of the receiver as read back, the method of the finals
        Assert.Equal(5, run.Tables.Count);
        Assert.Contains(run.Tables, u => u.Name == "Limiter" && u.Kind == "CableLoss");
        Assert.Contains(run.Tables, u => u.Name == "Test AV" && u.Kind == "LimitLine");
        Assert.Equal("time domain", run.Lines[0].Settings["scan_type"]);
        Assert.Contains("Measure at Marker", run.Lines[0].Settings["finals"]);
        Assert.Contains("TDS", run.ReceiverOptions);
        // the run set the corrections of the receiver to off for the run and set them back; auto align the same; bit 12 never judged
        Assert.True(bench.Mxe.CorrectionsApplied);
        Assert.Contains(run.Warnings, w => w.Contains("to off for the run and back to on"));
        Assert.Contains(run.Warnings, w => w.Contains("auto alignment to off for the run and back to ON"));
        Assert.Equal("ON", bench.Mxe.CalAuto);
        Assert.DoesNotContain(run.Warnings, w => w.Contains("overload"));
        Assert.Equal(12, bench.Mxe.MarkerMeasurements); // six peaks per line, both detectors in one Measure at Marker
        Assert.NotNull(run.EndedAt);
        Assert.Contains("least margin", run.Summary());
    }

    [Fact]
    public void A_scan_running_when_the_run_starts_is_stopped_before_anything_is_set_and_the_unused_final_detector_is_off_then_put_back()
    {
        var (bench, rx) = Twin();
        bench.Mxe.ScanRunning = true; // the continuous scan of the preset, or Start on the front panel: every scan-sequence setting answers -221 until the scan is stopped
        var t = Template();
        ConductedRehearsal.Stage(bench.Mxe, t, Factors, Limits);
        var run = new ConductedRunner(Factors, Limits).Run(t, rx, new Operator(), new ConductedRun { Simulated = true });
        Assert.True(run.Outcome == "complete", $"{run.Outcome}: {run.OutcomeDetail}");
        var log = bench.GetInstrument("mxe").CommandLog.ToList();
        // the Stop key before the Single of the meters, which a scan sequence in progress refuses (2015 edition p.646)
        Assert.True(log.FindIndex(c => c.Contains("SCAN:ABORt")) < log.FindIndex(c => c.StartsWith(":INITiate:CONTinuous OFF", StringComparison.Ordinal)));
        Assert.DoesNotContain(run.Warnings, w => w.Contains("-221"));
        // Measure at Marker measures all three final detectors together: the third, which the run does not request, is OFF for the finals and set back after them
        Assert.Contains(log, c => c.Contains("FINal:DETector3 OFF"));
        Assert.Equal(new[] { "QPE", "EAV", "EAV" }, bench.Mxe.FinalDetectors);
        Assert.Equal(1.0, bench.Mxe.FinalDwells[0], 6); // the preset dwell of the twin, not the 5 s of the run
        Assert.Contains(run.Warnings, w => w.Contains("final detectors for the run's finals and set them back"));
        // the receiver's condition register is read beside the event register, and said
        Assert.Contains(run.Lines[0].Settings.Keys, k => k == "finals");
    }

    [Fact]
    public void The_operator_stopping_at_the_line_prompt_aborts_the_run_and_the_receiver_is_still_released()
    {
        var (bench, rx) = Twin();
        bench.Mxe.CorrectionsApplied = true; bench.Mxe.CorrectionSetOn[0] = true;
        var t = Template();
        ConductedRehearsal.Stage(bench.Mxe, t, Factors, Limits);
        var op = new Operator(stopAt: 1);
        var run = new ConductedRunner(Factors, Limits).Run(t, rx, op, new ConductedRun { Simulated = true });
        Assert.Equal("aborted", run.Outcome);
        Assert.Contains("before N", run.OutcomeDetail);
        Assert.Single(run.Lines);
        Assert.Equal("ABORTED", run.Verdict);
        Assert.True(bench.Mxe.CorrectionsApplied);
        Assert.Equal("ON", bench.Mxe.CalAuto);
    }

    [Fact]
    public void A_cancellation_stops_the_receiver_within_a_poll_and_the_run_is_aborted()
    {
        var (bench, rx) = Twin();
        bench.Mxe.ScanTakes = TimeSpan.FromSeconds(5);
        var t = Template();
        ConductedRehearsal.Stage(bench.Mxe, t, Factors, Limits);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(600));
        var run = new ConductedRunner(Factors, Limits).Run(t, rx, new Operator(), new ConductedRun { Simulated = true }, cts.Token);
        Assert.Equal("aborted", run.Outcome);
        Assert.Contains("SCAN:ABORt sent", run.OutcomeDetail);
        Assert.Equal(1, bench.Mxe.Aborts);
    }

    [Fact]
    public void An_input_overload_in_the_scan_or_a_final_makes_the_run_incomplete_but_bit_12_alone_never_does()
    {
        var (bench, rx) = Twin();
        bench.Mxe.EmiSetsBit12 = true;
        var t = Template();
        ConductedRehearsal.Stage(bench.Mxe, t, Factors, Limits);
        bench.Mxe.OverloadAtMixerDbuv = 40; // every staged emission overloads the mixer of the twin at 10 dB of attenuation
        var run = new ConductedRunner(Factors, Limits).Run(t, rx, new Operator(), new ConductedRun { Simulated = true });
        Assert.True(run.Outcome == "complete", $"{run.Outcome}: {run.OutcomeDetail}");
        Assert.Contains("input overload", run.Lines[0].Integrity);
        Assert.Contains("bit 12 set", run.Lines[0].Integrity);
        Assert.Equal("INCOMPLETE", run.Verdict);

        // the same receiver with nothing overloaded: bit 12 is in the text of the record and judges nothing
        var (bench2, rx2) = Twin();
        bench2.Mxe.EmiSetsBit12 = true;
        ConductedRehearsal.Stage(bench2.Mxe, t, Factors, Limits);
        var clean = new ConductedRunner(Factors, Limits).Run(t, rx2, new Operator(), new ConductedRun { Simulated = true });
        Assert.Equal("PASS", clean.Verdict);
        Assert.Equal("", clean.Lines[0].Integrity);
        var integrity = rx2.Integrity();
        Assert.False(integrity.InputOverload);
    }

    [Fact]
    public void A_prescan_emission_over_the_limit_with_no_final_near_it_makes_the_run_incomplete_and_a_final_over_it_fails()
    {
        // no finals at all (Max peaks 0): the emission above the limit is uncovered, and a peak reading above the limit passes nothing
        var (bench, rx) = Twin();
        var t = Template(t => t.Ranges[1].MaxPeaks = 0);
        ConductedRehearsal.Stage(bench.Mxe, t, Factors, Limits);
        bench.Mxe.Emissions.Add(new VirtualEmission(3e6, 90));
        var run = new ConductedRunner(Factors, Limits).Run(t, rx, new Operator(), new ConductedRun { Simulated = true });
        Assert.True(run.Outcome == "complete", $"{run.Outcome}: {run.OutcomeDetail}");
        Assert.Empty(run.Finals);
        Assert.True(run.Lines[0].Judged);
        // the 3 MHz emission above the quasi-peak line, and the staged 235.5 kHz emission, whose PEAK reading is above the AVERAGE line: a
        // peak reading passes only below both limits (ANSI C63.4 8.3.2), thus without an average final it is also uncovered
        Assert.Equal(2, run.Lines[0].Uncovered.Count);
        Assert.Contains(run.Lines[0].Uncovered, p => Math.Abs(p.Hz - 3e6) < 2.3e3);
        Assert.Contains(run.Lines[0].Uncovered, p => Math.Abs(p.Hz - 235.5e3) < 2.3e3);
        Assert.Equal("INCOMPLETE", run.Verdict);
        // each uncovered point has the limit that it is above — the LOWEST limit there (the 60 dBµV of the average line above 600 kHz), so that the record says which limit
        Assert.Equal(60, run.Lines[0].Uncovered.First(p => Math.Abs(p.Hz - 3e6) < 2.3e3).LimitDb!.Value, 6);

        // the verdict of a line includes a chosen final that was not measured, the same as the verdict of the run
        var partial = new ConductedRun { Outcome = "complete", Lines = { new ConductedLineResult { Line = "L1", Judged = true }, new ConductedLineResult { Line = "N", Judged = true } } };
        partial.FinalsNotMeasured.Add("L1: the final at 3 MHz was NOT measured — the receiver answered nothing");
        Assert.Equal("INCOMPLETE", partial.Verdict);
        Assert.Equal("INCOMPLETE", partial.LineVerdict("L1"));
        Assert.Equal("PASS", partial.LineVerdict("N"));

        // two finals: the two points nearest (here, most above) the limits get them — the 3 MHz point fails, and nothing stays uncovered
        var (bench2, rx2) = Twin();
        var t2 = Template(t => t.Ranges[1].MaxPeaks = 2);
        ConductedRehearsal.Stage(bench2.Mxe, t2, Factors, Limits);
        bench2.Mxe.Emissions.Add(new VirtualEmission(3e6, 90));
        var failed = new ConductedRunner(Factors, Limits).Run(t2, rx2, new Operator(), new ConductedRun { Simulated = true });
        Assert.Equal(4, failed.Finals.Count(f => f.Line == "L1"));
        Assert.Contains(failed.Finals, f => !f.Pass && Math.Abs(f.Hz - 3e6) < 2.3e3);
        Assert.Empty(failed.Lines[0].Uncovered);
        Assert.Equal("FAIL", failed.Verdict);
        Assert.Equal("FAIL", failed.LineVerdict("L1"));
    }

    [Fact]
    public void Never_fewer_than_Max_peaks_when_the_trace_has_them_the_excursion_rule_aside()
    {
        // two emissions only: the excursion rule finds two significant local maxima; the rule of the suite of the lab is six per range, always — the
        // others are the next maxima nearest the limit (band-edge ripple on the October traces of the lab left one suggestion of six)
        var (bench, rx) = Twin();
        var t = Template();
        ConductedRehearsal.Stage(bench.Mxe, t, Factors, Limits);
        bench.Mxe.Emissions.Clear();
        bench.Mxe.Emissions.Add(new VirtualEmission(1e6, 50));
        bench.Mxe.Emissions.Add(new VirtualEmission(10e6, 45));
        var run = new ConductedRunner(Factors, Limits).Run(t, rx, new Operator(), new ConductedRun { Simulated = true });
        Assert.True(run.Outcome == "complete", $"{run.Outcome}: {run.OutcomeDetail}");
        Assert.Equal(6, run.Lines[0].Peaks.Count);
        Assert.Contains(run.Lines[0].Peaks, p => Math.Abs(p.Hz - 1e6) < 2.3e3);
        Assert.Contains(run.Lines[0].Peaks, p => Math.Abs(p.Hz - 10e6) < 2.3e3);
        // still one emission per peak spacing
        var sorted = run.Lines[0].Peaks.Select(p => p.Hz).OrderBy(h => h).ToList();
        for (var i = 1; i < sorted.Count; i++) Assert.True(sorted[i] - sorted[i - 1] > t.Ranges[1].EffectivePeakSpacingHz, "two suggestions within the peak spacing");
    }

    [Fact]
    public void A_template_the_plan_refuses_is_a_refused_record_and_the_receiver_is_never_touched()
    {
        var (bench, rx) = Twin();
        var run = new ConductedRunner(Factors, Limits).Run(Template(t => t.Factors.Add("No such LISN")), rx, new Operator(), new ConductedRun());
        Assert.Equal("refused", run.Outcome);
        Assert.Contains("No such LISN", run.OutcomeDetail);
        Assert.DoesNotContain(bench.GetInstrument("mxe").CommandLog, c => c.StartsWith(":INIT", StringComparison.Ordinal));
    }

    // ---- rule 6, from the instrument's side ----

    [Fact]
    public void Every_command_the_conducted_driver_sends_is_in_the_receivers_own_command_list()
    {
        // the list of the receiver (:SYST:HELP:HEAD? in the EMI application, firmware A.26.10), each entry with its optional nodes included and not included
        var list = File.ReadAllLines(Path.Combine(Repo(), "docs", "traces", "mxe-emi-command-list-A.26.10.txt"))
            .Where(l => l.Trim().Length > 0).SelectMany(Expand).Select(Norm).ToHashSet(StringComparer.Ordinal);
        Assert.True(list.Count > 1000);
        var (bench, rx) = Twin();
        var t = Template(t => t.Ranges[0].Enabled = true);
        ConductedRehearsal.Stage(bench.Mxe, t, Factors, Limits);
        new ConductedRunner(Factors, Limits).Run(t, rx, new Operator(), new ConductedRun { Simulated = true });
        // every long-form header that the driver wrote (the SYST:ERR? of the base class is a short form, proven on every instrument)
        var sent = bench.GetInstrument("mxe").CommandLog.Select(c => c.Split(' ')[0]).Where(c => c.StartsWith(':')).Distinct().ToList();
        Assert.True(sent.Count > 30, $"{sent.Count} headers");
        var missing = sent.Where(c => !list.Contains(Norm(c))).ToList();
        Assert.True(missing.Count == 0, "not in the receiver's list: " + string.Join(", ", missing));
    }

    /// <summary>The variants of a list entry: each bracketed (optional) node present or absent.</summary>
    private static IEnumerable<string> Expand(string entry)
    {
        var m = Regex.Match(entry, @"\[[^\]]*\]");
        if (!m.Success) { yield return entry; yield break; }
        var with = entry[..m.Index] + m.Value.Trim('[', ']') + entry[(m.Index + m.Length)..];
        var without = entry[..m.Index] + entry[(m.Index + m.Length)..];
        foreach (var v in Expand(with).Concat(Expand(without))) yield return v;
    }

    /// <summary>A header in the form that the receiver lists or that the driver writes, reduced to one key: upper case, no index ranges, no query mark, no numeric suffixes.</summary>
    private static string Norm(string header)
    {
        var s = Regex.Replace(header, @"/nquery/|/qonly/|\{[^}]*\}", "");
        s = Regex.Replace(s, @"\?$", "");
        return Regex.Replace(s, @"\d+", "").ToUpperInvariant();
    }

    private static string Repo()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "Caffeinated.sln"))) dir = Path.GetDirectoryName(dir);
        return dir ?? throw new InvalidOperationException("Caffeinated.sln not found above the test directory");
    }
}
