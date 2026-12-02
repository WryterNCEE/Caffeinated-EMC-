using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// The desk check of 2026-10-26 (no chamber time): the commands of the MXE compared with its manuals, a new review of the
/// engine, and every TDK set-up rehearsed on the twin. These tests pin what the desk check found.
/// </summary>
public partial class EmissionsRunTests
{
    [Fact]
    public void An_analyzer_final_at_the_band_edge_stays_inside_the_band_its_tables_cover()
    {
        // An emission immediately above 1 GHz: the last point of the prescan sees its skirt, and the zoom of the final goes
        // farther than the band. The peak there does not belong to this band, and the limit stops at 1 GHz (the run stopped
        // "outside its coverage").
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.Emissions.Add(new VirtualEmission(1000.08e6, 75));
        var template = Analyzer(b => b.MaxPeaks = 1);

        var run = new EmissionsRunner(Factors, Limits).Run(template, rx, new Operator(bench.Mxe), new EmissionsRun());

        Assert.True(run.Outcome == "complete", $"{run.Outcome}: {run.OutcomeDetail}");
        Assert.NotEmpty(run.Finals);
        Assert.All(run.Finals, f => Assert.InRange(f.Hz, 30e6, 1e9));
    }

    [Fact]
    public void One_CISPR_detector_at_a_time_is_what_the_analyzer_is_asked_for()
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.Emissions.Add(new VirtualEmission(500.0e6, 47, QpBelowPeakDb: 2, AvgBelowPeakDb: 6));
        var settings = EmiScanSettings.Of(Analyzer(b =>
        {
            b.Finals.Clear();
            foreach (var d in new[] { EmissionsDetector.QuasiPeak, EmissionsDetector.CisprAverage })
                b.Finals.Add(new EmissionsFinal { Detector = d, LimitName = "Class B", DwellS = 0.1 });
        }).Bands[0]);
        rx.PrepareScan(settings);

        var reading = rx.Measure(500.0e6, settings, 0.1);

