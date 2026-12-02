using System.Globalization;
using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Keysight;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// The finals of an analyzer band, TDK's current way on this receiver (the lab, 2026-10-23: "it leaves it in SA and cuts
/// span down, then uses clear write"; TDK's manual p.190). The analyzer stays selected and zooms to each emission. It does a
/// peak search, then one sweep for each detector on trace 1. Each sweep is at least as long as the dwell of the final.
/// Nothing in the receiver switches between finals. In the chamber, the finals through the meters made the receiver
/// click at each final.
/// </summary>
public partial class EmissionsRunTests
{
    [Fact]
    public void An_analyzer_bands_finals_are_taken_in_the_analyzer_zoomed_to_each_emission_with_a_trace_per_detector()
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.NoiseAvgBelowPeakDb = 10;
        // 500.03 MHz: 30 kHz from the 50 kHz prescan grid (500.00 / 500.05). Its average is 6 dB less than its peak.
        bench.Mxe.Emissions.Add(new VirtualEmission(500.03e6, Reading(40, "H"), AvgBelowPeakDb: 6, Polarization: "H"));
        var template = Analyzer(b =>
        {
            b.Finals.Clear();
            b.Finals.Add(new EmissionsFinal { Detector = EmissionsDetector.Peak, LimitName = "Class B", DwellS = 1 });
            b.Finals.Add(new EmissionsFinal { Detector = EmissionsDetector.CisprAverage, LimitName = "Class B", DwellS = 1 });
        });

        var run = new EmissionsRunner(Factors, Limits).Run(template, rx, new Operator(bench.Mxe), new EmissionsRun());

