using System.Text;
using Caffeinated.Core;
using Caffeinated.Data.TdkImport;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Keysight;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// The lab, 2026-10-24: "add everything that is missing, esp the detectors, filters, coupling; for peak selection build
/// something that works off the noise floor — a few peaks across the band regardless if it's close to the limit".
/// </summary>
public partial class EmissionsRunTests
{
    // ---- the detectors ----

    [Fact]
    public void The_meters_measure_the_finals_detectors_peak_first_and_QP_and_EMI_average_by_default()
    {
        EmiScanSettings S(params EmissionsDetector[] d) => EmiScanSettings.Of(Template(b => { b.Finals.Clear(); foreach (var x in d) b.Finals.Add(new EmissionsFinal { Detector = x, LimitName = "Class B" }); }).Bands[0]);
        Assert.Equal(new EmissionsDetector?[] { EmissionsDetector.Peak, EmissionsDetector.CisprAverage, EmissionsDetector.QuasiPeak }, MxeScanner.MeterPlan(S(EmissionsDetector.Peak, EmissionsDetector.CisprAverage)));
        Assert.Equal(new EmissionsDetector?[] { EmissionsDetector.Peak, EmissionsDetector.Average, null }, MxeScanner.MeterPlan(S(EmissionsDetector.Average)));
        Assert.Equal(new EmissionsDetector?[] { EmissionsDetector.Peak, EmissionsDetector.QuasiPeak, EmissionsDetector.CisprRms }, MxeScanner.MeterPlan(S(EmissionsDetector.QuasiPeak, EmissionsDetector.CisprRms)));
    }

    [Theory]
    [InlineData(EmissionsDetector.Average, ":SENSe:METer2:DETector AVER")]
    [InlineData(EmissionsDetector.CisprRms, ":SENSe:METer2:DETector RAV")]
    public void A_final_with_the_average_or_the_CISPR_RMS_detector_is_measured_on_a_meter_set_to_it(EmissionsDetector detector, string command)
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.Emissions.Add(new VirtualEmission(500.04e6, Reading(40, "H"), AvgBelowPeakDb: 8, Polarization: "H"));
        var template = Template(b => { b.Finals.Clear(); b.Finals.Add(new EmissionsFinal { Detector = detector, LimitName = "Class B", DwellS = 1 }); });
        Assert.True(EmissionsPlan.Check(template, Factors, Limits).Ok, string.Join("; ", EmissionsPlan.Check(template, Factors, Limits).Problems));

        var run = new EmissionsRunner(Factors, Limits).Run(template, rx, new Operator(bench.Mxe), new EmissionsRun());

