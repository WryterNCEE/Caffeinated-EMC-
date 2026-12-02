using System.Text.Json.Serialization;

namespace Caffeinated.Core;

/// <summary>How the figure of a contribution is given, and thus what divides it to get a standard uncertainty (GUM).</summary>
public enum UncertaintyDistribution
{
    /// <summary>An expanded uncertainty from a certificate, k = 2: divide by 2.</summary>
    NormalK2,
    /// <summary>A standard uncertainty (k = 1), for example a repeatability figure: divide by 1.</summary>
    NormalK1,
    /// <summary>A half-width in which each value is equally likely (a datasheet limit, a resolution, a tolerance): divide by √3.</summary>
    Rectangular,
    /// <summary>A half-width for mismatch (the value is at the extremes most of the time): divide by √2.</summary>
    UShaped,
    /// <summary>A half-width with the centre most likely: divide by √6.</summary>
    Triangular
}

/// <summary>
/// The two parts of an IEC 61000-4-3:2020 Annex J budget (roadmap S-11). The level-setting process
/// (Table J.1) is combined into CAL. The test process (Table J.2) takes CAL as one of its
/// lines. A budget with no level-setting line is one stage, as budgets were before.
/// </summary>
public enum UncertaintyStage { Test, LevelSetting }

/// <summary>
/// When a line counts (Annex J, Table J.2 note a). The contribution of the power meter counts if the
/// test levels the generator on the power meter (S-1 substitution). The stability of the generator and
/// of the amplifier counts as an alternative if the calibrated level is replayed.
/// </summary>
public enum UncertaintyCondition { Always, LevelledOnForwardPower, LevelReplayed }

/// <summary>One line of a budget: a figure in dB, where it comes from, and how it becomes a standard uncertainty.</summary>
public sealed class UncertaintyContribution
{
    /// <summary>The contribution whose figure is the template's forward-power tolerance at run time: the half-width to which the run was actually held.</summary>
    public const string AutoForwardTolerance = "forward-tolerance";

    public string Name { get; set; } = "";

    /// <summary>Where the figure comes from: a certificate, a datasheet, a standard's figure, a measurement.</summary>
    public string Source { get; set; } = "";

    /// <summary>The figure as given, in dB: an expanded uncertainty (k = 2), a standard uncertainty (k = 1) or a half-width, as <see cref="Distribution"/> tells.</summary>
    public double ValueDb { get; set; }

    public UncertaintyDistribution Distribution { get; set; } = UncertaintyDistribution.Rectangular;

    /// <summary>How much of the figure reaches the quantity (1 for a dB figure on the level itself).</summary>
    public double Sensitivity { get; set; } = 1.0;

    /// <summary>"" or <see cref="AutoForwardTolerance"/>: a figure that the software fills in from the run.</summary>
    public string Auto { get; set; } = "";

    /// <summary>Level setting (Table J.1, part of CAL) or the test (Table J.2).</summary>
    public UncertaintyStage Stage { get; set; } = UncertaintyStage.Test;

    public UncertaintyCondition AppliesWhen { get; set; } = UncertaintyCondition.Always;

    /// <summary>Tells if this line counts for a run that did (or did not) level on forward power.</summary>
    public bool AppliesTo(bool levelledOnForwardPower) => AppliesWhen switch
    {
        UncertaintyCondition.LevelledOnForwardPower => levelledOnForwardPower,
        UncertaintyCondition.LevelReplayed => !levelledOnForwardPower,
        _ => true
    };

    /// <summary>"only when levelled on forward power", "only when the level is replayed", or "".</summary>
    [JsonIgnore] public string ConditionText => AppliesWhen switch
    {
        UncertaintyCondition.LevelledOnForwardPower => "only when the test levels on forward power",
        UncertaintyCondition.LevelReplayed => "only when the calibrated level is replayed",
        _ => ""
    };

