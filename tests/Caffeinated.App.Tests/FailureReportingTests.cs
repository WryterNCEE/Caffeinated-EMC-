using System.IO;
using System.Windows;
using Caffeinated.App;
using Caffeinated.Core;

namespace Caffeinated.App.Tests;

/// <summary>
/// Roadmap A-3: a button whose action fails says so where the operator looks — the probe pane,
/// a message — and never causes the crash dialog. This class shares the dialog hook with the run-safety tests.
/// </summary>
[Collection(RunSafetyCollection.Name)]
public sealed class FailureReportingTests : IDisposable
{
    public void Dispose() => Dialogs.Handler = null;

    // a remote host (so Start is not offered) with no port: the transport refuses the address
    private static DeviceProfile BadProbe() => new()
    {
        Name = "LSProbe", Class = DeviceClass.FieldProbe, TransportUri = "tcp://192.0.2.1"
    };

    [Fact]
    public async Task A_probe_check_that_cannot_even_open_its_address_reports_it_in_the_pane()
    {
        var vm = new ProbeServerViewModel(BadProbe(), () => false);
        var status = await vm.CheckAsync();

        Assert.False(status.Reachable);
        Assert.Same(status, vm.LastStatus);
        Assert.StartsWith("Check failed:", vm.StatusText);
        Assert.Contains("host:port", vm.StatusText);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task A_laser_request_that_fails_says_the_state_is_unknown()
    {
        var asked = new List<string>();
        Dialogs.Handler = (text, caption, _) => { asked.Add(caption); return MessageBoxResult.Yes; };
        var vm = new ProbeServerViewModel(BadProbe(), () => false);

        vm.LaserOnCommand.Execute(null);                       // the operator confirms, then the address fails
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!vm.StatusText.Contains("request failed") && DateTime.UtcNow < deadline) await Task.Delay(20);

        Assert.Contains("Caffeinated EMC — Laser on", asked);
        Assert.StartsWith("⚠ Laser on request failed:", vm.StatusText);
        Assert.Contains("state is unknown", vm.StatusText);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public void Opening_a_file_that_is_gone_is_a_message_not_an_exception()
    {
        var shown = new List<string>();
        Dialogs.Handler = (text, caption, _) => { shown.Add(text); return MessageBoxResult.OK; };
        var missing = Path.Combine(Path.GetTempPath(), "caffeinated-gone-" + Guid.NewGuid().ToString("n"), "report.html");

        Assert.False(Shell.Open(missing, "the report"));
        var text = Assert.Single(shown);
        Assert.Contains("Could not open the report", text);
        Assert.Contains(missing, text);
    }

    // an idle RF KILL says "parked" only if that was true, for every generator that it reached
    [Fact]
    public void The_idle_kill_status_claims_only_what_each_generator_confirmed()
    {
        (string, string)[] Verified(bool parked) => parked
            ? new[] { ("rf.off", ""), ("rf.off.verified", "OUTP? = 0"), ("rf.parked", "") }
            : new[] { ("rf.off", ""), ("rf.off.verified", "OUTP? = 0"), ("rf.park.failed", "") };

        Assert.Equal("RF off, level parked at -60 dBm (GEN)",
            RunViewModel.KillOutcome(new[] { ("GEN", (IReadOnlyList<(string, string)>)Verified(true)) }));

        // OUTP? had no answer: RF OFF was sent but nobody knows — never "parked"
        var unknown = new[] { ("rf.off", ""), ("rf.off.unverified", "no answer"), ("rf.state.unknown", "") };
        Assert.StartsWith("RF KILL: RF state NOT confirmed on GEN",
            RunViewModel.KillOutcome(new[] { ("GEN", (IReadOnlyList<(string, string)>)unknown) }));

        var two = RunViewModel.KillOutcome(new[]
        {
            ("SML03", (IReadOnlyList<(string, string)>)Verified(true)),
            ("SMR20", (IReadOnlyList<(string, string)>)Verified(false))
        });
        Assert.Equal("RF off, level parked at -60 dBm (SML03); RF off, level NOT parked (SMR20)", two);
    }
}