        Assert.True(run.Outcome == "complete", $"{run.Outcome}: {run.OutcomeDetail}");
        Assert.Contains(command, bench.GetInstrument("mxe").CommandLog);
        var f = Assert.Single(run.Finals, x => x.Polarization == "H");
        Assert.Equal(detector, f.Detector);
        Assert.InRange(f.CorrectedDb, 31.5, 32.5); // the averaging detectors of the twin read the emission 8 dB less than its peak
        Assert.Equal("+0,\"No error\"", bench.GetInstrument("mxe").Handle("SYST:ERR?"));
    }

    [Fact]
    public void The_twin_refuses_the_average_detector_beside_an_EMI_detector_as_the_MXE_does_and_the_plan_says_so_first()
    {
        var bench = new VirtualBench();
        var mxe = bench.GetInstrument("mxe");
        mxe.Handle(":INSTrument:SELect EMI");
        mxe.Handle(":SENSe:METer2:DETector QPE");
        mxe.Handle(":SENSe:METer3:DETector AVER");
        Assert.StartsWith("-221", mxe.Handle("SYST:ERR?"));

        Assert.Contains(EmissionsPlan.Check(Template(b => { b.Finals.Clear(); b.Finals.Add(new EmissionsFinal { Detector = EmissionsDetector.Average, LimitName = "Class B" }); b.Finals.Add(new EmissionsFinal { Detector = EmissionsDetector.QuasiPeak, LimitName = "Class B" }); }), Factors, Limits).Problems,
                        p => p.Contains("mutually exclusive"));
        Assert.Contains(EmissionsPlan.Check(Template(b => b.Finals.Add(new EmissionsFinal { Detector = EmissionsDetector.Rms, LimitName = "Class B" })), Factors, Limits).Problems,
                        p => p.Contains("an analyzer band only"));
        Assert.Contains(EmissionsPlan.Check(Template(b => { b.Finals.Add(new EmissionsFinal { Detector = EmissionsDetector.CisprAverage, LimitName = "Class B" }); b.Finals.Add(new EmissionsFinal { Detector = EmissionsDetector.CisprRms, LimitName = "Class B" }); }), Factors, Limits).Problems,
                        p => p.Contains("a maximum of two EMI detectors"));
    }

    [Fact]
    public void An_analyzer_bands_RMS_final_is_the_average_detector_with_RMS_averaging_on_its_own_trace()
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.Emissions.Add(new VirtualEmission(500.0e6, 47, AvgBelowPeakDb: 5));
        var settings = EmiScanSettings.Of(Analyzer(b => { b.Finals.Clear(); b.Finals.Add(new EmissionsFinal { Detector = EmissionsDetector.Rms, LimitName = "Class B", DwellS = 0.1 }); }).Bands[0]);
        rx.PrepareScan(settings);

        var reading = rx.Measure(500.0e6, settings, 0.1);

        var log = bench.GetInstrument("mxe").CommandLog;
        Assert.Contains(":SENSe:DETector:TRACe1 AVERage", log);
        Assert.Contains(":SENSe:AVERage:TYPE RMS", log);
        Assert.Equal("RMS", bench.Mxe.SaAverageType);
        Assert.InRange(reading.RmsDbuv, 41.4, 42.6);
        Assert.True(reading.Has(EmissionsDetector.Rms));
        Assert.False(reading.Has(EmissionsDetector.QuasiPeak));
    }

    // ---- the coupling ----

    [Fact]
    public void A_DC_coupled_band_is_set_and_read_back_and_the_receivers_own_coupling_put_back()
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = -10;
        bench.Mxe.Emissions.Add(new VirtualEmission(5.001e6, 50));
        EmissionsTemplate Low(EmissionsInputCoupling c) => Template(b => { b.StartHz = 150e3; b.StopHz = 30e6; b.RbwHz = 9e3; b.StepHz = 4.5e3; b.InputCoupling = c; b.Finals.Clear(); });
        Assert.Contains(EmissionsPlan.Check(Low(EmissionsInputCoupling.Ac), Factors, Limits).Warnings, w => w.Contains("specified only from 10 MHz up when AC coupled"));
        Assert.Contains(EmissionsPlan.Check(Low(EmissionsInputCoupling.Dc), Factors, Limits).Warnings, w => w.Contains("200 mV DC"));

        var rb = rx.PrepareScan(EmiScanSettings.Of(Low(EmissionsInputCoupling.Dc).Bands[0]));
        Assert.Contains(":INPut:COUPling DC", bench.GetInstrument("mxe").CommandLog);
        Assert.Equal("DC", rb.Coupling);
        Assert.Equal("DC", bench.Mxe.Coupling);
        var dc = rx.RunScan(EmiScanSettings.Of(Low(EmissionsInputCoupling.Dc).Bands[0])).MinBy(p => Math.Abs(p.Hz - 5.001e6)).Dbuv;
        var released = rx.Release();
        Assert.Equal("AC", bench.Mxe.Coupling);
        Assert.Contains("measured DC coupled", released);

        // with AC coupling, the DC block of the twin removes 3 dB at less than 10 MHz, because the DC block of the MXE is not specified there
        var (bench2, rx2) = Twin();
        bench2.Mxe.NoiseFloorDbuv = -10;
        bench2.Mxe.Emissions.Add(new VirtualEmission(5.001e6, 50));
        rx2.PrepareScan(EmiScanSettings.Of(Low(EmissionsInputCoupling.Ac).Bands[0]));
        var ac = rx2.RunScan(EmiScanSettings.Of(Low(EmissionsInputCoupling.Ac).Bands[0])).MinBy(p => Math.Abs(p.Hz - 5.001e6)).Dbuv;
        Assert.InRange(dc - ac, 2.5, 3.5);
    }

    [Fact]
    public void A_receiver_with_one_coupling_runs_its_own_and_a_refused_band_still_gets_its_input_put_back()
    {
        var (bench, rx) = Twin();
        bench.Mxe.FixedCoupling = "DC";
        bench.Mxe.Coupling = "DC";
        EmissionsTemplate Band(EmissionsInputCoupling c, int input) => Template(b => { b.StartHz = 150e3; b.StopHz = 30e6; b.RbwHz = 9e3; b.StepHz = 4.5e3; b.InputCoupling = c; b.RfInput = input; b.Finals.Clear(); });

        // the band uses the coupling of the receiver: nothing is sent, so nothing is refused
        var rb = rx.PrepareScan(EmiScanSettings.Of(Band(EmissionsInputCoupling.Dc, 1).Bands[0]));
        Assert.Equal("DC", rb.Coupling);
        Assert.DoesNotContain(bench.GetInstrument("mxe").CommandLog, c => c.StartsWith(":INPut:COUPling ", StringComparison.Ordinal));

        // the other coupling on Input 2: refused with the message of the receiver — and the input that was changed is still put back
        var ex = Assert.Throws<ScpiException>(() => rx.PrepareScan(EmiScanSettings.Of(Band(EmissionsInputCoupling.Ac, 2).Bands[0])));
        Assert.Contains("one coupling refuses the other", ex.Message);
        Assert.Equal("RFIN2", bench.Mxe.RfPort);
        var released = rx.Release();
        Assert.Equal("RFIN", bench.Mxe.RfPort);
        Assert.Equal("DC", bench.Mxe.Coupling);
        Assert.Contains("set the receiver back to RFIN", released);
    }

    // ---- the filters ----

    [Fact]
    public void A_TDK_filter_response_is_a_filter_loss_added_to_the_reading_like_a_cable()
    {
        Assert.Equal(+1, EmissionsFactorKinds.SignOnReading(EmissionsFactorKind.FilterLoss));
        var dir = Path.Combine(Path.GetTempPath(), "caffeinated-flr-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "RS HPF.flr"), "1000\t74.81\n16000\t1.35\n18000\t1.5\n");
            var result = TdkImporter.ImportFolder(dir);
            var f = Assert.Single(result.Factors);
            Assert.Equal((EmissionsFactorKind.FilterLoss, "RS HPF"), (f.Kind, f.Name));
            Assert.Equal(1.35, f.ContributionAt(16e9), 2);
        }
        finally { Directory.Delete(dir, true); }
    }

    // ---- the peaks across the band ----

    [Fact]
    public void Peaks_across_the_band_come_off_the_noise_floor_near_the_limit_first_then_one_per_segment()
    {
        // 30 MHz–1 GHz, with a floor that increases 10 dB across it; eight emissions, one 2 dB less than the limit, the others 15–25 dB less than the limit, and ripple
        var trace = new List<EmissionsPoint>();
        var emissions = new (double Mhz, double Above)[] { (45, 12), (80, 9), (150, 10), (230, 30), (400, 8), (620, 11), (800, 14), (950, 9) };
        for (var hz = 30e6; hz <= 1e9; hz += 1e6)
        {
            var floor = 20 + 10 * (hz - 30e6) / 970e6 + 1.5 * Math.Sin(hz / 3.3e6);
            var level = floor;
            foreach (var (mhz, above) in emissions) if (Math.Abs(hz - mhz * 1e6) < 0.5e6) level = floor + above;
            trace.Add(new EmissionsPoint(hz, level, level, 54));
        }
        var picked = EmissionsPeaks.FindAcrossBand(trace, max: 5, spacingHz: 1.2e6, excursionDb: 0, aboveNoiseDb: 6, nearLimitDb: 6);

        Assert.Equal(5, picked.Count);
        Assert.Contains(picked, p => Math.Abs(p.Hz - 230e6) < 1); // 2 dB less than the limit: selected first
        // the remaining peaks are spread across the band (segments almost the same as octaves): one low, one in the middle, one high as a minimum
        Assert.Contains(picked, p => p.Hz < 100e6);
        Assert.Contains(picked, p => p.Hz is > 300e6 and < 700e6);
        Assert.Contains(picked, p => p.Hz > 700e6);
        Assert.All(picked, p => Assert.Contains(emissions, e => Math.Abs(e.Mhz * 1e6 - p.Hz) < 1)); // never the ripple
        // selection nearest the limit only (the old way) takes the 230 MHz emission and the next nearest, at any position in the band
        var near = EmissionsPeaks.Find(trace, max: 5, spacingHz: 1.2e6, excursionDb: 6, thresholdDb: 20);
        Assert.Contains(near, p => Math.Abs(p.Hz - 230e6) < 1);
        // the default for every band is across the band
        Assert.Equal(EmissionsPeakSelection.AcrossBand, new EmissionsBand().PeakSelection);
    }

    [Fact]
    public void A_run_suggests_its_peaks_across_the_band_by_default()
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        foreach (var mhz in new[] { 60.0, 300.0, 900.0 }) bench.Mxe.Emissions.Add(new VirtualEmission(mhz * 1e6 + 40e3, Reading(20, "H"), Polarization: "H")); // 20 dB less than the limit
        var nearOnly = new EmissionsRunner(Factors, Limits).Run(Template(b => { b.PeakSelection = EmissionsPeakSelection.NearLimit; b.PeakThresholdDb = 6; }), rx, new Operator(bench.Mxe), new EmissionsRun());
        Assert.Empty(nearOnly.Scans.Single(s => s.Polarization == "H").Peaks); // none nearer than 6 dB to the limit

        var (bench2, rx2) = Twin();
        bench2.Mxe.NoiseFloorDbuv = 5;
        foreach (var mhz in new[] { 60.0, 300.0, 900.0 }) bench2.Mxe.Emissions.Add(new VirtualEmission(mhz * 1e6 + 40e3, Reading(20, "H"), Polarization: "H"));
        var across = new EmissionsRunner(Factors, Limits).Run(Template(), rx2, new Operator(bench2.Mxe), new EmissionsRun());
        Assert.Equal(3, across.Scans.Single(s => s.Polarization == "H").Peaks.Count); // all three, which are clearly above the floor, across the band
    }
}
