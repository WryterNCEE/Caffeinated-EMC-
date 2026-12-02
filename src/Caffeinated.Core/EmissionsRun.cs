using System.Globalization;

namespace Caffeinated.Core;

/// <summary>A table that an emissions run used, as it was: its kind, its source, and a hash of its contents.</summary>
public sealed record EmissionsTableUse(string Name, string Kind, string SourceFile, string SourceSha256, string ContentHash)
{
    /// <summary>The signal path that the template named, if the table came through one ("" if the template named the table itself).</summary>
    public string Path { get; init; } = "";
    public string CalibrationId { get; init; } = "";
    public DateOnly? MeasuredOn { get; init; }
    public DateOnly? ValidUntil { get; init; }
    public string Method { get; init; } = "";
    public string Certificate { get; init; } = "";
    /// <summary>The equipment in the path now, as the register describes each item ("Storm cable s/n RE002").</summary>
    public List<string> Instruments { get; init; } = new();
    /// <summary>The equipment through which the calibration was swept, as the register describes each item; empty if the calibration did not say.</summary>
    public List<string> SweptThrough { get; init; } = new();

    /// <summary>The calibration said what it was swept through, and that is not the path as it is now.</summary>
    public bool SweptThroughOther => SweptThrough.Count > 0 && !new HashSet<string>(SweptThrough, StringComparer.OrdinalIgnoreCase).SetEquals(Instruments);
}

/// <summary>
/// One position of a prescan for which the run moved the mast and turntable itself: where they were sent and what
/// they read back after the move, the trace that was read there, and the highest point of that trace. The scan's own
/// trace is the maximum at each frequency of its positions.
/// </summary>
public sealed class EmissionsScanPosition
{
    /// <summary>The mast height that the template listed, in m; null if the run did not move the mast.</summary>
    public double? MastM { get; set; }
    /// <summary>The mast height that was read back after the move, in m.</summary>
    public double? MastReadM { get; set; }
    /// <summary>The turntable angle that the template listed, in °; null if the run did not turn the turntable.</summary>
    public double? TurntableDeg { get; set; }
    /// <summary>The turntable angle that was read back after the move, in °.</summary>
    public double? TurntableReadDeg { get; set; }
    public DateTimeOffset At { get; set; }
    /// <summary>The highest corrected level in the trace of this position, and its frequency.</summary>
    public double MaxCorrectedDb { get; set; }
    public double MaxHz { get; set; }
    /// <summary>What the receiver reported about the scan of this position (an overload…), "" if it reported nothing.</summary>
    public string Integrity { get; set; } = "";
    /// <summary>
    /// A sample that was taken while the positioner moved (a continuous prescan): the max-hold trace as it was then, at
    /// the position that was read then. It is kept if it tells where an emission was first seen at its highest.
    /// </summary>
    public bool Sampled { get; set; }
    /// <summary>The trace at this position. Not in run.json: the record keeps it in its own CSV adjacent to the CSV of the scan.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public List<EmissionsPoint> Points { get; set; } = new();
    public int PointCount { get => Points.Count > 0 ? Points.Count : _pointCount; set => _pointCount = value; }
    private int _pointCount;

    /// <summary>"mast 2.00 m, turntable 90°" — the axes that the run moved, as the template listed them.</summary>
    public string Describe() => new EmissionsPrescanPosition(MastM, TurntableDeg).Describe();

    /// <summary>"2.00 m · 90°" — the same, short, for the chip of a candidate.</summary>
    public string Short() => new EmissionsPrescanPosition(MastM, TurntableDeg).Short();

    /// <summary>The same, as read back after the moves ("mast 1.99 m, turntable 90.0°"); "" if nothing was read.</summary>
    public string DescribeRead() => string.Join(", ", new[]
    {
        MastReadM is { } m ? $"mast {m.ToString("F2", CultureInfo.InvariantCulture)} m" : null,
        TurntableReadDeg is { } d ? $"turntable {d.ToString("F1", CultureInfo.InvariantCulture)}°" : null
    }.OfType<string>());

