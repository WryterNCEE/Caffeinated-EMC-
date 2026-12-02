using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Keysight;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>What the measurement standards ask of a plan, a run and its report (docs/emissions-standards-review.md).</summary>
public partial class EmissionsRunTests
{
    /// <summary>An operator who is asked to maximise each final: what the receiver showed during the question, and what the operator said.</summary>
    private sealed class Maximiser(VirtualMxe mxe, Func<double, string?> said) : IEmissionsOperator
    {
        public List<(double Hz, bool Live, double MeterHz)> Asked { get; } = new();
        public bool ConfirmPosition(EmissionsBand band, string polarization) { mxe.AntennaPolarization = polarization; return true; }
        public void Progress(string message) { }
        public string? MaximiseAt(EmissionsBand band, string polarization, double hz)
        {
            Asked.Add((hz, mxe.MetersContinuous, mxe.MeterHz));
            return said(hz);
        }
    }

    /// <summary>A factor with points as close as ANSI C63.5 Table 2 asks (1 MHz below 200 MHz, 5 MHz to 1 GHz).</summary>
    private static EmissionsFactor Fine(string name, double db, EmissionsFactorKind kind = EmissionsFactorKind.AntennaFactor)
    {
        var f = new EmissionsFactor { Name = name, Kind = kind };
        for (var hz = 20e6; hz < 200e6; hz += 1e6) f.Points.Add(new CorrectionPoint(hz, db));
        for (var hz = 200e6; hz <= 1.1e9 + 1; hz += 5e6) f.Points.Add(new CorrectionPoint(hz, db));
        return f;
    }

    private static EmissionsRun RunOn(VirtualBench bench, MxeScanner rx, EmissionsTemplate t, IEmissionsOperator? op = null) =>
        new EmissionsRunner(Factors, Limits).Run(t, rx, op ?? new Operator(bench.Mxe), new EmissionsRun { Simulated = true, Eut = "box" });

    // ---- the plan ----

    [Theory]
    [InlineData(30e6, true, "C/D")]
    [InlineData(30e6, false, "B")]
    [InlineData(150e3, true, "B")]
    [InlineData(150e3, false, "A")]
    [InlineData(1e9, false, "C/D")]
    [InlineData(9e3, true, "A")]
    public void A_boundary_frequency_belongs_to_the_band_a_range_starts_or_ends_in(double hz, bool asStart, string band) =>
        Assert.Equal(band, EmissionsPlan.CisprBandAt(hz, asStart)?.Band);

    [Fact]
    public void There_is_no_quasi_peak_band_above_1_GHz_or_below_9_kHz()
    {
        Assert.Null(EmissionsPlan.CisprBandAt(1.001e9));
        Assert.Null(EmissionsPlan.CisprBandAt(8e3));
        Assert.Equal(120e3, EmissionsPlan.CisprBandAt(500e6)!.Value.QpRbwHz);
    }

    [Theory]
    [InlineData("quasi-peak above 1 GHz", "only up to 1 GHz")]
    [InlineData("spans bands", "is in CISPR bands B and C/D")]
    [InlineData("wrong bandwidth", "measured with 120 kHz")]
    [InlineData("distance", "is for 3 m but the template measures at 10 m")]
    public void The_plan_refuses_a_final_that_would_not_be_the_standards(string what, string said)
    {
        var limits = new Dictionary<string, LimitLine>(Limits, StringComparer.OrdinalIgnoreCase)
        {
            ["Class B 3 m"] = new LimitLine { Name = "Class B 3 m", Points = Limits["Class B"].Points.ToList() }
        };
        var t = Template(b =>
        {
            switch (what)
            {
                case "quasi-peak above 1 GHz": b.StopHz = 1.05e9; break;
                case "spans bands": b.StartHz = 25e6; break;
                case "wrong bandwidth": b.RbwHz = 100e3; b.StepHz = 50e3; break;
                case "distance": b.ScanLimitName = b.Finals[0].LimitName = "Class B 3 m"; break;
            }
        });
        if (what == "distance") t.MeasurementDistance = "10 m";

        var plan = EmissionsPlan.Check(t, Factors, limits);

        Assert.Contains(plan.Problems, p => p.Contains(said));
        // and the limit for the distance of the measurement is not refused
        if (what == "distance")
        {
            t.MeasurementDistance = "3 m";
            Assert.True(EmissionsPlan.Check(t, Factors, limits).Ok);
        }
    }

