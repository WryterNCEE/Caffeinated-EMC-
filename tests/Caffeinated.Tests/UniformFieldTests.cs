using Caffeinated.Core;

namespace Caffeinated.Tests;

/// <summary>
/// The IEC 61000-4-3 uniform-field combination, as the EMC32 of the lab applies it (the rule was recovered
/// from the March 2026 chamber calibration: 20 point files, 16 in the grid, 734 of 736 rows
/// reproduced exactly). These tests protect the facts that follow. The chosen power is the maximum that the
/// 6 dB window permits with 75 % of positions inside. The combined drive is the drive of the chosen position,
/// scaled to the target by the field-to-power law. A non-uniform frequency is flagged and never hidden.
/// Positions from different setups or grids are refused.
/// </summary>
public class UniformFieldTests
{
    /// <summary>A grid position: at every frequency the forward power that made the cal level there.</summary>
    private static CalTable Position(string name, double calLevel, double[] freqsHz, Func<int, double> forwardW, string hash = "h1") => new()
    {
        Name = name, SetupHash = hash, CalLevel = calLevel, ProbeSerial = "935",
        Points = freqsHz.Select((f, i) => new CalPoint(f, Rf.WToDbm(forwardW(i)) - 56.0, forwardW(i), 5.0)).ToList()
    };

    private static readonly double[] Grid = { 80e6, 100e6, 150e6, 200e6 };

    [Fact]
    public void The_weakest_kept_position_is_brought_to_target_with_the_most_power_the_window_allows()
    {
        // 16 positions for which 10, 11, …, 25 W are necessary: the strongest 12 span 10–21 W (3.2 dB). If the
        // 16th (25 W) is brought to target, the strongest is at +4.0 dB. All 16 are inside, thus k = 16
        var positions = Enumerable.Range(0, 16).Select(i => Position($"P{i + 1:00}", 10, Grid, _ => 10 + i)).ToList();

        var result = UniformFieldCombiner.Combine(positions, 10, "uf");

        Assert.Equal(12, result.MinimumKept);
        Assert.All(result.Rows, r => { Assert.True(r.IsUniform); Assert.Equal("P16", r.ChosenPosition); Assert.Equal(25, r.ForwardW, 9); Assert.Equal(16, r.KeptCount); });
        Assert.Equal(4, result.Rows.Count);
        Assert.Equal(4, result.UniformCount);
        Assert.Equal(10, result.Table.CalLevel);
        Assert.Equal(25, result.Table.Points[0].ForwardPowerW, 9);
    }

    [Fact]
    public void A_weak_corner_is_left_below_target_rather_than_pushing_the_rest_over_six_dB()
    {
        // 15 positions at 10 W and one corner for which 60 W is necessary. If the corner is brought to target,
        // the others are at +7.8 dB, and only 1 is inside. k = 15 keeps all fifteen at 0 dB. The corner
        // is 7.8 dB below the target and is not kept
        var positions = Enumerable.Range(0, 16).Select(i => Position($"P{i + 1:00}", 10, Grid, _ => i == 15 ? 60 : 10)).ToList();

        var row = UniformFieldCombiner.Combine(positions, 10, "uf").Rows[0];

        Assert.True(row.IsUniform);
        Assert.Equal(10, row.ForwardW, 9);
        Assert.Equal(15, row.KeptCount);
        var corner = row.Positions.Single(p => p.Position == "P16");
        Assert.False(corner.Kept);
        Assert.Equal(-7.78, corner.FieldDbReTarget, 2);
    }

