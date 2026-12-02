using System.Globalization;
using System.Text.Json.Serialization;

namespace Caffeinated.Core;

/// <summary>One method on the lab's scope of accreditation, with the range and the level that it covers.</summary>
public sealed class ScopeMethod
{
    /// <summary>The method as the scope names it ("IEC 61000-4-3", "ISO 11452-1").</summary>
    public string Method { get; set; } = "";

    /// <summary>Other names that a template can give to the same method: national adoptions ("EN 61000-4-3",
    /// "AS/NZS 61000.4.3"), or a product standard that the scope lists and that refers to this method.</summary>
    public List<string> Aliases { get; set; } = new();

    public double MinHz { get; set; }
    public double MaxHz { get; set; }

    /// <summary>The highest test level that the scope covers, in <see cref="Unit"/>; null = the scope states no level.</summary>
    public double? MaxLevel { get; set; }
    public string Unit { get; set; } = "V/m";

    public string Note { get; set; } = "";

    /// <summary>True if the Standard of the template names this method: it starts with the method or one of its aliases (the comparison ignores case and spacing).</summary>
    public bool Names(string? standard)
    {
        var s = Normalise(standard);
        return s.Length > 0 && new[] { Method }.Concat(Aliases).Select(Normalise)
            .Any(m => m.Length > 0 && (s == m || s.StartsWith(m + " ", StringComparison.Ordinal) ||
                                       s.StartsWith(m + ":", StringComparison.Ordinal) || s.StartsWith(m + "(", StringComparison.Ordinal)));
    }

    private static string Normalise(string? s) =>
        string.Join(' ', (s ?? "").ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));

    public string DescribeRange()
    {
        var inv = CultureInfo.InvariantCulture;
        string F(double hz) => hz >= 1e9 ? $"{(hz / 1e9).ToString("0.###", inv)} GHz" : $"{(hz / 1e6).ToString("0.###", inv)} MHz";
        return $"{F(MinHz)} to {F(MaxHz)}";
    }

    public string Describe() =>
        $"{Method}, {DescribeRange()}" + (MaxLevel is { } l ? $", up to {l.ToString("0.###", CultureInfo.InvariantCulture)} {Unit}" : "");
}

/// <summary>The result of a comparison of a template's run with the scope: covered or not covered, and the reason, in words for the record.</summary>
public sealed record ScopeAssessment(bool Covered, string Statement, IReadOnlyList<string> Reasons)
{
    /// <summary>There is no scope file: the record says nothing for or against accreditation.</summary>
    public static ScopeAssessment NotConfigured { get; } = new(false,
        "No scope of accreditation is configured on this station; this record makes no statement about accreditation.",
        Array.Empty<string>());
}

/// <summary>
/// The laboratory's scope of accreditation as data (CaffeinatedData\scope.json). With it, every record
/// can say if the test that it holds is on the scope, and never implies accreditation for a test that is not.
/// Each of these makes the run "not covered": a method that the scope does not name (ISO 11452-2 on a
/// scope that lists only ISO 11452-1), a frequency outside its range, a level more than its maximum,
/// or a scope that expired. Caffeinated EMC never decides if a customer report can show an
/// accreditation symbol — that is the lab's rule. It only states the facts that are necessary for the rule.
/// </summary>
public sealed class AccreditationScope
{
    public const int CurrentSchema = 1;
    public int Schema { get; set; } = CurrentSchema;

    /// <summary>The accreditation body ("A2LA").</summary>
    public string Body { get; set; } = "";
    /// <summary>The certificate or scope number.</summary>
    public string Certificate { get; set; } = "";
    /// <summary>The date on which the scope expires (inclusive); null = not stated.</summary>
    public DateTime? ValidUntil { get; set; }
    public string Note { get; set; } = "";

    public List<ScopeMethod> Methods { get; set; } = new();

    [JsonIgnore] public string Label => $"{Body} {Certificate}".Trim();