    [Fact]
    public void The_plan_warns_where_the_lab_must_look()
    {
        var t = Template(b =>
        {
            b.Finals[0].DwellS = 0.5; // less than the settling time of the quasi-peak meter
            b.DwellS = 1e-5;          // 0.01 ms for each 60 kHz step; 0.06 ms is necessary for a C/D peak scan
        });
        t.MaximiseEachFinal = false;

        var plan = EmissionsPlan.Check(t, Factors, Limits);

        Assert.True(plan.Ok, string.Join("; ", plan.Problems));
        Assert.Contains(plan.Warnings, w => w.Contains("too short for the settling time of the meter"));
        Assert.Contains(plan.Warnings, w => w.Contains("faster than CISPR 16-2-3 Table 1"));
        Assert.Contains(plan.Warnings, w => w.Contains("uncertainty is not stated"));
        Assert.Contains(plan.Warnings, w => w.Contains("does not state its measurement distance"));
        Assert.Contains(plan.Warnings, w => w.Contains("is not maximised"));
        Assert.Contains(plan.Warnings, w => w.Contains("FCC 15.33(b)(1)"));
        Assert.Contains(plan.Warnings, w => w.Contains("ANSI C63.5 Table 2")); // the two points of the flat AF are 1080 MHz apart
        Assert.Contains(plan.Warnings, w => w.Contains("preamplifier is in the chain"));
    }

    [Fact]
    public void A_template_that_says_what_the_standards_ask_is_not_warned_about_it()
    {
        var factors = new Dictionary<string, EmissionsFactor>(Factors, StringComparer.OrdinalIgnoreCase)
        {
            ["AF (H)"] = Fine("AF (H)", 15), ["AF (V)"] = Fine("AF (V)", 16),
            ["Cable"] = Fine("Cable", 2, EmissionsFactorKind.CableLoss), ["Preamp"] = Fine("Preamp", 24, EmissionsFactorKind.PreampGain),
        };
        var t = Template(b => b.UncertaintyDb = 5.2);
        t.MeasurementDistance = "3 m";

        var plan = EmissionsPlan.Check(t, factors, Limits);

        Assert.True(plan.Ok, string.Join("; ", plan.Problems));
        foreach (var said in new[] { "uncertainty", "measurement distance", "maximised", "C63.5", "16-2-3 Table 1", "settling", "above 1 GHz" })
            Assert.DoesNotContain(plan.Warnings, w => w.Contains(said));
    }

    [Fact]
    public void A_coarse_cable_or_preamp_table_is_warned_against_the_antenna_yardstick_and_told_no_standard_sets_its_own()
    {
        // the antenna factors are fine; the two-point cable and preamp tables (30 MHz and 1.1 GHz) are not
        var factors = new Dictionary<string, EmissionsFactor>(Factors, StringComparer.OrdinalIgnoreCase)
        {
            ["AF (H)"] = Fine("AF (H)", 15), ["AF (V)"] = Fine("AF (V)", 16),
        };
        var warnings = EmissionsPlan.Check(Template(), factors, Limits).Warnings;

        var cable = Assert.Single(warnings, w => w.Contains("cable loss 'Cable'"));
        Assert.Contains("a larger interval than the step that ANSI C63.5 Table 2 gives for an antenna calibration", cable);
        Assert.Contains("no standard gives a step for a cable loss table", cable);
        Assert.Contains("CISPR 16-4-2; ANSI C63.23 5.4.3", cable);
        Assert.Single(warnings, w => w.Contains("preamplifier gain 'Preamp'") && w.Contains("no standard gives a step for a preamplifier gain table"));
        Assert.DoesNotContain(warnings, w => w.Contains("antenna factor 'AF"));
    }

    [Fact]
    public void A_mast_named_for_another_distance_than_the_template_measures_at_is_warned()
    {
        var t = Template();
        (t.Mast, t.MeasurementDistance) = ("3 m", "10 m");
        Assert.Contains(EmissionsPlan.Check(t, Factors, Limits).Warnings, w => w.Contains("check which mast this test is for"));
        t.Mast = "10 m";
        Assert.DoesNotContain(EmissionsPlan.Check(t, Factors, Limits).Warnings, w => w.Contains("the correct mast"));
        t.Mast = "North mast"; // a name without a distance says nothing about it
        Assert.DoesNotContain(EmissionsPlan.Check(t, Factors, Limits).Warnings, w => w.Contains("the correct mast"));
    }