    [JsonIgnore] public double Divisor => Distribution switch
    {
        UncertaintyDistribution.NormalK2 => 2.0,
        UncertaintyDistribution.NormalK1 => 1.0,
        UncertaintyDistribution.Rectangular => Math.Sqrt(3.0),
        UncertaintyDistribution.UShaped => Math.Sqrt(2.0),
        UncertaintyDistribution.Triangular => Math.Sqrt(6.0),
        _ => 1.0
    };

    /// <summary>The figure that applies: the run's forward-power tolerance for the automatic line; if not, <see cref="ValueDb"/>.</summary>
    public double EffectiveValueDb(double? forwardToleranceDb = null) =>
        Auto == AutoForwardTolerance && forwardToleranceDb is { } t ? t : ValueDb;

    /// <summary>The standard uncertainty that this line contributes, in dB.</summary>
    public double StandardDb(double? forwardToleranceDb = null) =>
        Math.Abs(EffectiveValueDb(forwardToleranceDb)) / Divisor * Math.Abs(Sensitivity);

    public UncertaintyContribution Clone() => (UncertaintyContribution)MemberwiseClone();
}

/// <summary>
/// A measurement-uncertainty budget as data (ISO/IEC 17025 7.6): the contributions to the
/// uncertainty of the test level at the reference point. They are combined by root-sum-square of
/// their standard uncertainties and expanded with a coverage factor. The standards say which
/// contributions are important (IEC 61000-4-3:2020 Annex J, IEC TR 61000-1-6). The figures are the
/// lab's, from its certificates, datasheets and repeatability. Thus a budget is a JSON file that the
/// lab edits. It is bound to a hardware setup (the probe, meter and coupler belong to the path), kept
/// with every record and printed in the report with the arithmetic shown.
/// </summary>
public sealed class UncertaintyBudget
{
    public const int CurrentSchema = 1;
    public int Schema { get; set; } = CurrentSchema;

