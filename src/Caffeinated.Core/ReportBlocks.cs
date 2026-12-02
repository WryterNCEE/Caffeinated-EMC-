using System.Text.RegularExpressions;

namespace Caffeinated.Core;

/// <summary>The kinds of report that Caffeinated EMC writes, one per window.</summary>
public enum ReportKind { Radiated, Emissions, Conducted }

/// <summary>
/// One block of a report: a kind from the catalogue (<see cref="ReportBlocks"/>) and its own settings, in the sequence
/// in which the template lists them. A hidden block stays in the template, and the page does not include it.
/// </summary>
public sealed class ReportBlock
{
    public string Kind { get; set; } = "";
    public bool Hidden { get; set; }
    public Dictionary<string, string> Settings { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public static ReportBlock Of(string kind, params (string Key, string Value)[] settings)
    {
        var b = new ReportBlock { Kind = kind };
        foreach (var (k, v) in settings) b.Settings[k] = v;
        return b;
    }

    /// <summary>The text of a setting, or the default of the catalogue for it (or <paramref name="fallback"/>) if the block does not contain it.</summary>
    public string Get(string key, string fallback = "") => Settings.TryGetValue(key, out var v) ? v : fallback;

    /// <summary>A yes/no setting.</summary>
    public bool Is(string key, bool fallback = false) =>
        Settings.TryGetValue(key, out var v) ? v.Trim().Equals("true", StringComparison.OrdinalIgnoreCase) || v.Trim() == "1" || v.Trim().Equals("yes", StringComparison.OrdinalIgnoreCase) : fallback;

    public ReportBlock Copy() => new() { Kind = Kind, Hidden = Hidden, Settings = new Dictionary<string, string>(Settings, StringComparer.OrdinalIgnoreCase) };
}

public enum ReportSettingType { Check, Text, Multiline }

/// <summary>One setting that a block kind gives: its key in the block, how the user edits it, and its default.</summary>
public sealed record ReportBlockSetting(string Key, string Label, ReportSettingType Type, string Default, string Hint = "")
{
    public bool DefaultIsOn => Default.Equals("true", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// A kind of block as the catalogue describes it: what the editors show (group, title, hint), the settings that it
/// takes, and if a layout holds it one time at most (a section) or as many times as the user wants (text, an image, a
/// page break).
/// </summary>
public sealed record ReportBlockKind(string Kind, string Group, string Title, string Hint, IReadOnlyList<ReportBlockSetting> Settings, bool Once = true)
{
    /// <summary>A new block of this kind with every setting at its default.</summary>
    public ReportBlock New()
    {
        var b = new ReportBlock { Kind = Kind };
        foreach (var s in Settings) b.Settings[s.Key] = s.Default;
        return b;
    }

    /// <summary>A setting of a block of this kind, or the default of the catalogue if the block does not have it.</summary>
    public string Get(ReportBlock b, string key) =>
        b.Settings.TryGetValue(key, out var v) ? v : Settings.FirstOrDefault(s => s.Key.Equals(key, StringComparison.OrdinalIgnoreCase))?.Default ?? "";

    public bool Is(ReportBlock b, string key) => Get(b, key).Trim().Equals("true", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The catalogue of blocks for each kind of report: what each editor gives, in groups, and the two layouts from which
/// each lab starts (everything as the report issued at close; the results for a reader). The page builders in
/// Caffeinated.Data render a layout block by block, in its sequence. They skip a kind that they do not know.
/// </summary>
public static class ReportBlocks
{
    public const string Text = "Text and layout";
    public const string Who = "Who, when, how";
    public const string Setup = "Test setup and equipment";
    public const string Charts = "Charts";
    public const string Results = "Results";
    public const string Trail = "Trail and extras";

    /// <summary>The group titles in the sequence in which the editors show them.</summary>
    public static IReadOnlyList<string> GroupOrder { get; } = new[] { Text, Who, Setup, Charts, Results, Trail };

    private static readonly ReportBlockSetting Png = new("png", "As a PNG image", ReportSettingType.Check, "false", "The program saves the drawing of the window in the folder of the page and uses it instead of the vector drawing of the page. Only a report written from the window can have this drawing");

    /// <summary>The blocks that any report can contain at any position: a heading, a paragraph, the lab's logo, a page break, signature lines.</summary>
    private static readonly ReportBlockKind[] Common =
    {
        new("heading", Text, "Heading", "A title line. The program fills {EUT}, {Job}, {Template}, {Date} and the other placeholders from the record",
            new[] { new ReportBlockSetting("text", "Text", ReportSettingType.Text, "{Template}") }, Once: false),
        new("paragraph", Text, "Paragraph", "Free text, for example a statement or a method note. The program fills the placeholders from the record",
            new[] { new ReportBlockSetting("text", "Text", ReportSettingType.Multiline, "{EUT} (s/n {Serial}) was tested for job {Job} on {Date} by {Operator}.") }, Once: false),
        new("image", Text, "Lab logo", "The image file named in Settings → Reports. The program copies it into the folder of the page",
            new[] { new ReportBlockSetting("width", "Width (px)", ReportSettingType.Text, "180") }, Once: false),
        new("pagebreak", Text, "Page break", "Starts a new page when you print the report", Array.Empty<ReportBlockSetting>(), Once: false),
        new("signatures", Text, "Signature lines", "Lines to sign, each with a date",
            new[] { new ReportBlockSetting("roles", "Roles, comma-separated", ReportSettingType.Text, "Tested by, Reviewed by") }),
    };

    private static readonly ReportBlockKind[] RadiatedKinds =
    {
        new("banners", Trail, "Build banner", "If the build is unreleased or from a dirty tree, the top of the report tells you", Array.Empty<ReportBlockSetting>()),
        new("identity", Who, "Identity", "Outcome, template, accreditation, job, EUT and serial, operating mode, supply, criterion, EUT result, reviews, station, operator", Array.Empty<ReportBlockSetting>()),
        new("times", Who, "Times", "Started, ended, software, ambient temperature and humidity", Array.Empty<ReportBlockSetting>()),
        new("test-as-run", Who, "Test as run", "Level, dwell, level setting, modulation, positions, safety margins, threshold search, EUT monitors, test signal", Array.Empty<ReportBlockSetting>()),
        new("deviations", Who, "Deviations", "The deviations stated for the test, and the deviations that Caffeinated EMC found in the setup of the test", Array.Empty<ReportBlockSetting>()),
        new("band-segments", Setup, "Band segments", "Frequencies, level, signal, hardware setup and cal tables per band", Array.Empty<ReportBlockSetting>()),
        new("cal-tables", Setup, "Calibration tables used", "Performed, validity, level, probe, method, forward power, binding", Array.Empty<ReportBlockSetting>()),
        new("hardware-setups", Setup, "Hardware setups", "Setup hash and instruments; signal path, generator, power meter, corrections, switch paths, harmonics", Array.Empty<ReportBlockSetting>()),
        new("instruments", Setup, "Instruments and limits", "Model, serial, calibration due, the limits as configured", Array.Empty<ReportBlockSetting>()),
        new("uncertainty", Setup, "Measurement uncertainty", "The budget(s) bound to the setup, with their arithmetic", Array.Empty<ReportBlockSetting>()),
        new("readiness", Trail, "Readiness at start", "The warnings that were open when the run started", Array.Empty<ReportBlockSetting>()),
        new("notes", Trail, "Notes and reviews added after the run", "", Array.Empty<ReportBlockSetting>()),
        new("photos", Setup, "Setup photos", "The pictures of the cabling and equipment position, from the record", Array.Empty<ReportBlockSetting>()),
        new("positions", Setup, "Positions", "Antenna, distance, polarisation per band", Array.Empty<ReportBlockSetting>()),
        new("eut-result", Results, "EUT result against the criterion", "Per position: class, meets or not, rationale, monitor, events", Array.Empty<ReportBlockSetting>()),
        new("summary", Results, "Result summary", "Points pass, degraded, fail, inconclusive", Array.Empty<ReportBlockSetting>()),
        new("thresholds", Results, "Susceptibility thresholds", "Where the search found the EUT's recovery level", Array.Empty<ReportBlockSetting>()),
        new("chart", Charts, "Forward power vs frequency", "The chart, dashed = calibration expectation", new[] { Png }),
        new("sweep-points", Results, "Sweep points", "Every point: set level, expected and measured power, verdict", Array.Empty<ReportBlockSetting>()),
        new("event-log", Trail, "Event log", "", Array.Empty<ReportBlockSetting>()),
    };

    private static readonly ReportBlockKind[] EmissionsKinds =
    {
        new("banners", Trail, "Preliminary banner", "Tells the reader that radiated emissions in Caffeinated EMC are not validated and are not on the scope at this time", Array.Empty<ReportBlockSetting>()),
        new("verdict", Results, "Verdict", "PASS or FAIL, and how the run ended", Array.Empty<ReportBlockSetting>()),
        new("identity", Who, "Identity", "EUT, serial, job, operating mode, supply, chamber, operator, station, receiver, software, positioner", Array.Empty<ReportBlockSetting>()),
        new("times", Who, "Times", "Started, ended, duration", Array.Empty<ReportBlockSetting>()),
        new("methods", Who, "Methods", "The level formula, distance, uncertainty, maximising", Array.Empty<ReportBlockSetting>()),
        new("template", Setup, "Bands and settings", "The template as scanned", Array.Empty<ReportBlockSetting>()),
        new("scans", Who, "Scans", "Each scan: band, polarisation, time, points, peaks", Array.Empty<ReportBlockSetting>()),
        new("chart-all", Charts, "One chart over every band", "", new[] { Png }),
        new("chart-band", Charts, "A chart per band", "Each band's chart with its scan notes", new[] { Png }),
        new("positions", Results, "Prescan positions", "Each with its highest level", Array.Empty<ReportBlockSetting>()),
        new("finals", Results, "Final measurements", "Every one, with reading, factors, level, limit, margin, position", Array.Empty<ReportBlockSetting>()),
        new("six-highest", Results, "Six highest emissions per detector", "", Array.Empty<ReportBlockSetting>()),
        new("uncovered", Results, "Over the limit without a final", "", Array.Empty<ReportBlockSetting>()),
        new("warnings", Trail, "Warnings", "", Array.Empty<ReportBlockSetting>()),
        new("notes", Trail, "Notes and reviews added after the run", "", Array.Empty<ReportBlockSetting>()),
        new("equipment", Setup, "Equipment and calibrations", "Antenna, cables, preamp, receiver with serials and calibrations", Array.Empty<ReportBlockSetting>()),
        new("tables", Trail, "Tables used, with hashes", "", Array.Empty<ReportBlockSetting>()),
        new("readback", Trail, "Receiver settings as read back", "", Array.Empty<ReportBlockSetting>()),
    };

    private static readonly ReportBlockKind[] ConductedKinds =
    {
        new("banners", Trail, "Preliminary banner", "Tells the reader that the conducted-emissions measurement of Caffeinated EMC is not validated, and that no result from it is issued under the accreditation", Array.Empty<ReportBlockSetting>()),
        new("verdict", Results, "Verdict", "PASS or FAIL, each line's own, and how the run ended", Array.Empty<ReportBlockSetting>()),
        new("identity", Who, "Identity", "EUT, serial, job, operating mode, supply, operator, station, receiver, software", Array.Empty<ReportBlockSetting>()),
        new("times", Who, "Times", "Started, ended, duration, ambient", Array.Empty<ReportBlockSetting>()),
        new("methods", Who, "Methods", "The level formula, the LISN, the detectors, uncertainty", Array.Empty<ReportBlockSetting>()),
        new("template", Setup, "Lines, ranges and settings", "The template as scanned", Array.Empty<ReportBlockSetting>()),
        new("scans", Who, "Scans", "Each line: time, points, peaks", Array.Empty<ReportBlockSetting>()),
        new("chart-line", Charts, "A chart per line", "Peak and average traces, both limits, the finals", new[] { Png }),
        new("finals", Results, "Final measurements", "Every one, with reading, factors, level, limit, margin", Array.Empty<ReportBlockSetting>()),
        new("six-highest", Results, "Six highest emissions per detector", "", Array.Empty<ReportBlockSetting>()),
        new("uncovered", Results, "Over the limit without a final", "", Array.Empty<ReportBlockSetting>()),
        new("warnings", Trail, "Warnings", "", Array.Empty<ReportBlockSetting>()),
        new("notes", Trail, "Notes and reviews added after the run", "", Array.Empty<ReportBlockSetting>()),
        new("equipment", Setup, "Equipment and calibrations", "LISN, limiter, cable, receiver with serials and calibrations", Array.Empty<ReportBlockSetting>()),
        new("tables", Trail, "Tables used, with hashes", "", Array.Empty<ReportBlockSetting>()),
        new("readback", Trail, "Receiver settings as read back", "", Array.Empty<ReportBlockSetting>()),
    };

    /// <summary>The blocks that a kind of report gives: its sections in the sequence in which the report issued at close prints them, then the common blocks.</summary>
    public static IReadOnlyList<ReportBlockKind> For(ReportKind kind) => kind switch
    {
        ReportKind.Radiated => RadiatedKinds.Concat(Common).ToList(),
        ReportKind.Emissions => EmissionsKinds.Concat(Common).ToList(),
        _ => ConductedKinds.Concat(Common).ToList(),
    };

    public static ReportBlockKind? Find(ReportKind kind, string blockKind) =>
        For(kind).FirstOrDefault(k => k.Kind.Equals(blockKind, StringComparison.OrdinalIgnoreCase));

    /// <summary>Everything, in the sequence in which the report issued at close prints it (no signature lines).</summary>
    public static List<ReportBlock> Everything(ReportKind kind) =>
        (kind switch { ReportKind.Radiated => RadiatedKinds, ReportKind.Emissions => EmissionsKinds, _ => ConductedKinds }).Select(k => k.New()).ToList();

    /// <summary>The results for a reader: without the audit trail.</summary>
    public static List<ReportBlock> ResultsLayout(ReportKind kind)
    {
        var off = kind switch
        {
            ReportKind.Radiated => new[] { "hardware-setups", "readiness", "notes", "sweep-points", "event-log" },
            ReportKind.Emissions => new[] { "template", "positions", "tables", "readback", "warnings", "notes", "methods" },
            _ => new[] { "template", "tables", "readback", "warnings", "notes", "methods" },
        };
        return Everything(kind).Where(b => !off.Contains(b.Kind)).ToList();
    }

    /// <summary>The kind of report to which a typed options class belongs.</summary>
    public static ReportKind KindOf<T>() =>
        typeof(T) == typeof(RadiatedReportOptions) ? ReportKind.Radiated
        : typeof(T) == typeof(EmissionsReportOptions) ? ReportKind.Emissions
        : typeof(T) == typeof(ConductedReportOptions) ? ReportKind.Conducted
        : throw new NotSupportedException($"no report kind for {typeof(T).Name}");

    /// <summary>A tick template (the sections on or off) as blocks, in the issued sequence: this is how the program reads a template that is older than the layouts.</summary>
    public static List<ReportBlock> From(RadiatedReportOptions o)
    {
        var on = new Dictionary<string, bool>
        {
            ["banners"] = o.Banners, ["identity"] = o.Identity, ["times"] = o.Times, ["test-as-run"] = o.TestAsRun, ["deviations"] = o.Deviations,
            ["band-segments"] = o.BandSegments, ["cal-tables"] = o.CalTables, ["hardware-setups"] = o.HardwareSetups, ["instruments"] = o.Instruments,
            ["uncertainty"] = o.Uncertainty, ["readiness"] = o.Readiness, ["notes"] = o.Notes, ["photos"] = o.Photos, ["positions"] = o.Positions,
            ["eut-result"] = o.EutResult, ["summary"] = o.Summary, ["thresholds"] = o.Thresholds, ["chart"] = o.Chart, ["sweep-points"] = o.SweepPoints,
            ["event-log"] = o.EventLog,
        };
        var blocks = Everything(ReportKind.Radiated).Where(b => on[b.Kind]).ToList();
        foreach (var b in blocks.Where(b => b.Kind == "chart")) b.Settings["png"] = o.ChartAsPng ? "true" : "false";
        if (o.Signatures) blocks.Add(Find(ReportKind.Radiated, "signatures")!.New());
        return blocks;
    }

    public static List<ReportBlock> From(EmissionsReportOptions o)
    {
        var on = new Dictionary<string, bool>
        {
            ["banners"] = o.Banners, ["verdict"] = true, ["identity"] = o.Identity, ["times"] = o.Times, ["methods"] = o.Methods, ["template"] = o.TemplateSettings,
            ["scans"] = o.Times, ["chart-all"] = o.ChartAllBands, ["chart-band"] = o.ChartPerBand, ["positions"] = o.PrescanPositions, ["finals"] = o.Finals,
            ["six-highest"] = o.SixHighest, ["uncovered"] = o.Uncovered, ["warnings"] = o.Warnings, ["notes"] = o.Notes, ["equipment"] = o.Equipment,
            ["tables"] = o.TablesUsed, ["readback"] = o.ReceiverReadback,
        };
        var blocks = Everything(ReportKind.Emissions).Where(b => on[b.Kind]).ToList();
        foreach (var b in blocks.Where(b => b.Kind.StartsWith("chart", StringComparison.Ordinal))) b.Settings["png"] = o.ChartsAsPng ? "true" : "false";
        if (o.Signatures) blocks.Add(Find(ReportKind.Emissions, "signatures")!.New());
        return blocks;
    }

    public static List<ReportBlock> From(ConductedReportOptions o)
    {
        var on = new Dictionary<string, bool>
        {
            ["banners"] = o.Banners, ["verdict"] = true, ["identity"] = o.Identity, ["times"] = o.Times, ["methods"] = o.Methods, ["template"] = o.TemplateSettings,
            ["scans"] = o.Times, ["chart-line"] = o.ChartPerLine, ["finals"] = o.Finals, ["six-highest"] = o.SixHighest, ["uncovered"] = o.Uncovered,
            ["warnings"] = o.Warnings, ["notes"] = o.Notes, ["equipment"] = o.Equipment, ["tables"] = o.TablesUsed, ["readback"] = o.ReceiverReadback,
        };
        var blocks = Everything(ReportKind.Conducted).Where(b => on[b.Kind]).ToList();
        foreach (var b in blocks.Where(b => b.Kind.StartsWith("chart", StringComparison.Ordinal))) b.Settings["png"] = o.ChartsAsPng ? "true" : "false";
        if (o.Signatures) blocks.Add(Find(ReportKind.Conducted, "signatures")!.New());
        return blocks;
    }

    /// <summary>The blocks that are equivalent to a typed options object, of any kind.</summary>
    public static List<ReportBlock> From<T>(T options) where T : class => options switch
    {
        RadiatedReportOptions r => From(r),
        EmissionsReportOptions e => From(e),
        ConductedReportOptions c => From(c),
        _ => throw new NotSupportedException($"no blocks for {typeof(T).Name}"),
    };

    /// <summary>"Heading, Identity, Times, Verdict, … (2 hidden)": a layout in a line, for lists and tooltips.</summary>
    public static string Describe(ReportKind kind, IReadOnlyList<ReportBlock> blocks)
    {
        if (blocks.Count == 0) return "no blocks — an empty page";
        var shown = blocks.Where(b => !b.Hidden).Select(b => Find(kind, b.Kind)?.Title ?? b.Kind).ToList();
        var hidden = blocks.Count(b => b.Hidden);
        return string.Join(", ", shown) + (hidden > 0 ? $" ({hidden} hidden)" : "");
    }

    /// <summary>Shows if a layout already holds a kind that the catalogue permits one time.</summary>
    public static bool Holds(IEnumerable<ReportBlock> blocks, string kind) => blocks.Any(b => b.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase));

    private static readonly Regex Placeholder = new(@"\{([A-Za-z][A-Za-z0-9 ]*)\}", RegexOptions.Compiled);

    /// <summary>
    /// Fills {EUT}, {Serial}, {Job}, {Date}, {Operator}, {Station}, {Template}, {Standard}, {Outcome}, {Record} and
    /// all other names that <paramref name="values"/> holds (the comparison of names ignores case); an unknown placeholder
    /// stays as typed.
    /// </summary>
    public static string Fill(string text, IReadOnlyDictionary<string, string> values) =>
        Placeholder.Replace(text, m => values.TryGetValue(m.Groups[1].Value.Trim(), out var v) ? v : m.Value);
}