    [Fact]
    public void Ties_at_the_window_edge_go_to_the_larger_set_and_the_window_is_six_point_zero_dB()
    {
        // twelve at 10 W, four at 39.8 W (= +6.00 dB apart exactly): k = 16 keeps all 16
        var positions = Enumerable.Range(0, 16).Select(i => Position($"P{i + 1:00}", 10, Grid, _ => i < 12 ? 10 : 10 * Math.Pow(10, 0.6))).ToList();
        var row = UniformFieldCombiner.Combine(positions, 10, "uf").Rows[0];
        Assert.Equal(16, row.KeptCount);
        Assert.Equal(6.0, row.KeptSpreadDb, 6);

        // a very small amount more than 6 dB: if the weak four are brought to target, twelve go to +6.1 dB. Thus
        // those twelve are OUT and only 4 are inside. As an alternative k = 12, with all twelve at 0 dB
        var over = Enumerable.Range(0, 16).Select(i => Position($"P{i + 1:00}", 10, Grid, _ => i < 12 ? 10 : 10 * Math.Pow(10, 0.61))).ToList();
        var r2 = UniformFieldCombiner.Combine(over, 10, "uf").Rows[0];
        Assert.Equal(12, r2.KeptCount);
        Assert.Equal(10, r2.ForwardW, 9);
    }

    [Fact]
    public void A_frequency_where_no_twelve_fit_is_flagged_and_takes_the_weakest_position_as_EMC32_does()
    {
        // the powers spread across 20 dB: no set of 12 is in a range of 6 dB
        var positions = Enumerable.Range(0, 16).Select(i => Position($"P{i + 1:00}", 10, Grid, _ => Math.Pow(10, i / 15.0 * 2.0))).ToList();

        var result = UniformFieldCombiner.Combine(positions, 10, "uf");

        Assert.All(result.Rows, r => Assert.False(r.IsUniform));
        Assert.Equal("P16", result.Rows[0].ChosenPosition);
        Assert.Equal(0, result.UniformCount);
        Assert.Contains("NOT uniform at 4", result.Summary);
        Assert.Equal(4, result.Table.Points.Count);   // the table is still complete: playback can use it, the report says where it is weak
    }

    [Fact]
    public void Positions_calibrated_at_eighteen_volts_combine_to_ten_by_the_field_to_power_law()
    {
        // the March files: each position at 18 V/m, the table at 10 V/m — power × (10/18)², level −5.1 dB
        var positions = Enumerable.Range(0, 16).Select(i => Position($"P{i + 1:00}", 18, Grid, _ => 32.4)).ToList();

        var result = UniformFieldCombiner.Combine(positions, 10, "uf");

        Assert.Equal(10, result.TargetLevel);
        Assert.Equal(32.4 * (10.0 / 18) * (10.0 / 18), result.Rows[0].ForwardW, 6);
        Assert.Equal(positions[0].Points[0].GeneratorLevelDbm + 20 * Math.Log10(10.0 / 18), result.Rows[0].GeneratorLevelDbm, 6);
        Assert.Equal(5.0 - 20 * Math.Log10(10.0 / 18), result.Table.Points[0].HeadroomDb, 6); // playback at a lower level gives more headroom
    }

    [Fact]
    public void A_position_that_recorded_what_its_power_made_is_scaled_from_that_not_from_the_target()
    {
        // The constant-power method of EMC32: 32.4 W made 18 V/m at one position and 10 V/m at a different position.
        // For the second, (18/10)² = 3.24× the power is necessary for the same field. The CalLevel of the table
        // does not change this
        var strong = Position("P01", 18, Grid, _ => 32.4);
        var weak = Position("P02", 18, Grid, _ => 32.4);
        weak.Points = weak.Points.Select(p => p with { AchievedLevel = 10.0 }).ToList();
        var others = Enumerable.Range(2, 14).Select(i => Position($"P{i + 1:00}", 18, Grid, _ => 32.4)).ToList();

        var row = UniformFieldCombiner.Combine(new[] { strong, weak }.Concat(others).ToList(), 18, "uf").Rows[0];

        Assert.Equal(32.4, row.Positions.Single(p => p.Position == "P01").ForwardW, 6);
        Assert.Equal(32.4 * 3.24, row.Positions.Single(p => p.Position == "P02").ForwardW, 6);
        Assert.Equal("P02", row.ChosenPosition);           // brought to target: the others are at +5.1 dB, inside the window
        Assert.Equal(16, row.KeptCount);
    }

