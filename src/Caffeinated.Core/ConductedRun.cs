using System.Globalization;

namespace Caffeinated.Core;

/// <summary>
/// The prescan of one line: the settings of the receiver as read back, the peak and the average traces (every enabled
/// range in one scan), the peaks that were chosen for final measurement, and what the receiver said about the scan.
/// </summary>
public sealed class ConductedLineResult
{
    public string Line { get; set; } = "";
    public DateTimeOffset At { get; set; }
    /// <summary>The settings of the receiver as READ BACK after they were written (the start, stop, RBW, dwell, attenuation and input of each range; the scan type, coupling, unit).</summary>
    public Dictionary<string, string> Settings { get; set; } = new();

    /// <summary>The peak trace: every point, corrected, against the scan (quasi-peak) limit. Not in run.json: the record keeps it in the CSV of the line.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public List<EmissionsPoint> PeakPoints { get; set; } = new();
    /// <summary>The average trace: every point, corrected, against the average limit. Not in run.json: the record keeps it in the CSV of the line.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public List<EmissionsPoint> AveragePoints { get; set; } = new();
    /// <summary>The number of points that each trace had (run.json keeps the count; the CSV keeps the points).</summary>
    public int PointCount { get => PeakPoints.Count > 0 ? PeakPoints.Count : _pointCount; set => _pointCount = value; }
    private int _pointCount;

    /// <summary>The points that went to final measurement (the peaks that the prescan selected, for each range, as measured).</summary>
    public List<EmissionsPoint> Peaks { get; set; } = new();
    /// <summary>Who chose the final points: "automatic", or what the operator did with the suggestions. "" on a line without finals.</summary>
    public string PeaksChosenBy { get; set; } = "";

    /// <summary>There was a limit with which to judge this line. A line without a limit cannot pass or fail by itself.</summary>
    public bool Judged { get; set; }

    /// <summary>
    /// Prescan points that are more than the lowest applicable limit and that no final covers — the highest point of each
    /// such stretch. Each point has that lowest limit (that of the quasi-peak line or that of the average line, the lower
    /// of the two there). ANSI C63.4-2014 4.2.4.1 (and 47 CFR 15.35(a)) passes a frequency on a peak reading only if that
    /// reading is less than the limit. Thus any of these points makes the run INCOMPLETE. The comparison of the peak trace
    /// with the average line is the stricter interpretation of the clause, and the owner decides if it is relaxed
    /// (docs/conducted-pass-2026-11-05.md).
    /// </summary>
    public List<EmissionsPoint> Uncovered { get; set; } = new();

    /// <summary>What the receiver reported about the scan (an input overload, an uncalibrated measurement), "" if it reported nothing: such a scan passes nothing.</summary>
    public string Integrity { get; set; } = "";

    /// <summary>
    /// The places where the receiver's own noise, corrected, is less than 6 dB from the limit, "" if there are none:
    /// there, the prescan cannot show an emission that is less than the limit.
    /// </summary>
    public string Sensitivity { get; set; } = "";
}

/// <summary>One final measurement: a detector at the frequency of a peak on one line, corrected, against its limit.</summary>
public sealed record ConductedFinalResult(
    string Line, string Range, double Hz, EmissionsDetector Detector, double DwellS,
    double ReadingDbuv, double FactorsDb, double CorrectedDb, string LimitName, double LimitDb)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string DetectorName => EmissionsDetectors.Long(Detector);

    /// <summary>Limit minus level: positive = less than the limit.</summary>
    public double MarginDb => LimitDb - CorrectedDb;
    public bool Pass => MarginDb >= 0;

    /// <summary>False where the limit line says "no limit" (TDK's 1000 dB): the final is a reading only.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Limited => LimitLine.Limits(LimitDb);

    /// <summary>The prescan point at which the final was requested; <see cref="Hz"/> is where the receiver measured (the frequency of its marker as the receiver answered).</summary>
    public double ScanHz { get; init; }
    /// <summary>The resolution bandwidth with which the range was measured, in Hz.</summary>
    public double RbwHz { get; init; }
    /// <summary>The contribution of each table at <see cref="Hz"/>, in dB: their sum is <see cref="FactorsDb"/>.</summary>
    public Dictionary<string, double> Contributions { get; init; } = new();
    /// <summary>What a reader of the result should know (a reading near the noise floor…).</summary>
    public List<string> Notes { get; init; } = new();
    /// <summary>What the receiver reported about this measurement (an input overload…), "" if it reported nothing: such a reading decides nothing.</summary>
    public string Integrity { get; init; } = "";

    [System.Text.Json.Serialization.JsonIgnore]
    public string Verdict => Integrity.Length > 0 ? "not judged" : !Limited ? "no limit" : Pass ? "PASS" : "FAIL";

    [System.Text.Json.Serialization.JsonIgnore]
    public string NotesText => string.Join(" · ", (Integrity.Length > 0 ? new[] { Integrity } : Array.Empty<string>()).Concat(Notes));
}

/// <summary>
/// The record of one conducted-emissions run, for any outcome: what was requested (the template, copied), with what
/// (receiver identity, tables with hashes, software version), what occurred (the scan of each line, the finals, warnings)
/// and how it stopped. Caffeinated.Data.ConductedRecords writes it; a run that refuses before the receiver is touched is
/// also a record.
/// </summary>
public sealed class ConductedRun
{
    public const int CurrentSchema = 1;
    public int Schema { get; set; } = CurrentSchema;
    public string Id { get; set; } = Guid.NewGuid().ToString("n");
    public string SoftwareVersion { get; set; } = SoftwareIdentity.Version;

