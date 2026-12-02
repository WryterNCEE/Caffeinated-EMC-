using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// The alignment of the receiver at the start of a run (the lab's list of 2026-10-23, item 5: "check for analyzer alignments at
/// start and then offer the option to align then turn off auto alignment"): the run reads the state, does Align Now on request,
/// sets auto align to off for the run and sets it back at the end of the run.
/// </summary>
public partial class EmissionsRunTests
{
    [Fact]
    public void The_receivers_alignment_is_read_can_be_run_and_auto_align_is_switched_off_for_the_run_and_put_back()
    {
        var (bench, rx) = Twin();
        var a = rx.Alignment()!;
        Assert.Equal("ON", a.AutoAlign);
        Assert.True(a.AutoAlignOn);
        Assert.False(a.Expired);
        Assert.Equal("auto align ON, alignments current", a.Describe());
        bench.Mxe.CalExpired = true;
        Assert.True(rx.Alignment()!.Expired);
        Assert.Contains("overdue", rx.Alignment()!.Describe());

        Assert.Equal("", rx.Align()); // Align Now, All: passed
        Assert.Equal(1, bench.Mxe.CalAlignments);
        Assert.False(bench.Mxe.CalExpired);
        Assert.Contains(":CALibration:ALL?", bench.GetInstrument("mxe").CommandLog);

        rx.SetAutoAlign(false);
        Assert.Equal("OFF", bench.Mxe.CalAuto);
        Assert.False(rx.Alignment()!.AutoAlignOn);

        // the run: nothing aligns itself during a scan; Release sets the setting back and the record says so
        var run = new EmissionsRunner(Factors, Limits).Run(Template(), rx, new Operator(bench.Mxe), new EmissionsRun());
        Assert.True(run.Outcome == "complete", $"{run.Outcome}: {run.OutcomeDetail}");
        Assert.Equal("ON", bench.Mxe.CalAuto);
        Assert.Contains("Caffeinated EMC set the receiver's auto alignment to off for the run and back to ON at the end of the run.", run.Warnings);
        Assert.Equal("+0,\"No error\"", bench.GetInstrument("mxe").Handle("SYST:ERR?"));

        // ALERt only shows a message, PARTial aligns itself; a firmware without :CALibration:EXPired? cannot say if an alignment is overdue
        var (bench2, rx2) = Twin();
        bench2.Mxe.CalAuto = "ALER";
        Assert.False(rx2.Alignment()!.AutoAlignOn);
        bench2.Mxe.CalAuto = "PART";
        Assert.True(rx2.Alignment()!.AutoAlignOn);
        bench2.Mxe.HasCalExpiredQuery = false;
        Assert.Null(rx2.Alignment()!.Expired);
        Assert.Equal("auto align PART", rx2.Alignment()!.Describe());
        Assert.Equal("+0,\"No error\"", bench2.GetInstrument("mxe").Handle("SYST:ERR?")); // the -113 that the query left was cleared

        // an alignment that does not pass is reported, not hidden
        var (bench3, rx3) = Twin();
        bench3.Mxe.CalFails = true;
        Assert.Contains("did not pass", rx3.Align());

        // what a run does before it starts (the lab, 2026-10-23: ask only if an alignment is due; if not, only prevent an
        // alignment of the receiver during a scan)
        Assert.Equal(AlignmentPlan.SwitchAutoAlignOff, new EmiAlignment("ON", false).Plan);
        Assert.Equal(AlignmentPlan.SwitchAutoAlignOff, new EmiAlignment("PART", null).Plan);
        Assert.Equal(AlignmentPlan.Ask, new EmiAlignment("ON", true).Plan);
        Assert.Equal(AlignmentPlan.Ask, new EmiAlignment("OFF", true).Plan);
        Assert.Equal(AlignmentPlan.Nothing, new EmiAlignment("OFF", false).Plan);
        Assert.Equal(AlignmentPlan.Nothing, new EmiAlignment("ALER", null).Plan);
    }
}
