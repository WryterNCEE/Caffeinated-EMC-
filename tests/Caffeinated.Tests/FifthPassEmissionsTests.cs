using System.IO;
using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>The emissions items of the fifth pass (docs/fifth-pass-2026-11-02.md): the video bandwidth of a final, the reference bandwidth of a prescan, the conditions on the record.</summary>
public partial class EmissionsRunTests
{
    [Fact]
    public void An_analyzer_final_is_measured_with_a_video_bandwidth_of_at_least_three_times_the_RBW_and_records_it()
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.Emissions.Add(new VirtualEmission(500.03e6, Reading(40, "H"), Polarization: "H"));
        var template = Analyzer(b =>
        {
            b.Finals.Clear();
            b.Finals.Add(new EmissionsFinal { Detector = EmissionsDetector.Peak, LimitName = "Class B", DwellS = 1 });
        });

        var run = new EmissionsRunner(Factors, Limits).Run(template, rx, new Operator(bench.Mxe), new EmissionsRun());

        Assert.True(run.Outcome == "complete", $"{run.Outcome}: {run.OutcomeDetail}");
        var log = bench.GetInstrument("mxe").CommandLog;
        // ANSI C63.4 4.2.4.1: VBW ≥ 3 × RBW for a peak measurement with a spectrum analyzer — it is set, not left to the 1:1 coupling of the analyzer
        Assert.Contains(":SENSe:BANDwidth:VIDeo:AUTO OFF", log);
        Assert.Contains(log, c => c.StartsWith(":SENSe:BANDwidth:VIDeo ", StringComparison.Ordinal) && !c.Contains("AUTO"));
        var final = run.Finals.Single(f => f.Polarization == "H");
        Assert.True(final.VbwHz >= 3 * final.RbwHz * 0.99, $"VBW {final.VbwHz} Hz for RBW {final.RbwHz} Hz");
    }

    [Fact]
    public void The_plan_warns_of_an_analyzer_band_whose_video_bandwidth_is_under_three_times_the_RBW()
    {
        var plan = EmissionsPlan.Check(Analyzer(b => b.VbwHz = 2 * b.RbwHz), Factors, Limits);
        Assert.Contains(plan.Warnings, w => w.Contains("less than three times") && w.Contains("C63.4 4.2.4.1"));
        Assert.DoesNotContain(EmissionsPlan.Check(Analyzer(b => b.VbwHz = 3 * b.RbwHz), Factors, Limits).Warnings, w => w.Contains("less than three times"));
    }

    [Fact]
    public void The_plan_warns_of_a_prescan_narrower_than_the_reference_bandwidth_whatever_the_finals()
    {
        // 9 kHz in 30 MHz–1 GHz with only peak finals: a reading less than the limit there does not represent the 120 kHz measurement
        var narrow = Template(b =>
        {
            b.RbwHz = 9e3; b.StepHz = 4.5e3;
            b.Finals.Clear();
            b.Finals.Add(new EmissionsFinal { Detector = EmissionsDetector.Peak, LimitName = "Class B", DwellS = 1 });
        });
        var plan = EmissionsPlan.Check(narrow, Factors, Limits);
        Assert.Contains(plan.Warnings, w => w.Contains("narrower than the 120 kHz reference bandwidth") && w.Contains("15.35(a)"));
        // at the reference bandwidth, there is nothing to say
        Assert.DoesNotContain(EmissionsPlan.Check(Template(), Factors, Limits).Warnings, w => w.Contains("reference bandwidth"));
    }

    [Fact]
    public void An_emissions_record_carries_the_conditions_and_the_account_and_the_report_prints_them()
    {
        var (bench, rx) = Twin();
        bench.Mxe.Emissions.Add(new VirtualEmission(100.02e6, Reading(40, "H")));
        var root = Path.Combine(Path.GetTempPath(), "caffeinated-fifth-emi-" + Guid.NewGuid().ToString("n"));
        try
        {
            var data = new CaffeinatedDataLayout(root);
            var blank = new EmissionsRunner(Factors, Limits).Run(Template(), rx, new Operator(bench.Mxe), new EmissionsRun { Simulated = true, Eut = "box" });
            var dir = EmissionsRecords.Save(data, blank, new AuditLog(data));
            Assert.Contains("not recorded", File.ReadAllText(Path.Combine(dir, "report.html")));

            var (bench2, rx2) = Twin();
            bench2.Mxe.Emissions.Add(new VirtualEmission(100.02e6, Reading(40, "H")));
            var filled = new EmissionsRunner(Factors, Limits).Run(Template(), rx2, new Operator(bench2.Mxe),
                new EmissionsRun { Simulated = true, Eut = "box", Operator = "kb", WindowsAccount = "lab@CHAMBER-PC", AmbientTempC = "22.5", HumidityPct = "38" });
            dir = EmissionsRecords.Save(data, filled, new AuditLog(data));
            var html = File.ReadAllText(Path.Combine(dir, "report.html"));
            Assert.Contains("22.5 °C", html);
            Assert.Contains("38 % RH", html);
            Assert.Contains("lab@CHAMBER-PC", html);
            var back = JsonStore.Load<EmissionsRun>(Path.Combine(dir, "run.json"));
            Assert.Equal("22.5", back.AmbientTempC);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
