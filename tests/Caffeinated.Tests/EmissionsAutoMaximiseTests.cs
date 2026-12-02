using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// The run itself maximises each final, TDK's way (the lab, 2026-10-24: "let's build the last two"). The receiver is
/// live on the emission. The run sweeps the turntable through the range of the template and leaves it at its highest
/// reading. Then the run does the same with the mast, then the measurement.
/// </summary>
public partial class EmissionsRunTests
{
    private static EmissionsTemplate AutoMaximising(Action<EmissionsBand>? edit = null)
    {
        var t = Template(edit);
        t.AutoMaximiseFinals = true;
        t.MaximiseEachFinal = false;
        t.Positioner = new EmissionsPositionerLimits { TurntableMinDeg = 0, TurntableMaxDeg = 359 };
        return t;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Each_final_is_maximised_by_sweeping_the_turntable_then_the_mast_and_measured_at_the_maximum(bool analyzer)
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        // Strongest at 2.5 m and 200°. The prescan sees it lower, at any position where the run starts.
        bench.Mxe.Emissions.Add(new VirtualEmission(500.04e6, Reading(40, "H"), Polarization: "H", BestHeightM: 2.5, BestAngleDeg: 200));
        var template = AutoMaximising(b => { b.MaxPeaks = 1; if (analyzer) { b.ScanType = EmissionsScanType.Analyzer; b.StepHz = 60e3; } });
        Assert.True(EmissionsPlan.Check(template, Factors, Limits).Ok, string.Join("; ", EmissionsPlan.Check(template, Factors, Limits).Problems));
        using var positioner = TwinPositioner(bench, template);

        var run = new EmissionsRunner(Factors, Limits).Run(template, rx, new Operator(bench.Mxe), new EmissionsRun(), default, positioner);

        Assert.True(run.Outcome == "complete", $"{run.Outcome}: {run.OutcomeDetail}");
        var f = Assert.Single(run.Finals, x => x.Polarization == "H" && Math.Abs(x.Hz - 500.04e6) < 1e6);
        Assert.StartsWith("maximised automatically (", f.Position);
        Assert.Contains("turntable swept 0–359°, highest at", f.Position);
        Assert.Contains("mast swept 1–4 m, highest at", f.Position);
        Assert.InRange(f.TurntableDeg!.Value, 190, 210);
        Assert.InRange(f.MastM!.Value, 2.35, 2.65);
        Assert.InRange(f.CorrectedDb, 38.5, 40.6); // the emission at its maximum (the roll-off of the twin is in the step of the reading)
        Assert.Contains(run.Warnings, w => w.Contains("each final was maximised automatically — the turntable"));
    }

    [Fact]
    public void Automatic_maximisation_without_a_mast_is_refused_before_anything_is_touched_and_the_plan_says_what_it_sweeps()
    {
        var (bench, rx) = Twin();
        var template = AutoMaximising();
        var run = new EmissionsRunner(Factors, Limits).Run(template, rx, new Operator(bench.Mxe), new EmissionsRun());
        Assert.Equal("refused", run.Outcome);
        Assert.Contains("maximises each final automatically", run.OutcomeDetail);
        Assert.Contains("no mast", run.OutcomeDetail);
        Assert.Equal(0, bench.Mxe.ScansRun);

        Assert.Equal("turntable 0–359°, then mast 1–4 m", EmissionsPlan.DescribeAutoMaximise(template));
        template.Positioner = null;
        Assert.Contains("the turntable is left where the final starts", EmissionsPlan.DescribeAutoMaximise(template));
        Assert.True(template.UsesPositioner);
        Assert.False(template.MovesPositioner);
    }
}
