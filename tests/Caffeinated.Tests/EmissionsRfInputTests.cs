using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// The RF input of a band (2026-10-24): TDK runs the 30 MHz–1 GHz of the 10 m chamber on RF Input 2 of the MXE, which
/// Caffeinated EMC never selected before. The input of the band is selected for its scan and finals and read back, and the
/// input of the receiver is put back at the end of the run.
/// </summary>
public partial class EmissionsRunTests
{
    [Fact]
    public void A_band_on_RF_Input_2_is_scanned_and_measured_there_and_the_receivers_own_input_is_put_back()
    {
        foreach (var analyzer in new[] { false, true })
        {
            var (bench, rx) = Twin();
            bench.Mxe.NoiseFloorDbuv = 5;
            bench.Mxe.AntennaPort = "RFIN2"; // the cable of the 10 m chamber
            bench.Mxe.Emissions.Add(new VirtualEmission(500.0e6, Reading(40, "H"), Polarization: "H"));
            var template = Template(b => { b.RfInput = 2; if (analyzer) { b.ScanType = EmissionsScanType.Analyzer; b.StepHz = 50e3; } });
            Assert.True(EmissionsPlan.Check(template, Factors, Limits).Ok);

            var run = new EmissionsRunner(Factors, Limits).Run(template, rx, new Operator(bench.Mxe), new EmissionsRun());

            Assert.True(run.Outcome == "complete", $"{run.Outcome}: {run.OutcomeDetail}");
            var log = bench.GetInstrument("mxe").CommandLog;
            Assert.Contains(":SENSe:FEED:RF:PORT RFIN2", log);
            // Input 1 only one time: the input of the receiver is put back after the last measurement on Input 2
            Assert.Equal(1, log.Count(c => c == ":SENSe:FEED:RF:PORT RFIN"));
            Assert.True(log.LastIndexOf(":SENSe:FEED:RF:PORT RFIN2") < log.IndexOf(":SENSe:FEED:RF:PORT RFIN"));
            if (!analyzer) Assert.Contains(":SENSe:FSCan:SCAN1:FEED:RF:PORT RFIN2", log);
            Assert.Equal("RFIN2", run.Scans[0].Settings["input_port"]);
            var f = Assert.Single(run.Finals, x => x.Polarization == "H");
            Assert.InRange(f.CorrectedDb, 39.0, 41.0); // the emission, seen on the input that its cable is on
            // the receiver was on RF Input 1 before: it is put back, and the record says that the run measured on Input 2
            Assert.Equal("RFIN", bench.Mxe.RfPort);
            Assert.Contains(run.Warnings, w => w.Contains("measured on RF Input 2"));
        }

        // a band on Input 1 with the cable on Input 2 sees only the noise: the input is important, and Caffeinated EMC now follows the band
        var (bench1, rx1) = Twin();
        bench1.Mxe.NoiseFloorDbuv = 5;
        bench1.Mxe.AntennaPort = "RFIN2";
        bench1.Mxe.Emissions.Add(new VirtualEmission(500.0e6, Reading(40, "H"), Polarization: "H"));
        var wrong = new EmissionsRunner(Factors, Limits).Run(Template(), rx1, new Operator(bench1.Mxe), new EmissionsRun());
        Assert.DoesNotContain(wrong.Finals, x => Math.Abs(x.Hz - 500.0e6) < 1e6 && x.CorrectedDb > 30);
    }

    [Fact]
    public void An_RF_input_other_than_1_or_2_is_refused_by_the_plan_and_TDKs_input_2_is_imported()
    {
        Assert.Contains(EmissionsPlan.Check(Template(b => b.RfInput = 3), Factors, Limits).Problems, p => p.Contains("RF input 3"));
        Assert.Equal(("RFIN2", "RF Input 2"), (EmiScanSettings.Of(Template(b => b.RfInput = 2).Bands[0]) is var s ? (s.PortText, s.InputText) : default));
        Assert.Equal(1, new EmissionsBand().RfInput);
    }
}
