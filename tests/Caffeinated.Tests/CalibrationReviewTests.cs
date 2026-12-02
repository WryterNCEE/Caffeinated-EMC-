using Caffeinated.Core;

namespace Caffeinated.Tests;

/// <summary>
/// The uniform-field combination, from the 2026-10-05 review. The combiner never combines an area
/// above any field that its positions made. A hole in the first position is a hole the same as any
/// other hole. The recorded level setting is the lowest level at which the positions were set. The
/// area is as old as its oldest position.
/// </summary>
public class CalibrationReviewTests
{
    private static readonly double[] Grid = { 80e6, 100e6, 150e6, 200e6 };

    /// <summary>A grid position levelled to <paramref name="level"/> V/m at every frequency.</summary>
    private static CalTable Position(string name, double level, double forwardW, double[]? freqs = null, DateTimeOffset? at = null) => new()
    {
        Name = name, SetupHash = "h1", CalLevel = level, ProbeSerial = "000003",
        PerformedAt = at ?? DateTimeOffset.UtcNow.AddDays(-1),
        Points = (freqs ?? Grid).Select(f => new CalPoint(f, Rf.WToDbm(forwardW) - 56.0, forwardW, 5.0, AchievedLevel: level)).ToList()
    };

    private static List<CalTable> SixteenAt(double level) =>
        Enumerable.Range(0, 16).Select(i => Position($"P{i + 1:00}", level, 10 + i)).ToList();

    [Fact]
    public void An_area_is_not_combined_above_any_field_its_positions_made()
    {
        var positions = SixteenAt(18);

        // 28 typed for a pulse test: +3.8 dB on every drive and 2.4 × every power, and none of that was measured
        var ex = Assert.Throws<ArgumentException>(() => UniformFieldCombiner.Combine(positions, 28, "uf"));
        Assert.Contains("above the highest field any position made (18)", ex.Message);
        // "10,0" read incorrectly as 100
        Assert.Throws<ArgumentException>(() => UniformFieldCombiner.Combine(positions, 100, "uf"));

        // at the set level, and below it (the substitution method scales down): permitted
        Assert.Equal(18, UniformFieldCombiner.Combine(positions, 18, "uf").Table.CalLevel);
        var lower = UniformFieldCombiner.Combine(positions, 10, "uf").Table;
        Assert.Equal(10, lower.CalLevel);
        Assert.Equal(18, lower.LevelSettingField);                 // and the table still says where it was set
    }

    [Fact]
    public void Constant_power_positions_combine_between_the_fields_they_made()
    {
        // one power, four fields (8 to 20 V/m): a combination at 10 is the method, not an extrapolation of the area
        var positions = new[] { 10.0, 12.5, 8.0, 20.0 }.Select((field, i) => Position($"P{i + 1:00}", field, 1.0)).ToList();
        var rule = new UniformityRule { WindowDb = 6, MinimumFraction = 0.75 };

        var result = UniformFieldCombiner.Combine(positions, 10, "uf", rule);

        Assert.True(result.Rows[0].IsUniform);
        Assert.Equal(1.5625, result.Rows[0].ForwardW, 6);          // the weakest kept point (8 V/m) brought to 10
        Assert.Throws<ArgumentException>(() => UniformFieldCombiner.Combine(positions, 25, "uf", rule));   // above all four
    }

    [Fact]
    public void The_level_setting_recorded_is_the_lowest_the_positions_were_set_at()
    {
        var positions = SixteenAt(18);
        positions[5] = Position("P06", 16, 12);                    // one position done again at a lower level

        var table = UniformFieldCombiner.Combine(positions, 10, "uf").Table;

        // not "unknown, so the combine level": the amplifier was shown to be linear to 16 V/m at that position, and not above that
        Assert.Equal(16, table.LevelSettingField);
    }

    [Fact]
    public void Positions_that_record_no_level_setting_leave_the_tables_as_it_always_was()
    {
        // EMC32 position files: a field for each row, and no level that the position was "set at"
        var positions = new[] { 10.0, 12.5, 8.0, 20.0 }.Select((field, i) =>
        {
            var p = Position($"P{i + 1:00}", field, 1.0);
            p.CalLevel = null;
            return p;
        }).ToList();
        var rule = new UniformityRule { WindowDb = 6, MinimumFraction = 0.75 };

        var table = UniformFieldCombiner.Combine(positions, 10, "uf", rule).Table;

        // not "the lowest field any row made": that changed a 10 V/m area into an area set at 8, and refused tests that it ran before
        Assert.Null(table.LevelSettingLevel);
        Assert.Equal(10, table.LevelSettingField);
    }

    [Fact]
    public void A_frequency_missing_at_the_first_position_is_refused_like_any_other_hole()
    {
        var positions = SixteenAt(18);
        positions[0] = Position("P01", 18, 10, Grid.Where(f => f != 150e6).ToArray());   // P01 did not converge at 150 MHz

        var ex = Assert.Throws<ArgumentException>(() => UniformFieldCombiner.Combine(positions, 18, "uf"));
        Assert.Contains("position 'P01' has no point at 150 MHz", ex.Message);

        positions = SixteenAt(18);
        positions[7] = Position("P08", 18, 17, Grid.Where(f => f != 100e6).ToArray());
        Assert.Contains("position 'P08' has no point at 100 MHz",
            Assert.Throws<ArgumentException>(() => UniformFieldCombiner.Combine(positions, 18, "uf")).Message);
    }

    [Fact]
    public void An_area_is_as_old_as_its_oldest_position()
    {
        var lastYear = DateTimeOffset.UtcNow.AddDays(-360);
        var positions = Enumerable.Range(0, 16).Select(i => Position($"P{i + 1:00}", 18, 10 + i, at: lastYear)).ToList();
        positions[6] = Position("P07", 18, 16, at: DateTimeOffset.UtcNow);   // one position done again today

        var table = UniformFieldCombiner.Combine(positions, 18, "uf").Table;

        // one position done again does not renew the other fifteen: the validity period starts from the oldest
        Assert.Equal(lastYear, table.PerformedAt);
        Assert.True(table.AgeDays >= 359);
    }
}
