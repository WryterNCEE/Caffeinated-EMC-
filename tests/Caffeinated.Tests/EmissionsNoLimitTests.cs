using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// TDK's "no limit": a .lim holds 1000 dB where the line does not apply (70 of the lab's 457). There the scan has no limit
/// and no margin, a final there is only a reading, and the record says "no limit" and not a 950 dB margin
/// (the third desk pass, 2026-10-27).
/// </summary>
public partial class EmissionsRunTests
{
    private static readonly Dictionary<string, LimitLine> Gapped = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Gapped"] = new LimitLine
        {
            Name = "Gapped",
            Points = { new(30e6, 40), new(400e6, 40), new(400e6, 1000), new(600e6, 1000), new(600e6, 40), new(1e9, 40) }
        }
    };

    [Fact]
    public void A_limit_line_at_TDKs_1000_dB_is_no_limit()
    {
        var line = Gapped["Gapped"];
        Assert.Equal(40, line.LimitAt(200e6));
        Assert.Null(line.LimitAt(500e6));
        Assert.False(LimitLine.Limits(1000));
        Assert.True(LimitLine.Limits(120));
    }

    [Fact]
    public void Where_the_line_sets_no_limit_the_scan_has_no_margin_and_a_final_there_is_a_reading_only()
    {
        var (bench, rx) = Twin();
        bench.Mxe.Emissions.Add(new VirtualEmission(500.0e6, Reading(70, "H")));
        bench.Mxe.Emissions.Add(new VirtualEmission(200.0e6, Reading(35, "H")));
        var t = Template(b => { b.ScanLimitName = "Gapped"; b.Finals[0].LimitName = "Gapped"; b.MaxPeaks = 6; });
        var run = new EmissionsRunner(Factors, Gapped).Run(t, rx, new Operator(bench.Mxe), new EmissionsRun());

        var scan = run.Scans[0];
        Assert.All(scan.Points.Where(p => p.Hz > 400e6 && p.Hz < 600e6), p => Assert.Null(p.MarginDb));
        Assert.Equal("PASS", run.Verdict);

        var free = run.Finals.Where(f => Math.Abs(f.Hz - 500e6) < 1e6).ToList();
        Assert.NotEmpty(free);
        Assert.All(free, f => Assert.False(f.Limited));
        var csv = EmissionsRecords.FinalsCsv(run);
        Assert.Contains(",no limit,", csv);
        Assert.DoesNotContain(",1000.00,", csv);
        Assert.DoesNotContain(">1000.00<", EmissionsReport.Html(run));
    }
}