    [Fact]
    public void Positions_from_another_setup_or_another_grid_are_refused()
    {
        var a = Enumerable.Range(0, 15).Select(i => Position($"P{i + 1:00}", 10, Grid, _ => 10)).ToList();
        a.Add(Position("P16", 10, Grid, _ => 10, hash: "other"));
        Assert.Throws<ArgumentException>(() => UniformFieldCombiner.Combine(a, 10, "uf"));

        var b = Enumerable.Range(0, 15).Select(i => Position($"P{i + 1:00}", 10, Grid, _ => 10)).ToList();
        b.Add(Position("P16", 10, new[] { 80e6, 100e6, 150e6 }, _ => 10));   // one frequency short
        Assert.Throws<ArgumentException>(() => UniformFieldCombiner.Combine(b, 10, "uf"));

        var c = Enumerable.Range(0, 16).Select(i => Position($"P{i + 1:00}", 10, Grid, _ => 10)).ToList();
        c[3].CalLevel = null;
        Assert.Throws<ArgumentException>(() => UniformFieldCombiner.Combine(c, 10, "uf"));
    }

    [Fact]
    public void Position_tables_are_named_under_the_area_and_found_again()
    {
        Assert.Equal("3m chamber 2026 · P07", UniformFieldNaming.PositionTableName("3m chamber 2026", 7));
        Assert.Equal(7, UniformFieldNaming.PositionIndex("3m chamber 2026 · P07", "3m chamber 2026"));
        Assert.Null(UniformFieldNaming.PositionIndex("3m chamber 2026", "3m chamber 2026"));
        Assert.Null(UniformFieldNaming.PositionIndex("3m chamber 2026 · P07", "other area"));
        Assert.Null(UniformFieldNaming.PositionIndex("3m chamber 2026 · Px", "3m chamber 2026"));
    }

