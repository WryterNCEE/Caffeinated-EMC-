using Caffeinated.Core;
using Caffeinated.Data;

namespace Caffeinated.Tests;

/// <summary>
/// Calibration methods as data. These tests protect the items that follow. The shipped presets load
/// and are valid. The generators put positions where the standards put probes. The combiner obeys a
/// rule — every point of a five-point minimum UFA, the relaxed +10 dB window for not more than its
/// share of frequencies, the mean of four probes of ISO 11451-2, and a single reference point that
/// passes through.
/// </summary>
public class CalibrationMethodTests
{
    private static readonly string RepoMethods = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "calmethods"));

    private static CalTable Position(string name, double calLevel, double[] freqsHz, Func<int, double> forwardW, string hash = "h1") => new()
    {
        Name = name, SetupHash = hash, CalLevel = calLevel, ProbeSerial = "935",
        Points = freqsHz.Select((f, i) => new CalPoint(f, Rf.WToDbm(forwardW(i)) - 56.0, forwardW(i), 5.0)).ToList()
    };

    private static readonly double[] Grid = { 80e6, 100e6, 150e6, 200e6 };

    [Fact]
    public void The_shipped_presets_load_are_sound_and_say_what_the_standards_say()
    {
        var presets = CalMethodLibrary.LoadFrom(RepoMethods, builtIn: true);

        Assert.True(presets.Count >= 6, $"only {presets.Count} presets under {RepoMethods}");
        Assert.Equal(presets.Count, presets.Select(p => p.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(presets, p => { Assert.True(p.BuiltIn); Assert.Empty(p.Problems()); });

        var ufa16 = presets.Single(p => p.Id == "iec-61000-4-3-ufa-16");
        Assert.Equal(16, ufa16.PositionCount);
        Assert.Equal((150.0, 150.0), (ufa16.Positions.Max(p => p.XCm), ufa16.Positions.Max(p => p.YCm)));
        Assert.Equal(12, ufa16.Uniformity.MinimumKept(16));
        Assert.Equal(1.8, ufa16.LevelFactor);
        Assert.Equal((5.1, 3.1, 7.1), (ufa16.Linearity.StepDb, ufa16.Linearity.MinDropDb, ufa16.Linearity.MaxDropDb));
        Assert.Equal(10, ufa16.Uniformity.RelaxedWindowDb);
        Assert.Equal(1e9, ufa16.Uniformity.RelaxedBelowHz);

        var min = presets.Single(p => p.Id == "iec-61000-4-3-ufa-min");
        Assert.Equal(5, min.PositionCount);
        Assert.Equal(5, min.Uniformity.MinimumKept(5));                       // all five
        Assert.Contains(min.Positions, p => p.XCm == 25 && p.YCm == 25);      // the centre point

        var iso = presets.Single(p => p.Id == "iso-11452-2-reference-point");
        Assert.False(iso.IsArea);
        Assert.Equal(CombineReference.SinglePoint, iso.Uniformity.Reference);
        Assert.Equal(1.0, iso.LevelFactor);
        Assert.False(iso.Linearity.Enabled);
        Assert.Contains("150", iso.Positions[0].Note);

        var vehicle = presets.Single(p => p.Id == "iso-11451-2-four-probe-low-roof");
        Assert.Equal(new[] { 50.0, 80.0, 100.0, 120.0 }, vehicle.Positions.Select(p => p.YCm));
        Assert.Equal(CombineReference.MeanField, vehicle.Uniformity.Reference);
    }

    [Fact]
    public void The_generators_put_probes_where_the_standards_put_them()
    {
        var grid = CalibrationLayouts.Grid(4, 4, 50, GridNumbering.TopRight);
        Assert.Equal(16, grid.Count);
        Assert.Equal((150.0, 150.0), (grid[0].XCm, grid[0].YCm));            // P01 top-right
        Assert.Equal((100.0, 150.0), (grid[1].XCm, grid[1].YCm));            // P02 to its left
        Assert.Contains("row 4 of 4 from the bottom, column 4 of 4", grid[0].Note);

        var corners = CalibrationLayouts.CornersAndCentre(50);
        Assert.Equal(5, corners.Count);
        Assert.Equal("P05", corners[4].Label);
        Assert.Equal((25.0, 25.0), (corners[4].XCm, corners[4].YCm));

        var line = CalibrationLayouts.VerticalLine(120, 50, 80, 100);
        Assert.Equal(new[] { 50.0, 80.0, 100.0, 120.0 }, line.Select(p => p.YCm));   // numbered from the lowest
        Assert.All(line, p => Assert.Equal(0, p.XCm));

        var single = CalibrationLayouts.Single("on the table");
        Assert.Single(single);
        Assert.Equal("REF", single[0].Label);
    }

    [Fact]
    public void A_method_round_trips_through_json_and_a_clone_is_the_labs_own()
    {
        var m = new CalibrationMethod
        {
            Id = "lab-4x4", Name = "Lab 4 × 4", Standard = "house", Positions = CalibrationLayouts.Grid(4, 4, 15, GridNumbering.TopRight),
            Uniformity = UniformityRule.Iec61000_4_3(16), LevelFactor = 1.8, BuiltIn = true
        };
        var dir = Path.Combine(Path.GetTempPath(), "caffeinated-cm-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "lab.calmethod.json");
            JsonStore.Save(path, m);
            var back = JsonStore.Load<CalibrationMethod>(path);
            Assert.Equal(16, back.PositionCount);
            Assert.Equal((45.0, 45.0), (back.Positions[0].XCm, back.Positions[0].YCm));
            Assert.Equal(0.75, back.Uniformity.MinimumFraction);
            Assert.Equal(10, back.Uniformity.RelaxedWindowDb);
            Assert.False(back.BuiltIn);                                        // never stored
            Assert.Empty(back.Problems());

            var copy = m.Clone();
            copy.Name = "edited";
            copy.Positions[0].XCm = 1;
            Assert.False(copy.BuiltIn);
            Assert.Equal("Lab 4 × 4", m.Name);
            Assert.Equal(45.0, m.Positions[0].XCm);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_method_says_what_is_wrong_with_it()
    {
        var m = new CalibrationMethod { Id = "x", Name = "x", Positions = CalibrationLayouts.Single("here"), Uniformity = UniformityRule.Iec61000_4_3(16) };
        Assert.Contains(m.Problems(), p => p.Contains("single-point"));
        m.Uniformity = UniformityRule.None(CombineReference.SinglePoint);
        Assert.Empty(m.Problems());
        m.LevelFactor = 0.5;
        Assert.Contains(m.Problems(), p => p.Contains("factor"));
    }

    [Fact]
    public void The_five_point_minimum_area_needs_every_point_inside()
    {
        var rule = UniformityRule.Iec61000_4_3(5);
        var good = Enumerable.Range(0, 5).Select(i => Position($"P{i + 1:00}", 10, Grid, _ => 10 + i)).ToList();
        var bad = Enumerable.Range(0, 5).Select(i => Position($"P{i + 1:00}", 10, Grid, _ => i == 4 ? 60 : 10)).ToList();

        var ok = UniformFieldCombiner.Combine(good, 10, "min", rule);
        var weak = UniformFieldCombiner.Combine(bad, 10, "min", rule);

        Assert.Equal(5, ok.MinimumKept);
        Assert.All(ok.Rows, r => { Assert.True(r.IsUniform); Assert.Equal(5, r.KeptCount); Assert.Equal("P05", r.ChosenPosition); });
        // one corner is 7,8 dB weak: with four inside, the 75 % rule passes, but the all-five rule does not
        Assert.All(weak.Rows, r => Assert.False(r.IsUniform));
        Assert.Equal(4, UniformFieldCombiner.Combine(bad, 10, "min", new UniformityRule { WindowDb = 6, MinimumFraction = 0.75 }).Rows[0].KeptCount);
        Assert.True(UniformFieldCombiner.Combine(bad, 10, "min", new UniformityRule { WindowDb = 6, MinimumFraction = 0.75 }).Rows[0].IsUniform);
    }

    [Fact]
    public void The_relaxed_window_is_granted_to_no_more_than_its_share_of_frequencies_lowest_first()
    {
        // 100 frequencies; the positions have a spread of 8 dB at the listed frequencies (fails +6, passes +10)
        var freqs = Enumerable.Range(0, 100).Select(i => 80e6 * Math.Pow(1.01, i)).ToArray();
        var wide = new HashSet<int> { 3, 10, 20, 40, 50 };
        var positions = Enumerable.Range(0, 16).Select(p => Position($"P{p + 1:00}", 10, freqs,
            i => wide.Contains(i) ? (p < 8 ? 10 : 63.1) : 10 + p * 0.1)).ToList();   // 63.1 W = +8 dB over 10 W
        var rule = UniformityRule.Iec61000_4_3(16);

        var result = UniformFieldCombiner.Combine(positions, 10, "uf", rule);

        Assert.Equal(3, result.RelaxedAllowed);                                // 3 % of 100
        Assert.Equal(3, result.RelaxedCount);
        var relaxed = result.Rows.Where(r => r.WindowDbUsed == 10).Select(r => Array.IndexOf(freqs, r.FrequencyHz)).ToList();
        Assert.Equal(new[] { 3, 10, 20 }, relaxed);                            // the lowest three
        Assert.All(relaxed, i => Assert.True(result.Rows[i].IsUniform));
        Assert.False(result.Rows[40].IsUniform);
        Assert.False(result.Rows[50].IsUniform);
        Assert.Equal(6, result.Rows[0].WindowDbUsed);
        Assert.Contains("3 of them only within the relaxed", result.Summary);

        // above 1 GHz the relaxation does not apply at all
        var high = Enumerable.Range(0, 16).Select(p => Position($"P{p + 1:00}", 10, new[] { 1.2e9 }, _ => p < 8 ? 10 : 63.1)).ToList();
        Assert.False(UniformFieldCombiner.Combine(high, 10, "uf", rule).Rows[0].IsUniform);
    }

    [Fact]
    public void The_relaxed_share_is_counted_over_the_frequencies_up_to_1_GHz_only_and_recorded()
    {
        // 100 frequencies up to 1 GHz (the last exactly 1 GHz) and 100 above: 3 % of 100 is 3, not 6
        var low = Enumerable.Range(0, 100).Select(i => 1e9 / Math.Pow(1.01, 99 - i)).ToArray();
        var high = Enumerable.Range(1, 100).Select(i => 1e9 * Math.Pow(1.01, i)).ToArray();
        var freqs = low.Concat(high).ToArray();
        var wide = new HashSet<int> { 5, 20, 60, 99, 150 };                    // 99 = 1 GHz itself, 150 = above
        var positions = Enumerable.Range(0, 16).Select(p => Position($"P{p + 1:00}", 10, freqs,
            i => wide.Contains(i) ? (p < 8 ? 10 : 63.1) : 10 + p * 0.1)).ToList();
        var rule = UniformityRule.Iec61000_4_3(16);

        var result = UniformFieldCombiner.Combine(positions, 10, "uf", rule);

        Assert.Equal(3, result.RelaxedAllowed);                                // of the 100 up to 1 GHz
        Assert.Equal(new[] { freqs[5], freqs[20], freqs[60] }, result.Table.RelaxedUniformityHz);
        Assert.Equal(10, result.Table.RelaxedUniformityWindowDb);
        Assert.False(result.Rows[99].IsUniform);                               // eligible, but the share is used
        Assert.False(result.Rows[150].IsUniform);                              // above 1 GHz: never relaxed
        Assert.True(rule.RelaxedAppliesAt(1e9));
        Assert.False(rule.RelaxedAppliesAt(1.001e9));

        // with only one wide frequency, 1 GHz itself can take it
        var at1G = Enumerable.Range(0, 16).Select(p => Position($"P{p + 1:00}", 10, freqs,
            i => i == 99 ? (p < 8 ? 10 : 63.1) : 10 + p * 0.1)).ToList();
        Assert.Equal(new[] { 1e9 }, UniformFieldCombiner.Combine(at1G, 10, "uf", rule).Table.RelaxedUniformityHz.Select(f => Math.Round(f)));
    }

    [Fact]
    public void The_report_states_where_the_relaxed_window_was_used()
    {
        var cal = new CalTable { Name = "UFA", RelaxedUniformityHz = { 123.4e6, 456e6 }, RelaxedUniformityWindowDb = 10, Points = { new CalPoint(123.4e6, -20, 10, 0) } };
        var session = new TestSession { Id = "S-S5", Outcome = "completed",
            Points = { new PointResult(123.4e6, "Face 1 / V", "seg", -20, 10, 10, 0, PointVerdict.Pass) } };
        var html = Caffeinated.Data.SessionReport.Html(session, new SessionSnapshot { CalTables = { cal } });
        Assert.Contains("relaxed 0..+10 dB window at 2 frequencies: 123.4, 456 MHz", html);
        Assert.Contains("1 point(s) of this run was at one of them", html);
    }

    [Fact]
    public void The_mean_of_four_probes_is_brought_to_target()
    {
        // for two probes 10 W is necessary, for two 40 W is necessary: at 17,8 W the mean field is the target
        var positions = Enumerable.Range(0, 4).Select(i => Position($"P{i + 1:00}", 10, Grid, _ => i < 2 ? 10 : 40)).ToList();

        var result = UniformFieldCombiner.Combine(positions, 10, "car", UniformityRule.None(CombineReference.MeanField));

        var row = result.Rows[0];
        Assert.True(row.IsUniform);
        Assert.Equal(17.78, row.ForwardW, 2);
        Assert.Equal(4, row.KeptCount);
        var meanField = row.Positions.Average(p => Math.Pow(10, p.FieldDbReTarget / 20));
        Assert.Equal(1.0, meanField, 3);
        Assert.Equal(17.78, result.Table.Points[0].ForwardPowerW, 2);
    }

    [Fact]
    public void A_single_reference_point_passes_through_scaled_to_the_target()
    {
        var reference = Position("REF", 18, Grid, _ => 32.4);   // 32,4 W for 18 V/m

        var result = UniformFieldCombiner.Combine(new[] { reference }, 10, "ref", UniformityRule.None(CombineReference.SinglePoint));

        Assert.All(result.Rows, r => { Assert.True(r.IsUniform); Assert.Equal("REF", r.ChosenPosition); Assert.Equal(10.0, r.ForwardW, 6); });
        Assert.Equal(10, result.Table.CalLevel);
        Assert.Throws<ArgumentException>(() => UniformFieldCombiner.Combine(new[] { reference, reference }, 10, "x", UniformityRule.None(CombineReference.SinglePoint)));
    }

    [Fact]
    public void The_report_names_the_method_and_the_window_each_frequency_used()
    {
        var positions = Enumerable.Range(0, 5).Select(i => Position($"P{i + 1:00}", 10, Grid, _ => 10 + i)).ToList();
        var method = CalMethodLibrary.LoadFrom(RepoMethods, true).Single(p => p.Id == "iec-61000-4-3-ufa-min");
        var result = UniformFieldCombiner.Combine(positions, 10, "min", method.Uniformity);
        var dir = Path.Combine(Path.GetTempPath(), "caffeinated-uf-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(dir);
        try
        {
            var (csv, json) = UniformFieldExport.Write(result, dir, "min", method);
            var report = JsonStore.Load<UniformFieldExport.ReportFile>(json);
            Assert.Equal(method.Name, report.Method);
            Assert.Equal(1.0, report.Rule!.MinimumFraction);
            Assert.Equal(5, report.Positions.Count);
            Assert.Equal("centre", report.Positions.Single(p => p.Position == "P05").Note);
            Assert.Contains("window_db", File.ReadAllLines(csv)[0]);
        }
        finally { Directory.Delete(dir, true); }
    }
}
