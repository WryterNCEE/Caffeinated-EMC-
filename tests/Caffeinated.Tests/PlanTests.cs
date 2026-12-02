using Caffeinated.Core;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

public class PlanTests
{
    [Fact]
    public void Happy_path_plan_is_runnable_with_expected_points()
    {
        var world = new TestWorld();
        var plan = world.BuildPlan();

        Assert.True(plan.IsRunnable, string.Join("; ", plan.Issues.Select(i => i.Message)));
        Assert.Equal(world.Cal.Points.Count * world.Template.Positions.Count, plan.Points.Count);
        Assert.All(plan.Points, p => Assert.Equal(world.TargetForwardW, p.ExpectedForwardW, 3));
        // 80 % AM peak: 3.24× the CW forward power
        Assert.All(plan.Points, p => Assert.Equal(world.TargetForwardW * 3.24, p.PeakForwardW, 2));
    }

    [Fact]
    public void Modulated_peak_beyond_amp_rating_is_an_error()
    {
        // CW ≈123 W levels correctly, but the 80 % AM peak ≈400 W is more than a 200 W amp permits (§12.3)
        var world = new TestWorld(ampMaxForwardW: 200);
        var plan = world.BuildPlan();

        Assert.False(plan.IsRunnable);
        Assert.Contains(plan.Issues, i =>
            i.Severity == IssueSeverity.Error && i.Message.Contains("exceeds amplifier rating"));
    }

    [Fact]
    public void Same_power_without_modulation_is_runnable()
    {
        var world = new TestWorld(ampMaxForwardW: 200);
        world.Template.Modulation.Enabled = false;
        var plan = world.BuildPlan();

        Assert.True(plan.IsRunnable, string.Join("; ", plan.Issues.Select(i => i.Message)));
    }

    [Fact]
    public void Carrier_held_AM_above_the_level_setting_over_one_point_eight_is_refused()
    {
        // IEC 61000-4-3 6.3.1: E_T shall not exceed E_L / 1,8 — 12 V/m on the 18 V/m table is 10.8 too high
        var world = new TestWorld();
        world.Template.TargetValue = 12.0;
        var plan = world.BuildPlan();
        Assert.False(plan.IsRunnable);
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("E_T shall not exceed E_L / 1.8"));