    public ConductedTemplate Template { get; set; } = new();
    public string Eut { get; set; } = "";
    public string Operator { get; set; } = "";
    /// <summary>The Windows account under which the run was made (ISO/IEC 17025 7.5.1: who), in addition to the name of the operator.</summary>
    public string WindowsAccount { get; set; } = "";
    /// <summary>The conditions as typed in the station bar at the start (17025 7.8.3.1 b); "" = not recorded, and the report says so.</summary>
    public string AmbientTempC { get; set; } = "";
    public string HumidityPct { get; set; } = "";
    public string Notes { get; set; } = "";

    public string ReceiverUri { get; set; } = "";
    public string ReceiverIdn { get; set; } = "";
    /// <summary>The options of the receiver as it lists them (*OPT?): this shows if it has the time domain scan (TDS).</summary>
    public string ReceiverOptions { get; set; } = "";
    /// <summary>The bench or room that this PC controls, as records name it ("" if none is named).</summary>
    public string Station { get; set; } = "";
    /// <summary>What was tested, for whom and how, as entered under Test details before the run.</summary>
    public RunDetails? Details { get; set; }
    /// <summary>True if the receiver was the simulation twin: such a record is a rehearsal, never a measurement.</summary>
    public bool Simulated { get; set; }

    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? EndedAt { get; set; }

    /// <summary>"complete", "aborted" (the operator stopped it), "refused" (the plan did not pass), "error", "bus-fault".</summary>
    public string Outcome { get; set; } = "";
    public string OutcomeDetail { get; set; } = "";

    public List<string> Warnings { get; set; } = new();
    /// <summary>Finals that were chosen but not measured (the receiver or the tables refused that final), each with the reason: the run cannot PASS with them.</summary>
    public List<string> FinalsNotMeasured { get; set; } = new();
    public List<EmissionsTableUse> Tables { get; set; } = new();
    /// <summary>The equipment that the run used, with its calibration state on the day (17025 6.4.13): the receiver, and every item of every path.</summary>
    public List<EquipmentUse> Equipment { get; set; } = new();
    /// <summary>The source of the equipment register against which the run checked ("" if the lab has none).</summary>
    public string EquipmentRegister { get; set; } = "";

    public List<ConductedLineResult> Lines { get; set; } = new();
    public List<ConductedFinalResult> Finals { get; set; } = new();

    /// <summary>
    /// FAIL if a final about which the receiver reported nothing is more than its limit. INCOMPLETE if a prescan emission
    /// that is more than the limit has no final, if a chosen final could not be measured, or if the receiver reported an
    /// overload (or an uncalibrated measurement) in a scan or a final. PASS if every final is at or less than its limit and
    /// every other prescan point is less than the lowest limit (a peak reading less than the quasi-peak and average limits
    /// is sufficient: ANSI C63.4-2014 4.2.3 and 4.2.4.1, 47 CFR 15.35(a)). PRESCAN ONLY if nothing could be judged. If
    /// not, the outcome of a run that did not complete.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Verdict =>
        Outcome != "complete" ? Outcome.ToUpperInvariant()
        : Finals.Any(f => !f.Pass && f.Integrity.Length == 0) ? "FAIL"
        : Lines.Any(l => l.Uncovered.Count > 0 || l.Integrity.Length > 0) || Finals.Any(f => f.Integrity.Length > 0) || FinalsNotMeasured.Count > 0 ? "INCOMPLETE"
        : Finals.Count > 0 || Lines.Any(l => l.Judged) ? "PASS"
        : "PRESCAN ONLY";

    /// <summary>"L1 PASS · N PASS": the verdict of each line, for a list.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string LineVerdicts => string.Join(" · ", Lines.Select(l => $"{l.Line} {LineVerdict(l.Line)}"));

    /// <summary>The verdict of one line by the same rules as those of the run.</summary>
    public string LineVerdict(string line)
    {
        var l = Lines.FirstOrDefault(x => x.Line.Equals(line, StringComparison.OrdinalIgnoreCase));
        if (l is null) return "not scanned";
        var finals = Finals.Where(f => f.Line.Equals(line, StringComparison.OrdinalIgnoreCase)).ToList();
        // a chosen final of this line that was not measured (the text of the runner starts with the line): the line cannot PASS, and the run also cannot
        var notMeasured = FinalsNotMeasured.Any(w => w.StartsWith(l.Line + ": ", StringComparison.OrdinalIgnoreCase));
        return finals.Any(f => !f.Pass && f.Integrity.Length == 0) ? "FAIL"
            : l.Uncovered.Count > 0 || l.Integrity.Length > 0 || finals.Any(f => f.Integrity.Length > 0) || notMeasured ? "INCOMPLETE"
            : finals.Count > 0 || l.Judged ? "PASS"
            : "PRESCAN ONLY";
    }

    /// <summary>"6 final(s), least margin 9.6 dB at 0.235 MHz (N, quasi-peak)": the run in one line of text.</summary>
    public string Summary()
    {
        var judged = Finals.Where(f => f.Limited && f.Integrity.Length == 0).ToList();
        if (judged.Count == 0) return $"{Lines.Count} line(s) scanned, no final judged";
        var worst = judged.MinBy(f => f.MarginDb)!;
        return $"{Finals.Count} final(s), least margin {worst.MarginDb.ToString("F1", CultureInfo.InvariantCulture)} dB at {(worst.Hz / 1e6).ToString("F3", CultureInfo.InvariantCulture)} MHz ({worst.Line}, {worst.DetectorName})";
    }
}