    /// <summary>A label that a file name can contain: "2.00 m 90 deg".</summary>
    public string FileLabel => string.Join(" ", new[]
    {
        MastM is { } m ? $"{m.ToString("F2", CultureInfo.InvariantCulture)} m" : null,
        TurntableDeg is { } d ? $"{d.ToString("0.#", CultureInfo.InvariantCulture)} deg" : null
    }.OfType<string>());
}

/// <summary>One scan: a band at one polarisation, the settings of the receiver as it read them back, the corrected trace and its peaks.</summary>
public sealed class EmissionsScanResult
{
    public string Band { get; set; } = "";
    public string Polarization { get; set; } = "";
    public DateTimeOffset At { get; set; }
    /// <summary>The settings of the receiver as READ BACK after they were written (start, stop, RBW, step, dwell, attenuation, detector, unit).</summary>
    public Dictionary<string, string> Settings { get; set; } = new();
    /// <summary>Every point of the trace. Not in run.json: the record keeps them in the CSV of the scan (under the same manifest), which is a fifth of the size.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public List<EmissionsPoint> Points { get; set; } = new();
    /// <summary>The number of points that the trace had (run.json keeps the count; the CSV keeps the points).</summary>
    public int PointCount { get => Points.Count > 0 ? Points.Count : _pointCount; set => _pointCount = value; }
    private int _pointCount;
    /// <summary>The points that went to final measurement (if the template has finals); if not, the peaks that the prescan selected.</summary>
    public List<EmissionsPoint> Peaks { get; set; } = new();

    /// <summary>
    /// The positions to which the run moved the mast and turntable for this prescan, in the order taken, each with its
    /// own trace; <see cref="Points"/> is then their maximum at each frequency. For a continuous prescan, the samples
    /// that were taken during the motion and that tell where a final point was first seen at its highest. Empty if the
    /// operator set the position.
    /// </summary>
    public List<EmissionsScanPosition> Positions { get; set; } = new();

    /// <summary>
    /// A continuous prescan: how the positioner moved while the receiver held the maximum ("continuous: 3 move(s) …,
    /// 123 s, about 120 sweep(s) … in max hold"); "" for any other scan.
    /// </summary>
    public string Motion { get; set; } = "";

    /// <summary>
    /// A continuous prescan: every sample that was taken during the motion, in the order taken (where the mast and
    /// turntable were at each read of the max hold; no traces), and the last sample where the motion stopped. Not in
    /// run.json: the CSV of the scan contains the first-seen position of each point, and <see cref="Positions"/> contains
    /// the samples that answer for a final.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore] public List<EmissionsScanPosition> Samples { get; set; } = new();

    /// <summary>
    /// A continuous prescan: for each point of <see cref="Points"/>, the index into <see cref="Samples"/> of the read at
    /// which the max hold first held the final level of that point — where the emission was first seen at its highest,
    /// for every point, and this includes the points that the operator adds. -1: not known. Null for any other scan.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore] public int[]? FirstSeen { get; set; }

    /// <summary>
    /// Where a final at (nearest) <paramref name="hz"/> starts. A continuous prescan: the sample at which that point was
    /// first seen at its highest (<see cref="FirstSeen"/>) — each point has its own sample, independently of what was
    /// chosen. A stepped prescan: the position whose trace was highest there, or the first such position if there is a
    /// tie. Null if the run did not move, or if the traces of the positions are not loaded.
    /// </summary>
    public EmissionsScanPosition? BestPositionAt(double hz)
    {
        if (FirstSeen is { } seen && seen.Length == Points.Count && Points.Count > 0)
        {
            var i = NearestIndex(Points, hz);
            return seen[i] >= 0 && seen[i] < Samples.Count ? Samples[seen[i]] : null;
        }
        // stable: if there is a tie, the earlier position is used (the positions are in the order taken)
        return Positions.Where(p => p.Points.Count > 0).Select(p => (Position: p, Level: EmissionsPeaks.Nearest(p.Points, hz)!.CorrectedDb))
            .OrderByDescending(x => x.Level).ThenBy(x => x.Position.At).Select(x => x.Position).FirstOrDefault();
    }