        Assert.Empty(bench.Mxe.DetectorsForced);
        Assert.InRange(reading.PeakDbuv, 46.4, 47.6);
        Assert.InRange(reading.QuasiPeakDbuv, 44.4, 45.6);
        Assert.InRange(reading.CisprAverageDbuv, 40.4, 41.6);
        var log = bench.GetInstrument("mxe").CommandLog;
        // only trace 1, and its detector changes between sweeps: peak, then quasi-peak, then CISPR average
        var onTrace1 = log.Where(c => c.StartsWith(":SENSe:DETector:TRACe1 ", StringComparison.Ordinal)).Select(c => c.Split(' ')[1]).ToList();
        Assert.Equal(new[] { "POSitive", "QPEak", "EAVerage" }, onTrace1.Where((d, k) => k == 0 || d != onTrace1[k - 1]).TakeLast(3));
    }

    [Fact]
    public void A_Legacy_trace_switch_left_on_is_switched_off_for_the_run_and_put_back()
    {
        var (bench, rx) = Twin();
        bench.Mxe.CompatibleTrace = true; // TDK or the front panel left it on: a "single" max hold would be one sweep
        rx.PrepareScan(EmiScanSettings.Of(Analyzer().Bands[0]));
        Assert.False(bench.Mxe.CompatibleTrace);
        var released = rx.Release();
        Assert.True(bench.Mxe.CompatibleTrace);
        Assert.Contains("Legacy trace switch was on", released);

        var (bench2, rx2) = Twin();
        rx2.PrepareScan(EmiScanSettings.Of(Analyzer().Bands[0]));
        Assert.DoesNotContain("Legacy", rx2.Release()); // it was off when found: there is nothing to say
        Assert.DoesNotContain(":CONTrol:COMPatible:TRACe OFF", bench2.GetInstrument("mxe").CommandLog);
    }

    [Fact]
    public void A_table_listed_twice_is_refused_not_counted_twice()
    {
        var plan = EmissionsPlan.Check(Template(b => b.Factors.Add("cable")), Factors, Limits);
        Assert.False(plan.Ok);
        Assert.Contains(plan.Problems, p => p.Contains("'Cable' is among the band's losses and gains twice"));
    }

    [Fact]
    public void A_run_that_turns_the_antenna_itself_takes_H_and_V_only()
    {
        var template = Template();
        template.Polarizations = new List<string> { "Horizontal", "V" };
        template.AutoMaximiseFinals = true;
        Assert.Contains(EmissionsPlan.Check(template, Factors, Limits).Problems, p => p.Contains("polarisation 'Horizontal'") && p.Contains("H and V only"));
        template.AutoMaximiseFinals = false; // the operator turns it: any name that the lab uses
        Assert.DoesNotContain(EmissionsPlan.Check(template, Factors, Limits).Problems, p => p.Contains("H and V only"));
    }

    [Fact]
    public void A_missing_limit_or_table_names_the_ones_CaffeinatedData_has_like_it()
    {
        // a TDK set-up names "… Limit at 10m" where CaffeinatedData has "… Limit at 10m (2dB down) PEAK" (the file was renamed after that time)
        var plan = EmissionsPlan.Check(Template(b => { b.ScanLimitName = "Class"; b.Factors[0] = "Cab"; }), Factors, Limits);
        Assert.Contains(plan.Problems, p => p.Contains("limit line 'Class' is not in CaffeinatedData — in CaffeinatedData: 'Class B'"));
        Assert.Contains(plan.Problems, p => p.Contains("factor 'Cab' is not in CaffeinatedData") && !p.Contains("in CaffeinatedData: 'Cable'")); // less than 4 letters: no guess
    }

    [Fact]
    public void Peak_settings_and_the_long_dwell_are_checked()
    {
        var plan = EmissionsPlan.Check(Template(b => { b.PeakExcursionDb = -1; b.NearLimitDb = -2; b.LongDwellWithinDb = 3; b.LongDwellS = 0; b.MaxPeaks = 5000; }), Factors, Limits);
        Assert.Contains(plan.Problems, p => p.Contains("peak excursion must be 0 dB or more"));
        Assert.Contains(plan.Problems, p => p.Contains("'near the limit' must be 0 dB or more"));
        Assert.Contains(plan.Problems, p => p.Contains("a long dwell of 0 s is outside 0–100 s"));
        Assert.Contains(plan.Problems, p => p.Contains("Max peaks of 5000"));
        var shortDwell = EmissionsPlan.Check(Template(b => b.LongDwellS = 5), Factors, Limits);
        Assert.Contains(shortDwell.Warnings, w => w.Contains("15 s or more"));
        // a swept or analyzer band has no dwell for each step to check
        Assert.DoesNotContain(EmissionsPlan.Check(Analyzer(b => b.DwellS = 0), Factors, Limits).Problems, p => p.Contains("per step is outside"));
    }

    [Fact]
    public void A_scan_that_sees_only_the_receivers_noise_says_to_check_the_antennas_input()
    {
        // the cable of the antenna is on RF Input 1, and the band measures on Input 2: the run sees only noise and would PASS without a message
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.AntennaPort = "RFIN";
        bench.Mxe.Emissions.Add(new VirtualEmission(500.0e6, 60));
        var run = new EmissionsRunner(Factors, Limits).Run(Analyzer(b => b.RfInput = 2), rx, new Operator(bench.Mxe), new EmissionsRun());
        Assert.Contains(run.Warnings, w => w.Contains("nothing in the band stands 6 dB above the receiver's own noise") && w.Contains("RF Input 2"));

        // on the correct input the run sees the emission: it says nothing
        var (bench2, rx2) = Twin();
        bench2.Mxe.NoiseFloorDbuv = 5;
        bench2.Mxe.AntennaPort = "RFIN2";
        bench2.Mxe.Emissions.Add(new VirtualEmission(500.0e6, 60));
        var run2 = new EmissionsRunner(Factors, Limits).Run(Analyzer(b => b.RfInput = 2), rx2, new Operator(bench2.Mxe), new EmissionsRun());
        Assert.DoesNotContain(run2.Warnings, w => w.Contains("receiver's own noise"));
    }

    [Fact]
    public void A_chosen_final_that_could_not_be_measured_keeps_the_run_from_passing()
    {
        var run = new EmissionsRun { Outcome = "complete" };
        run.Scans.Add(new EmissionsScanResult { Judged = true });
        Assert.Equal("PASS", run.Verdict);
        run.FinalsNotMeasured.Add("30-1000 H: the final at 500 MHz was NOT measured — a meter answered -1000");
        Assert.Equal("INCOMPLETE", run.Verdict);
    }
}

