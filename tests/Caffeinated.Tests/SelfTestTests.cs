using Caffeinated.Core;
using Caffeinated.SelfTest;

namespace Caffeinated.Tests;

public class SelfTestTests
{
    [Fact]
    public void Healthy_virtual_world_passes_every_check()
    {
        var w = new TestWorld();
        var results = SelfTestRunner.Run(
            new[] { w.GenProfile, w.MeterProfile, w.AmpProfile },
            new[] { w.Setup }, new[] { w.Cal }, new[] { w.Template }, w.Bench);

        Assert.All(results, r => Assert.True(r.Ok, $"{r.Area}/{r.Subject}: {r.Detail}"));
        // the self-test really probed the instruments, it did not skip them
        var gen = results.Single(r => r.Area == "device" && r.Subject == w.GenProfile.Name);
        Assert.Contains("SML03-SIM", gen.Detail);
    }

    [Fact]
    public void Unbound_setup_and_broken_template_are_caught()
    {
        var w = new TestWorld();
        w.Setup.GeneratorProfileId = "no-such-profile";

        var results = SelfTestRunner.Run(
            new[] { w.GenProfile, w.MeterProfile, w.AmpProfile },
            new[] { w.Setup }, new[] { w.Cal }, new[] { w.Template }, w.Bench);

        Assert.False(results.Single(r => r.Area == "setup").Ok);
        // the template dry-run should also fail: its setup does not bind now
        Assert.False(results.Single(r => r.Area == "template").Ok);
    }

    [Fact]
    public void Unreachable_device_fails_and_review_required_template_is_skipped_not_failed()
    {
        var w = new TestWorld();
        w.GenProfile.TransportUri = "virtual://no-such-instrument";
        w.Template.ReviewRequired = true;

        var results = SelfTestRunner.Run(
            new[] { w.GenProfile, w.MeterProfile, w.AmpProfile },
            new[] { w.Setup }, new[] { w.Cal }, new[] { w.Template }, w.Bench);

        Assert.False(results.Single(r => r.Area == "device" && r.Subject == w.GenProfile.Name).Ok);
        var template = results.Single(r => r.Area == "template");
        Assert.True(template.Ok);
        Assert.Contains("review-required", template.Detail);
    }

    [Fact]
    public void No_idn_quirk_probes_open_only()
    {
        var w = new TestWorld();
        w.GenProfile.Quirks["noIdn"] = "true";

        var results = SelfTestRunner.Run(
            new[] { w.GenProfile }, Array.Empty<HardwareSetup>(),
            Array.Empty<CalTable>(), Array.Empty<TestTemplate>(), w.Bench);

        var gen = results.Single(r => r.Area == "device");
        Assert.True(gen.Ok, gen.Detail);
        Assert.Contains("pre-488.2", gen.Detail);
    }
}