    /// <summary>The index of the point, in a trace that is in frequency order, that is nearest to <paramref name="hz"/> (the trace is not empty).</summary>
    public static int NearestIndex(IReadOnlyList<EmissionsPoint> trace, double hz)
    {
        int lo = 0, hi = trace.Count - 1;
        while (hi - lo > 1) { var mid = (lo + hi) / 2; if (trace[mid].Hz < hz) lo = mid; else hi = mid; }
        return Math.Abs(trace[lo].Hz - hz) <= Math.Abs(trace[hi].Hz - hz) ? lo : hi;
    }

    /// <summary>
    /// The samples that answer for <paramref name="points"/> (a continuous prescan), in the order taken, each one time:
    /// these are what the record keeps as the positions of the scan.
    /// </summary>
    public List<EmissionsScanPosition> SamplesFor(IEnumerable<EmissionsPoint> points) =>
        points.Select(p => BestPositionAt(p.Hz)).OfType<EmissionsScanPosition>().Distinct().OrderBy(s => Samples.IndexOf(s)).ToList();

    /// <summary>
    /// Who chose the final points: "automatic" (the peaks of the prescan, as selected), or what the operator did with them
    /// ("the operator: 3 of 4 suggested kept, 1 added"). "" on older records, and on a prescan without finals.
    /// </summary>
    public string PeaksChosenBy { get; set; } = "";

    /// <summary>
    /// There was a limit with which to judge this scan (the scan limit or the limit of a final). False on records from
    /// before this was kept, and for a template with no limit — such a scan cannot pass or fail by itself.
    /// </summary>
    public bool Judged { get; set; }

    /// <summary>
    /// Prescan emissions OVER the lowest applicable limit (the scan limit or the limit of any final) that no final
    /// measurement covers — the highest point of each such stretch. The decision trees of CISPR 32 (C.3–C.5) and ANSI
    /// C63.4 8.3.2 pass a frequency on a peak reading only if it is less than the limit. Thus any of these makes the
    /// run INCOMPLETE.
    /// </summary>
    public List<EmissionsPoint> Uncovered { get; set; } = new();

    /// <summary>
    /// What the receiver reported about the scan (an input overload, an uncalibrated measurement), "" if it reported
    /// nothing. A scan with a report cannot be used to pass a frequency (CISPR 16-2-3 and ANSI C63.4 each ask for a
    /// measurement without receiver overload): the run is INCOMPLETE.
    /// </summary>
    public string Integrity { get; set; } = "";

    /// <summary>
    /// The places where the receiver's own noise, corrected, is less than 6 dB from the limit ("NOT SENSITIVE ENOUGH over
    /// 80 % of the band …"), "" if there are none: there, the prescan cannot show an emission that is less than the limit.
    /// The warnings of the run also say it; a final that is more than its limit and less than 6 dB from the noise decides
    /// nothing (INCOMPLETE, not FAIL).
    /// </summary>
    public string Sensitivity { get; set; } = "";

    /// <summary>
    /// The receiver's own noise in this band as the meters read it before the finals, at a quiet point of the trace
    /// ("peak 28.7, QP 24.1, average 17.3 dBµV at 5123.400 MHz"): a final that is more than its limit, and that could not
    /// reach the limit with this noise subtracted, decides nothing. "" if no final was measured, and on records from
    /// before 2026-10-23.
    /// </summary>
    public string NoiseMeters { get; set; } = "";
}

