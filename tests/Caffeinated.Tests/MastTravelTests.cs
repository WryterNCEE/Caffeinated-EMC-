using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Sunol;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// The travel of the mast is a property of the equipment (the lab's masts travel 1–5.6 m; 4 m was a property of the
/// test). The station gives the travel, the program keeps every move in it, and a template only narrows it. Until a
/// station gives its travel, the travel is 1–4 m as before.
/// </summary>
public sealed class MastTravelTests
{
    private const string TowerUri = "virtual://sc99v-tower";

    /// <summary>A twin with a mast that travels <paramref name="travel"/>: its soft limits are those of the mast, as the lab sets them at the controller.</summary>
    private static VirtualBench Bench(MastTravel travel)
    {
        var bench = new VirtualBench();
        var tower = bench.Sc99v.Tower;
        (tower.LowerLimit, tower.UpperLimit, tower.HardLower, tower.HardUpper) = (travel.MinM * 100, travel.MaxM * 100, travel.MinM * 100 - 5, travel.MaxM * 100 + 5);
        (tower.VerticalLower, tower.VerticalUpper) = (travel.MinM * 100, travel.MaxM * 100);
        tower.TimeScale = 50;
        return bench;
    }

    private static Sc99vMover Mover(VirtualBench bench, PositionerRange range) =>
        new(Sc99vPositioner.ProfileFor(Sc99vAxis.Tower, TowerUri), TransportFactory.Create(TowerUri, bench), Sc99vAxis.Tower, range,
            PositionerTiming.For(Sc99vAxis.Tower) with { Poll = TimeSpan.FromMilliseconds(5), AntennaTurn = TimeSpan.Zero });

    [Fact]
    public void A_travel_is_a_range_from_zero_up_with_a_ceiling_and_the_default_is_the_standards_1_to_4_m()
    {
        Assert.Equal((1.0, 4.0), (MastTravel.Default.MinM, MastTravel.Default.MaxM));
        Assert.Null(new MastTravel(1, 5.6).Problem());
        Assert.Null(new MastTravel(0, 2).Problem());
        Assert.Contains("minimum at or above 0", new MastTravel(-1, 4).Problem());
        Assert.Contains("below its maximum", new MastTravel(4, 4).Problem());
        Assert.NotNull(new MastTravel(1, 56).Problem()); // 56 is cm typed as m: refused, never sent
        Assert.NotNull(new MastTravel(double.NaN, 4).Problem());
        Assert.Equal("1–5.6 m", new MastTravel(1, 5.6).Text);
        Assert.True(new MastTravel(1, 5.6).Contains(1, 5.6));
        Assert.False(new MastTravel(1, 4).Contains(1, 5.6));
    }

    [Fact]
    public void A_template_may_ask_for_the_whole_5_6_m_and_the_mast_goes_there_when_its_travel_allows()
    {
        var limits = new EmissionsPositionerLimits { MastMinM = 1, MastMaxM = 5.6 };
        Assert.Empty(limits.Problems()); // this is not "not inside 1–4 m" now: the travel of the station is the bound
        var travel = new MastTravel(1, 5.6);
        var range = PositionerRange.For(Sc99vAxis.Tower, limits, travel);
        Assert.Equal((100.0, 560.0), (range.Min, range.Max));
        Assert.Same(travel, range.Travel);

        var bench = Bench(travel);
        using var m = Mover(bench, range);
        m.Connect();
        var move = m.MoveTo(550);
        Assert.InRange(move.Reached, 549, 551);
        Assert.InRange(bench.Sc99v.Tower.Position, 549, 551);
    }

    [Fact]
    public void A_template_asking_for_more_than_the_mast_travels_is_refused_before_anything_moves()
    {
        var limits = new EmissionsPositionerLimits { MastMinM = 1, MastMaxM = 5.6 };
        // the station never gave its travel: 1–4 m, as before this change
        var ex = Assert.Throws<SafetyException>(() => PositionerRange.For(Sc99vAxis.Tower, limits));
        Assert.Contains("outside this mast's travel, 1–4 m", ex.Message);
        Assert.Contains("Positioner tab", ex.Message);
        // the station gives 1–4.5 m: still not sufficient for this template
        ex = Assert.Throws<SafetyException>(() => PositionerRange.For(Sc99vAxis.Tower, limits, new MastTravel(1, 4.5)));
        Assert.Contains("1–4.5 m", ex.Message);
        // A mover that gets a range outside its travel also refuses. (This is the check of the mover itself,
        // whatever built the range.)
        var raw = new PositionerRange(100, 560, 2) { Travel = new MastTravel(1, 4) };
        var bench = Bench(new MastTravel(1, 5.6));
        var ex2 = Assert.Throws<SafetyException>(() => Mover(bench, raw));
        Assert.Contains("moves only within its travel, 1–4 m", ex2.Message);
        // and a travel that is not a travel is refused by name
        Assert.Contains("mast travel", Assert.Throws<SafetyException>(() => PositionerRange.For(Sc99vAxis.Tower, null, new MastTravel(5, 1))).Message);
    }

    [Fact]
    public void A_template_without_a_range_keeps_the_standards_1_to_4_m_on_a_mast_that_travels_further()
    {
        // The travel is the bound, not the range: a template that gives no range scans 1–4 m as the standards do.
        var range = PositionerRange.For(Sc99vAxis.Tower, null, new MastTravel(1, 5.6));
        Assert.Equal((100.0, 400.0), (range.Min, range.Max));
        var bench = Bench(new MastTravel(1, 5.6));
        using var m = Mover(bench, range);
        m.Connect();
        var ex = Assert.Throws<SafetyException>(() => m.MoveTo(500));
        Assert.Contains("outside the permitted range of 100–400 cm", ex.Message);
        Assert.Contains("nothing was sent", ex.Message);
    }

    [Fact]
    public void The_runs_positioner_takes_the_stations_travel_and_a_prescan_at_5_m_is_made()
    {
        var template = new EmissionsTemplate
        {
            PrescanHeightsM = { 1, 5 },
            Positioner = new EmissionsPositionerLimits { MastMinM = 1, MastMaxM = 5.6 },
        };
        var bench = Bench(new MastTravel(1, 5.6));
        var timing = PositionerTiming.For(Sc99vAxis.Tower) with { Poll = TimeSpan.FromMilliseconds(5), AntennaTurn = TimeSpan.Zero };
        using var p = Sc99vRunPositioner.Open(template, (TowerUri, "10 m"), null, bench, timing, mastTravel: new MastTravel(1, 5.6));
        Assert.Empty(p.Check(template.PrescanHeightsM, Array.Empty<double>(), new[] { "H" }));
        Assert.InRange(p.MoveMast(5, CancellationToken.None), 4.99, 5.01);

        // The same template on a station that never gave its travel: refused when the positioner of the run
        // opens, and nothing moved.
        var ex = Assert.Throws<SafetyException>(() => Sc99vRunPositioner.Open(template, (TowerUri, "10 m"), null, bench, timing));
        Assert.Contains("outside this mast's travel, 1–4 m", ex.Message);
    }
}
