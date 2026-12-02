using Caffeinated.Core;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// The mechanical switching of the receiver kept low (the lab, 2026-10-26: "we avoid clicking as much as possible? … masts
/// are always cheaper than an analyzer"): the measurement preset and the application switch occur one time for each run.
/// The run takes the finals band by band, so that each band is set up one time for them.
/// </summary>
public partial class EmissionsRunTests
{
    [Fact]
    public void A_two_band_run_presets_the_analyzer_once_and_takes_its_finals_band_by_band()
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        foreach (var (mhz, pol) in new[] { (100.0, "H"), (120.0, "V"), (600.0, "H"), (700.0, "V") })
            bench.Mxe.Emissions.Add(new VirtualEmission(mhz * 1e6, Reading(40, pol), Polarization: pol));
        var template = Analyzer(b => { b.StopHz = 500e6; b.MaxPeaks = 1; b.Name = "low"; });
        var high = template.Bands[0];
        template.Bands.Add(new EmissionsBand
        {
            Name = "high", StartHz = 500e6, StopHz = 1e9, RbwHz = high.RbwHz, StepHz = high.StepHz, ScanType = EmissionsScanType.Analyzer, AttenuationDb = 10,
            AntennaFactor = high.AntennaFactor, Factors = high.Factors.ToList(), ScanLimitName = high.ScanLimitName, MaxPeaks = 1,
            Finals = { new EmissionsFinal { Detector = EmissionsDetector.QuasiPeak, LimitName = "Class B", DwellS = 1 } },
        });

        var run = new EmissionsRunner(Factors, Limits).Run(template, rx, new Operator(bench.Mxe), new EmissionsRun());

        Assert.True(run.Outcome == "complete", $"{run.Outcome}: {run.OutcomeDetail}");
        var log = bench.GetInstrument("mxe").CommandLog;
        Assert.Equal(1, log.Count(c => c == ":CONFigure:SANalyzer"));          // the measurement preset one time
        Assert.Equal(1, log.Count(c => c == ":INSTrument:SELect SA"));         // into the analyzer one time; never the EMI application
        Assert.DoesNotContain(":INSTrument:SELect EMI", log);
        // the finals: every final of one band, then those of the other band — the band that the receiver was on goes first
        var bands = run.Finals.Select(f => f.Band).ToList();
        Assert.Equal(4, bands.Count);
        Assert.Equal(bands.Distinct().Count(), bands.Select((b, i) => i == 0 || bands[i - 1] != b).Count(x => x));
        Assert.Equal(run.Scans[^1].Band, bands[0]);
        // the settings still read back as set at every set-up (if not, the run refuses), and this includes those of the second band
        Assert.Equal(4, run.Scans.Count);
    }
}