    /// <summary>The reasons why this file cannot be used, in words; empty if it can be used.</summary>
    public IReadOnlyList<string> Problems()
    {
        var list = new List<string>();
        if (Label.Length == 0) list.Add("the scope names no accreditation body or certificate");
        if (Body.Trim().StartsWith("Example", StringComparison.OrdinalIgnoreCase) || Certificate.Trim() == "0000.00")
            list.Add("the scope still carries the shipped example's body or certificate — put the lab's own in before any record cites it");
        if (Methods.Count == 0) list.Add("the scope lists no methods");
        foreach (var m in Methods)
        {
            if (m.Method.Trim().Length == 0) list.Add("a method has no name");
            if (!(m.MinHz >= 0) || !(m.MaxHz > m.MinHz) || !double.IsFinite(m.MaxHz))
                list.Add($"{m.Method}: frequency range {m.MinHz}–{m.MaxHz} Hz is not a range");
            if (m.MaxLevel is { } l && !(l > 0)) list.Add($"{m.Method}: maximum level {l} is not a positive number");
        }
        return list;
    }

    /// <summary>
    /// A comparison of the run that this template describes with the scope, on <paramref name="when"/>:
    /// the method that its Standard names, every frequency of every band, and the level of every band.
    /// </summary>
    public ScopeAssessment Assess(TestTemplate template, DateTimeOffset when)
    {
        var inv = CultureInfo.InvariantCulture;
        var reasons = new List<string>();
        var problems = Problems();
        if (problems.Count > 0)
            return new(false, $"The scope of accreditation file cannot be used ({string.Join("; ", problems)}); this record makes no statement about accreditation.", problems);

        if (ValidUntil is { } until && when.Date > until.Date)
            reasons.Add($"the scope expired on {until:yyyy-MM-dd}");

        var method = Methods.FirstOrDefault(m => m.Names(template.Standard));
        if (method is null)
        {
            reasons.Add($"{(template.Standard.Trim().Length > 0 ? template.Standard.Trim() : "the template's method")} is not on the scope " +
                        $"(it lists {string.Join(", ", Methods.Select(m => m.Method))})");
        }
        else
        {
            var unit = template.LeveledKind == LeveledKind.FieldStrength ? "V/m" : template.LeveledKind.ToString();
            foreach (var segment in template.Segments)
            {
                IReadOnlyList<double> freqs;
                try { freqs = segment.Frequencies().PointsHz; }
                catch (ArgumentException) { freqs = Array.Empty<double>(); }
                var outside = freqs.Where(hz => hz < method.MinHz * (1 - 1e-9) || hz > method.MaxHz * (1 + 1e-9)).ToList();
                if (outside.Count > 0)
                    reasons.Add($"band '{segment.Name}' runs {outside.Count} frequenc{(outside.Count == 1 ? "y" : "ies")} outside " +
                                $"{method.DescribeRange()} ({(outside[0] / 1e6).ToString("0.###", inv)} MHz" +
                                (outside.Count > 1 ? $" to {(outside[^1] / 1e6).ToString("0.###", inv)} MHz" : "") + ")");
                var level = segment.TargetValue ?? template.TargetValue;
                if (method.MaxLevel is { } max)
                {
                    if (!string.Equals(unit, method.Unit, StringComparison.OrdinalIgnoreCase))
                        reasons.Add($"band '{segment.Name}' is levelled in {unit}; the scope states its level in {method.Unit}");
                    else if (level > max * (1 + 1e-9))
                        reasons.Add($"band '{segment.Name}' runs at {level.ToString("0.###", inv)} {unit}, above the scope's {max.ToString("0.###", inv)} {unit}");
                }
            }
            if (template.Segments.Count == 0) reasons.Add("the template has no bands");
        }

        if (reasons.Count == 0)
            return new(true, $"Within the scope of accreditation {Label}: {method!.Describe()}.", reasons);
        return new(false,
            $"NOT covered by the laboratory's accreditation ({Label}): {string.Join("; ", reasons)}. " +
            "This test must not be reported as accredited.", reasons);
    }
}
