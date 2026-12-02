using Caffeinated.Core;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

public class GettingStartedTests
{
    [Fact]
    public void Empty_lab_points_at_adding_instruments_first()
    {
        var steps = GettingStarted.Analyze(
            Array.Empty<DeviceProfile>(), Array.Empty<HardwareSetup>(),
            Array.Empty<CalTable>(), Array.Empty<TestTemplate>());

        Assert.All(steps, s => Assert.False(s.Done));
        var actionable = steps.Single(s => s.Actionable);
        Assert.Equal(GuideStepId.AddDevices, actionable.Id); // exactly one, and it is the first
    }

    [Fact]
    public void Steps_cascade_and_a_fully_configured_world_is_ready_to_run()
    {
        var world = new TestWorld();
        var steps = GettingStarted.Analyze(
            new[] { world.GenProfile, world.MeterProfile, world.AmpProfile, world.ProbeProfile },
            new[] { world.Setup }, new[] { world.Cal }, new[] { world.Template });

        // The devices, the setup, the cal and the runnable template are all done.
        Assert.True(steps.Single(s => s.Id == GuideStepId.AddDevices).Done);
        Assert.True(steps.Single(s => s.Id == GuideStepId.BindSetup).Done);
        Assert.True(steps.Single(s => s.Id == GuideStepId.HaveCal).Done);
        Assert.True(steps.Single(s => s.Id == GuideStepId.RunnableTemplate).Done);

        // The only open step is "run a test", and it is the actionable step.
        var actionable = steps.Single(s => s.Actionable);
        Assert.Equal(GuideStepId.RunTest, actionable.Id);
    }

    [Fact]
    public void A_review_required_template_does_not_count_as_runnable()
    {
        var world = new TestWorld();
        world.Template.ReviewRequired = true; // imported, not cleared
        var steps = GettingStarted.Analyze(
            new[] { world.GenProfile, world.MeterProfile, world.AmpProfile, world.ProbeProfile },
            new[] { world.Setup }, new[] { world.Cal }, new[] { world.Template });

        Assert.False(steps.Single(s => s.Id == GuideStepId.RunnableTemplate).Done);
        Assert.Equal(GuideStepId.RunnableTemplate, steps.Single(s => s.Actionable).Id);
    }

    [Fact]
    public void Sessions_complete_the_last_step()
    {
        var world = new TestWorld();
        var steps = GettingStarted.Analyze(
            new[] { world.GenProfile, world.MeterProfile, world.AmpProfile, world.ProbeProfile },
            new[] { world.Setup }, new[] { world.Cal }, new[] { world.Template }, hasSessions: true);

        Assert.All(steps, s => Assert.True(s.Done));
        Assert.DoesNotContain(steps, s => s.Actionable); // no step remains to point at
    }
}
