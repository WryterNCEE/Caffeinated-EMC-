using Caffeinated.Core;

namespace Caffeinated.Engine;

/// <summary>The stage of a point in its life: what the runner does to it at this moment.</summary>
public enum PlaybackStage
{
    /// <summary>RF off; the program asks the operator to set the position, polarisation or band before the point.</summary>
    Prompt,
    /// <summary>The runner writes the frequency and level, RF off.</summary>
    Setting,
    /// <summary>RF on at the calibrated drive, unmodulated: the runner compares the forward power with the calibration.</summary>
    Verifying,
    /// <summary>Substitution: the runner adjusts the drive to the calibrated forward power.</summary>
    Levelling,
    /// <summary>The dwell: the test signal is on the EUT (modulated if the template says so).</summary>
    Dwelling,
    /// <summary>The dwell is complete: the runner takes the end reading, samples the EUT monitors and makes the verdict.</summary>
    Judging,
    /// <summary>The point is in the record.</summary>
    Done
}

/// <summary>A stage of one point when the runner reaches it. (The runner reports it before, during and after the dwell; the record is the Progress report.)</summary>
/// <param name="Index">1-based, the same as the count of the Progress report.</param>
/// <param name="DriveDbm">The generator drive in use, if it is known (after levelling).</param>
/// <param name="Note">The text of the prompt for <see cref="PlaybackStage.Prompt"/>; empty for the other stages.</param>
public sealed record PlaybackWhere(int Index, int Total, PlannedPoint Point, PlaybackStage Stage, double? DriveDbm = null, double DwellSeconds = 0, string Note = "");

/// <summary>One band of the sweep as the plan arranged it: the span of its points, the setup on which it runs, its count.</summary>
public sealed record SweepBand(string Name, double StartHz, double StopHz, string SetupId, int Points);

/// <summary>
/// The shape of a sweep, from the plan: the bands in the order in which the run does them, the positions in their
/// order, and every point. Thus the window can say where a point is during the run (which position of how many, which
/// band, how far along) and what comes next (the next frequency, a position that the program will ask the operator to
/// set, a band change).
/// </summary>
public sealed class SweepLayout
{
    public IReadOnlyList<SweepBand> Bands { get; }
    public IReadOnlyList<string> Positions { get; }
    public IReadOnlyList<PlannedPoint> Points { get; }
    public double MinHz { get; }
    public double MaxHz { get; }
    /// <summary>The signal of the template, in words ("AM 80 % 1 kHz", "CW").</summary>
    public string Signal { get; }
    public double DwellSeconds { get; }

    private SweepLayout(IReadOnlyList<SweepBand> bands, IReadOnlyList<string> positions, IReadOnlyList<PlannedPoint> points, string signal, double dwell)
    {
        Bands = bands; Positions = positions; Points = points; Signal = signal; DwellSeconds = dwell;
        MinHz = points.Count > 0 ? points.Min(p => p.FrequencyHz) : 0;
        MaxHz = points.Count > 0 ? points.Max(p => p.FrequencyHz) : 0;
    }

    public static SweepLayout Of(SweepPlan plan)
    {
        var points = plan.Points;
        var bands = new List<SweepBand>();
        foreach (var g in points.GroupBy(p => p.Segment))
        {
            if (bands.Any(b => b.Name == g.Key)) continue;
            var hz = g.Select(p => p.FrequencyHz).ToList();
            bands.Add(new SweepBand(g.Key, hz.Min(), hz.Max(), g.First().SetupId, g.Count()));
        }
        var positions = points.Select(p => p.Position).Distinct().ToList();
        var mod = plan.Template.Modulation;
        return new SweepLayout(bands, positions, points, mod.Enabled ? mod.Describe() : "CW", plan.Template.DwellSeconds);
    }

