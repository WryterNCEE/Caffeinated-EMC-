using System.Diagnostics;
using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Keysight;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// Stop gets to the receiver in less than a poll, not after the scan (the lab, 2026-11-04: "it takes a bit before it stops").
/// A scan on the twin takes time (<see cref="Caffeinated.Drivers.Virtual.VirtualMxe.ScanTakes"/>). The twin reports Measuring,
/// arms *OPC and answers *ESR? as the receiver does (N6141-90001, 2015 edition, p.149-151), and counts the Stop key.
/// </summary>
public partial class EmissionsRunTests
{
    private static CancellationTokenSource CancelAfter(TimeSpan delay)
    {
        var cts = new CancellationTokenSource();
        cts.CancelAfter(delay);
        return cts;
    }

    [Fact]
    public void A_stop_during_a_scan_aborts_the_receiver_at_once_and_the_record_says_so()
    {
        var (bench, rx) = Twin();
        bench.Mxe.ScanTakes = TimeSpan.FromSeconds(30);
        using var cts = CancelAfter(TimeSpan.FromMilliseconds(400));

        var clock = Stopwatch.StartNew();
        var run = new EmissionsRunner(Factors, Limits).Run(Template(), rx, new Operator(bench.Mxe), new EmissionsRun(), cts.Token);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"the stop took {clock.Elapsed.TotalSeconds:F1} s to end the run");
        Assert.Equal("aborted", run.Outcome);
        Assert.Contains(":SENSe:FSCan:SCAN:ABORt sent to the receiver, and answered", run.OutcomeDetail);
        Assert.Equal(1, bench.Mxe.Aborts);
        Assert.False(bench.Mxe.ScanRunning);
        Assert.Empty(run.Scans); // the scan that was stopped early is not a scan of the record
        var log = bench.GetInstrument("mxe").CommandLog;
        Assert.Contains("*OPC", log);
        Assert.Contains("*ESR?", log);
        // the Stop of the set-up itself (after the measurement preset a scan still runs) comes first; the stop that was asked for comes after the scan started
        Assert.True(log.LastIndexOf(":SENSe:FSCan:SCAN:ABORt") > log.LastIndexOf(":INITiate2:IMMediate"), "the Stop key came after the scan was started");
        Assert.True(bench.Mxe.MetersContinuous); // still released
    }

    [Fact]
    public void A_stop_during_an_analyzer_sweep_sends_the_analyzers_abort()
    {
        var (bench, rx) = Twin();
        bench.Mxe.ScanTakes = TimeSpan.FromSeconds(30);
        using var cts = CancelAfter(TimeSpan.FromMilliseconds(400));

        var clock = Stopwatch.StartNew();
        var template = Template(b => { b.ScanType = EmissionsScanType.Analyzer; b.StepHz = 50e3; });
        var run = new EmissionsRunner(Factors, Limits).Run(template, rx, new Operator(bench.Mxe), new EmissionsRun(), cts.Token);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"the stop took {clock.Elapsed.TotalSeconds:F1} s to end the run");
        Assert.Equal("aborted", run.Outcome);
        Assert.Contains(":ABORt sent to the analyzer, and answered", run.OutcomeDetail);
        Assert.Equal(1, bench.Mxe.Aborts);
    }

    [Fact]
    public void A_scan_that_takes_its_time_is_waited_for_by_polling_and_completes()
    {
        var (bench, rx) = Twin();
        bench.Mxe.ScanTakes = TimeSpan.FromMilliseconds(700);

        var run = new EmissionsRunner(Factors, Limits).Run(Template(), rx, new Operator(bench.Mxe), new EmissionsRun());

        Assert.Equal("complete", run.Outcome);
        Assert.Equal(2, run.Scans.Count);
        Assert.Equal(0, bench.Mxe.Aborts);
        var log = bench.GetInstrument("mxe").CommandLog;
        Assert.True(log.Count(c => c == "*ESR?") >= 4, "the completion was polled, not held on the bus");
        // the sequential *OPC? of the scan is not sent now between the start of the scan and its trace
        var start = log.IndexOf(":INITiate2:IMMediate");
        var fetch = log.FindIndex(start, c => c.StartsWith(":FETCh:FSCan2?", StringComparison.Ordinal));
        Assert.DoesNotContain("*OPC?", log.GetRange(start, fetch - start));
    }

    [Fact]
    public void A_receiver_that_never_completes_is_told_to_stop_and_the_run_is_an_error_not_a_bus_fault()
    {
        var (bench, rx) = Twin();
        bench.Mxe.ScanTakes = TimeSpan.FromMinutes(30);
        rx.FreshTraceTimeout = TimeSpan.FromSeconds(1);
        var settings = EmiScanSettings.Of(Template().Bands[0]);
        rx.PrepareScan(settings);

        // the timeout of the scan itself is hours; a cancel stops the poll early, in the same way as a timeout would stop it
        using var cts = CancelAfter(TimeSpan.FromMilliseconds(300));
        rx.Cancellation = cts.Token;
        var ex = Assert.Throws<OperationCanceledException>(() => { rx.RunScan(settings); });
        Assert.Contains("sent to the receiver, and answered", ex.Message);
        Assert.Equal(ex.Message, rx.LastStop);
        Assert.Equal(1, bench.Mxe.Aborts);
    }
}