        // peak-conserving AM (ISO 11452-1) and CW have no such rule
        world.Template.Modulation = Modulation.Iso11452Am();
        Assert.True(world.BuildPlan().IsRunnable);
        world.Template.Modulation = Modulation.Cw();
        Assert.True(world.BuildPlan().IsRunnable);
    }

    [Fact]
    public void Missing_cal_coverage_is_an_error()
    {
        var world = new TestWorld();
        world.Template.Segments[0].StopHz = 200e6; // the cal covers only 80–100 MHz
        var plan = world.BuildPlan();

        Assert.False(plan.IsRunnable);
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public void Cal_recorded_against_different_setup_warns()
    {
        var world = new TestWorld();
        world.Cal.SetupHash = "0000000000000000";
        var plan = world.BuildPlan();

        Assert.True(plan.IsRunnable);
        Assert.Contains(plan.Issues, i =>
            i.Severity == IssueSeverity.Warning && i.Message.Contains("hash mismatch"));
    }

    [Fact]
    public void Review_required_template_cannot_run()
    {
        var world = new TestWorld();
        world.Template.ReviewRequired = true;
        var plan = world.BuildPlan();

        Assert.False(plan.IsRunnable);
        Assert.Contains(plan.Issues, i => i.Message.Contains("review-required"));
    }

    [Fact]
    public void Physical_run_without_safety_limits_warns_but_virtual_does_not()
    {
        var world = new TestWorld();
        // the virtual bench (the default) has limits and gives no warning about this
        Assert.DoesNotContain(world.BuildPlan().Issues, i => i.Message.Contains("drive ceiling"));

        // the plan must flag a real generator with no ceiling, and a real amp with no rating
        world.GenProfile.Mode = DeviceMode.Physical;
        world.GenProfile.Limits.MaxDriveDbm = null;
        world.AmpProfile.Mode = DeviceMode.Physical;
        world.AmpProfile.Limits.MaxForwardPowerW = null;
        world.AmpProfile.Limits.MaxReflectedPowerW = null;

        var issues = world.BuildPlan().Issues;
        Assert.Contains(issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("drive ceiling"));
        Assert.Contains(issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("power rating"));
        Assert.Contains(issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("reflected-power limit"));
    }

    [Fact]
    public void Malformed_segment_range_is_an_error_not_an_exception()
    {
        var world = new TestWorld();
        world.Template.Segments[0].StopHz = world.Template.Segments[0].StartHz; // stop <= start
        var plan = world.BuildPlan(); // must not throw

        Assert.False(plan.IsRunnable);
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public void Physical_run_without_safety_limits_warns_but_still_runs()
    {
        var world = new TestWorld();
        // make it a run on real hardware, with the limits that an operator forgot to enter
        world.GenProfile.Mode = DeviceMode.Physical;
        world.GenProfile.Limits.MaxDriveDbm = null;
        world.AmpProfile.Mode = DeviceMode.Physical;
        world.AmpProfile.Limits.MaxForwardPowerW = null;
        world.AmpProfile.Limits.MaxReflectedPowerW = null;

        var plan = world.BuildPlan();

        Assert.True(plan.IsRunnable); // permitted — but flagged clearly
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("drive ceiling"));
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("power rating"));
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("reflected-power limit"));
    }

    [Fact]
    public void Virtual_run_does_not_nag_about_safety_limits()
    {
        var world = new TestWorld(); // SIM profiles are Virtual by default
        world.GenProfile.Limits.MaxDriveDbm = null;
        var plan = world.BuildPlan();

        Assert.DoesNotContain(plan.Issues, i => i.Message.Contains("drive ceiling"));
    }

    [Fact]
    public void Horizontal_positions_use_the_h_cal_and_are_refused_without_one()
    {
        var world = new TestWorld();
        world.Template.Positions.Clear();
        world.Template.Positions.Add("Face 1 / V");
        world.Template.Positions.Add("Face 1 / H");

        // no H table bound → refused (S-7): the drive of the V table does not make the H field
        var refused = world.BuildPlan();
        Assert.False(refused.IsRunnable);
        Assert.Contains(refused.Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("no H cal table"));
        Assert.DoesNotContain(refused.Points, p => p.Position == "Face 1 / H");

        // an H table is never necessary for a band that runs vertical only (ISO 11452-2 below 400 MHz)
        world.Template.Segments[0].Polarisations = BandPolarisations.VerticalOnly;
        var vOnly = world.BuildPlan();
        Assert.True(vOnly.IsRunnable, string.Join("; ", vOnly.Issues.Select(i => i.Message)));
        Assert.All(vOnly.Points, p => Assert.Equal("Face 1 / V", p.Position));
        world.Template.Segments[0].Polarisations = BandPolarisations.Both;

        // bind an H cal that is 2 dB hotter (the same as the real lab tables — the V drive and the H drive are different)
        var calH = new CalTable
        {
            Name = "SIM-CAL-H",
            CalLevel = world.Cal.CalLevel,
            SetupHash = world.Setup.ContentHash(),
            PerformedAt = DateTimeOffset.UtcNow.AddDays(-5),
            Points = world.Cal.Points
                .Select(p => new CalPoint(p.FrequencyHz, p.GeneratorLevelDbm + 2.0, p.ForwardPowerW, p.HeadroomDb))
                .ToList()
        };
        world.Template.Segments[0].CalTableNameH = "SIM-CAL-H";
        var cals = new Dictionary<string, CalTable> { [world.Cal.Name] = world.Cal, ["SIM-CAL-H"] = calH };

        var plan = SweepPlanBuilder.Build(world.Template, world.Setups, cals, world.Profiles);
        Assert.True(plan.IsRunnable, string.Join("; ", plan.Issues.Select(i => i.Message)));

        var vPoints = plan.Points.Where(p => p.Position == "Face 1 / V").ToList();
        var hPoints = plan.Points.Where(p => p.Position == "Face 1 / H").ToList();
        Assert.NotEmpty(vPoints);
        Assert.Equal(vPoints.Count, hPoints.Count);
        for (var i = 0; i < vPoints.Count; i++)
            Assert.Equal(vPoints[i].GeneratorLevelDbm + 2.0, hPoints[i].GeneratorLevelDbm, 6);
    }

    [Fact]
    public void Imported_style_template_becomes_runnable_once_bound_and_cleared()
    {
        // Simulate the output of the EMC32 importer: review-required, and the segment points at an
        // EMC32 setup path with no cal binding. The function of the Template editor is to correct this.
        var world = new TestWorld();
        var imported = new TestTemplate
        {
            Name = "EN 61000-4-3 (imported)",
            // the 10 ms dwell and the 5 % steps of the fixture are not IEC 61000-4-3 — the label tells this;
            // if not, the step rules refuse it
            Standard = "Caffeinated EMC simulation (not a standard test)",
            TargetValue = 10,
            DwellSeconds = 0.01,
            ReviewRequired = true,
            Segments =
            {
                new BandSegment
                {
                    Name = "80-100M",
                    StartHz = 80e6, StopHz = 100e6, StepPercent = 5,
                    HardwareSetupId = "EMS radiated\\IMS Radiated", // EMC32 path — not resolved
                    CalTableName = ""                                // no cal bound
                }
            }
        };

        // as imported: not runnable
        var before = SweepPlanBuilder.Build(imported, world.Setups, world.Cals, world.Profiles);
        Assert.False(before.IsRunnable);

        // the editor binds the segment to a real setup + cal and clears the review
        imported.Segments[0].HardwareSetupId = world.Setup.Name;
        imported.Segments[0].CalTableName = world.Cal.Name;
        imported.ReviewRequired = false;

        var after = SweepPlanBuilder.Build(imported, world.Setups, world.Cals, world.Profiles);
        Assert.True(after.IsRunnable, string.Join("; ", after.Issues.Select(i => i.Message)));
        Assert.NotEmpty(after.Points);
    }

    // ── the amplifier's band is a hard edge: the 150W1000M3 stops at 1 GHz where the 30S1G3M3
    // starts, and a segment on the wrong setup is a dead field at best (bench, 2026-09-21) ──

    [Fact]
    public void A_segment_outside_the_amplifiers_band_is_refused_before_RF()
    {
        var world = new TestWorld();
        world.AmpProfile.Limits.MinFrequencyHz = 1e9;      // a 1-3 GHz amplifier bound into an 80-100 MHz band
        world.AmpProfile.Limits.MaxFrequencyHz = 3e9;

        var plan = world.BuildPlan();

        Assert.False(plan.IsRunnable);
        var issue = Assert.Single(plan.Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("outside the band"));
        Assert.Contains("amplifier 'SIM-AMP-150W'", issue.Message);
        Assert.Contains("1000–3000 MHz", issue.Message);
    }

    [Fact]
    public void A_segment_that_ends_exactly_at_the_band_edge_is_fine_and_one_past_it_is_not()
    {
        var world = new TestWorld();
        world.AmpProfile.Limits.MinFrequencyHz = 80e6;
        world.AmpProfile.Limits.MaxFrequencyHz = 100e6;  // the segment is 80-100 MHz
        Assert.True(world.BuildPlan().IsRunnable);

        world.AmpProfile.Limits.MaxFrequencyHz = 99e6;
        Assert.Contains(world.BuildPlan().Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("outside the band"));
    }

    [Fact]
    public void A_profile_with_no_band_entered_is_not_checked_and_the_generator_band_counts_too()
    {
        var world = new TestWorld();
        Assert.Empty(SetupContext.BandProblems(world.Setup, world.Profiles, 80e6, 100e6));

        world.GenProfile.Limits.MaxFrequencyHz = 90e6;
        var problems = SetupContext.BandProblems(world.Setup, world.Profiles, 80e6, 100e6);
        Assert.Contains(problems, p => p.Contains("generator 'SIM-GEN-1'"));
        Assert.False(world.BuildPlan().IsRunnable);
    }
}