        Assert.True(run.Outcome == "complete", $"{run.Outcome}: {run.OutcomeDetail}");
        var log = bench.GetInstrument("mxe").CommandLog;
        Assert.DoesNotContain(":INSTrument:SELect EMI", log);
        Assert.Contains(":SENSe:DETector:TRACe1 POSitive", log);
        // one sweep for each detector on trace 1, and the others are inactive: the analyzer runs one CISPR detector at a time (SA manual, Trace/Detector)
        Assert.Contains(":SENSe:DETector:TRACe1 EAVerage", log);
        Assert.DoesNotContain(log, c => c.StartsWith(":SENSe:DETector:TRACe2", StringComparison.Ordinal) || c.StartsWith(":SENSe:DETector:TRACe3", StringComparison.Ordinal));
        Assert.DoesNotContain(log, c => c is ":TRACe2:UPDate ON" or ":TRACe3:UPDate ON");
        Assert.Empty(bench.Mxe.DetectorsForced); // no detector was forced at any time "due to physical constraints"
        Assert.Contains(":SENSe:BANDwidth:VIDeo:AUTO ON", log);
        Assert.DoesNotContain(":TRACe:DATA? TRACE2", log);
        var finals = run.Finals.Where(f => f.Polarization == "H").ToList();
        Assert.Equal(2, finals.Count);
        var peak = finals.Single(f => f.Detector == EmissionsDetector.Peak);
        var avg = finals.Single(f => f.Detector == EmissionsDetector.CisprAverage);
        // The final was measured on the emission. The peak search found the emission in the 240 kHz span (the prescan point was the adjacent grid point).
        Assert.InRange(peak.Hz, 500.03e6 - 3000, 500.03e6 + 3000); // in a few 1.2 kHz buckets: the ripple of the twin tilts the flat top
        Assert.Equal(peak.Hz, avg.Hz);
        Assert.InRange(Math.Abs(peak.ScanHz - peak.Hz), 15e3, 35e3);
        Assert.Contains(peak.Notes, n => n.StartsWith("re-centred from the prescan point") && n.Contains("240 kHz span"));
        Assert.InRange(peak.CorrectedDb, 39.4, 40.6);
        Assert.InRange(avg.CorrectedDb, 33.4, 34.6);
        Assert.Equal(1, peak.DwellS, 6); // the dwell of the final was the sweep time (the sweep time of the analyzer is shorter)
        Assert.Contains(":SENSe:SWEep:TIME 1", log);
        Assert.True(bench.Mxe.SaSweepTimeAuto); // and the sweep time is auto again after it
        // The record says how the run took the finals. The noise reading has only the detectors that the finals use.
        var h = run.Scans.Single(s => s.Polarization == "H");
        Assert.Equal("in the analyzer (TDK's way): span 240 kHz (2 × RBW) around each emission, 201 points, clear write on trace 1, a peak search then " +
                     "one sweep per detector (peak, CISPR average), each of at least the final's dwell across the span " +
                     "(each point is swept for its share of it, not watched for the whole dwell; the analyzer runs one CISPR detector at a time); " +
                     "Presel Center once per final above 3.6 GHz", h.Settings["finals"]);
        Assert.Contains("peak ", h.NoiseMeters);
        Assert.Contains("CISPR avg ", h.NoiseMeters);
        Assert.DoesNotContain("QP", h.NoiseMeters);
        Assert.Equal("", peak.Integrity);
        // the run leaves the receiver in the analyzer, and the analyzer sweeps
        Assert.Equal("SA", bench.Mxe.Mode);
        Assert.True(bench.Mxe.Continuous);
    }

    [Fact]
    public void An_analyzer_final_above_3_6_GHz_centres_the_preselector_once_and_a_band_may_leave_it_as_it_is()
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.PreselMistuneDb = 3; // the reading is 3 dB low unless the preselector is centred
        bench.Mxe.Emissions.Add(new VirtualEmission(4.5e9, 50));
        var band = Analyzer(b =>
        {
            b.StartHz = 4e9; b.StopHz = 5e9; b.RbwHz = 1e6; b.StepHz = 500e3;
            b.Finals.Clear();
            b.Finals.Add(new EmissionsFinal { Detector = EmissionsDetector.Peak, LimitName = "Class B", DwellS = 0.1 });
        }).Bands[0];
        var settings = EmiScanSettings.Of(band);
        rx.PrepareScan(settings);

        var reading = rx.Measure(4.5e9, settings, 0.1);

        Assert.InRange(reading.PeakDbuv, 49.4, 50.6);
        Assert.StartsWith("preselector centred at 4500.000 MHz (adjust", reading.Preselector);
        Assert.Equal(1, bench.Mxe.PreselCentres);
        var log = bench.GetInstrument("mxe").CommandLog;
        Assert.Equal(1, log.Count(c => c == ":SENSe:POWer:RF:PCENter")); // one time for each final, at the prescan frequency — not six times
        Assert.Contains(":CALCulate:MARKer1:X 4500000000", log);
        Assert.Contains(":SENSe:FREQuency:SPAN 2000000", log); // twice the 1 MHz RBW
        Assert.True(double.IsNaN(reading.QuasiPeakDbuv)); // it was not asked for: there is no trace and no reading
        Assert.False(reading.Has(EmissionsDetector.CisprAverage));
        Assert.True(reading.Has(EmissionsDetector.Peak));
        Assert.Equal(0.1, reading.SweepTimeS, 6);

        // the band does not change the preselector: there is no centring, the reading is low by the mistune, and the reading says so
        var (bench2, rx2) = Twin();
        bench2.Mxe.NoiseFloorDbuv = 5;
        bench2.Mxe.PreselMistuneDb = 3;
        bench2.Mxe.Emissions.Add(new VirtualEmission(4.5e9, 50));
        band.CentrePreselector = false;
        var left = EmiScanSettings.Of(band);
        rx2.PrepareScan(left);
        var r2 = rx2.Measure(4.5e9, left, 0.1);
        Assert.InRange(r2.PeakDbuv, 46.4, 47.6);
        Assert.Equal(0, bench2.Mxe.PreselCentres);
        Assert.StartsWith("preselector not centred at 4500.000 MHz (the band's choice)", r2.Preselector);
        Assert.DoesNotContain(":SENSe:POWer:RF:PCENter", bench2.GetInstrument("mxe").CommandLog);
        Assert.EndsWith("the preselector left as it is", rx2.DescribeFinals(left));

        // the same switch applies to the meters of an EMI band
        var (bench3, rx3) = Twin();
        bench3.Mxe.PreselMistuneDb = 3;
        bench3.Mxe.Emissions.Add(new VirtualEmission(4.5e9, 50));
        var meters = EmiScanSettings.Of(Template(b => { b.StartHz = 4e9; b.StopHz = 5e9; b.StepHz = 1e6; b.RbwHz = 1e6; b.CentrePreselector = false; }).Bands[0]);
        rx3.PrepareScan(meters);
        var r3 = rx3.Measure(4.5e9, meters, 0.1);
        Assert.Equal(47, r3.PeakDbuv, 1);
        Assert.Equal(0, bench3.Mxe.PreselCentres);
        Assert.StartsWith("preselector not centred", r3.Preselector);
    }

    [Fact]
    public void While_the_operator_maximises_an_analyzer_band_the_zoomed_sweep_runs_and_is_read_live()
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.Emissions.Add(new VirtualEmission(500.0e6, 47));
        var settings = EmiScanSettings.Of(Analyzer().Bands[0]); // the final of the test template is quasi-peak: the receiver measures it in its own sweep, not live
        rx.PrepareScan(settings);

        rx.ShowLive(500.0e6);

        Assert.True(bench.Mxe.Continuous);
        Assert.Equal("SA", bench.Mxe.Mode);
        var live = rx.PeekMeters(500.0e6);
        Assert.NotNull(live);
        Assert.InRange(live!.PeakDbuv, 46.4, 47.6);
        Assert.False(live.Has(EmissionsDetector.QuasiPeak)); // live: only the peak detector, at its speed
        Assert.False(live.Has(EmissionsDetector.CisprAverage));
        Assert.InRange(live.Hz, 500.0e6 - 1300, 500.0e6 + 1300);
        var log = bench.GetInstrument("mxe").CommandLog;
        Assert.DoesNotContain(":CALCulate:METer:POWer?", log);
        Assert.DoesNotContain(":INSTrument:SELect EMI", log);
        // the final after it: the sweep is single again, with the same zoom
        var reading = rx.Measure(500.0e6, settings, 1);
        Assert.False(bench.Mxe.Continuous);
        Assert.InRange(reading.QuasiPeakDbuv, 46.4, 47.6);
        Assert.Equal("", reading.Preselector); // there is nothing to centre at less than 3.6 GHz

        // the live display of an EMI band is the meters, as before
        var (bench2, rx2) = Twin();
        bench2.Mxe.Emissions.Add(new VirtualEmission(500.0e6, 47));
        var emi = EmiScanSettings.Of(Template().Bands[0]);
        rx2.PrepareScan(emi);
        rx2.ShowLive(500.0e6);
        Assert.NotNull(rx2.PeekMeters(500.0e6));
        Assert.Contains(":CALCulate:METer:POWer?", bench2.GetInstrument("mxe").CommandLog);
        Assert.Equal("EMI", bench2.Mxe.Mode);
    }

    [Fact]
    public void An_analyzer_final_without_re_centring_reads_the_prescan_point_itself()
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.Emissions.Add(new VirtualEmission(500.03e6, Reading(40, "H"), Polarization: "H"));
        var template = Analyzer(b => b.RecentreFinals = false);

        var run = new EmissionsRunner(Factors, Limits).Run(template, rx, new Operator(bench.Mxe), new EmissionsRun());

        Assert.True(run.Outcome == "complete", $"{run.Outcome}: {run.OutcomeDetail}");
        var f = Assert.Single(run.Finals, x => x.Polarization == "H");
        Assert.Equal(f.ScanHz, f.Hz, 0);
        Assert.InRange(f.CorrectedDb, 38.7, 39.9); // 20 kHz from the emission: 0.67 dB down the 120 kHz filter (± the ripple of the twin)
        Assert.DoesNotContain(f.Notes, n => n.StartsWith("re-centred"));
        var finals = run.Scans.Single(s => s.Polarization == "H").Settings["finals"];
        Assert.Contains("one sweep per detector (peak, quasi-peak), each of at least the final's dwell", finals);
        Assert.DoesNotContain("peak search", finals);
    }

    [Fact]
    public void The_twins_analyzer_keeps_a_detector_a_type_and_data_per_trace_and_marker_1_with_Presel_Center_at_it()
    {
        var bench = new VirtualBench();
        var mxe = bench.GetInstrument("mxe");
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.NoiseAvgBelowPeakDb = 10;
        bench.Mxe.PreselMistuneDb = 3;
        bench.Mxe.Emissions.Add(new VirtualEmission(4.5e9, 50, AvgBelowPeakDb: 6));
        foreach (var c in new[]
                 {
                     ":INSTrument:SELect SA", ":CONFigure:SANalyzer", ":INITiate:CONTinuous OFF", ":SENSe:FREQuency:SPAN 2 MHz", ":SENSe:FREQuency:CENTer 4.5 GHz",
                     ":SENSe:BANDwidth:RESolution 1 MHz", ":SENSe:SWEep:POINts 201", ":SENSe:DETector:TRACe1 POSitive", ":TRACe3:UPDate ON", ":SENSe:DETector:TRACe3 AVERage",
                     ":TRACe3:TYPE WRITe", ":CALCulate:MARKer1:MODE POSition", ":CALCulate:MARKer1:X 4.5 GHz", ":SENSe:POWer:RF:PCENter", ":INITiate:IMMediate",
                 })
            mxe.Handle(c);
        double Reply(string query) => double.Parse(mxe.Handle(query)!, CultureInfo.InvariantCulture);
        List<double> Trace(int n) => mxe.Handle($":TRACe:DATA? TRACE{n}")!.Split(',').Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToList();

        Assert.Equal(4.5e9, Reply(":SENSe:FREQuency:CENTer?"), 0);
        Assert.Equal(2e6, Reply(":SENSe:FREQuency:SPAN?"), 0);
        Assert.Equal(4.499e9, Reply(":SENSe:FREQuency:STARt?"), 0);
        Assert.Equal("AVE", mxe.Handle(":SENSe:DETector:TRACe3?")); // peak and average at the same time: neither of them is a CISPR detector
        Assert.Equal("POS", mxe.Handle(":SENSe:DETector:TRACe1?"));
        Assert.Equal("WRIT", mxe.Handle(":TRACe3:TYPE?"));
        Assert.Equal("1", mxe.Handle(":TRACe3:UPDate?"));
        Assert.Equal("0", mxe.Handle(":TRACe2:UPDate?"));
        Assert.Equal(1, bench.Mxe.PreselCentres); // at the marker, and the marker was on
        var t1 = Trace(1);
        var t3 = Trace(3);
        Assert.Equal(201, t1.Count);
        Assert.Equal(201, t3.Count);
        Assert.InRange(t1[100], 49.4, 50.6); // centred: no mistune
        Assert.InRange(t3[100], 43.4, 44.6); // the average detector reads 6 dB less than the peak
        Assert.True(Trace(2).All(v => v < -800), "a trace that does not update holds no data");
        // the marker: a peak search on trace 1, then its X and Y
        mxe.Handle(":CALCulate:MARKer1:MAXimum");
        Assert.InRange(Reply(":CALCulate:MARKer1:X?"), 4.5e9 - 50e3, 4.5e9 + 50e3); // on the flat top of the 1 MHz filter, where the ripple of the twin puts the maximum
        Assert.InRange(Reply(":CALCulate:MARKer1:Y?"), 49.4, 50.6);
        Assert.Equal("+0,\"No error\"", mxe.Handle("SYST:ERR?"));
        // a CISPR detector on an active trace: every active trace changes to it (SA manual, Trace/Detector, "physical constraints")
        mxe.Handle(":SENSe:DETector:TRACe3 EAVerage");
        Assert.Equal("EAV", mxe.Handle(":SENSe:DETector:TRACe1?"));
        Assert.Contains(bench.Mxe.DetectorsForced, m => m.Contains("Detector 1 changed"));

        // without the centring, the mistune of the microwave preselector shows in the sweep of the analyzer, as it does in the meters
        var bench2 = new VirtualBench();
        var mxe2 = bench2.GetInstrument("mxe");
        bench2.Mxe.NoiseFloorDbuv = 5;
        bench2.Mxe.PreselMistuneDb = 3;
        bench2.Mxe.Emissions.Add(new VirtualEmission(4.5e9, 50));
        foreach (var c in new[] { ":INSTrument:SELect SA", ":CONFigure:SANalyzer", ":INITiate:CONTinuous OFF", ":SENSe:FREQuency:SPAN 2 MHz", ":SENSe:FREQuency:CENTer 4.5 GHz",
                                  ":SENSe:BANDwidth:RESolution 1 MHz", ":SENSe:SWEep:POINts 201", ":SENSe:DETector:TRACe1 POSitive", ":INITiate:IMMediate" })
            mxe2.Handle(c);
        var low = mxe2.Handle(":TRACe:DATA? TRACE1")!.Split(',').Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToList();
        Assert.InRange(low[100], 46.4, 47.6);
        Assert.Equal(0, bench2.Mxe.PreselCentres);
    }
}
