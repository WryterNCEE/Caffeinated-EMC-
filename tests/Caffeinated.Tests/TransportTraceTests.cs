using Caffeinated.Drivers;
using Caffeinated.Drivers.Virtual;

namespace Caffeinated.Tests;

/// <summary>Tests that set process-wide state (TransportTrace.Current) run alone. If not, every transport that a different test opens writes into it.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessWideState { public const string Name = "process-wide state"; }

[Collection(ProcessWideState.Name)]
public class TransportTraceTests
{
    [Fact]
    public void Active_trace_records_every_command_and_reply_through_the_factory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "caffeinated-trace-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(dir, "trace.txt");
        var bench = new VirtualBench();
        try
        {
            using (var trace = new TransportTrace(path))
            {
                TransportTrace.Current = trace;
                trace.Mark("run.start", "unit test");

                // built through the factory -> the factory automatically wraps it in a TracingTransport
                using var t = TransportFactory.Create("virtual://gen", bench);
                t.Open();
                var idn = t.Query("*IDN?", 1000);
                Assert.Contains("SML03-SIM", idn);
            }
            TransportTrace.Current = null;

            var log = File.ReadAllText(path);
            Assert.Contains("run.start", log);          // teed high-level event
            Assert.Contains("open", log);               // transport open
            Assert.Contains("*IDN?", log);              // exact command sent
            Assert.Contains("SML03-SIM", log);          // exact reply received
            Assert.Contains("ms", log);                 // timing on the reply
        }
        finally
        {
            TransportTrace.Current = null;
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void No_active_trace_means_no_wrapping_and_no_overhead()
    {
        TransportTrace.Current = null;
        using var t = TransportFactory.Create("virtual://gen", new VirtualBench());
        Assert.IsNotType<TracingTransport>(t); // the raw transport, unwrapped
    }
}