/// <summary>One final measurement: a detector at the frequency of a peak, corrected, against its limit.</summary>
public sealed record EmissionsFinalResult(
    string Band, string Polarization, double Hz, EmissionsDetector Detector, double DwellS,
    double ReadingDbuv, double FactorsDb, double CorrectedDb, string LimitName, double LimitDb)
{
    /// <summary>The detector as a person reads it ("quasi-peak", "CISPR average"): the column of the Finals tab.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string DetectorName => EmissionsDetectors.Long(Detector);

    /// <summary>Limit minus level: positive = less than the limit.</summary>
    public double MarginDb => LimitDb - CorrectedDb;
    public bool Pass => MarginDb >= 0;

    /// <summary>False where the limit line says "no limit" (TDK's 1000 dB): the final is a reading only, with no margin to quote.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Limited => LimitLine.Limits(LimitDb);

    /// <summary>The prescan point from which the final came (it is measured at <see cref="Hz"/>, after re-centring). 0 on old records.</summary>
    public double ScanHz { get; init; }

    /// <summary>The resolution bandwidth with which the band was measured (Hz). 0 on old records.</summary>
    public double RbwHz { get; init; }

    /// <summary>
    /// An analyzer final: the video bandwidth with which it was measured (Hz), read back from the receiver — set to a
    /// minimum of 3 × RBW for a peak measurement (ANSI C63.4 4.2.4.1, CISPR 25 4.4.1). 0 for the EMI meters (no video
    /// filter in the reading) and on records from before 2026-11-02.
    /// </summary>
    public double VbwHz { get; init; }

    /// <summary>The contribution of each table at <see cref="Hz"/>, in dB (antenna factor and losses +, gains −): their sum is <see cref="FactorsDb"/>.</summary>
    public Dictionary<string, double> Contributions { get; init; } = new();

    /// <summary>Where the emission was maximised: the confirmation of the operator, and the mast and turntable if the positioner was read.</summary>
    public string Position { get; init; } = "";

    /// <summary>
    /// Where the prescan found this emission highest ("mast 2.00 m, turntable 90°") — the run moved there before the
    /// final. "" if the run did not move the positioner.
    /// </summary>
    public string PrescanPosition { get; init; } = "";

    /// <summary>
    /// The mast height (m) and turntable angle (°) that were read from the positioner immediately before the measurement
    /// — where the final was taken, after the operator maximised (this includes a jog). Null without a positioner, if the
    /// axis did not answer, and on records from before 2026-10-22.
    /// </summary>
    public double? MastM { get; init; }
    public double? TurntableDeg { get; init; }

    /// <summary>What a reader of the result should know: a long dwell that was taken near the limit, a reading near the noise floor.</summary>
    public List<string> Notes { get; init; } = new();

    /// <summary>What the receiver reported about this measurement (an input overload…), "" if it reported nothing: such a reading decides nothing.</summary>
    public string Integrity { get; init; } = "";

    /// <summary>
    /// The verdict of the final as the column of the Finals tab shows it: "not judged" if the receiver flagged the
    /// reading (the run is INCOMPLETE because of it), "no limit" where the limit line says none, and PASS or FAIL in
    /// other cases. Not stored: the record keeps the numbers, and the verdict of the run is calculated from them.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Verdict => Integrity.Length > 0 ? "not judged" : !Limited ? "no limit" : Pass ? "PASS" : "FAIL";

    /// <summary>The receiver's integrity report first, then the notes, as one line for a table column.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string NotesText => string.Join(" · ", (Integrity.Length > 0 ? new[] { Integrity } : Array.Empty<string>()).Concat(Notes));
}

/// <summary>
/// The record of one emissions run, for any outcome: what was requested (the template, copied), with what
/// (receiver identity, tables with hashes, software version), what occurred (scans, finals, warnings) and how
/// it stopped. Caffeinated.Data.EmissionsRecords writes it; a run that refuses before the receiver is touched is
/// also a record.
/// </summary>
public sealed class EmissionsRun
{
    public const int CurrentSchema = 1;
    public int Schema { get; set; } = CurrentSchema;
    public string Id { get; set; } = Guid.NewGuid().ToString("n");
    public string SoftwareVersion { get; set; } = SoftwareIdentity.Version;