    [Fact]
    public void The_report_is_written_beside_the_table_as_csv_and_json()
    {
        var positions = Enumerable.Range(0, 16).Select(i => Position($"P{i + 1:00}", 10, Grid, f => i == 15 && f == 0 ? 60 : 10 + i * 0.1)).ToList();
        var result = UniformFieldCombiner.Combine(positions, 10, "area");
        var dir = Path.Combine(Path.GetTempPath(), "caffeinated-uf-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(dir);
        try
        {
            var (csv, json) = Caffeinated.Data.UniformFieldExport.Write(result, dir, "area");
            var lines = File.ReadAllLines(csv);
            Assert.Equal(1 + result.Rows.Count, lines.Length);
            Assert.StartsWith("frequency_hz,chosen_position,forward_w,generator_level_dbm,kept,positions,uniform,window_db,kept_spread_db,P01_db_re_target", lines[0]);
            Assert.Contains(",15,16,yes,", lines[1]);                  // the corner is out at the first frequency
            var report = Caffeinated.Data.JsonStore.Load<Caffeinated.Data.UniformFieldExport.ReportFile>(json);
            Assert.Equal(result.Rows.Count, report.Rows.Count);
            Assert.Equal(result.Summary, report.Summary);
            Assert.Equal(3, report.KeptCountByPosition["P16"]);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_stop_the_last_step_already_landed_on_is_not_swept_twice()
    {
        // 80 MHz × 1.01^22 is the cal-grid frequency that the bench templates stop on
        var stop = 80e6 * Math.Pow(1.01, 22);
        var list = FrequencyList.LogSteps("t", 80e6, stop, 1);
        Assert.Equal(23, list.PointsHz.Count);
        Assert.Equal(stop, list.PointsHz[^1], 3);
        // a stop between steps is still appended
        Assert.Equal(100e6, FrequencyList.LogSteps("t", 80e6, 100e6, 5).PointsHz[^1]);
    }

    [Fact]
    public void The_grid_is_numbered_from_the_bottom_left_unless_told_otherwise_and_drawn_top_row_first()
    {
        var lab = new UniformFieldLayout(4, 4, 15);           // 4 × 4 at 15 cm, P01 bottom-left
        Assert.Equal(16, lab.Count);
        Assert.Equal((1, 1), lab.Cell(1));
        Assert.Equal((2, 3), lab.Cell(7));
        Assert.Equal(7, lab.IndexAt(2, 3));
        Assert.Equal((30.0, 15.0), lab.Coordinates(7));       // column 3 → 30 cm across, row 2 → 15 cm up
        Assert.Equal(2, lab.RowFromBottom(7));
        Assert.Equal((45.0, 45.0), lab.Coordinates(16));
        Assert.Equal(new[] { 13, 14, 15, 16, 9, 10, 11, 12, 5, 6, 7, 8, 1, 2, 3, 4 }, lab.DisplayOrder());
        Assert.Contains("row 2 of 4 from the bottom, column 3 of 4", lab.Describe(7));

        var topLeft = new UniformFieldLayout(4, 4, 15, GridNumbering.TopLeft);
        Assert.Equal((0.0, 45.0), topLeft.Coordinates(1));    // P01 top-left is 45 cm up
        Assert.Equal(4, topLeft.RowFromBottom(1));
        Assert.Equal(Enumerable.Range(1, 16), topLeft.DisplayOrder());

        // the sketch of the lab: P1 top-right, P2 to its left
        var sketch = new UniformFieldLayout(4, 4, 15, GridNumbering.TopRight);
        Assert.Equal((45.0, 45.0), sketch.Coordinates(1));
        Assert.Equal((30.0, 45.0), sketch.Coordinates(2));
        Assert.Equal(4, sketch.ColumnFromLeft(1));
        Assert.Equal(new[] { 4, 3, 2, 1, 8, 7, 6, 5, 12, 11, 10, 9, 16, 15, 14, 13 }, sketch.DisplayOrder());
        Assert.Equal(16, sketch.IndexAt(1, 1));               // bottom-left is the last position

        Assert.Throws<ArgumentOutOfRangeException>(() => lab.Cell(17));
        Assert.Throws<ArgumentOutOfRangeException>(() => lab.IndexAt(5, 1));
    }

    [Fact]
    public void The_report_records_where_each_position_sat_when_a_layout_is_given()
    {
        var positions = Enumerable.Range(0, 16).Select(i => Position($"P{i + 1:00}", 10, Grid, _ => 10 + i * 0.1)).ToList();
        var result = UniformFieldCombiner.Combine(positions, 10, "area");
        var dir = Path.Combine(Path.GetTempPath(), "caffeinated-uf-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(dir);
        try
        {
            var (_, json) = Caffeinated.Data.UniformFieldExport.Write(result, dir, "area", new UniformFieldLayout(4, 4, 15));
            var report = Caffeinated.Data.JsonStore.Load<Caffeinated.Data.UniformFieldExport.ReportFile>(json);
            Assert.NotNull(report.Layout);
            Assert.Equal(16, report.Positions.Count);
            var p7 = report.Positions.Single(p => p.Position == "P07");
            Assert.Equal((2, 3, 30.0, 15.0), (p7.RowFromBottom, p7.Column, p7.XCm, p7.YCm));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void The_report_says_how_often_each_position_was_inside_and_which_corner_is_weak()
    {
        var positions = Enumerable.Range(0, 16).Select(i => Position($"P{i + 1:00}", 10, Grid, f => i == 15 && f < 2 ? 60 : 10)).ToList();
        var result = UniformFieldCombiner.Combine(positions, 10, "uf");
        Assert.Equal(2, result.KeptCountByPosition["P16"]);   // out at two frequencies of four
        Assert.Equal(4, result.KeptCountByPosition["P01"]);
    }
}
