using Caffeinated.Core;

namespace Caffeinated.Tests;

/// <summary>
/// The three-column limit entry (dBm | dBW | W: edit one column and the other columns follow).
/// These tests protect this: an amplifier limit is a safety number. Thus an edit must never drift
/// silently, a rejected edit must never apply in part, and blank must never become zero.
/// </summary>
public class PowerEntryTests
{
    [Fact]
    public void Typing_watts_fills_in_both_dB_columns()
    {
        var entry = new LinkedPowerEntry();

        Assert.True(entry.TrySet(PowerUnit.Watt, "150"));

        Assert.Equal("150", entry.WattText);
        Assert.Equal("51.76", entry.DbmText);
        Assert.Equal("21.76", entry.DbwText);
        Assert.Equal(150.0, entry.Watts!.Value, 9);
    }

    [Fact]
    public void Typing_dBm_or_dBW_fills_in_the_other_two()
    {
        var entry = new LinkedPowerEntry();

        Assert.True(entry.TrySet(PowerUnit.Dbm, "0"));      // the rated input of an AR amplifier
        Assert.Equal("0.001", entry.WattText);
        Assert.Equal("-30.00", entry.DbwText);

        Assert.True(entry.TrySet(PowerUnit.Dbw, "20"));
        Assert.Equal("100", entry.WattText);
        Assert.Equal("50.00", entry.DbmText);
        Assert.Equal(PowerUnit.Dbw, entry.EnteredAs);
    }

    [Fact]
    public void The_field_that_was_typed_in_keeps_its_text_verbatim()
    {
        var entry = new LinkedPowerEntry();

        entry.TrySet(PowerUnit.Dbm, "51.8");

        Assert.Equal("51.8", entry.DbmText);        // not "51.80", and never calculated again from watts
        Assert.Equal("151.4", entry.WattText);      // four significant figures
        Assert.Equal(151.356, entry.Watts!.Value, 3); // the stored value has full precision
    }

    [Fact]
    public void A_rejected_edit_changes_nothing_at_all()
    {
        var entry = LinkedPowerEntry.FromWatts(150);

        Assert.False(entry.TrySet(PowerUnit.Watt, "15o"));
        Assert.NotNull(entry.Error);
        Assert.Equal(150.0, entry.Watts!.Value, 9);
        Assert.Equal("150", entry.WattText);
        Assert.Equal("51.76", entry.DbmText);

        Assert.False(entry.TrySet(PowerUnit.Watt, "0"));    // zero watts is not a limit
        Assert.False(entry.TrySet(PowerUnit.Watt, "-5"));
        Assert.Equal(150.0, entry.Watts!.Value, 9);

        Assert.True(entry.TrySet(PowerUnit.Dbm, "-10"));    // negative dB is a real value
        Assert.Null(entry.Error);
        Assert.Equal("0.0001", entry.WattText);
    }

    [Fact]
    public void Blank_means_no_limit_entered_and_is_never_zero()
    {
        var entry = LinkedPowerEntry.FromWatts(150);

        Assert.True(entry.TrySet(PowerUnit.Dbm, "  "));

        Assert.Null(entry.Watts);
        Assert.Equal("", entry.WattText);
        Assert.Equal("", entry.DbwText);
        Assert.Null(LinkedPowerEntry.FromWatts(null).Watts);
        Assert.Null(LinkedPowerEntry.FromWatts(0).Watts);   // a stored zero is also not a limit
    }

    [Fact]
    public void A_unit_typed_out_of_habit_is_accepted_only_in_its_own_column()
    {
        var entry = new LinkedPowerEntry();

        Assert.True(entry.TrySet(PowerUnit.Dbm, "51.8 dBm"));
        Assert.Equal("51.8", entry.DbmText);
        Assert.True(entry.TrySet(PowerUnit.Watt, "150W"));
        Assert.Equal("150", entry.WattText);

        Assert.False(entry.TrySet(PowerUnit.Dbm, "150 W"));     // watts in the dBm column: refuse, do not guess
        Assert.False(entry.TrySet(PowerUnit.Watt, "21.8 dBW"));
        Assert.Equal(150.0, entry.Watts!.Value, 9);
    }

    [Fact]
    public void A_stored_limit_reloads_into_all_three_columns_without_drift()
    {
        var typed = new LinkedPowerEntry();
        typed.TrySet(PowerUnit.Dbm, "51.8");

        var reloaded = LinkedPowerEntry.FromWatts(typed.Watts);  // the value that the device file holds
        Assert.Equal("51.80", reloaded.DbmText);
        Assert.Equal("21.80", reloaded.DbwText);

        // If the operator opens the editor and saves again with no change, the limit must not move.
        var again = LinkedPowerEntry.FromWatts(reloaded.Watts);
        Assert.Equal(typed.Watts!.Value, again.Watts!.Value, 12);
    }

    [Fact]
    public void A_drive_ceiling_stored_in_dBm_gets_the_same_three_columns()
    {
        var entry = LinkedPowerEntry.FromDbm(-22.5);

        Assert.Equal("-22.50", entry.DbmText);
        Assert.Equal("-52.50", entry.DbwText);
        Assert.Equal("0.000005623", entry.WattText);
        Assert.Equal(-22.5, entry.Dbm!.Value, 9);
    }

    [Theory]
    [InlineData(150.0, "51.76 dBm (150 W)")]
    [InlineData(0.001, "0.00 dBm (0.001 W)")]
    [InlineData(170.0, "52.30 dBm (170 W)")]
    public void Messages_quote_a_power_in_dB_with_the_watt_figure_beside_it(double watts, string expected) =>
        Assert.Equal(expected, LinkedPowerEntry.Both(watts));

    [Fact]
    public void A_watchdog_trip_reads_in_both_units()
    {
        var dog = new Caffeinated.Engine.Watchdog(maxReflectedW: 25, maxForwardW: 150);
        dog.Feed(170, 0);
        Assert.Contains("52.30 dBm (170 W)", dog.TripReason);
        Assert.Contains("51.76 dBm (150 W)", dog.TripReason);
    }

    [Theory]
    [InlineData(150.0, "150")]
    [InlineData(151.356, "151.4")]
    [InlineData(31.62, "31.62")]
    [InlineData(0.25, "0.25")]
    [InlineData(2000.0, "2000")]
    [InlineData(0.001, "0.001")]
    public void Watts_show_four_significant_figures_without_exponents(double watts, string expected) =>
        Assert.Equal(expected, LinkedPowerEntry.FormatWatts(watts));

    // "150" that is meant as watts but typed in the dBm box would be a 10^12 W limit — a limit that limits nothing
    [Fact]
    public void Watts_typed_in_a_log_box_are_refused_and_nothing_changes()
    {
        var entry = LinkedPowerEntry.FromWatts(150);
        Assert.False(entry.TrySet(PowerUnit.Dbm, "150"));
        Assert.Contains("W box", entry.Error);
        Assert.Equal(150, entry.Watts!.Value, 9);                 // the limit is still 150 W
        Assert.False(entry.TrySet(PowerUnit.Dbw, "150"));
        Assert.Equal(150, entry.Watts!.Value, 9);

        Assert.True(entry.TrySet(PowerUnit.Dbm, "90"));             // 1 MW is still a number that a person can mean
        Assert.True(entry.TrySet(PowerUnit.Dbm, "0"));              // 1 mW: a real drive ceiling
        Assert.Equal(0.001, entry.Watts!.Value, 9);
    }
}
