using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>The lab's list of 2026-10-23, item 10: the report page of the record prints itself from the browser.</summary>
public partial class EmissionsRunTests
{
    [Fact]
    public void The_report_page_carries_its_own_Print_button_off_the_paper_and_the_layout_editors_preview_does_not()
    {
        var (bench, rx) = Twin();
        bench.Mxe.Emissions.Add(new VirtualEmission(100.02e6, Reading(40, "H")));
        var run = new EmissionsRunner(Factors, Limits).Run(Template(), rx, new Operator(bench.Mxe), new EmissionsRun { Simulated = true, Eut = "box" });

        var html = EmissionsReport.Html(run);

        Assert.Contains("<button type=\"button\" onclick=\"window.print()\"", html);
        Assert.Contains("@media print{.noprint{display:none}}", html);
        Assert.True(html.IndexOf("class=\"noprint\"", StringComparison.Ordinal) < html.IndexOf("<h1>", StringComparison.Ordinal), "the button sits at the top of the page");
        Assert.DoesNotContain("window.print()", EmissionsReport.Html(run, anchors: true)); // the preview of the layout editor is not for print
    }
}