    // ---- the run ----

    [Fact]
    public void A_final_is_measured_on_the_emission_not_on_the_step_beside_it()
    {
        // 100.05 MHz is halfway between two steps (100.02, 100.08): 1.5 dB down the 120 kHz filter from either
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.Emissions.Add(new VirtualEmission(100.05e6, Reading(38, "H"), Polarization: "H"));

        var f = Assert.Single(RunOn(bench, rx, Template()).Finals);

        Assert.Equal(100.05e6, f.Hz, 0);
        Assert.Equal(38, f.CorrectedDb, 2);
        Assert.Equal(30e3, Math.Abs(f.ScanHz - f.Hz), 0);
        Assert.Contains(f.Notes, n => n.Contains("re-centred"));

        // without re-centring the final reads the skirt of the filter
        var (bench2, rx2) = Twin();
        bench2.Mxe.NoiseFloorDbuv = 5;
        bench2.Mxe.Emissions.Add(new VirtualEmission(100.05e6, Reading(38, "H"), Polarization: "H"));

        var g = Assert.Single(RunOn(bench2, rx2, Template(b => b.RecentreFinals = false)).Finals);

        Assert.Equal(g.ScanHz, g.Hz);
        Assert.Equal(36.5, g.CorrectedDb, 2);
    }

    [Fact]
    public void A_final_close_to_its_limit_is_watched_for_the_long_dwell_and_that_reading_stands()
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.Emissions.Add(new VirtualEmission(100.02e6, Reading(42, "H"), Polarization: "H")); // 1.5 dB less than 43.52
        bench.Mxe.Emissions.Add(new VirtualEmission(500.04e6, Reading(36, "H"), Polarization: "H")); // 10 dB less than 46.02

        var run = RunOn(bench, rx, Template());

