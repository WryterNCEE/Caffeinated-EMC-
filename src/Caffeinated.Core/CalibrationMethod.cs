using System.Text.Json.Serialization;

namespace Caffeinated.Core;

/// <summary>
/// One probe position of a calibration method, on the plane that the operator faces: x goes across to
/// the right and y goes up, in centimetres from the origin of the method (the bottom-left position of a
/// grid, the single reference point, the lowest probe of a line). The note gives the physical location
/// ("150 mm above the ground plane, 100 mm in from its front edge") so that the report can repeat it.
/// </summary>
public sealed class CalPosition
{
    public int Index { get; set; }
    public string Label { get; set; } = "";
    public double XCm { get; set; }
    public double YCm { get; set; }
    public string Note { get; set; } = "";

    public string Describe() => Invariant.Run(() => $"{Label} · x {XCm:0.#} cm, y {YCm:0.#} cm" + (Note.Length > 0 ? $" · {Note}" : ""));

    public CalPosition Clone() => new() { Index = Index, Label = Label, XCm = XCm, YCm = YCm, Note = Note };
}

/// <summary>How the calibration levels the positions: the field to the target at every position (IEC 61000-4-3 6.3.2), or one forward power for all positions (6.3.3).</summary>
public enum LevelSettingMethod { ConstantField, ConstantPower }

/// <summary>The position whose power becomes the power of the table.</summary>
public enum CombineReference
{
    /// <summary>IEC 61000-4-3: the weakest position that is kept in the window goes to the target.</summary>
    WeakestKept,
    /// <summary>ISO 11451-2: the power at which the MEAN of the fields of the positions is the target.</summary>
    MeanField,
    /// <summary>One reference point (ISO 11452-2, RTCA DO-160 §20.5): its own power.</summary>
    SinglePoint
}

/// <summary>
/// The uniformity criterion and the combination rule. IEC 61000-4-3: a minimum of
/// <see cref="MinimumFraction"/> of the positions are in 0..+<see cref="WindowDb"/> dB of the
/// reference. Up to 1 GHz, a wider <see cref="RelaxedWindowDb"/> is permitted for a maximum of
/// <see cref="RelaxedMaxFraction"/> of the frequencies, and the report states it. A fraction of 1
/// is "every position" (the minimum 0,5 m × 0,5 m area of the standard); a fraction of 0 is no
/// criterion (ISO 11452-2, ISO 11451-2, DO-160 have none).
/// </summary>
public sealed class UniformityRule
{
    public double WindowDb { get; set; } = 6.0;
    public double MinimumFraction { get; set; } = 0.75;
    public double? RelaxedWindowDb { get; set; }
    public double RelaxedMaxFraction { get; set; } = 0.03;
    /// <summary>
    /// The relaxed window applies only up to and including this frequency, and the rule counts its
    /// share for those frequencies only (IEC 61000-4-3 6.3.1: 3 % of the frequencies up to 1 GHz); null =
    /// at every frequency.
    /// </summary>
    public double? RelaxedBelowHz { get; set; }

    /// <summary>True if the relaxed window can apply at <paramref name="hz"/>.</summary>
    public bool RelaxedAppliesAt(double hz) => RelaxedBelowHz is not { } limit || hz <= limit * (1 + 1e-9);
    public CombineReference Reference { get; set; } = CombineReference.WeakestKept;

    public bool HasCriterion => MinimumFraction > 0 && WindowDb > 0;
    public bool HasRelaxedWindow => RelaxedWindowDb is > 0 && RelaxedWindowDb > WindowDb && RelaxedMaxFraction > 0;

    /// <summary>The number of positions that must be in the window for a count of <paramref name="positionCount"/>.</summary>
    public int MinimumKept(int positionCount) => HasCriterion ? (int)Math.Ceiling(positionCount * MinimumFraction - 1e-9) : 0;

