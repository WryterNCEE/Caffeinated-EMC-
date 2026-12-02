namespace Caffeinated.Core;

/// <summary>The basic standard that the <see cref="TestTemplate.Standard"/> of a template names, for its step and dwell rules only.</summary>
public enum StandardFamily
{
    /// <summary>A product standard or a lab procedure: it sets its own frequencies and dwell, and Caffeinated EMC checks only that they can run.</summary>
    None,
    /// <summary>IEC 61000-4-3 and its national adoptions (EN, KS C 9610-4-3, AS/NZS 61000.4.3, SANS 61000-4-3).</summary>
    Iec61000_4_3,
    /// <summary>ISO 11452 (the general part 1 sets the dwell and the step table for every part).</summary>
    Iso11452
}

/// <summary>
/// The dwell and step rules of the two basic standards for which the lab is accredited, applied to a
/// template that names one of them. The clause numbers are those of the copies of the lab
/// (IEC 61000-4-3:2020, ISO 11452-1:2005; it is necessary to check the ISO rows again against the 2025
/// edition, see docs/roadmap-1.0.md D-1). These rules do not apply to a template whose Standard names a
/// product standard (IEC 60601-1-2, CISPR 35, IEC 60945): those standards select their own
/// spot frequencies, steps and sweep rates, and the template contains them.
/// </summary>
public static class StandardRules
{
    /// <summary>The rules that apply. Only a Standard that STARTS with the number of the basic standard is accepted:
    /// "IEC 60601-1-2 (IEC 61000-4-3 method)" is a product standard.</summary>
    public static StandardFamily FamilyOf(string? standard)
    {
        var s = (standard ?? "").Trim().ToUpperInvariant();
        foreach (var prefix in new[] { "IEC ", "EN ", "BS EN ", "EN IEC ", "KS C ", "AS/NZS ", "SANS ", "ISO ", "" })
        {
            if (!s.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var rest = s[prefix.Length..].TrimStart();
            if (rest.StartsWith("61000-4-3") || rest.StartsWith("61000.4.3") || rest.StartsWith("9610-4-3")) return StandardFamily.Iec61000_4_3;
            if (rest.StartsWith("11452")) return StandardFamily.Iso11452;
        }
        return StandardFamily.None;
    }

    /// <summary>
    /// The METHOD that a template runs: the basic standard that it names. For a product standard on the scope of the
    /// lab that refers to IEC 61000-4-3 for its radiated immunity test (IEC 60601-1-2, CISPR 35 / EN 55035, CISPR 24 /
    /// EN 55024, CISPR 20 / EN 55020, IEC 61326, IEC 61000-6-1/-6-2, CISPR 14-2 / EN 55014-2, EN 50130-4,
    /// ETSI EN 301 489), it is that method. The minimum dwell (8.3) and the step rule (8.4) of that method still apply
    /// unless the product standard names its own alternative (CISPR 35 4.2.2.1 does: see <see cref="IsCispr35"/>).
    /// None for a lab procedure or a standard with its own method (for example, the 400 Hz signal of IEC 60945).
    /// </summary>
    public static StandardFamily MethodFamilyOf(string? standard)
    {
        var family = FamilyOf(standard);
        if (family != StandardFamily.None) return family;
        var s = (standard ?? "").ToUpperInvariant().Replace(" ", "");
        foreach (var mark in new[] { "60601-1-2", "55035", "CISPR35", "55024", "CISPR24", "55020", "CISPR20", "61326", "61000-6-1", "61000-6-2",
                                     "61000.6.1", "61000.6.2", "55014-2", "CISPR14-2", "50130-4", "301489" })
            if (s.Contains(mark, StringComparison.Ordinal)) return StandardFamily.Iec61000_4_3;
        return StandardFamily.None;
    }

    /// <summary>True for a product standard whose method family is inherited (not the basic standard itself).</summary>
    public static bool IsProductStandard(string? standard) => FamilyOf(standard) == StandardFamily.None && MethodFamilyOf(standard) != StandardFamily.None;

    /// <summary>CISPR 35 / EN 55035: 4.2.2.1 lets a step up to 4 % replace 1 % if the level is twice the level of Table 1. The record must say so.</summary>
    public static bool IsCispr35(string? standard)
    {
        var s = (standard ?? "").ToUpperInvariant().Replace(" ", "");
        return s.Contains("55035", StringComparison.Ordinal) || s.Contains("CISPR35", StringComparison.Ordinal);
    }

    /// <summary>
    /// IEC 61000-4-3 Table 2 (and the AM signal of ISO 11452-1): the test signal is 80 % ± 10 % AM at 1 kHz ± 0,1 kHz.
    /// A template of the family (or its method) with a different AM is not that test: the reasons, or none.
    /// </summary>
    public static IReadOnlyList<string> AmProblems(StandardFamily method, Modulation mod)
    {
        var list = new List<string>();
        if (method == StandardFamily.None || !mod.IsAm) return list;
        if (mod.DepthPercent < 72 - 1e-9 || mod.DepthPercent > 88 + 1e-9)
            list.Add($"AM depth {mod.DepthPercent:G3} % is outside 80 % ± 10 % (IEC 61000-4-3 Table 2)");
        if (mod.RateHz < 900 - 1e-9 || mod.RateHz > 1100 + 1e-9)
            list.Add($"AM rate {mod.RateHz:G4} Hz is outside 1 kHz ± 0,1 kHz (IEC 61000-4-3 Table 2)");
        return list;
    }

    /// <summary>IEC 61000-4-3 8.3: at least 0,5 s. ISO 11452-1 4.5: at least 1 s. Null: the template decides.</summary>
    public static double? MinDwellSeconds(StandardFamily family) => family switch
    {
        StandardFamily.Iec61000_4_3 => 0.5,
        StandardFamily.Iso11452 => 1.0,
        _ => null
    };

    public static string DwellClause(StandardFamily family) => family switch
    {
        StandardFamily.Iec61000_4_3 => "IEC 61000-4-3 8.3",
        StandardFamily.Iso11452 => "ISO 11452-1 4.5",
        _ => ""
    };

    public static string StepClause(StandardFamily family) => family switch
    {
        StandardFamily.Iec61000_4_3 => "IEC 61000-4-3 8.4",
        StandardFamily.Iso11452 => "ISO 11452-1 4.6, Table 2",
        _ => ""
    };

    /// <summary>ISO 11452-1:2005 Table 2: the band in which a step starts, and its largest linear (Hz) and log (%) step.</summary>
    private static readonly (double UpToHz, double LinearHz, double LogPercent)[] IsoTable =
    {
        (0.1e6, 0.01e6, 10),
        (1e6, 0.1e6, 10),
        (10e6, 1e6, 10),
        (200e6, 5e6, 5),
        (400e6, 10e6, 5),
        (1000e6, 20e6, 2),
        (18000e6, 40e6, 2)
    };

    /// <summary>
    /// The largest step permitted from <paramref name="fromHz"/> to the next frequency, in hertz, for
    /// the stepping in use; null if the family sets no rule (or the frequency is not in its table).
    /// IEC 61000-4-3 8.4: at most 1 % of the preceding frequency, for log steps and for linear steps.
    /// </summary>
    public static double? MaxStepHz(StandardFamily family, FrequencyStepping stepping, double fromHz)
    {
        switch (family)
        {
            case StandardFamily.Iec61000_4_3:
                return fromHz * 0.01;
            case StandardFamily.Iso11452:
                foreach (var row in IsoTable)
                    if (fromHz <= row.UpToHz)
                        return stepping == FrequencyStepping.Linear ? row.LinearHz : fromHz * row.LogPercent / 100.0;
                return null;
            default:
                return null;
        }
    }

    /// <summary>
    /// The steps in <paramref name="frequenciesHz"/> that are larger than the family permits, as (from, to, allowed)
    /// triples. Spot lists are exempt: a product standard names each frequency, and they are not
    /// a sweep. A 1 ppm allowance absorbs the rounding of a computed grid.
    /// </summary>
    public static IReadOnlyList<(double FromHz, double ToHz, double AllowedHz)> OversizedSteps(
        StandardFamily family, FrequencyStepping stepping, IReadOnlyList<double> frequenciesHz)
    {
        var list = new List<(double, double, double)>();
        if (family == StandardFamily.None || stepping == FrequencyStepping.List) return list;
        for (var i = 1; i < frequenciesHz.Count; i++)
        {
            var (a, b) = (frequenciesHz[i - 1], frequenciesHz[i]);
            if (MaxStepHz(family, stepping, a) is { } allowed && b - a > allowed * (1 + 1e-6) + b * 1e-9)
                list.Add((a, b, allowed));
        }
        return list;
    }
}
