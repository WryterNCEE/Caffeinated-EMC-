using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// The measured gain reference. The rule of the lab is that safety margins stay tight and software
/// never loosens them. But the live calibration of the lab has a NOMINAL forward-power column, and
/// a healthy rack differs from that column by a maximum of 3.9 dB. Thus a tight run trips at
/// 150 MHz. The answer is a better expectation, not a wider margin: survey the real chain at a low
/// level, and expect planned drive + measured gain. These tests protect three things. The survey
/// never writes a reference for a path that is not there. The reference never moves a drive level.
/// With the reference, a tight run completes on a rack that is healthy but not nominal.
/// </summary>
public class GainSurveyTests
{
    private static async Task<GainSurveyResult> Survey(TestWorld world, SweepPlan plan, ISwitchUnit? switchUnit = null,
        double driveDbm = GainSurveyOptions.DefaultDriveDbm, IReadOnlyDictionary<string, DeviceProfile>? profiles = null)
    {
        var context = SetupContext.Resolve(world.Setup, profiles ?? world.Profiles, null);
        var runner = new GainSurveyRunner(world.NewGenerator(), world.NewMeter(), context.NewWatchdog(),
            new GainSurveyOptions
            {
                DriveDbm = driveDbm, Operator = "test", SoftwareVersion = "test",
                SetupContexts = new Dictionary<string, SetupContext> { [world.Setup.Id] = context },
                SwitchUnit = switchUnit
            });
        return await runner.RunAsync(plan);
    }

    /// <summary>A world where the cal gives one gain and the rack has a different gain. This is the situation of the lab at 150 MHz.</summary>
    private static TestWorld HotterThanNominal()
    {
        var world = new TestWorld();
        world.Cal.ForwardPowerIsNominal = true;
        world.Bench.AmpGainDb += 3.9;
        // The case of the lab: a 10 V/m cal that the run plays back at 3 V/m. (At the full 10 V/m the
        // measured expectation shows that the AM peak is more than the rating of this amplifier, and the
        // plan refuses. The nominal figure is 3.9 dB short and hid this.)
        world.Template.TargetValue = 3.0;
        // The replay is 15.6 dB below the 18 V/m level setting (the forward power of the cal is a
        // calculated value). The amplifier must be shown to be linear there (S-3). A linearity check on
        // this linear rack would show that.
        world.Linearity.Add(world.PassingLinearity(1, 100));
        return world;
    }

    [Fact]
    public async Task The_survey_measures_the_real_chain_at_the_plans_own_frequencies_at_low_level()
    {
        var world = HotterThanNominal();
        var plan = world.BuildPlan();

        var result = await Survey(world, plan);

        Assert.Equal("completed", result.Outcome);
        var reference = Assert.Single(result.References);
        Assert.Equal(world.Setup.ContentHash(), reference.SetupHash);
        Assert.Equal(-30.0, reference.DriveDbm);
        Assert.Equal(plan.Points.Select(p => p.FrequencyHz).Distinct().Count(), reference.Points.Count);
        Assert.All(reference.Points, p => Assert.Equal(world.Bench.AmpGainDb, p.GainDb, 2));
        Assert.True(reference.MaxSurveyedForwardW < 1.0);           // a measurement, not an exposure
        Assert.False(world.Bench.RfOn);
        Assert.Equal(RfSafety.ParkLevelDbm, world.Bench.LevelDbm, 6); // the level stays parked at the floor, not at the survey level
        Assert.Contains(result.Events, e => e.Type == "rf.parked");
    }

    [Fact]
    public async Task With_a_reference_a_tight_run_completes_on_a_rack_that_is_not_nominal_and_no_level_moves()
    {
        var world = HotterThanNominal();
        var nominalPlan = world.BuildPlan();
        var survey = await Survey(world, nominalPlan);

        var plan = SweepPlanBuilder.Build(world.Template, world.Setups, world.Cals, world.Profiles, null, survey.References, linearity: world.Linearity);

        // the reference replaces the expectation and nothing else
        Assert.Equal(nominalPlan.Points.Select(p => p.GeneratorLevelDbm), plan.Points.Select(p => p.GeneratorLevelDbm));
        Assert.All(plan.Points, p => Assert.False(p.ExpectedIsNominal));
        Assert.All(plan.Points.Zip(nominalPlan.Points), pair =>
            Assert.Equal(3.9, 10 * Math.Log10(pair.First.ExpectedForwardW / pair.Second.ExpectedForwardW), 2));
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Info && i.Message.Contains("MEASURED gain reference"));
        Assert.DoesNotContain(plan.Issues, i => i.Message.Contains("NOMINAL forward power"));
        Assert.False(world.Template.Margins.IsLoosened);             // nobody changed the margins

