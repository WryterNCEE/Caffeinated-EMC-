using System.Globalization;
using System.Text;
using Caffeinated.Core;

namespace Caffeinated.Data;

/// <summary>
/// The uniformity report beside the combined cal table. It has one row for each frequency, with the
/// chosen position, the forward power and drive, and the number of positions that were in the window.
/// The row also says if the frequency met the rule, and gives the field of every position in dB re
/// target. The table alone says what to play back. This report says how good the area was and where:
/// the evidence that an assessor asks for. CSV is for people, JSON is for software. The program writes
/// both, and a run never reads back one or the other.
/// </summary>
public static class UniformFieldExport
{
    public sealed class ReportFile
    {
        public int Schema { get; set; } = 1;
        public string Name { get; set; } = "";
        public double TargetLevel { get; set; }
        public double WindowDb { get; set; }
        public int MinimumKept { get; set; }
        public int PositionCount { get; set; }
        public int UniformCount { get; set; }
        public string Summary { get; set; } = "";
        public Dictionary<string, int> KeptCountByPosition { get; set; } = new();
        public List<UniformFieldRow> Rows { get; set; } = new();

        /// <summary>The method that the positions follow, its rule, and the number of frequencies that used the relaxed window.</summary>
        public string Method { get; set; } = "";
        public string Standard { get; set; } = "";
        public UniformityRule? Rule { get; set; }
        public int RelaxedCount { get; set; }
        public int RelaxedAllowed { get; set; }

        /// <summary>The grid on which the positions were put, if it was a grid, and the location of each position.</summary>
        public UniformFieldLayout? Layout { get; set; }
        public List<PositionPlace> Positions { get; set; } = new();
    }

    public sealed record PositionPlace(string Position, int RowFromBottom, int Column, double XCm, double YCm, string Note = "");

    /// <summary>The grid form: it gives the places as row/column and also as centimetres.</summary>
    public static (string CsvPath, string JsonPath) Write(UniformFieldResult result, string directory, string safeBaseName,
                                                         UniformFieldLayout? layout = null)
    {
        var places = layout is null ? null : Enumerable.Range(1, layout.Count).Select(i =>
        {
            var (x, y) = layout.Coordinates(i);
            return new PositionPlace($"P{i:00}", layout.RowFromBottom(i), layout.ColumnFromLeft(i), x, y);
        }).ToList();
        return Write(result, directory, safeBaseName, places, layout, null);
    }

    /// <summary>Any method: places come from its position list.</summary>
    public static (string CsvPath, string JsonPath) Write(UniformFieldResult result, string directory, string safeBaseName,
                                                         CalibrationMethod method) =>
        Write(result, directory, safeBaseName,
              method.Positions.Select(p => new PositionPlace(p.Label, 0, 0, p.XCm, p.YCm, p.Note)).ToList(), null, method);

    private static (string CsvPath, string JsonPath) Write(UniformFieldResult result, string directory, string safeBaseName,
                                                          List<PositionPlace>? places, UniformFieldLayout? layout, CalibrationMethod? method)
    {
        var positions = result.Rows.Count > 0
            ? result.Rows[0].Positions.Select(p => p.Position).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList()
            : new List<string>();

        var csv = new StringBuilder();
        csv.Append("frequency_hz,chosen_position,forward_w,generator_level_dbm,kept,positions,uniform,window_db,kept_spread_db");
        foreach (var p in positions) csv.Append(',').Append(p).Append("_db_re_target");
        csv.AppendLine();
        var inv = CultureInfo.InvariantCulture;
        foreach (var r in result.Rows)
        {
            csv.Append(r.FrequencyHz.ToString("R", inv)).Append(',').Append(r.ChosenPosition).Append(',')
               .Append(r.ForwardW.ToString("G6", inv)).Append(',').Append(r.GeneratorLevelDbm.ToString("F2", inv)).Append(',')
               .Append(r.KeptCount).Append(',').Append(r.PositionCount).Append(',').Append(r.IsUniform ? "yes" : "NO").Append(',')
               .Append((r.WindowDbUsed > 0 ? r.WindowDbUsed : result.WindowDb).ToString("0.#", inv)).Append(',')
               .Append(r.KeptSpreadDb.ToString("F2", inv));
            var byName = r.Positions.ToDictionary(p => p.Position);
            foreach (var p in positions) csv.Append(',').Append(byName.TryGetValue(p, out var pr) ? pr.FieldDbReTarget.ToString("F2", inv) : "");
            csv.AppendLine();
        }
        var csvPath = Path.Combine(directory, $"{safeBaseName}.uniformity.csv");
        DurableFile.WriteAllText(csvPath, csv.ToString(), new UTF8Encoding(false));

        var jsonPath = Path.Combine(directory, $"{safeBaseName}.uniformity.json");
        JsonStore.Save(jsonPath, new ReportFile
        {
            Name = result.Table.Name,
            TargetLevel = result.TargetLevel,
            WindowDb = result.WindowDb,
            MinimumKept = result.MinimumKept,
            PositionCount = positions.Count,
            UniformCount = result.UniformCount,
            Summary = result.Summary,
            KeptCountByPosition = result.KeptCountByPosition.ToDictionary(k => k.Key, k => k.Value),
            Rows = result.Rows.ToList(),
            Method = method?.Name ?? "",
            Standard = method?.Standard ?? "",
            Rule = result.Rule,
            RelaxedCount = result.RelaxedCount,
            RelaxedAllowed = result.RelaxedAllowed,
            Layout = layout,
            Positions = places ?? new List<PositionPlace>()
        });
        return (csvPath, jsonPath);
    }
}