        var near = Assert.Single(run.Finals, f => Math.Abs(f.Hz - 100.02e6) < 1);
        Assert.Equal(15, near.DwellS);
        Assert.Contains(near.Notes, n => n.Contains("measured again for 15 s"));
        var far = Assert.Single(run.Finals, f => Math.Abs(f.Hz - 500.04e6) < 1);
        Assert.Equal(1, far.DwellS);
        Assert.Empty(far.Notes);
    }

    [Fact]
    public void A_reading_near_the_receiver_noise_says_so()
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = Reading(30, "H"); // the noise corrects to 30 dBµV/m
        bench.Mxe.Emissions.Add(new VirtualEmission(100.02e6, Reading(34, "H"), Polarization: "H"));

        // 4 dB more than the floor: suggested when the height above the noise of the band permits it (across the band asks for 6 dB by default)
        var run = RunOn(bench, rx, Template(b => { b.PeakExcursionDb = 3; b.PeakAboveNoiseDb = 3; }));

        var f = Assert.Single(run.Finals);
        Assert.Contains(f.Notes, n => n.Contains("receiver noise"));
    }

    [Fact]
    public void Each_final_waits_for_the_operator_to_maximise_it_with_the_meters_live_and_records_what_they_said()
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.Emissions.Add(new VirtualEmission(100.02e6, Reading(38, "H"), Polarization: "H"));
        var op = new Maximiser(bench.Mxe, _ => "maximised by the operator — turntable 135°, mast 1.6 m");

        var run = RunOn(bench, rx, Template(), op);

        var asked = Assert.Single(op.Asked);
        Assert.True(asked.Live);
        Assert.Equal(100.02e6, asked.MeterHz, 0);
        Assert.Equal("maximised by the operator — turntable 135°, mast 1.6 m", Assert.Single(run.Finals).Position);

        // with maximisation off, no person is asked, and nothing is recorded as maximised
        var (bench2, rx2) = Twin();
        bench2.Mxe.NoiseFloorDbuv = 5;
        bench2.Mxe.Emissions.Add(new VirtualEmission(100.02e6, Reading(38, "H"), Polarization: "H"));
        var op2 = new Maximiser(bench2.Mxe, _ => "should not be asked");
        var t = Template();
        t.MaximiseEachFinal = false;

        var run2 = RunOn(bench2, rx2, t, op2);

        Assert.Empty(op2.Asked);
        Assert.Equal("", Assert.Single(run2.Finals).Position);
        Assert.Contains(run2.Warnings, w => w.Contains("not maximised", StringComparison.OrdinalIgnoreCase) || w.Contains("NOT maximised"));
    }

    [Fact]
    public void The_operator_can_stop_the_run_while_maximising()
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.Emissions.Add(new VirtualEmission(100.02e6, Reading(38, "H"), Polarization: "H"));

        var run = RunOn(bench, rx, Template(), new Maximiser(bench.Mxe, _ => null));

        Assert.Equal("aborted", run.Outcome);
        Assert.Contains("maximising", run.OutcomeDetail);
        Assert.Empty(run.Finals);
        Assert.Equal("SA", bench.Mxe.Mode); // still released
    }

    [Fact]
    public void An_emission_over_the_limit_without_a_final_makes_the_run_incomplete_not_a_pass()
    {
        // two broadband emissions, with peak more than the limit and quasi-peak 10 dB less than it; MaxPeaks 1 measures only the nearer emission
        void Stage(VirtualMxe mxe)
        {
            mxe.NoiseFloorDbuv = 5;
            mxe.Emissions.Add(new VirtualEmission(100.02e6, Reading(46, "H"), QpBelowPeakDb: 10, Polarization: "H")); // peak 2.48 more than 43.52
            mxe.Emissions.Add(new VirtualEmission(300e6, Reading(49, "H"), QpBelowPeakDb: 10, Polarization: "H"));    // peak 2.98 more than 46.02
        }
        var (bench, rx) = Twin();
        Stage(bench.Mxe);

        var run = RunOn(bench, rx, Template(b => b.MaxPeaks = 1));

        Assert.Equal("INCOMPLETE", run.Verdict);
        var f = Assert.Single(run.Finals);
        Assert.Equal(300e6, f.Hz, 0);
        Assert.True(f.Pass);
        Assert.Equal(100.02e6, Assert.Single(run.Scans.Single(s => s.Polarization == "H").Uncovered).Hz, 0);

        // with room for both, both are measured and the run passes
        var (bench2, rx2) = Twin();
        Stage(bench2.Mxe);
        var all = RunOn(bench2, rx2, Template());
        Assert.Equal("PASS", all.Verdict);
        Assert.Equal(2, all.Finals.Count);
        Assert.All(all.Scans, s => Assert.Empty(s.Uncovered));
    }

    [Fact]
    public void A_prescan_passes_on_its_peak_reading_only_when_every_point_is_under_the_limit()
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.Emissions.Add(new VirtualEmission(100.02e6, Reading(30, "H"), Polarization: "H"));
        var under = RunOn(bench, rx, Template(b => b.Finals.Clear()));
        Assert.Equal("PASS", under.Verdict);
        Assert.All(under.Scans, s => Assert.True(s.Judged));

        var (bench2, rx2) = Twin();
        bench2.Mxe.NoiseFloorDbuv = 5;
        bench2.Mxe.Emissions.Add(new VirtualEmission(100.02e6, Reading(45, "H"), Polarization: "H")); // 1.48 over
        Assert.Equal("INCOMPLETE", RunOn(bench2, rx2, Template(b => b.Finals.Clear())).Verdict);

        // with no limit at all nothing can be judged
        var (bench3, rx3) = Twin();
        Assert.Equal("PRESCAN ONLY", RunOn(bench3, rx3, Template(b => { b.Finals.Clear(); b.ScanLimitName = ""; })).Verdict);
    }

    [Fact]
    public void The_receivers_integrity_register_is_read_and_cleared()
    {
        var (bench, rx) = Twin();
        bench.Mxe.IntegrityEvent = 16 | 8; // bit 4 Input Overload, bit 3 Uncalibrated summary (N9020-90095)

        var i = rx.Integrity();

        Assert.True(i.InputOverload);
        Assert.True(i.Uncalibrated);
        Assert.Equal("", i.Unreadable);
        Assert.Contains("overload", i.Describe());
        Assert.Contains("[integrity 24, uncalibrated 0]", i.Describe()); // the bits read, for the record
        Assert.False(rx.Integrity().Questionable);
        Assert.Contains(":STATus:QUEStionable:INTegrity:EVENt?", bench.GetInstrument("mxe").CommandLog);
        Assert.Contains(":STATus:QUEStionable:INTegrity:UNCalibrated:EVENt?", bench.GetInstrument("mxe").CommandLog);
        // bit 12 is counted as the overload of the receiver in the EMI application (the reading of the EMI reference), not in the analyzer,
        // where the lab's MXE set it after every sweep (2026-10-21) with nothing overloaded
        bench.Mxe.IntegrityEvent = 4096;
        Assert.True(rx.Integrity().InputOverload);
        rx.PrepareScan(EmiScanSettings.Of(Template(b => { b.ScanType = EmissionsScanType.Analyzer; b.StepHz = 50e3; }).Bands[0]));
        rx.Integrity(); // what the switch latched (12288), cleared
        bench.Mxe.IntegrityEvent = 4096;
        var sa = rx.Integrity();
        Assert.False(sa.InputOverload);
        Assert.False(sa.Questionable);
        Assert.Equal("", sa.Describe());
        bench.Mxe.IntegrityEvent = 16;
        Assert.True(rx.Integrity().InputOverload);
    }

    [Fact]
    public void A_receiver_overload_in_a_scan_or_a_final_decides_nothing()
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.OverloadAtMixerDbuv = 40; // the emission reaches the mixer at 45 dBµV through 10 dB of attenuation
        bench.Mxe.Emissions.Add(new VirtualEmission(100.02e6, Reading(48, "H"), Polarization: "H")); // more than the limit

        var run = RunOn(bench, rx, Template());

        Assert.Equal("INCOMPLETE", run.Verdict); // not FAIL: an overloaded reading is not that of the emission
        Assert.Contains("overload", run.Scans.Single(s => s.Polarization == "H").Integrity);
        Assert.Equal("", run.Scans.Single(s => s.Polarization == "V").Integrity);
        var f = Assert.Single(run.Finals);
        Assert.False(f.Pass);
        Assert.Contains("overload", f.Integrity);
    }

    [Fact]
    public void An_overload_latched_before_the_run_is_cleared_not_blamed_on_a_scan()
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.IntegrityEvent = 4096; // from anything that ran before
        bench.Mxe.Emissions.Add(new VirtualEmission(100.02e6, Reading(38, "H"), Polarization: "H"));

        var run = RunOn(bench, rx, Template());

        Assert.Equal("PASS", run.Verdict);
        Assert.All(run.Scans, s => Assert.Equal("", s.Integrity));
        Assert.All(run.Finals, f => Assert.Equal("", f.Integrity));
    }

    [Fact]
    public void The_verdict_puts_a_clean_fail_first_then_what_the_run_cannot_say_then_a_pass()
    {
        static EmissionsFinalResult Final(double level, string integrity = "") =>
            new("b", "H", 100e6, EmissionsDetector.QuasiPeak, 1, level, 0, level, "L", 40) { Integrity = integrity };
        static EmissionsRun Complete(params EmissionsFinalResult[] finals) =>
            new() { Outcome = "complete", Finals = finals.ToList(), Scans = { new EmissionsScanResult { Judged = true } } };

        Assert.Equal("FAIL", Complete(Final(41), Final(30, "overload")).Verdict);
        Assert.Equal("INCOMPLETE", Complete(Final(41, "overload")).Verdict);
        Assert.Equal("INCOMPLETE", Complete(Final(30, "overload")).Verdict);
        Assert.Equal("PASS", Complete(Final(30)).Verdict);
        var uncovered = Complete(Final(30));
        uncovered.Scans[0].Uncovered.Add(new EmissionsPoint(200e6, 50, 45, 40));
        Assert.Equal("INCOMPLETE", uncovered.Verdict);
        var overloadedScan = Complete(Final(30));
        overloadedScan.Scans[0].Integrity = "overload";
        Assert.Equal("INCOMPLETE", overloadedScan.Verdict);
        Assert.Equal("PRESCAN ONLY", new EmissionsRun { Outcome = "complete", Scans = { new EmissionsScanResult() } }.Verdict);
        Assert.Equal("ABORTED", new EmissionsRun { Outcome = "aborted" }.Verdict);
    }

    // ---- choosing the final points ----

    /// <summary>An operator who answers each ChoosePeaks call from a script: round 0 and the "more" rounds.</summary>
    private sealed class Chooser(VirtualMxe mxe, Func<EmissionsScanResult, IReadOnlyList<EmissionsPoint>, int, PeakChoice?> choose) : IEmissionsOperator
    {
        public List<(string Pol, int Round, int Suggested)> Asked { get; } = new();
        public bool ConfirmPosition(EmissionsBand band, string polarization) { mxe.AntennaPolarization = polarization; return true; }
        public void Progress(string message) { }
        public PeakChoice? ChoosePeaks(EmissionsScanResult scan, EmissionsBand band, string polarization, IReadOnlyList<EmissionsPoint> suggested, int round)
        {
            Asked.Add((polarization, round, suggested.Count));
            return choose(scan, suggested, round);
        }
    }

    private static void TwoEmissions(VirtualMxe mxe)
    {
        mxe.NoiseFloorDbuv = 5;
        mxe.Emissions.Add(new VirtualEmission(100.02e6, Reading(40, "H"), Polarization: "H")); // 3.5 dB under
        mxe.Emissions.Add(new VirtualEmission(300e6, Reading(48, "H"), Polarization: "H"));    // 2 dB over
    }

    [Fact]
    public void By_default_the_prescans_peaks_are_measured_as_picked_and_the_record_says_automatic()
    {
        var (bench, rx) = Twin();
        TwoEmissions(bench.Mxe);
        var run = RunOn(bench, rx, Template());
        var h = run.Scans.Single(s => s.Polarization == "H");
        Assert.Equal("automatic", h.PeaksChosenBy);
        Assert.Equal(2, h.Peaks.Count);
        Assert.Equal(2, run.Finals.Count(f => f.Polarization == "H"));
        Assert.Equal("FAIL", run.Verdict);
    }

    [Fact]
    public void The_operator_may_drop_and_add_points_and_a_dropped_point_over_the_limit_leaves_the_run_incomplete()
    {
        var (bench, rx) = Twin();
        TwoEmissions(bench.Mxe);
        var op = new Chooser(bench.Mxe, (scan, suggested, round) => round > 0 ? new(Array.Empty<EmissionsPoint>(), PeakChoice.Operator)
            // drop the emission that is more than the limit, keep the other, add a point of the trace between them (given 1 Hz off: snapped)
            : new(suggested.Where(p => p.Hz < 200e6).Append(scan.Points.First(p => p.Hz > 150e6) with { Hz = scan.Points.First(p => p.Hz > 150e6).Hz + 1 }).ToList(), PeakChoice.Operator));

        var run = RunOn(bench, rx, Template(), op);

        var h = run.Scans.Single(s => s.Polarization == "H");
        Assert.Equal("the operator: 1 of 2 suggested kept, 1 added", h.PeaksChosenBy);
        Assert.Equal(2, h.Peaks.Count);
        Assert.DoesNotContain(h.Peaks, p => Math.Abs(p.Hz - 300e6) < 1);
        Assert.Contains(h.Peaks, p => Math.Abs(p.Hz - 100.02e6) < 1);
        var added = h.Peaks.Single(p => p.Hz > 150e6);
        Assert.Contains(added, h.Points); // snapped onto the trace
        Assert.All(run.Finals.Where(f => f.Polarization == "H"), f => Assert.True(f.Pass));
        // the emission that is more than the limit was not measured: the run cannot pass it
        Assert.Equal("INCOMPLETE", run.Verdict);
        Assert.Equal(300e6, Assert.Single(h.Uncovered).Hz, 0);
        // asked one time for every scan with the suggestions, one more time for every scan after the finals (the emission that was not measured is still offered)
        Assert.Equal(new[] { ("H", 0, 2), ("V", 0, 0), ("H", 1, 1), ("V", 1, 0) }, op.Asked);
    }

    [Fact]
    public void After_the_finals_the_operator_may_measure_more_and_an_already_measured_point_is_not_measured_twice()
    {
        var (bench, rx) = Twin();
        TwoEmissions(bench.Mxe);
        var op = new Chooser(bench.Mxe, (scan, suggested, round) => round switch
        {
            0 => new(suggested.Take(1).ToList(), PeakChoice.Operator),                           // only the first
            1 => new(suggested.Concat(scan.Points.Where(p => Math.Abs(p.Hz - 100.02e6) < 1)).ToList(), PeakChoice.Operator), // the rest, plus one already measured
            _ => new(Array.Empty<EmissionsPoint>(), PeakChoice.Operator)
        });

        var run = RunOn(bench, rx, Template(), op);

        var h = run.Scans.Single(s => s.Polarization == "H");
        Assert.Equal(2, h.Peaks.Count);
        Assert.Equal(2, run.Finals.Count(f => f.Polarization == "H"));
        Assert.Equal("the operator: 2 of 2 suggested kept, 0 added", h.PeaksChosenBy);
        Assert.Equal("FAIL", run.Verdict);
        Assert.Equal(3, op.Asked.Count(a => a.Pol == "H"));
    }

    [Fact]
    public void Stopping_while_choosing_aborts_the_run_and_leaves_the_suggestions_on_the_scan()
    {
        var (bench, rx) = Twin();
        TwoEmissions(bench.Mxe);
        var run = RunOn(bench, rx, Template(), new Chooser(bench.Mxe, (_, _, _) => null));
        Assert.Equal("aborted", run.Outcome);
        Assert.Contains("choosing the final points", run.OutcomeDetail);
        Assert.Equal(2, run.Scans.Count); // every polarisation scanned before the choice
        Assert.Equal(2, run.Scans.Single(s => s.Polarization == "H").Peaks.Count);
        Assert.Empty(run.Finals);
        Assert.Equal("SA", bench.Mxe.Mode);
    }

    [Fact]
    public void A_prescan_without_finals_keeps_its_peaks_and_asks_nobody()
    {
        var (bench, rx) = Twin();
        TwoEmissions(bench.Mxe);
        var op = new Chooser(bench.Mxe, (_, _, _) => throw new InvalidOperationException("not asked"));
        var run = RunOn(bench, rx, Template(b => b.Finals.Clear()), op);
        Assert.Empty(op.Asked);
        Assert.Equal(2, run.Scans.Single(s => s.Polarization == "H").Peaks.Count);
        Assert.Equal("", run.Scans[0].PeaksChosenBy);
    }

    [Fact]
    public void Nearest_finds_the_closest_trace_point()
    {
        var trace = Enumerable.Range(0, 100).Select(i => new EmissionsPoint(30e6 + i * 1e6, 0, 0, null)).ToList();
        Assert.Equal(30e6, EmissionsPeaks.Nearest(trace, 1e6)!.Hz);
        Assert.Equal(129e6, EmissionsPeaks.Nearest(trace, 5e9)!.Hz);
        Assert.Equal(57e6, EmissionsPeaks.Nearest(trace, 57.4e6)!.Hz);
        Assert.Equal(58e6, EmissionsPeaks.Nearest(trace, 57.6e6)!.Hz);
        Assert.Null(EmissionsPeaks.Nearest(Array.Empty<EmissionsPoint>(), 1e6));
    }

    // ---- the report ----

    [Fact]
    public void The_report_says_how_each_level_was_reached_the_highest_emissions_and_what_was_left_unmeasured()
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.Emissions.Add(new VirtualEmission(100.02e6, Reading(46, "H"), QpBelowPeakDb: 10, Polarization: "H"));
        bench.Mxe.Emissions.Add(new VirtualEmission(300e6, Reading(49, "H"), QpBelowPeakDb: 10, Polarization: "H"));
        var t = Template(b => { b.MaxPeaks = 1; b.UncertaintyDb = 5.2; });
        t.MeasurementDistance = "3 m";

        var run = RunOn(bench, rx, t);
        var html = EmissionsReport.Html(run);
        var csv = EmissionsRecords.FinalsCsv(run);

        Assert.Contains("receiver reading (dBµV) + antenna factor (dB/m)", html);
        Assert.Contains("±5.2 dB (k = 2)", html);
        Assert.Contains("not used to decide them", html);
        Assert.Contains("measured at 3 m", html);
        Assert.Contains("Highest emissions relative to the limit", html);
        Assert.Contains("came within 20 dB of the limit", html); // one final: the noise level is given as an alternative
        Assert.Contains("without a final measurement", html);
        Assert.Contains("dwell 1 ms per step", html);
        Assert.StartsWith("band,polarization,frequency_mhz,detector,dwell_s,reading_dbuv,factors_db,corrected_db,limit,limit_db,margin_db,result," +
                          "prescan_mhz,rbw_khz,contributions,position,notes,prescan_position,mast_m,turntable_deg\n", csv);
        Assert.Contains("AF (H)=15.00; Cable=2.00; Preamp=-24.00", csv);
    }

    [Fact]
    public void A_report_takes_the_sections_asked_for_and_pictures_the_charts_the_window_drew()
    {
        var (bench, rx) = Twin();
        TwoEmissions(bench.Mxe);
        var t = Template(b => b.StopHz = 300e6); // two bands inside the range of the tables: 30–300 and 300–1000 MHz
        var high = Template(b => { b.Name = "high"; b.StartHz = 300e6; b.StopHz = 1e9; }).Bands[0];
        t.Bands.Add(high);
        var run = RunOn(bench, rx, t);
        run.Station = "3 m chamber";
        run.Details = new RunDetails { Eut = "Widget", EutSerial = "W-001", JobReference = "J-42", OperatingMode = "idle", Supply = "120 V 60 Hz", Chamber = "3 m" };

        // everything, as at close: every section, the chart of both bands and one for each band
        var all = EmissionsReport.Html(run);
        foreach (var section in new[] { "Bands and settings", "<h2>Scans</h2>", "All bands", "Final measurements", "Highest emissions", "Tables used", "Receiver settings (read back)" })
            Assert.Contains(section, all);
        Assert.Contains("s/n W-001", all);
        Assert.Contains("<dt>Job</dt><dd>J-42</dd>", all);
        Assert.Contains("<dt>Station</dt><dd>3 m chamber</dd>", all);
        Assert.Contains("<dt>Supply</dt><dd>120 V 60 Hz</dd>", all);
        Assert.Equal(3, all.Split("<svg ").Length - 1); // all bands, and each band
        Assert.Contains("stroke-dasharray", all);        // the band edge on the chart of both bands
        Assert.DoesNotContain("Tested by", all);

        // the results preset: for a reader, without the trail; signatures if asked for
        var signed = EmissionsReportOptions.Results;
        signed.Signatures = true;
        var results = EmissionsReport.Html(run, options: signed);
        foreach (var gone in new[] { "Bands and settings", "Tables used", "Receiver settings (read back)", "<h2>Warnings</h2>" })
            Assert.DoesNotContain(gone, results);
        Assert.Contains("Final measurements", results);
        Assert.Contains("Highest emissions", results);
        Assert.Contains("Tested by", results);
        Assert.Contains("Reviewed by", results);
        Assert.Contains("reported ", results); // says that it was made from the record at a later time

        // PNG charts: the images of the window replace the drawing of the page, where the window gave them
        var pngs = EmissionsReport.Html(run, options: new EmissionsReportOptions { ChartsAsPng = true },
                                        charts: new Dictionary<string, string> { ["*"] = "charts/all bands.png", ["30-1000"] = "charts/30-1000.png" });
        Assert.Contains("<img src=\"charts/all bands.png\"", pngs);
        Assert.Contains("<img src=\"charts/30-1000.png\"", pngs);
        Assert.Equal(1, pngs.Split("<svg ").Length - 1); // the band with no image keeps its drawing

        // the writer: its own folder, and the record is not changed
        var dir = Path.Combine(Path.GetTempPath(), "caffeinated-report-" + Guid.NewGuid().ToString("n"));
        try
        {
            var path = EmissionsReportWriter.Write(dir, run, ReportBlocks.ResultsLayout(ReportKind.Emissions));
            Assert.Equal(Path.Combine(dir, "report.html"), path);
            Assert.Contains("Final measurements", File.ReadAllText(path));
            // for the pane of the editor: every block is anchored with its index, and the click script occurs one time
            var anchored = EmissionsReport.Html(run, layout: ReportBlocks.ResultsLayout(ReportKind.Emissions), anchors: true);
            Assert.Contains("<div class=\"blk\" data-block=\"0\">", anchored);
            Assert.Contains("chrome.webview.postMessage", anchored);
            Assert.DoesNotContain("data-block=", File.ReadAllText(path));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