    public string Describe(int positionCount) => Invariant.Run(() => Reference switch
    {
        CombineReference.SinglePoint => "single reference point, its own forward power",
        CombineReference.MeanField => $"mean field of {positionCount} positions at target" + (HasCriterion ? $", {MinimumKept(positionCount)} within 0..+{WindowDb:0.#} dB" : ""),
        _ => HasCriterion
            ? $"{MinimumKept(positionCount)} of {positionCount} positions within 0..+{WindowDb:0.#} dB, weakest kept position at target" +
              (HasRelaxedWindow ? $" (0..+{RelaxedWindowDb:0.#} dB allowed for {RelaxedMaxFraction:P0} of the frequencies" + (RelaxedBelowHz is { } hz ? $" up to {hz / 1e6:0.###} MHz" : "") + ")" : "")
            : "weakest position at target, no uniformity criterion"
    });

    public UniformityRule Clone() => new()
    {
        WindowDb = WindowDb, MinimumFraction = MinimumFraction, RelaxedWindowDb = RelaxedWindowDb,
        RelaxedMaxFraction = RelaxedMaxFraction, RelaxedBelowHz = RelaxedBelowHz, Reference = Reference
    };

    /// <summary>IEC 61000-4-3:2020 6.3.1 for a UFA with this number of points: 75 % in 0..+6 dB, every point for the five-point minimum area, +10 dB for 3 % of the frequencies up to 1 GHz.</summary>
    public static UniformityRule Iec61000_4_3(int positionCount) => new()
    {
        WindowDb = 6, MinimumFraction = positionCount <= 5 ? 1.0 : 0.75, RelaxedWindowDb = 10, RelaxedMaxFraction = 0.03, RelaxedBelowHz = 1e9,
        Reference = CombineReference.WeakestKept
    };

    public static UniformityRule None(CombineReference reference) => new() { MinimumFraction = 0, Reference = reference };
}

/// <summary>
/// The amplifier saturation check of IEC 61000-4-3 6.3.2 step 5 / 6.3.3 step 7, as written. Start
/// from the drive that gives P_L at the level-setting field E_L. Decrease the generator by
/// <see cref="StepDb"/> (5,1 dB — E_L/1,8, where the test runs). The forward power must then
/// decrease by <see cref="MinDropDb"/>..<see cref="MaxDropDb"/>. If it does not, the test system is
/// not suitable for tests at that frequency (roadmap S-2). A step down never gives more power than
/// the calibration made before.
/// </summary>
public sealed class LinearityCheck
{
    public bool Enabled { get; set; } = true;
    public double StepDb { get; set; } = 5.1;
    public double MinDropDb { get; set; } = 3.1;
    public double MaxDropDb { get; set; } = 7.1;

    /// <summary>Half of the acceptance window, for a runner that checks |measured − step| ≤ tolerance.</summary>
    public double ToleranceDb => Math.Max(0, (MaxDropDb - MinDropDb) / 2);

    /// <summary>The drop that was measured when the drive decreased by <see cref="StepDb"/> is in the window.</summary>
    public bool Accepts(double dropDb) => double.IsFinite(dropDb) && dropDb >= MinDropDb - 1e-9 && dropDb <= MaxDropDb + 1e-9;

    public string Describe() => Invariant.Run(() => Enabled
        ? $"saturation check: −{StepDb:0.#} dB of drive must drop forward power by {MinDropDb:0.#}..{MaxDropDb:0.#} dB"
        : "no saturation check");

    public LinearityCheck Clone() => new() { Enabled = Enabled, StepDb = StepDb, MinDropDb = MinDropDb, MaxDropDb = MaxDropDb };
}

/// <summary>
/// A calibration method as data: where the probe goes, how the calibration levels the positions, how
/// they combine into one table, how much higher than the test level the calibration level is, the
/// amplifier check, the step, and the time for which the result is valid. The app supplies the standards
/// as presets (calmethods/*.calmethod.json adjacent to the app); a lab makes a copy of one and edits it.
/// A run depends on the method only through the table that the method produced.
/// </summary>
public sealed class CalibrationMethod
{
    public const int CurrentSchema = 1;
    public int Schema { get; set; } = CurrentSchema;

    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>The clause that this method follows, for the report ("IEC 61000-4-3:2020, 6.3.3").</summary>
    public string Standard { get; set; } = "";
    public string Description { get; set; } = "";

