using System.Globalization;
using System.Text;
using Caffeinated.Core;

namespace Caffeinated.App;

/// <summary>
/// A table as the operator reads it (roadmap A-4): what it is, where it came from, who uses it, and
/// every point — read-only. The program builds it from the loaded object, so it shows exactly what a run would use.
/// </summary>
public sealed class TableView
{
    public string Title { get; init; } = "";
    public IReadOnlyList<(string Label, string Value)> Summary { get; init; } = Array.Empty<(string, string)>();
    public IReadOnlyList<string> Columns { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string[]> Rows { get; init; } = Array.Empty<string[]>();

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static string Mhz(double hz) => (hz / 1e6).ToString("0.######", Inv);
    private static string N(double v, string format = "G6") => v.ToString(format, Inv);
    private static string N(double? v, string format = "G6") => v is { } x ? x.ToString(format, Inv) : "—";
    private static string When(DateTimeOffset at) => at.LocalDateTime.ToString("yyyy-MM-dd HH:mm", Inv);
    private static string Users(IReadOnlyList<string> users, string none) => users.Count == 0 ? none : string.Join("; ", users);

    public static TableView Of(CalTable t, IReadOnlyList<string> usedBy, IReadOnlyList<string> files)
    {
        var summary = new List<(string, string)>
        {
            ("Performed", $"{When(t.PerformedAt)} ({t.AgeDays} days ago)"),
            ("Valid for", t.ValidityDays is { } d ? $"{d} days — due {t.PerformedAt.AddDays(d).LocalDateTime:yyyy-MM-dd}" : "no validity period set"),
            ("Target", t.TargetDescription.Length > 0 ? t.TargetDescription : "—"),
            ("Method", t.Method.Length > 0 ? t.Method : "—"),
            ("Probe", t.ProbeSerial.Length > 0 ? t.ProbeSerial : "—"),
            ("Setup hash", t.SetupHash.Length > 0 ? t.SetupHash : "—"),
            ("Points", t.Points.Count == 0 ? "none"
                : $"{t.Points.Count}, {Mhz(t.Points.Min(p => p.FrequencyHz))}–{Mhz(t.Points.Max(p => p.FrequencyHz))} MHz")
        };
        if (t.ForwardPowerIsNominal || t.LooksNominal()) summary.Add(("Forward power", "NOMINAL — not measured at calibration"));
        if (t.SaturationCheck is { Enabled: true } sat)
            summary.Add(("Saturation check", $"drive down {N(sat.StepDb, "0.0#")} dB, forward power to drop {N(sat.MinDropDb, "0.0#")}–{N(sat.MaxDropDb, "0.0#")} dB"));
        if (t.SaturationOverride.Length > 0) summary.Add(("Saturation override", t.SaturationOverride));
        if (t.RelaxedUniformityHz.Count > 0)
            summary.Add(("Relaxed uniformity", $"{t.RelaxedUniformityHz.Count} frequenc{(t.RelaxedUniformityHz.Count == 1 ? "y" : "ies")}" +
                                               (t.RelaxedUniformityWindowDb is { } w ? $", window {N(w, "0.##")} dB" : "")));
        summary.Add(("Used by", Users(usedBy, "no template segment")));
        summary.Add(("File", string.Join("; ", files)));

        return new TableView
        {
            Title = $"Calibration table — {t.Name}",
            Summary = summary,
            Columns = new[] { "MHz", "Generator dBm", "Forward W", "Reflected W", "Headroom dB", "Achieved", "Saturation drop dB" },
            Rows = t.Points.OrderBy(p => p.FrequencyHz).Select(p => new[]
            {
                Mhz(p.FrequencyHz), N(p.GeneratorLevelDbm, "0.00"), N(p.ForwardPowerW), N(p.ReflectedPowerW), N(p.HeadroomDb, "0.00"),
                N(p.AchievedLevel, "G5"), N(p.SaturationDropDb, "0.00")
            }).ToList()
        };
    }

    public static TableView Of(CorrectionTable t, IReadOnlyList<string> usedBy, IReadOnlyList<string> files) => new()
    {
        Title = $"Correction table — {t.Name}",
        Summary = new List<(string, string)>
        {
            ("Points", t.Points.Count == 0 ? "none"
                : $"{t.Points.Count}, {Mhz(t.Points.Min(p => p.FrequencyHz))}–{Mhz(t.Points.Max(p => p.FrequencyHz))} MHz (never extrapolated)"),
            ("Used by", Users(usedBy, "no hardware setup")),
            ("File", string.Join("; ", files))
        },
        Columns = new[] { "MHz", "dB" },
        Rows = t.Points.OrderBy(p => p.FrequencyHz).Select(p => new[] { Mhz(p.FrequencyHz), N(p.ValueDb, "0.###") }).ToList()
    };

    public static TableView Of(GainReference g, IReadOnlyList<string> files)
    {
        var summary = new List<(string, string)>
        {
            ("Performed", $"{When(g.PerformedAt)} ({g.AgeDays} days ago) by {(g.Operator.Length > 0 ? g.Operator : "—")}"),
            ("Setup", $"{(g.SetupName.Length > 0 ? g.SetupName : "—")} (hash {(g.SetupHash.Length > 0 ? g.SetupHash : "—")})"),
            ("Drive", $"{N(g.DriveDbm, "0.0")} dBm"),
            ("Software", g.SoftwareVersion.Length > 0 ? g.SoftwareVersion : "—"),
            ("Points", g.Points.Count == 0 ? "none"
                : $"{g.Points.Count}, {Mhz(g.Points.Min(p => p.FrequencyHz))}–{Mhz(g.Points.Max(p => p.FrequencyHz))} MHz")
        };
        foreach (var line in g.Provenance) summary.Add(("Provenance", line));
        summary.Add(("File", string.Join("; ", files)));
        return new TableView
        {
            Title = $"Measured gain — {g.Name}",
            Summary = summary,
            Columns = new[] { "MHz", "Gain dB", "Forward W" },
            Rows = g.Points.OrderBy(p => p.FrequencyHz).Select(p => new[] { Mhz(p.FrequencyHz), N(p.GainDb, "0.00"), N(p.ForwardW) }).ToList()
        };
    }

    /// <summary>The points as CSV (invariant numbers, a header row) — for a spreadsheet or a comparison with a certificate.</summary>
    public string ToCsv()
    {
        // a missing value is an empty cell, not a dash that a spreadsheet reads as text
        static string Cell(string s) => s == "—" ? "" : s.Contains(',') || s.Contains('"') ? $"\"{s.Replace("\"", "\"\"")}\"" : s;
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", Columns.Select(Cell)));
        foreach (var row in Rows) sb.AppendLine(string.Join(",", row.Select(Cell)));
        return sb.ToString();
    }
}
