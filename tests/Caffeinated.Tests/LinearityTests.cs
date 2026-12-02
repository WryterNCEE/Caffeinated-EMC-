using System.Globalization;
using Caffeinated.Core;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// Roadmap S-3: for a test below its level setting, the amplifier must be shown to be linear in the range
/// that the test uses (IEC 61000-4-3 6.3.1, Annex D.4). The saturation check covers 5.1 dB below E_L.
/// Levelling on forward power is the D.4.2.4 remedy. If not, a passing Annex D record that covers the band
/// is necessary.
/// </summary>
public class LinearityTests
{
    private static double PowOf(string command) => double.Parse(command[4..], CultureInfo.InvariantCulture);

    /// <summary>3 V/m on the 18 V/m table with the generator level replayed: 15.6 dB below E_L.</summary>
    private static TestWorld FarBelowReplayed()
    {
        var world = new TestWorld();
        world.Template.TargetValue = 3.0;
        world.Template.Levelling = PlaybackLevelling.GeneratorLevel;
        return world;
    }

    private static Task<LinearityResult> Check(TestWorld world, SweepPlan plan) =>
        new LinearityRunner(world.NewGenerator(), world.NewMeter(), new Watchdog(20, maxForwardW: 500), new LinearityOptions
        {
            SetupContexts = new Dictionary<string, SetupContext> { [world.Setup.Id] = SetupContext.Resolve(world.Setup, world.Profiles, null) }
        }).RunAsync(plan);

    [Fact]
    public void Far_below_the_level_setting_and_replayed_needs_a_record_and_levelling_needs_none()
    {
        var world = FarBelowReplayed();
        var plan = world.BuildPlan();
        Assert.False(plan.IsRunnable);
        var error = Assert.Single(plan.Issues, i => i.Severity == IssueSeverity.Error);
        Assert.Contains(SweepPlanBuilder.LinearityGapMarker, error.Message);
        Assert.Contains("there is no linearity record for this setup", error.Message);

        // levelled on forward power (the default): the remedy of D.4.2.4 — no record is necessary
        world.Template.Levelling = PlaybackLevelling.ForwardPower;
        Assert.True(world.BuildPlan().IsRunnable);

        // at exactly E_L / 1.8 the saturation check covers it
        world = FarBelowReplayed();
        world.Template.TargetValue = 10.0;
        Assert.True(world.BuildPlan().IsRunnable);
    }

    [Fact]
    public void A_passing_record_that_covers_the_band_clears_it_one_that_does_not_is_named()
    {
        var world = FarBelowReplayed();
        // the band's output range: 3 V/m carrier ±5.1 dB for 80 % AM held — 3.4 to 36 W
        world.Linearity.Add(world.PassingLinearity(10, 36)); // starts too high
        var short1 = world.BuildPlan();
        Assert.Contains(short1.Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("not all of it"));

        world.Linearity.Add(world.PassingLinearity(3, 40));
        var ok = world.BuildPlan();
        Assert.True(ok.IsRunnable, string.Join("; ", ok.Issues.Select(i => i.Message)));
        Assert.Contains(ok.Issues, i => i.Severity == IssueSeverity.Info && i.Message.Contains("shows the amplifier linear"));

        // a record for a different version of the setup is not evidence for this setup
        world.Linearity.Clear();
        var other = world.PassingLinearity(3, 40);
        other.SetupHash = "someothersetup";
        world.Linearity.Add(other);
        Assert.False(world.BuildPlan().IsRunnable);
    }

    [Fact]
    public async Task The_check_on_a_linear_amplifier_passes_covers_the_band_and_never_passes_the_tests_own_peak()
    {
        var world = FarBelowReplayed();
        var result = await Check(world, world.BuildPlan()); // the check runs although the plan is refused because the record is missing

        Assert.Equal("completed", result.Outcome);
        var record = Assert.Single(result.Records);
        Assert.True(record.Passed, record.Summary);
        Assert.Equal(3, record.Frequencies.Count);                                    // lowest, middle, highest
        Assert.All(record.Frequencies, f => Assert.True(f.Steps.Count >= 10));        // ~10 dB of range in 1 dB steps
        Assert.All(record.Frequencies, f => Assert.InRange(f.MaxDeviationDb, 0, 0.05));
        Assert.Equal(world.Setup.ContentHash(), record.SetupHash);
        Assert.False(world.Bench.RfOn);

        // The highest output of the test is its AM peak: 3 V/m carrier + 5.1 dB = 36 W. No level is more than that + 1 dB.
        var peakW = world.TargetForwardW * 0.09 * 3.24;
        var pows = world.Bench.GetInstrument("gen").CommandLog.Where(c => c.StartsWith("POW ")).Select(PowOf).ToList();
        Assert.All(pows, dbm => Assert.True(Rf.DbmToW(dbm + world.Bench.AmpGainDb) <= peakW * 1.26 + 1e-6, $"{dbm} dBm"));

        world.Linearity.Add(record);
        Assert.True(world.BuildPlan().IsRunnable);
    }

    [Fact]
    public async Task A_saturating_amplifier_fails_the_check_and_the_plan_says_the_record_failed()
    {
        var world = FarBelowReplayed();
        world.Bench.AmpSaturationW = 30; // the peak of the band is 36 W: the amplifier is 1.6 dB short at the top of the ladder
        var result = await Check(world, world.BuildPlan());

        var record = Assert.Single(result.Records);
        Assert.False(record.Passed, record.Summary);
        world.Linearity.Add(record);
        Assert.Contains(world.BuildPlan().Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("FAILED"));
    }

    [Fact]
    public void The_output_range_counts_the_modulation_as_the_standard_does()
    {
        // D.4.2.1: 3 V/m from a 10 V/m level setting spans 1.67 to 18 V/m — carrier held AM counts 5.1 dB each way
        var (min, max) = LinearityRecord.OutputRange(new[] { (10.0, Modulation.Iec61000_4_3()) });
        Assert.Equal(10.0 / 3.24, min, 3);
        Assert.Equal(10.0 * 3.24, max, 3);
        // peak-conserving: the peak is the calibrated level, and the carrier is 5.1 dB below it
        (min, max) = LinearityRecord.OutputRange(new[] { (10.0, Modulation.Iso11452Am()) });
        Assert.Equal(10.0 / 3.24, min, 3);
        Assert.Equal(10.0, max, 3);
        // CW, pulse and FM: the carrier only
        (min, max) = LinearityRecord.OutputRange(new[] { (10.0, Modulation.Cw()), (20.0, Modulation.Pulse(217, 50)) });
        Assert.Equal((10.0, 20.0), (min, max));
    }
}