    public List<CalPosition> Positions { get; set; } = new();
    public LevelSettingMethod LevelSetting { get; set; } = LevelSettingMethod.ConstantField;
    public UniformityRule Uniformity { get; set; } = new();

    /// <summary>E_L / E_T: the calibration level divided by the test level. 1,8 for 80 % AM as specified in IEC 61000-4-3; 1 where the modulation is peak-conserving (ISO 11452-1) or there is no modulation.</summary>
    public double LevelFactor { get; set; } = 1.8;

    public LinearityCheck Linearity { get; set; } = new();

    /// <summary>The largest step between calibration frequencies, as a percentage of the frequency before it (IEC 61000-4-3 8.4: 1 %).</summary>
    public double MaxStepPercent { get; set; } = 1.0;

    /// <summary>
    /// The reason why these calibration frequencies do not obey the step rule of the method
    /// (<see cref="MaxStepPercent"/>: IEC 61000-4-3 8.4 limits level setting to steps of a maximum of 1 %
    /// of the frequency before), or "" if they obey it. A spot list is not a sweep: the calibration is made
    /// at exactly the frequencies that a spot-list test plays, and the rule does not apply.
    /// </summary>
    public string StepProblem(BandSegment band)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var max = MaxStepPercent;
        switch (band.Stepping)
        {
            case FrequencyStepping.List:
                return "";
            case FrequencyStepping.Linear:
                // the largest relative step is the first step, from the lowest frequency
                var first = band.StepHz / band.StartHz * 100;
                if (first <= max + 1e-9) return "";
                var from = band.StepHz * 100 / max;
                return $"linear steps of {(band.StepHz / 1e6).ToString("0.###", inv)} MHz are {first.ToString("0.##", inv)} % at " +
                       $"{(band.StartHz / 1e6).ToString("0.###", inv)} MHz, and the method '{Name}' permits {max.ToString("0.##", inv)} %. " +
                       $"Start at {(from / 1e6).ToString("0.###", inv)} MHz or more, or use a smaller step";
            default:
                return band.StepPercent <= max + 1e-9 ? ""
                    : $"the method '{Name}' permits steps of a maximum of {max.ToString("0.##", inv)} %, and {band.StepPercent.ToString("0.##", inv)} % is more";
        }
    }

    /// <summary>The time for which a level setting stays valid if nothing changes (IEC 61000-4-3: a minimum of one time each year). 0 = no limit.</summary>
    public int ValidityDays { get; set; } = 365;

    public string ProbePlacement { get; set; } = "";
    public string AntennaPlacement { get; set; } = "";

    /// <summary>Supplied with the app (read-only in the UI; make a copy to edit it). Not stored.</summary>
    [JsonIgnore] public bool BuiltIn { get; set; }

    public int PositionCount => Positions.Count;
    public bool IsArea => Positions.Count > 1;

    public string Summary => Invariant.Run(() =>
        (IsArea ? $"{Positions.Count} positions" : "1 reference point") +
        $" · {(LevelSetting == LevelSettingMethod.ConstantPower ? "constant power" : "constant field")}" +
        $" · {Uniformity.Describe(Positions.Count)}" +
        $" · calibrate at {LevelFactor:0.##} × the test level" +
        $" · {Linearity.Describe()}");

    /// <summary>The reasons why this method cannot be used at this time; empty if it can be used.</summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(Id)) problems.Add("The method must have an id.");
        if (string.IsNullOrWhiteSpace(Name)) problems.Add("The method must have a name.");
        if (Positions.Count == 0) problems.Add("A minimum of one probe position is necessary.");
        if (Positions.Select(p => p.Label.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Positions.Count)
            problems.Add("Each position must have a different label.");
        if (Positions.Any(p => string.IsNullOrWhiteSpace(p.Label))) problems.Add("A position has no label.");
        if (Uniformity.WindowDb < 0) problems.Add("The window cannot be negative.");
        if (Uniformity.MinimumFraction is < 0 or > 1) problems.Add("The fraction of positions in the window must be between 0 and 1.");
        if (Uniformity.HasRelaxedWindow && Uniformity.RelaxedMaxFraction > 1) problems.Add("The share of frequencies for the relaxed window must be between 0 and 1.");
        if (Uniformity.Reference == CombineReference.SinglePoint && Positions.Count != 1) problems.Add("A single-point method must have only one position.");
        if (Uniformity.Reference != CombineReference.SinglePoint && Positions.Count == 1 && Uniformity.HasCriterion) problems.Add("One position cannot meet a uniformity criterion. Use the single-point reference.");
        if (LevelFactor < 1) problems.Add("The calibration level must not be less than the test level (factor ≥ 1).");
        if (Linearity.Enabled && (Linearity.StepDb <= 0 || Linearity.MinDropDb < 0 || Linearity.MaxDropDb < Linearity.MinDropDb)) problems.Add("The linearity check must have a positive step and a window from the minimum to the maximum.");
        if (MaxStepPercent <= 0) problems.Add("The frequency step must be a positive percentage.");
        if (ValidityDays < 0) problems.Add("The validity must be a number of days, or 0 for no limit.");
        return problems;
    }

    public CalibrationMethod Clone() => new()
    {
        Schema = Schema, Id = Id, Name = Name, Standard = Standard, Description = Description,
        Positions = Positions.Select(p => p.Clone()).ToList(), LevelSetting = LevelSetting, Uniformity = Uniformity.Clone(),
        LevelFactor = LevelFactor, Linearity = Linearity.Clone(), MaxStepPercent = MaxStepPercent, ValidityDays = ValidityDays,
        ProbePlacement = ProbePlacement, AntennaPlacement = AntennaPlacement, BuiltIn = false
    };
}

