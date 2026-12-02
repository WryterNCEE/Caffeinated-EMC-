using System.Globalization;

namespace Caffeinated.Core;

/// <summary>
/// The effect of an emissions correction on a receiver reading. The kind gives the sign, never the file:
/// TDK writes every factor as a positive number — "even though they represent a loss" (TDK Emissions Lab
/// User Manual, To create a loss file). TDK's own final tables add the antenna factor and the cable loss
/// and subtract the preamplifier gain (EMI = reading + transducer + cable − preamp, checked against a lab
/// table in <c>docs/emissions-tdk-import.md</c>).
/// </summary>
public enum EmissionsFactorKind
{
    /// <summary>Antenna factor, dB/m: dBµV at the receiver + AF = dBµV/m at the antenna (TDK .trf).</summary>
    AntennaFactor,
    /// <summary>Cable or path loss, dB, positive = loss: added back to the reading (TDK .clf).</summary>
    CableLoss,
    /// <summary>Preamplifier gain, dB: subtracted from the reading (TDK .pag).</summary>
    PreampGain,
    /// <summary>
    /// The insertion loss of a filter, dB, positive = loss: added back to the reading, the same as that of a cable (TDK .flr
    /// "filter response": the lab's RS high-pass reads 74.8 dB at 1 GHz, its stopband, and 1.4 dB at 16 GHz; TDK's tables
    /// show it thus, in the "Filter" column adjacent to "Cable", and its manual says: "accounts for any power losses in
    /// filters"). Pinned 2026-10-24.
    /// </summary>
    FilterLoss,
}

public static class EmissionsFactorKinds
{
    /// <summary>+1 if the factor is added to the receiver reading, −1 if it is subtracted.</summary>
    public static int SignOnReading(EmissionsFactorKind kind) => kind switch
    {
        EmissionsFactorKind.AntennaFactor or EmissionsFactorKind.CableLoss or EmissionsFactorKind.FilterLoss => +1,
        EmissionsFactorKind.PreampGain => -1,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "no sign is defined for this factor kind")
    };

    public static string Describe(EmissionsFactorKind kind) => kind switch
    {
        EmissionsFactorKind.AntennaFactor => "antenna factor (dB/m, added)",
        EmissionsFactorKind.CableLoss => "cable loss (dB, added)",
        EmissionsFactorKind.PreampGain => "preamplifier gain (dB, subtracted)",
        EmissionsFactorKind.FilterLoss => "filter loss (dB, added)",
        _ => kind.ToString()
    };
}

/// <summary>The source of an imported table: the file as it was (path, SHA-256 of its bytes) and the time when it was read.</summary>
public sealed record TableSource(string Program, string File, string Sha256, DateTimeOffset ImportedAt);

/// <summary>
/// A table of (frequency, dB) points in file order, where a frequency can occur more than one time: a step.
/// Between points it is linear in dB over log frequency; it is never extrapolated. Of the points at one
/// frequency, the first is the value that arrives from below and the last is the value that leaves upwards.
/// AT that frequency, the rule of the caller selects one of them (a limit line takes the lowest, a factor
/// takes the one that reads worse).
/// </summary>
public static class SteppedTable
{
    public static double ValueAt(IReadOnlyList<CorrectionPoint> points, double hz, Func<IEnumerable<double>, double> atStep, string what)
    {
        if (points.Count == 0) throw new TableRangeException($"{what} is empty");
        // the order tells on which side of a step a value is: a table that is out of order has no meaning that can be interpolated
        for (var i = 1; i < points.Count; i++)
            if (points[i].FrequencyHz < points[i - 1].FrequencyHz)
                throw new TableRangeException($"{what}: the frequency of its points decreases at {Mhz(points[i].FrequencyHz)} MHz — the program cannot read it");
        var first = points[0].FrequencyHz;
        var last = points[^1].FrequencyHz;
        if (!(hz >= first * (1 - CalTable.SamePointTolerance)) || !(hz <= last * (1 + CalTable.SamePointTolerance)))
            throw new TableRangeException($"{what}: {Mhz(hz)} MHz is outside its coverage ({Mhz(first)}–{Mhz(last)} MHz). The program refuses extrapolation.");

        var at = points.Where(p => Math.Abs(p.FrequencyHz - hz) <= hz * CalTable.SamePointTolerance).Select(p => p.ValueDb).ToList();
        if (at.Count == 1) return at[0];
        if (at.Count > 1) return atStep(at);

        var below = -1;
        for (var i = 0; i < points.Count; i++) if (points[i].FrequencyHz < hz) below = i;
        var (a, b) = (points[below], points[below + 1]);
        var t = (Math.Log(hz) - Math.Log(a.FrequencyHz)) / (Math.Log(b.FrequencyHz) - Math.Log(a.FrequencyHz));
        return a.ValueDb + t * (b.ValueDb - a.ValueDb);
    }