    /// <summary>Where point <paramref name="index"/> (1-based) is, at this stage.</summary>
    public SweepPosition At(int index, PlaybackStage stage, EutVerdict eut = EutVerdict.NotMonitored, double? driveDbm = null, double dwellFraction = 0)
    {
        var i = Math.Clamp(index, 1, Math.Max(Points.Count, 1)) - 1;
        if (Points.Count == 0) return new SweepPosition(0, 0, null, stage, 0, 0, 0, 0, 0, 0, 0, 0, null, null, null, false, dwellFraction, eut, driveDbm, Signal, 0);
        var p = Points[i];
        var positionIndex = Positions.ToList().IndexOf(p.Position);
        var bandIndex = Bands.ToList().FindIndex(b => b.Name == p.Segment);
        var inPosition = Points.Take(i + 1).Count(x => x.Position == p.Position);
        var perPosition = Points.Count(x => x.Position == p.Position);
        var inBand = Points.Take(i + 1).Count(x => x.Position == p.Position && x.Segment == p.Segment);
        var perBand = Points.Count(x => x.Position == p.Position && x.Segment == p.Segment);
        var next = i + 1 < Points.Count ? Points[i + 1] : null;
        var nextPosition = next is not null && next.Position != p.Position ? next.Position : null;
        var nextBand = next is not null && next.Segment != p.Segment ? next.Segment : null;
        var done = stage == PlaybackStage.Done ? i + 1 : i;
        return new SweepPosition(index, Points.Count, p, stage, positionIndex, Positions.Count, inPosition, perPosition,
            bandIndex, Bands.Count, inBand, perBand, next?.FrequencyHz, nextPosition, nextBand,
            nextPosition is not null || nextBand is not null, dwellFraction, eut, driveDbm, Signal, (double)done / Points.Count);
    }
}

/// <summary>Where a sweep is during its run, as facts from which the window and the picture draw.</summary>
public sealed record SweepPosition(
    int Index, int Total, PlannedPoint? Point, PlaybackStage Stage,
    int PositionIndex, int PositionCount, int InPosition, int PerPosition,
    int BandIndex, int BandCount, int InBand, int PerBand,
    double? NextHz, string? NextPosition, string? NextBand, bool NextNeedsOperator,
    double DwellFraction, EutVerdict Eut, double? DriveDbm, string Signal, double RunFraction)
{
    private static string Mhz(double hz) => Invariant.Run(() => hz >= 1e9 ? $"{hz / 1e9:0.###} GHz" : $"{hz / 1e6:0.###} MHz");

    /// <summary>"Face 1 / V · band 80–230 MHz · point 12 of 23 · 97.240 MHz".</summary>
    public string Describe()
    {
        if (Point is null) return "";
        var where = $"{Point.Position}";
        if (PositionCount > 1) where += $" ({PositionIndex + 1} of {PositionCount})";
        where += $" · {Point.Segment}";
        if (BandCount > 1) where += $" (band {BandIndex + 1} of {BandCount})";
        return $"{where} · point {InPosition} of {PerPosition} at this position · {Mhz(Point.FrequencyHz)}";
    }

    /// <summary>What occurs to the point at this moment, in words.</summary>
    public string StageText => Stage switch
    {
        PlaybackStage.Prompt => "RF off · the run waits for the operator",
        PlaybackStage.Setting => "RF off · the run sets frequency and level",
        PlaybackStage.Verifying => "RF on · the run compares forward power with the calibration (CW)",
        PlaybackStage.Levelling => "RF on · the run levels to the calibrated forward power",
        PlaybackStage.Dwelling => $"dwell · {Signal}" + (DriveDbm is { } d ? Invariant.Run(() => $" · drive {d:0.00} dBm") : ""),
        PlaybackStage.Judging => "dwell complete · end reading and the EUT monitors",
        _ => "recorded"
    };

    /// <summary>"next: 102.1 MHz" · "next: Face 2 / H — the operator is asked" · "next: band 230–1000 MHz — the operator is asked".</summary>
    public string NextText
    {
        get
        {
            if (NextHz is null) return "last point of the sweep";
            if (NextBand is not null) return $"next: {NextBand}{(NextPosition is not null ? $" at {NextPosition}" : "")} — RF off, the program asks the operator";
            if (NextPosition is not null) return $"next: {NextPosition} — RF off, the program asks the operator";
            return $"next: {Mhz(NextHz.Value)}";
        }
    }
}
