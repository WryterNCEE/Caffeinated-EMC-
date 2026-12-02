using Caffeinated.App;
using Caffeinated.Core;

namespace Caffeinated.App.Tests;

/// <summary>The Channels of the Positioner tab: the travel of a mast is typed and kept on this PC, and the default applies until then.</summary>
public sealed class PositionerChannelTravelTests
{
    private static PositionerChannelRow Row(EmiPositionerChannel c) => new(c, () => { }, _ => { });

    [Fact]
    public void A_mast_without_a_travel_is_1_to_4_m_and_says_so()
    {
        var row = Row(new EmiPositionerChannel { Name = "3 m" });
        Assert.Equal(MastTravel.Default, row.Travel);
        Assert.Equal("", row.TravelProblem);
        Assert.Equal("1–4 m until set", row.TravelText);
        var saved = row.ToSetting();
        Assert.Null(saved.TravelMinM);
        Assert.Null(saved.TravelMaxM);
    }

    [Fact]
    public void A_typed_travel_is_the_masts_and_round_trips_through_the_setting()
    {
        var row = Row(new EmiPositionerChannel { Name = "10 m" });
        row.TravelMin = "1";
        row.TravelMax = "5.6";
        Assert.Equal(new MastTravel(1, 5.6), row.Travel);
        Assert.Equal("travel 1–5.6 m", row.TravelText);
        var saved = row.ToSetting();
        Assert.Equal((1.0, 5.6), (saved.TravelMinM, saved.TravelMaxM));
        var again = Row(saved);
        Assert.Equal(("1", "5.6"), (again.TravelMin, again.TravelMax));
        Assert.Equal(new MastTravel(1, 5.6), again.Travel);
    }

    [Fact]
    public void A_pair_that_is_no_travel_is_said_and_the_default_is_used_meanwhile()
    {
        var row = Row(new EmiPositionerChannel { Name = "10 m" });
        row.TravelMin = "1";
        Assert.Contains("type both numbers", row.TravelProblem);
        Assert.Equal(MastTravel.Default, row.Travel);
        Assert.Equal("not a travel: 1–4 m used", row.TravelText);
        row.TravelMax = "560"; // cm typed as m
        Assert.Contains("at or below 20 m", row.TravelProblem);
        Assert.Equal(MastTravel.Default, row.Travel);
        Assert.Null(row.ToSetting().TravelMaxM); // not saved as typed
        row.TravelMax = "0.5";
        Assert.Contains("below its maximum", row.TravelProblem);
    }

    [Fact]
    public void A_turntable_has_no_travel()
    {
        var row = Row(new EmiPositionerChannel { Name = "Turntable", IsTurntable = true, TravelMinM = 1, TravelMaxM = 5 });
        Assert.Null(row.ToSetting().TravelMinM);
    }
}
