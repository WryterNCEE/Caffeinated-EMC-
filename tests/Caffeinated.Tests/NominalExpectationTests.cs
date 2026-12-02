using Caffeinated.Core;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// The live March 2026 cal of EMC32 contains COMPUTED forward power: generator level + 56.0 dB at
/// every point to 1 GHz. The real chain, measured 2026-09-21, has 54.1–59.9 dB across the same
/// band. Thus a +3 dB over-expectation trip fired on a healthy rack in one second (150 MHz: 0.89 W
/// against a 0.74 W trip). These tests use those numbers.
///
/// The rule that they hold (lab decision, same day): margins are TIGHT BY DEFAULT AND ADJUSTABLE ON
/// PURPOSE. Caffeinated EMC tells the operator that an expectation is nominal. It also tells why the
/// cause of a trip against it can be the assumption and not the rack. But it never widens a margin by
/// itself. A person does that, for each template, in a bounded range, and the session records it.
/// </summary>
public class NominalExpectationTests
{
    private static CalTable TableWithGain(Func<double, double> gainDbAt)
    {
        var table = new CalTable { Name = "t" };
        foreach (var mhz in Enumerable.Range(0, 40).Select(i => 80.0 * Math.Pow(1.06, i)))
        {
            var level = -12.0 + Math.Sin(mhz / 37.0) * 3.0;
            table.Points.Add(new CalPoint(mhz * 1e6, level, Rf.DbmToW(level + gainDbAt(mhz)), 0));
        }
        return table;
    }

    [Fact]
    public void One_gain_figure_per_band_is_a_computed_column()
    {
        Assert.True(TableWithGain(mhz => mhz <= 1000 ? 56.0 : 35.5).LooksNominal()); // the March 2026 cal
        Assert.True(TableWithGain(_ => 56.0).LooksNominal());
    }

    [Fact]
    public void A_measured_chain_ripples_and_is_not_mistaken_for_one()
    {
        // the survey of the bench itself: 55.05, 54.14, 59.90, 55.61 … — tenths of a dB everywhere
        Assert.False(TableWithGain(mhz => 55.5 + 1.4 * Math.Sin(mhz / 53.0) + 0.3 * Math.Cos(mhz / 7.0)).LooksNominal());
        Assert.False(new CalTable().LooksNominal()); // too few points for a conclusion
    }

    [Fact]
    public void A_nominal_expectation_does_NOT_move_the_margin_it_only_changes_what_the_trip_says()
    {
        var dog = new Watchdog(maxReflectedW: 25);
        // 150 MHz, 3 V/m: nominal 0.37 W, the real chain delivered 0.89 W (+3.8 dB)
        dog.FeedAgainstExpectation(0.89, 0, 0.37, expectationIsNominal: true);

        Assert.Equal(TripLevel.RfOff, dog.State);                 // the tight default stays, nominal or not
        Assert.Contains("NOMINALLY", dog.TripReason);
        Assert.Contains("Safety margins", dog.TripReason);        // and tells where the deliberate choice is
    }

    [Fact]
    public void A_person_can_loosen_the_trip_for_a_template_and_a_real_over_field_still_trips()
    {
        var margins = new SafetyMargins { OverExpectationTripDb = 5.0 };
        Assert.Empty(margins.Problems());
        Assert.True(margins.IsLoosened);

        var context = new SetupContext(new HardwareSetup(), PathCorrections.None, 25, 150, "test");
        var dog = context.NewWatchdog(margins);
        Assert.Equal(5.0, dog.OverExpectationTripDb);

        dog.FeedAgainstExpectation(0.89, 0, 0.37, expectationIsNominal: true);   // the healthy +3.8 dB
        Assert.Equal(TripLevel.None, dog.State);
        dog.FeedAgainstExpectation(0.37 * Math.Pow(10, 0.7), 0, 0.37, true);     // +7 dB: a hotter amp, or an incorrect path
        Assert.Equal(TripLevel.RfOff, dog.State);

        Assert.Equal(3.0, context.NewWatchdog().OverExpectationTripDb);          // no margins given = the tight default
    }

