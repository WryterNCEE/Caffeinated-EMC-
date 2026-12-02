using System.Reflection;

namespace Caffeinated.Core;

public enum PointVerdict
{
    Pass,
    Degraded,
    Fail,
    Inconclusive
}

/// <summary>The result that the EUT monitor channels gave during the dwell of this point (P1.5, §10).</summary>
public enum EutVerdict
{
    NotMonitored,
    Ok,
    Degraded,
    Fail,
    Inconclusive
}

public sealed record SessionEvent(DateTimeOffset At, string Type, string Detail);

/// <summary>
/// One susceptibility threshold that the on-failure search found (§10.4): the EUT failed
/// at the test level and recovered at <see cref="RecoveryLevelDbm"/>. That level is
/// <see cref="SeverityDb"/> below the target, ≈ <see cref="EstimatedValue"/> in the
/// leveled quantity of the template.
/// </summary>
public sealed record ThresholdResult(
    double FrequencyHz,
    string Position,
    double RecoveryLevelDbm,
    double SeverityDb,
    double EstimatedValue);

public sealed record PointResult(
    double FrequencyHz,
    string Position,
    string Segment,
    double SetLevelDbm,
    double ExpectedForwardW,
    double MeasuredForwardW,
    double ReflectedW,
    PointVerdict Verdict,
    EutVerdict Eut = EutVerdict.NotMonitored)
{
    /// <summary>
    /// The value that an independent field probe read at this point, in V/m, CW. It is the witness to a
    /// playback (the run commands a level from a cal table; this is the field that the chamber made).
    /// Null = no probe in the run, or the probe had no reading (it answered NaN). Never zero
    /// for "unknown". Always V/m in the record, for any unit that a screen shows.
    /// </summary>
    public double? FieldVm { get; init; }

    /// <summary>
    /// The test signal during the dwell of this point, as the runner applied it: "CW", "AM 80 % 1 kHz",
    /// "AM 80 % 1 kHz, peak-conserving (carrier −5.1 dB)", "PM 577 µs on / 4600 µs period …".
    /// The runner always makes the CW verification at <see cref="SetLevelDbm"/>. A peak-conserving dwell
    /// ran the carrier lower by the offset that it names. Empty on records from before the program kept signals.
    /// </summary>
    public string Modulation { get; init; } = "";
}

/// <summary>
/// Event-sourced test session (§8.1): who/what/when, config hash, serial manifest,
/// software identification (§12.1), every event and point result. Local-first; the
/// folder is the record, and anything downstream reads it from there.
/// </summary>
public sealed class TestSession
{
    public const int CurrentSchema = 1;
    public int Schema { get; set; } = CurrentSchema;

    public string Id { get; set; } = $"S-{DateTimeOffset.UtcNow:yyMMdd-HHmmss}";
    public string TemplateId { get; set; } = "";
    public string StationId { get; set; } = "";
    /// <summary>The person who ran it, in the form that the lab wants on the record, selected on the Test Run tab.</summary>
    public string Operator { get; set; } = "";

    /// <summary>The Windows account from which the run was started (user@machine), recorded with the name of the operator.</summary>
    public string WindowsAccount { get; set; } = "";

    /// <summary>The software that made this record: the first question of an assessor (§12.1).</summary>
    public string SoftwareVersion { get; set; } = ResolveSoftwareVersion();

    /// <summary>Hash of the active hardware setup at run time (§8.1 config snapshot).</summary>
    public string SetupHash { get; set; } = "";

    /// <summary>The serial numbers of every Physical device used, so that a person can check a record against calibration dates.</summary>
    public List<string> InstrumentManifest { get; set; } = new();

    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public string Outcome { get; set; } = "";

    /// <summary>The environmental conditions, entered manually (§12.7); blank if not recorded.</summary>
    public string AmbientTempC { get; set; } = "";
    public string HumidityPct { get; set; } = "";

    /// <summary>
    /// True if no instrument of the run touched hardware (the simulated bench). Such a record is a rehearsal,
    /// never a test result. Its report and every list say so, the same as the records of the emissions tool. False
    /// on records from before the field existed: only their instrument manifest can identify those records.
    /// </summary>
    public bool Simulated { get; set; }

    public List<SessionEvent> Events { get; set; } = new();
    public List<PointResult> Points { get; set; } = new();
    public List<ThresholdResult> Thresholds { get; set; } = new();

    /// <summary>
    /// The readiness issues that applied when the run started ("Warning: …" / "Info: …"): the
    /// notes that the operator accepted (an error stops the run). Without them a record hides
    /// that the cal was old, a margin was loosened or the expectation was nominal. The runner sets them.
    /// </summary>
    public List<string> PlanIssues { get; set; } = new();

    /// <summary>
    /// A statement, in words, that tells if this test is on the scope of accreditation of the laboratory, as
    /// assessed when the run started (<see cref="AccreditationScope.Assess"/>): "Within the scope …", "NOT covered
    /// … and why", or that no scope is configured. The report prints it. Caffeinated EMC never implies
    /// accreditation for a test that the scope does not cover. Empty on records from before the statement existed.
    /// </summary>
    public string ScopeStatement { get; set; } = "";

    /// <summary>"" for a test; <see cref="PreCheckPurpose"/> for a pre-test check of the system (S-15), which tests no EUT.</summary>
    public string Purpose { get; set; } = "";
    public const string PreCheckPurpose = "pre-test check";
    public bool IsPreCheck => Purpose == PreCheckPurpose;

    /// <summary>What was tested, for whom, against which criterion (R-9) — entered before the run.</summary>
    public RunDetails Details { get; set; } = new();

    /// <summary>Antenna, distance and polarisation for every position in every band, as planned (R-9).</summary>
    public List<PositionSetup> PositionSetups { get; set; } = new();

    /// <summary>
    /// The judgement of the operator about the EUT for each position, made when the run ended and before
    /// the record closed (R-9): the class on <see cref="ResultScale"/>, if it meets the criterion, and the
    /// reason. Empty if the operator did not make it then (in that case a note on the record contains it).
    /// </summary>
    public List<EutPositionResult> EutResults { get; set; } = new();

    /// <summary>The classification scale that the results use ("IEC 61000-4-3 clause 9", "ISO 11452-1 Annex A (FPSC)").</summary>
    public string ResultScale { get; set; } = "";

    public void Log(string type, string detail) =>
        Events.Add(new SessionEvent(DateTimeOffset.UtcNow, type, detail));

    private static string ResolveSoftwareVersion() => SoftwareIdentity.Version;
}