/// <summary>The positioner review of 2026-10-26: a positioner failure stops the run; after a pause, nothing moves until the operator says that the chamber is clear.</summary>
public partial class EmissionsRunTests
{
    /// <summary>A mast and turntable that fail on the first turntable move (for example, a runaway).</summary>
    private sealed class FailingPositioner : IEmissionsPositioner
    {
        public int Moves;
        public bool HasMast => true;
        public bool HasTurntable => true;
        public string Describe() => "failing twin";
        public IReadOnlyList<string> Check(IReadOnlyList<double> heightsM, IReadOnlyList<double> anglesDeg, IReadOnlyList<string> polarizations) => Array.Empty<string>();
        public void SetPolarization(string polarization, CancellationToken cancel) { }
        public double MoveMast(double heightM, CancellationToken cancel, Action<double>? whileMoving = null) { Moves++; whileMoving?.Invoke(heightM); return heightM; }
        public double MoveTurntable(double deg, CancellationToken cancel, Action<double>? whileMoving = null) { Moves++; throw new ScpiException("turntable runaway: 386° and still turning"); }
        public (double? MastM, double? TurntableDeg) MoveTo(double? heightM, double? deg, CancellationToken cancel) { Moves++; return (heightM, deg); }
        public string ReadPosition() => "mast 1 m, turntable 0°";
        public (double? MastM, double? TurntableDeg) ReadPositions() => (1, 0);
        public event Action<Caffeinated.Drivers.Sunol.Sc99vAxis, double>? PositionRead { add { } remove { } }
        public void Dispose() { }
    }

    /// <summary>An operator who maximises manually (a pause) and says that the chamber is clear only the first <paramref name="clears"/> times.</summary>
    private sealed class NotClearOperator(VirtualMxe mxe, int clears = 0) : IEmissionsOperator
    {
        public List<string> Asked { get; } = new();
        public bool ConfirmPosition(EmissionsBand band, string polarization) { mxe.AntennaPolarization = polarization; return true; }
        public void Positioned(EmissionsBand band, string polarization, EmissionsScanPosition position, int index, int count) => mxe.AntennaPolarization = polarization;
        public void Progress(string message) { }
        public string? MaximiseAt(EmissionsBand band, string polarization, double hz) => "";
        public bool ConfirmChamberClear(string next) { Asked.Add(next); return Asked.Count <= clears; }
    }

    [Fact]
    public void A_positioner_failure_during_the_finals_ends_the_run_and_never_moves_on_to_the_next_final()
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.Emissions.Add(new VirtualEmission(300.0e6, Reading(40, "H"), Polarization: "H"));
        bench.Mxe.Emissions.Add(new VirtualEmission(600.0e6, Reading(42, "H"), Polarization: "H"));
        var template = AutoMaximising(b => b.MaxPeaks = 2);
        template.Polarizations = new List<string> { "H" };
        var positioner = new FailingPositioner();

        var run = new EmissionsRunner(Factors, Limits).Run(template, rx, new Operator(bench.Mxe), new EmissionsRun(), default, positioner);

        Assert.Equal("error", run.Outcome);
        Assert.Contains("runaway", run.OutcomeDetail);
        Assert.Empty(run.FinalsNotMeasured); // not "one final skipped": the run stopped
        Assert.Equal(1, positioner.Moves);
    }

    [Fact]
    public void After_maximising_by_hand_the_mast_and_turntable_wait_for_the_chamber_to_be_said_clear()
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.Emissions.Add(new VirtualEmission(300.0e6, Reading(40, "H"), Polarization: "H"));
        bench.Mxe.Emissions.Add(new VirtualEmission(600.0e6, Reading(42, "H"), Polarization: "H"));
        var template = AutoMaximising(b => b.MaxPeaks = 2);
        template.MaximiseEachFinal = true; // the run maximises, then the operator maximises — possibly in the chamber
        template.Polarizations = new List<string> { "H" };
        using var positioner = TwinPositioner(bench, template);
        // clear after the prompt of the scan (the first move of the finals asks: the review of 2026-10-27), not after the manual maximisation
        var op = new NotClearOperator(bench.Mxe, clears: 1);

        var run = new EmissionsRunner(Factors, Limits).Run(template, rx, op, new EmissionsRun(), default, positioner);

        Assert.Equal("aborted", run.Outcome);
        Assert.Contains("the operator did not confirm that the chamber is clear", run.OutcomeDetail);
        Assert.Equal(2, op.Asked.Count); // after the prompt of the scan, then after the first pause; the second answer stopped everything
        Assert.Single(run.Finals.Select(f => f.Hz).Distinct()); // the first final, measured before the pause stopped; nothing after it
    }
}