    public EmissionsTemplate Template { get; set; } = new();
    public string Eut { get; set; } = "";
    public string Operator { get; set; } = "";
    /// <summary>The Windows account under which the run was made (ISO/IEC 17025 7.5.1: who), in addition to the name of the operator; "" in records from before it.</summary>
    public string WindowsAccount { get; set; } = "";
    /// <summary>The conditions as typed in the station bar at the start (17025 7.8.3.1 b); "" = not recorded, and the report says so.</summary>
    public string AmbientTempC { get; set; } = "";
    public string HumidityPct { get; set; } = "";
    public string Notes { get; set; } = "";

    public string ReceiverUri { get; set; } = "";
    public string ReceiverIdn { get; set; } = "";

    /// <summary>The mast and turntable from which the positions were read, by the names and addresses of the station ("" = none is set up).</summary>
    public string Positioner { get; set; } = "";
    /// <summary>The bench or room that this PC controls, as records name it ("" if none is named).</summary>
    public string Station { get; set; } = "";
    /// <summary>What was tested, for whom and how, as entered under Test details before the run (null in a record from before this field).</summary>
    public RunDetails? Details { get; set; }
    /// <summary>True if the receiver was the simulation twin: such a record is a rehearsal, never a measurement.</summary>
    public bool Simulated { get; set; }

    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? EndedAt { get; set; }

    /// <summary>"complete", "aborted" (the operator stopped it), "refused" (the plan did not pass), "error".</summary>
    public string Outcome { get; set; } = "";
    public string OutcomeDetail { get; set; } = "";

    public List<string> Warnings { get; set; } = new();

    /// <summary>Finals that were chosen but not measured (the receiver, the tables or the positioner refused that final), each with the reason: the run cannot PASS with them.</summary>
    public List<string> FinalsNotMeasured { get; set; } = new();
    public List<EmissionsTableUse> Tables { get; set; } = new();
    /// <summary>The equipment that the run used, with its calibration state on the day (17025 6.4.13): the receiver, and every item of every path.</summary>
    public List<EquipmentUse> Equipment { get; set; } = new();
    /// <summary>The source of the equipment register against which the run checked ("" if the lab has none).</summary>
    public string EquipmentRegister { get; set; } = "";
    public List<EmissionsScanResult> Scans { get; set; } = new();
    public List<EmissionsFinalResult> Finals { get; set; } = new();

    /// <summary>
    /// FAIL if a final about which the receiver reported nothing is more than its limit. INCOMPLETE if a prescan emission
    /// that is more than the limit has no final, if a chosen final could not be measured, or if the receiver reported an
    /// overload (or an uncalibrated measurement) in a scan or a final — the run cannot say. PASS if every final is at or
    /// less than its limit and every other prescan point is less than the lowest limit (a peak reading less than a
    /// quasi-peak or average limit is sufficient: CISPR 32 A.1, C63.4 4.2.3 d, FCC 15.35(a)). PRESCAN ONLY if nothing
    /// could be judged. If not, the outcome of a run that did not complete.
    /// </summary>
    public string Verdict =>
        Outcome != "complete" ? Outcome.ToUpperInvariant()
        : Finals.Any(f => !f.Pass && f.Integrity.Length == 0) ? "FAIL"
        : Scans.Any(s => s.Uncovered.Count > 0 || s.Integrity.Length > 0) || Finals.Any(f => f.Integrity.Length > 0) || FinalsNotMeasured.Count > 0 ? "INCOMPLETE"
        : Finals.Count > 0 || Scans.Any(s => s.Judged) ? "PASS"
        : "PRESCAN ONLY";
}