/// <summary>The sets of positions that the standards use, as generators; a lab edits the list afterwards if its bench is different.</summary>
public static class CalibrationLayouts
{
    /// <summary>rows × columns at one spacing, with the numbers that <paramref name="numbering"/> gives; row 1 is the lowest row and column 1 is the leftmost column.</summary>
    public static List<CalPosition> Grid(int rows, int columns, double spacingCm, GridNumbering numbering = GridNumbering.BottomLeft)
    {
        var layout = new UniformFieldLayout(rows, columns, spacingCm, numbering);
        return Enumerable.Range(1, layout.Count).Select(i =>
        {
            var (x, y) = layout.Coordinates(i);
            return new CalPosition
            {
                Index = i, Label = $"P{i:00}", XCm = x, YCm = y,
                Note = $"row {layout.RowFromBottom(i)} of {rows} from the bottom, column {layout.ColumnFromLeft(i)} of {columns} from the left"
            };
        }).ToList();
    }

    /// <summary>The minimum UFA of IEC 61000-4-3: the four corners of a square and its centre (P05).</summary>
    public static List<CalPosition> CornersAndCentre(double sizeCm) => new()
    {
        new CalPosition { Index = 1, Label = "P01", XCm = 0, YCm = sizeCm, Note = "top-left corner" },
        new CalPosition { Index = 2, Label = "P02", XCm = sizeCm, YCm = sizeCm, Note = "top-right corner" },
        new CalPosition { Index = 3, Label = "P03", XCm = 0, YCm = 0, Note = "bottom-left corner" },
        new CalPosition { Index = 4, Label = "P04", XCm = sizeCm, YCm = 0, Note = "bottom-right corner" },
        new CalPosition { Index = 5, Label = "P05", XCm = sizeCm / 2, YCm = sizeCm / 2, Note = "centre" }
    };

    /// <summary>Probes on one vertical line at the given heights (ISO 11451-2), numbered from the lowest.</summary>
    public static List<CalPosition> VerticalLine(params double[] heightsCm) =>
        heightsCm.OrderBy(h => h).Select((h, i) => new CalPosition { Index = i + 1, Label = $"P{i + 1:00}", XCm = 0, YCm = h, Note = $"{h / 100:0.##} m above the floor" }).ToList();

    public static List<CalPosition> Single(string note) => new()
    {
        new CalPosition { Index = 1, Label = "REF", XCm = 0, YCm = 0, Note = note }
    };
}