    [Theory]
    [InlineData(0.5, 1.0)]     // trip below the floor: it would fire on meter noise
    [InlineData(10.5, 1.0)]    // trip above the ceiling: it cannot tell "a bit hot" from "wrong amplifier" now
    [InlineData(3.0, 0.1)]
    [InlineData(3.0, 11.0)]
    [InlineData(double.NaN, 1.0)]
    [InlineData(3.0, 4.0)]     // tolerance wider than the trip: nothing could ever be Degraded
    public void Margins_outside_the_allowed_range_are_a_plan_error_never_clamped(double tripDb, double toleranceDb)
    {
        var world = new TestWorld();
        world.Template.Margins = new SafetyMargins { OverExpectationTripDb = tripDb, ForwardToleranceDb = toleranceDb };

        var plan = world.BuildPlan();

        Assert.False(plan.IsRunnable);
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("safety margins"));
    }

    [Fact]
    public void A_watchdog_cannot_be_built_around_a_margin_outside_the_range()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Watchdog(25, 150, overExpectationTripDb: 12));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Watchdog(25, 150, overExpectationTripDb: double.NaN));
    }

    [Fact]
    public async Task Loosened_margins_are_warned_about_before_RF_and_recorded_in_the_session()
    {
        var world = new TestWorld(ampMaxForwardW: 2000);   // the AM peak of the hotter chain stays below the rating: the margins are the subject
        world.Cal.ForwardPowerIsNominal = true;
        world.Bench.AmpGainDb += 3.9;                     // the real chain is 3.9 dB hotter than the nominal figure
        world.Template.Margins = new SafetyMargins { OverExpectationTripDb = 5.0, ForwardToleranceDb = 4.5 };

        var plan = world.BuildPlan();
        Assert.True(plan.IsRunnable);
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("LOOSENED safety margins"));
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("NOMINAL forward power"));

        var context = SetupContext.Resolve(world.Setup, world.Profiles, null);
        var session = await new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup,
                context.NewWatchdog(world.Template.Margins),
                new PlaybackOptions { ForwardToleranceDb = world.Template.Margins.ForwardToleranceDb })
            .RunAsync(plan, new TestSession { Operator = "test" });

        Assert.Equal("completed", session.Outcome);
        Assert.All(session.Points, p => Assert.Equal(PointVerdict.Pass, p.Verdict));
        var recorded = Assert.Single(session.Events, e => e.Type == "run.margins.loosened");
        Assert.Contains("+5.0 dB", recorded.Detail);
        Assert.Contains("±4.5 dB", recorded.Detail);
    }

    [Fact]
    public async Task With_the_tight_defaults_the_same_run_halts_and_the_session_says_the_margins_were_tight()
    {
        var world = new TestWorld(ampMaxForwardW: 2000);   // the AM peak of the hotter chain stays below the rating: the margins are the subject
        world.Cal.ForwardPowerIsNominal = true;
        world.Bench.AmpGainDb += 3.9;

        var context = SetupContext.Resolve(world.Setup, world.Profiles, null);
        var session = await new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, context.NewWatchdog())
            .RunAsync(world.BuildPlan(), new TestSession { Operator = "test" });

        Assert.Equal("halted-by-watchdog", session.Outcome);
        Assert.Contains(session.Events, e => e.Type == "run.margins" && e.Detail.Contains("+3.0 dB"));
        Assert.DoesNotContain(session.Events, e => e.Type == "run.margins.loosened");
        Assert.Contains(session.Events, e => e.Type == "watchdog.RfOff" && e.Detail.Contains("NOMINALLY"));
    }

    [Fact]
    public async Task Against_a_nominal_expectation_degraded_verdicts_are_explained_once_not_hidden()
    {
        var world = new TestWorld(ampMaxForwardW: 2000);   // the AM peak of the hotter chain stays below the rating: the margins are the subject
        world.Cal.ForwardPowerIsNominal = true;
        world.Bench.AmpGainDb += 2.0;                     // inside the +3 dB trip, outside the ±1 dB tolerance

        var session = await new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20, 2000))
            .RunAsync(world.BuildPlan(), new TestSession { Operator = "test" });

        Assert.Equal("completed", session.Outcome);
        Assert.All(session.Points, p => Assert.Equal(PointVerdict.Degraded, p.Verdict)); // honest, not hidden
        Assert.Single(session.Events, e => e.Type == "level.nominal");                   // and explained, once
    }

    [Fact]
    public void A_template_saved_before_margins_existed_loads_with_the_tight_defaults()
    {
        const string legacy = """{ "Schema": 1, "Name": "old", "TargetValue": 10, "Segments": [], "Positions": ["Face 1 / V"] }""";

        var template = Caffeinated.Data.JsonStore.Deserialize<TestTemplate>(legacy);

        Assert.Equal(SafetyMargins.DefaultOverExpectationTripDb, template.Margins.OverExpectationTripDb);
        Assert.Equal(SafetyMargins.DefaultForwardToleranceDb, template.Margins.ForwardToleranceDb);
        Assert.False(template.Margins.IsLoosened);
    }

    [Theory]
    [InlineData(double.NaN, 0.0)]
    [InlineData(-63_600_000.0, 0.0)]            // a dBm noise floor read as watts, through a 60 dB coupler
    [InlineData(10.0, double.NaN)]
    [InlineData(double.PositiveInfinity, 0.0)]
    public void A_reading_that_is_not_a_power_trips_instead_of_blinding_the_watchdog(double forwardW, double reflectedW)
    {
        var dog = new Watchdog(maxReflectedW: 25, maxForwardW: 150);

        dog.Feed(forwardW, reflectedW);

        Assert.Equal(TripLevel.RfOff, dog.State);
        Assert.Contains("not a power", dog.TripReason);
    }

    [Fact]
    public void A_zeroed_sensor_reading_a_hair_below_zero_is_a_noise_floor_not_a_fault()
    {
        var dog = new Watchdog(maxReflectedW: 25, maxForwardW: 150);
        dog.Feed(-2.1e-5, -1e-6); // −21 pW at the sensor, through 60 dB
        Assert.Equal(TripLevel.None, dog.State);
    }
}