        var context = SetupContext.Resolve(world.Setup, world.Profiles, null);
        var session = await new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup,
            context.NewWatchdog(world.Template.Margins)).RunAsync(plan, new TestSession { Operator = "test" });

        Assert.Equal("completed", session.Outcome);
        Assert.All(session.Points, p => Assert.Equal(PointVerdict.Pass, p.Verdict));
        Assert.Contains(session.Events, e => e.Type == "run.margins");      // tight, and recorded as tight
        Assert.Contains(session.Events, e => e.Type == "plan.Info");
    }

    [Fact]
    public async Task With_a_reference_the_tight_trip_still_catches_a_gain_knob_that_moved_afterwards()
    {
        var world = HotterThanNominal();
        var survey = await Survey(world, world.BuildPlan());
        var plan = SweepPlanBuilder.Build(world.Template, world.Setups, world.Cals, world.Profiles, null, survey.References, linearity: world.Linearity);

        world.Bench.AmpGainDb += 4;          // somebody increased the amplifier gain after the survey

        var context = SetupContext.Resolve(world.Setup, world.Profiles, null);
        var session = await new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup,
            context.NewWatchdog()).RunAsync(plan, new TestSession { Operator = "test" });

        Assert.Equal("halted-by-watchdog", session.Outcome);
        var trip = session.Events.Single(e => e.Type == "watchdog.RfOff").Detail;
        Assert.Contains("above", trip);
        Assert.DoesNotContain("NOMINALLY", trip);                    // a reading that is more than a measured expectation means that the rack changed
    }

    [Fact]
    public async Task A_dead_path_yields_no_reference_even_though_its_noise_floor_would_read_as_gain()
    {
        var world = new TestWorld();
        world.Bench.SwitchedRack = true;
        world.Bench.LeaveRackOnHighBand();                           // not routed, as on the bench that morning

        var result = await Survey(world, world.BuildPlan());

        Assert.Equal("halted-dead-path", result.Outcome);
        Assert.Empty(result.References);
        Assert.Contains("does not respond to RF", result.HaltReason);
        Assert.Contains("signal path", result.HaltReason);
        Assert.False(world.Bench.RfOn);
    }

    [Fact]
    public async Task A_routed_setup_is_routed_by_the_survey_too_with_RF_off()
    {
        var world = new TestWorld();
        world.Bench.SwitchedRack = true;
        world.Bench.LeaveRackOnHighBand();
        var repoPacks = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "packs"));
        var map = PackLibrary.LoadFrom(repoPacks).Single(p => p.Model == "R&S TS-RSP").SwitchMap!.Clone();
        map.InterWriteDelayMs = 0;
        map.Paths.Add(SwitchPath.Parse("SMLnew-150W1000M3", "K1_NC K2_NO"));
        map.Paths.Add(SwitchPath.Parse("DC6180-NRVDA", "K3_NC K4_NO"));
        map.Paths.Add(SwitchPath.Parse("DC6180-NRVDB", "K5_NC K6_NO K7_NO"));
        map.Paths.Add(SwitchPath.Parse("150W1000M3-ANT", "K11_1 K12_1 K13_1"));
        var panel = new DeviceProfile
        {
            Name = "SIM-TS-RSP", Class = DeviceClass.SwitchUnit, Model = "R&S TS-RSP", TransportUri = "virtual://tsrsp?termchar=lf",
            SwitchMap = map, Quirks = { ["expectIdn"] = "IEC-TTL-INTERFACE" }
        };
        world.Setup.SwitchUnitProfileId = panel.Id;
        world.Setup.SwitchPaths.AddRange(new[] { "SMLnew-150W1000M3", "DC6180-NRVDA", "DC6180-NRVDB", "150W1000M3-ANT" });
        world.Cal.SetupHash = world.Setup.ContentHash();
        var profiles = world.Profiles; profiles[panel.Id] = panel;
        var plan = SweepPlanBuilder.Build(world.Template, world.Setups, world.Cals, profiles, linearity: world.Linearity);
        using var unit = new RegisterSwitchUnit(panel, new VirtualTransport(world.Bench.GetInstrument("tsrsp"), lineFeedEndsReads: true)) { Delay = _ => { } };

        var result = await Survey(world, plan, unit, profiles: profiles);

        Assert.Equal("completed", result.Outcome);
        var reference = Assert.Single(result.References);
        Assert.NotEmpty(world.Bench.SwitchWrites);
        Assert.All(world.Bench.SwitchWrites, w => Assert.False(w.RfWasOn));
        // The file tells how it was made: the instruments, the route that was set, the RF-off floor.
        Assert.Contains(reference.Provenance, line => line.Contains("survey.instrument") && line.Contains("IEC-TTL-INTERFACE"));
        Assert.Contains(reference.Provenance, line => line.Contains("switch.route") && line.Contains("SMLnew-150W1000M3"));
        Assert.Contains(reference.Provenance, line => line.Contains("survey.floor"));
    }

    [Fact]
    public async Task A_survey_level_outside_its_bounds_is_refused_not_clamped()
    {
        var world = new TestWorld();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Survey(world, world.BuildPlan(), driveDbm: -10));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Survey(world, world.BuildPlan(), driveDbm: double.NaN));
        Assert.False(world.Bench.RfOn);
        Assert.Equal(-60, world.Bench.LevelDbm);                     // nothing went to the generator
    }

    [Fact]
    public async Task The_amplifier_limits_still_apply_during_a_survey()
    {
        var world = new TestWorld();
        var plan = world.BuildPlan();
        world.AmpProfile.Limits.MaxForwardPowerW = 0.01;             // a rating that is less than even the survey level
        var result = await Survey(world, plan);

        Assert.Equal("halted-by-watchdog", result.Outcome);
        Assert.Empty(result.References);
        Assert.False(world.Bench.RfOn);
    }

    [Fact]
    public async Task A_reference_for_another_version_of_the_setup_is_not_used_and_the_plan_says_so()
    {
        var world = HotterThanNominal();
        var survey = await Survey(world, world.BuildPlan());

        world.Setup.ForwardCorrectionDb = 0.5;                       // the setup was edited after the survey
        var plan = SweepPlanBuilder.Build(world.Template, world.Setups, world.Cals, world.Profiles, null, survey.References, linearity: world.Linearity);

        Assert.All(plan.Points, p => Assert.True(p.ExpectedIsNominal));
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("NOT used"));
        Assert.Contains(plan.Issues, i => i.Message.Contains("NOMINAL forward power"));
    }

    [Fact]
    public async Task Frequencies_the_survey_did_not_visit_fall_back_and_are_counted()
    {
        var world = HotterThanNominal();
        var survey = await Survey(world, world.BuildPlan());
        var reference = survey.References[0];
        reference.Points.RemoveRange(0, 2);                          // as if the survey used a shorter template

        var plan = SweepPlanBuilder.Build(world.Template, world.Setups, world.Cals, world.Profiles, null, survey.References, linearity: world.Linearity);

        Assert.Equal(2, plan.Points.Count(p => p.ExpectedIsNominal));
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("other 2 were not in the survey"));
        Assert.Null(reference.GainAt(1.234e9));
    }

    [Fact]
    public async Task A_later_survey_with_a_shorter_template_does_not_push_a_full_reference_aside()
    {
        var world = HotterThanNominal();
        var full = (await Survey(world, world.BuildPlan())).References[0];
        full.PerformedAt = DateTimeOffset.UtcNow.AddHours(-2);
        var partial = (await Survey(world, world.BuildPlan())).References[0];
        partial.Points.RemoveRange(1, partial.Points.Count - 1);   // a later grid check that visited one frequency

        var plan = SweepPlanBuilder.Build(world.Template, world.Setups, world.Cals, world.Profiles, null, new[] { partial, full }, linearity: world.Linearity);

        Assert.All(plan.Points, p => Assert.False(p.ExpectedIsNominal));
        Assert.Contains(plan.Issues, i => i.Message.Contains(full.Name));
        Assert.DoesNotContain(plan.Issues, i => i.Message.Contains("not in the survey"));
    }

    [Fact]
    public async Task A_reference_survives_the_store_and_the_newest_one_for_a_setup_wins()
    {
        var world = HotterThanNominal();
        var first = (await Survey(world, world.BuildPlan())).References[0];
        first.PerformedAt = DateTimeOffset.UtcNow.AddDays(-3);
        world.Bench.AmpGainDb += 1.0;
        var second = (await Survey(world, world.BuildPlan())).References[0];

        var dir = Path.Combine(Path.GetTempPath(), "caffeinated-gainref-" + Guid.NewGuid().ToString("n"));
        try
        {
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "a.gain.json");
            JsonStore.Save(path, second);
            var reloaded = JsonStore.Load<GainReference>(path);
            Assert.Equal(second.Points.Count, reloaded.Points.Count);
            Assert.Equal(second.SetupHash, reloaded.SetupHash);

            var plan = SweepPlanBuilder.Build(world.Template, world.Setups, world.Cals, world.Profiles, null, new[] { first, reloaded }, linearity: world.Linearity);
            Assert.Contains(plan.Issues, i => i.Message.Contains(second.Name));
            var expectedGain = Rf.WToDbm(plan.Points[0].ExpectedForwardW) - plan.Points[0].GeneratorLevelDbm;
            Assert.Equal(world.Bench.AmpGainDb, expectedGain, 2);
        }
        finally { Directory.Delete(dir, true); }
    }
}