    public string Id { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>What the budget is about, for example "Test level at the reference point (field strength), dB".</summary>
    public string Quantity { get; set; } = "Test level at the reference point (field strength), dB";

    /// <summary>The standard whose contribution list this follows.</summary>
    public string Standard { get; set; } = "IEC 61000-4-3:2020 Annex J";
    public string Description { get; set; } = "";

    public List<UncertaintyContribution> Contributions { get; set; } = new();

    /// <summary>The unit of every figure: "dB" (a level).</summary>
    public string Unit { get; set; } = "dB";

    /// <summary>k for the expanded uncertainty; 2 for ≈ 95 %.</summary>
    public double CoverageFactor { get; set; } = 2.0;

    /// <summary>Shipped beside the app (a lab file with the same id replaces it).</summary>
    [JsonIgnore] public bool BuiltIn { get; set; }

    /// <summary>An Annex J budget in two stages: it has level-setting lines, combined into CAL.</summary>
    [JsonIgnore] public bool IsTwoStage => Contributions.Any(c => c.Stage == UncertaintyStage.LevelSetting);

    public IEnumerable<UncertaintyContribution> LevelSettingLines => Contributions.Where(c => c.Stage == UncertaintyStage.LevelSetting);

    /// <summary>The test stage's own lines that count for this run.</summary>
    public IEnumerable<UncertaintyContribution> TestLines(bool levelledOnForwardPower = true) =>
        Contributions.Where(c => c.Stage == UncertaintyStage.Test && c.AppliesTo(levelledOnForwardPower));

    /// <summary>U_CAL, the expanded uncertainty of the level-setting process (k = <see cref="CoverageFactor"/>); null for a one-stage budget.</summary>
    public double? CalExpandedDb() => IsTwoStage
        ? CoverageFactor * Math.Sqrt(LevelSettingLines.Sum(c => c.StandardDb() * c.StandardDb()))
        : null;

    /// <summary>
    /// Combined standard uncertainty u_c of the test level, dB: root-sum-square of the test lines
    /// that count, with CAL included as U_CAL / k (Annex J, Table J.2: normal, divisor 2).
    /// </summary>
    public double CombinedDb(double? forwardToleranceDb = null, bool levelledOnForwardPower = true)
    {
        var squares = TestLines(levelledOnForwardPower).Sum(c => c.StandardDb(forwardToleranceDb) * c.StandardDb(forwardToleranceDb));
        if (CalExpandedDb() is { } cal) squares += Math.Pow(cal / CoverageFactor, 2);
        return Math.Sqrt(squares);
    }

    /// <summary>Expanded uncertainty U = k · u_c, dB.</summary>
    public double ExpandedDb(double? forwardToleranceDb = null, bool levelledOnForwardPower = true) =>
        CoverageFactor * CombinedDb(forwardToleranceDb, levelledOnForwardPower);

    /// <summary>The dB figure as the asymmetric percentages that it represents on a level: +18.9 % / −15.9 % for 1.5 dB.</summary>
    public static string AsPercent(double db) => Invariant.Run(() =>
        $"+{(Math.Pow(10, db / 20) - 1) * 100:0.#} % / −{(1 - Math.Pow(10, -db / 20)) * 100:0.#} %");

    public string Summary(double? forwardToleranceDb = null, bool levelledOnForwardPower = true) => Invariant.Run(() =>
        $"U = ±{ExpandedDb(forwardToleranceDb, levelledOnForwardPower):0.00} {Unit} (k = {CoverageFactor:0.#}" +
        (CalExpandedDb() is { } cal ? $"; level setting U_CAL = ±{cal:0.00} dB, then the test" : $", {Contributions.Count} contributions") + ")");

    /// <summary>What prevents the use of this budget, in words; empty if nothing does.</summary>
    public IReadOnlyList<string> Problems()
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(Name)) list.Add("The budget must have a name.");
        if (Contributions.Count == 0) list.Add("The budget has no contributions.");
        if (!(CoverageFactor > 0)) list.Add("The coverage factor must be positive (2 for approximately 95 %).");
        foreach (var c in Contributions)
        {
            if (string.IsNullOrWhiteSpace(c.Name)) list.Add("A contribution has no name.");
            if (c.ValueDb < 0 || double.IsNaN(c.ValueDb)) list.Add($"'{c.Name}': the figure must be zero or positive {Unit} ({c.ValueDb}).");
            if (c.Sensitivity == 0 || double.IsNaN(c.Sensitivity)) list.Add($"'{c.Name}': the sensitivity cannot be zero.");
            if (c.Auto.Length > 0 && c.Auto != UncertaintyContribution.AutoForwardTolerance)
                list.Add($"'{c.Name}': the automatic figure '{c.Auto}' is not known (only '{UncertaintyContribution.AutoForwardTolerance}' exists).");
            if (c.Stage == UncertaintyStage.LevelSetting && c.Auto.Length > 0)
                list.Add($"'{c.Name}': the run's forward-power tolerance belongs to the test stage, not to level setting.");
            if (c.Stage == UncertaintyStage.LevelSetting && c.AppliesWhen != UncertaintyCondition.Always)
                list.Add($"'{c.Name}': a level-setting line always counts. How a test sets its level is a test-stage condition.");
        }
        if (Unit != "dB") list.Add("A radiated budget is in dB (the level at the reference point).");
        if (IsTwoStage && !TestLines(true).Any() && !TestLines(false).Any())
            list.Add("A two-stage budget must also have test-stage lines (Annex J Table J.2): the level setting alone is not the test.");
        return list;
    }

    public UncertaintyBudget Clone() => new()
    {
        Schema = Schema, Id = Id, Name = Name, Quantity = Quantity, Standard = Standard, Description = Description,
        CoverageFactor = CoverageFactor, BuiltIn = BuiltIn, Unit = Unit, Contributions = Contributions.Select(c => c.Clone()).ToList()
    };
}
