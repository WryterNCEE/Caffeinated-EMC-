using Caffeinated.Core;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// Roadmap S-15, IEC 61000-4-3:2020 8.3: before the test, the system is verified. Here the check uses the field
/// at a point of the uniform field area, CW at the test level, at the first frequency of each band.
/// </summary>
public class PreTestCheckTests
{
    private static TestWorld IecWorld()
    {
        var world = new TestWorld();
        world.Template.Standard = "IEC 61000-4-3";
        world.Template.DwellSeconds = 0.5;                            // 8.3
        world.Template.Segments[0].StepPercent = 1.0;                 // 8.4
        world.Template.AllowCalInterpolation = true;                  // the fixture cal is on a 5 % grid
        world.Template.Segments[0].CalTableNameH = world.Cal.Name;    // both polarisations (8.3), one fixture table
        world.Template.Positions = new List<string> { "Face 1 / V", "Face 1 / H" };
        world.Linearity.Add(world.PassingLinearity(0.001, 1000));
        return world;
    }

    [Fact]
    public void The_check_is_the_first_frequency_of_each_band_CW_at_the_test_level()
    {
        var world = IecWorld();
        var plan = world.BuildPlan();
        var check = PreTestCheck.PlanFrom(plan);

        var point = Assert.Single(check.Points);                     // one band in the fixture
        var first = plan.Points.First();
        Assert.Equal(first.FrequencyHz, point.FrequencyHz);
        Assert.Equal(first.GeneratorLevelDbm, point.GeneratorLevelDbm); // set exactly as the test sets it
        Assert.Equal(first.LevelToForwardW, point.LevelToForwardW);
        Assert.False(point.Modulation.Enabled);                      // CW
        Assert.Equal(point.ExpectedForwardW, point.PeakForwardW);
        Assert.Equal(PreTestCheck.PositionName, point.Position);
    }

    private static PreCheckRecord Evaluate(TestWorld world, double? fieldVm, PointVerdict verdict = PointVerdict.Pass)
    {
        var check = PreTestCheck.PlanFrom(world.BuildPlan());
        var p = check.Points[0];
        var session = new TestSession { StartedAt = DateTimeOffset.UtcNow, Operator = "t",
            Points = { new PointResult(p.FrequencyHz, p.Position, p.Segment, p.GeneratorLevelDbm, p.ExpectedForwardW, p.ExpectedForwardW, 0, verdict) { FieldVm = fieldVm } } };
        return PreTestCheck.Evaluate(session, check, world.Setups);
    }

    [Fact]
    public void The_field_must_fall_in_the_window_and_the_forward_power_must_pass()
    {
        var world = IecWorld();
        var target = PreTestCheck.PlanFrom(world.BuildPlan()).Points[0].TargetValue;

        Assert.True(Evaluate(world, target).Passed);
        Assert.True(Evaluate(world, target * 1.9).Passed);           // +5.6 dB: a strong point of the area
        var low = Evaluate(world, target * 0.6);                     // −4.4 dB
        Assert.False(low.Passed);
        Assert.Contains("more than 3 dB below the target", low.Describe());
        Assert.False(Evaluate(world, target * 2.2).Passed);          // +6.8 dB
        Assert.Contains("no field reading", Evaluate(world, null).Describe());
        Assert.Contains("forward power fail", Evaluate(world, target, PointVerdict.Fail).Describe());
    }

    [Fact]
    public void A_test_looks_for_todays_passing_check_on_its_setups()
    {
        var world = IecWorld();
        List<PreCheckRecord> records = new();
        SweepPlan Plan() => SweepPlanBuilder.Build(world.Template, world.Setups, world.Cals, world.Profiles, linearity: world.Linearity, preChecks: records);

        var none = Assert.Single(Plan().Issues, i => i.Message.Contains("no pre-test check today"));
        Assert.Equal(IssueSeverity.Warning, none.Severity);          // an IEC 61000-4-3 test: 8.3 says "shall"

        var passed = Evaluate(world, PreTestCheck.PlanFrom(world.BuildPlan()).Points[0].TargetValue);
        records.Add(passed);
        Assert.Contains(Plan().Issues, i => i.Severity == IssueSeverity.Info && i.Message.Contains("pre-test check passed"));
        Assert.True(Plan().IsRunnable);

        // a later failed check today refuses the test
        var failed = Evaluate(world, 0.1);
        failed.PerformedAt = passed.PerformedAt.AddMinutes(5);
        records.Add(failed);
        Assert.Contains(Plan().Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("pre-test check FAILED"));
        Assert.False(Plan().IsRunnable);

        // the check of yesterday does not count
        records.Clear();
        passed.PerformedAt = DateTimeOffset.Now.AddDays(-1);
        records.Add(passed);
        Assert.Contains(Plan().Issues, i => i.Message.Contains("no pre-test check today"));

        // and a check made on the setup before the setup changed also does not count
        passed.PerformedAt = DateTimeOffset.Now;
        world.Setup.AntennaDistanceM = 3;                            // a different content hash now
        Assert.Contains(Plan().Issues, i => i.Message.Contains("no pre-test check today"));
    }

    [Fact]
    public void Without_the_records_passed_nothing_is_said()
    {
        // the survey, the linearity check and the plan of the check itself do not evaluate it
        Assert.DoesNotContain(IecWorld().BuildPlan().Issues, i => i.Message.Contains("pre-test check"));
    }

    [Fact]
    public async Task The_check_runs_through_the_same_runner_and_is_judged_by_the_probe()
    {
        var world = IecWorld();
        var check = PreTestCheck.PlanFrom(world.BuildPlan());
        var session = await new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20),
                new PlaybackOptions { FieldProbe = world.NewProbe() })
            .RunAsync(check, new TestSession { Operator = "t", Purpose = TestSession.PreCheckPurpose });

        Assert.Equal("completed", session.Outcome);
        Assert.Single(session.Points);
        Assert.NotNull(session.Points[0].FieldVm);
        Assert.Equal("CW", session.Points[0].Modulation);
        Assert.False(world.Bench.RfOn);

        var record = PreTestCheck.Evaluate(session, check, world.Setups);
        Assert.Single(record.Points);
        Assert.NotNull(record.Points[0].DeviationDb);
        Assert.True(record.Covers(world.Setup));
    }
}
