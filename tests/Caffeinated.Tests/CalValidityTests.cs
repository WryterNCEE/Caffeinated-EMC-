using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>A level setting is evidence for the time that its method gives — after that time the plan refuses; it does not only warn.</summary>
public class CalValidityTests
{
    [Fact]
    public void A_cal_past_its_methods_validity_is_refused()
    {
        var world = new TestWorld();
        world.Cal.ValidityDays = 30;
        world.Cal.PerformedAt = DateTimeOffset.UtcNow.AddDays(-40);
        var plan = world.BuildPlan();

        Assert.False(plan.IsRunnable);
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("valid until") && i.Message.Contains("40 days old"));
    }

    [Fact]
    public void Inside_its_validity_a_cal_runs_without_an_age_warning()
    {
        var world = new TestWorld();
        world.Cal.ValidityDays = 30;
        world.Cal.PerformedAt = DateTimeOffset.UtcNow.AddDays(-10);
        var plan = world.BuildPlan();

        Assert.True(plan.IsRunnable, string.Join("; ", plan.Issues.Select(i => i.Message)));
        Assert.DoesNotContain(plan.Issues, i => i.Message.Contains("days old"));
    }

    [Fact]
    public void A_cal_without_a_recorded_validity_keeps_the_one_year_warning()
    {
        var world = new TestWorld();
        world.Cal.ValidityDays = null;   // an EMC32 import, or a table from before validity was recorded
        world.Cal.PerformedAt = DateTimeOffset.UtcNow.AddDays(-400);
        var plan = world.BuildPlan();

        Assert.True(plan.IsRunnable, string.Join("; ", plan.Issues.Select(i => i.Message)));
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("400 days old"));
    }

    [Fact]
    public void A_method_that_sets_no_limit_still_warns_after_a_year()
    {
        var world = new TestWorld();
        world.Cal.ValidityDays = 0;
        world.Cal.PerformedAt = DateTimeOffset.UtcNow.AddDays(-400);
        var plan = world.BuildPlan();

        Assert.True(plan.IsRunnable, string.Join("; ", plan.Issues.Select(i => i.Message)));
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("400 days old"));
    }
}