    /// <summary>The frequencies where the table steps, with the values that are written there (file order).</summary>
    public static IReadOnlyList<(double Hz, IReadOnlyList<double> Values)> Steps(IReadOnlyList<CorrectionPoint> points) =>
        points.GroupBy(p => p.FrequencyHz).Where(g => g.Count() > 1)
              .Select(g => (g.Key, (IReadOnlyList<double>)g.Select(p => p.ValueDb).ToList())).ToList();

    internal static string Mhz(double hz) => (hz / 1e6).ToString("G9", CultureInfo.InvariantCulture);
}

/// <summary>
/// One frequency-dependent emissions correction: an antenna factor, a cable loss or a preamplifier gain.
/// It interpolates as every Caffeinated EMC table does — linear in dB over log frequency — and never extrapolates.
/// A frequency that is written twice is a step (the lab's cable and preamp files join two calibration sweeps at
/// 30 MHz, 1 GHz… and write the two values there). Below and above it, each sweep applies. AT it, the value
/// that reads worse is used — the larger loss or antenna factor, the smaller gain.
/// </summary>
public sealed class EmissionsFactor
{
    public const int CurrentSchema = 1;
    public int Schema { get; set; } = CurrentSchema;
    public string Name { get; set; } = "";
    public EmissionsFactorKind Kind { get; set; }

    /// <summary>The column that the file named ("H", "V", "X"…) if it had one for each polarisation or axis; "" for a plain two-column file.</summary>
    public string Column { get; set; } = "";

    public TableSource? Source { get; set; }
    public List<CorrectionPoint> Points { get; set; } = new();

    /// <summary>The factor at <paramref name="hz"/>, in dB. Outside the table: <see cref="TableRangeException"/>.</summary>
    public double DbAt(double hz) =>
        SteppedTable.ValueAt(Points, hz, at => EmissionsFactorKinds.SignOnReading(Kind) > 0 ? at.Max() : at.Min(), $"Factor '{Name}'");

    /// <summary>What this factor adds to a reading at <paramref name="hz"/> (negative for a gain).</summary>
    public double ContributionAt(double hz) => EmissionsFactorKinds.SignOnReading(Kind) * DbAt(hz);
}

/// <summary>
/// An emissions limit as a list of (frequency, level) points in file order. Between points, the limit is
/// linear in dB over log frequency (this is how CISPR writes its sloped limits, and how TDK interpolates a .lim).
/// More than one point can have the same frequency — a step: the first is the level that arrives from below,
/// the last is the level that leaves upwards, and AT that frequency the lowest of them applies (CISPR 32 and
/// FCC 15: at a transition frequency the lower limit applies). A frequency outside the line is refused, never
/// extrapolated.
/// </summary>
public sealed class LimitLine
{
    public const int CurrentSchema = 1;
    public int Schema { get; set; } = CurrentSchema;
    public string Name { get; set; } = "";

    /// <summary>The unit of the level (dBµV/m, dBµV…) if it is known. A TDK .lim does not give it: "" until a person gives it.</summary>
    public string Unit { get; set; } = "";

    public TableSource? Source { get; set; }

    /// <summary>In order of frequency; points that have the same frequency keep their order (the order tells on which side of the step each point is).</summary>
    public List<CorrectionPoint> Points { get; set; } = new();

    /// <summary>The limit at <paramref name="hz"/>; at a step, the lowest level stated there.</summary>
    public double DbAt(double hz) => SteppedTable.ValueAt(Points, hz, at => at.Min(), $"Limit line '{Name}'");

    /// <summary>
    /// A level at or more than this is no limit: TDK writes 1000 dB where a line does not apply (70 of the lab's 457
    /// .lim files, between the FCC restricted bands and in equivalent places). Such a point has no limit and no margin.
    /// </summary>
    public const double NoLimitDb = 500;

    /// <summary>True if <paramref name="db"/> is a limit (not TDK's "no limit" level).</summary>
    public static bool Limits(double db) => db < NoLimitDb;

    /// <summary>The limit at <paramref name="hz"/>, or null where the line says "no limit".</summary>
    public double? LimitAt(double hz) => DbAt(hz) is var db && Limits(db) ? db : null;
}

public static class EmissionsLevel
{
    /// <summary>
    /// The level at the EUT side of the chain: the receiver reading plus the contribution of every factor
    /// (antenna factor and losses added, gains subtracted). The caller states the unit of the reading —
    /// dBµV in, dBµV/m out if an antenna factor is in the chain.
    /// </summary>
    public static double Corrected(double readingDbuv, double hz, IEnumerable<EmissionsFactor> chain) =>
        readingDbuv + chain.Sum(f => f.ContributionAt(hz));

    /// <summary>Margin to the limit in dB: positive = less than the limit (TDK's "Margin" column).</summary>
    public static double Margin(double correctedDb, double hz, LimitLine limit) => limit.DbAt(hz) - correctedDb;
}
