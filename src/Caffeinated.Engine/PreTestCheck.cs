using Caffeinated.Core;

namespace Caffeinated.Engine;

/// <summary>
/// The pre-test check as a run (roadmap S-15): the plan of the template, cut to the first frequency
/// of each band, CW, at the test level set exactly as the test sets it. It uses the same runner, the
/// same routing, levelling, watchdog and witness probe. Then the field that the probe read gives the
/// verdict.
/// </summary>
public static class PreTestCheck
{
    /// <summary>The thing that the program asks the operator to set up: the "position" of every point of the check.</summary>
    public const string PositionName = "pre-test check — field probe at a point of the uniform field area, EUT not in place";

    /// <summary>The first point of each band (from the first position that runs it), unmodulated.</summary>
    public static SweepPlan PlanFrom(SweepPlan plan) => new()
    {
        Template = plan.Template,
        Snapshot = plan.Snapshot,
        Issues = plan.Issues.ToList(),
        Points = plan.Points
            .GroupBy(p => p.Segment)
            .Select(g => g.First() with
            {
                Position = PositionName,
                Modulation = new Modulation { Enabled = false },
                PeakForwardW = g.First().ExpectedForwardW // CW: the peak is the carrier
            })
            .ToList()
    };

    /// <summary>The verdict of the check for each point: a field reading in the window, and a forward power that the test accepts.</summary>
    public static PreCheckRecord Evaluate(TestSession session, SweepPlan check, IReadOnlyDictionary<string, HardwareSetup> setups,
                                          double windowLowDb = PreCheckWindow.DefaultLowDb, double windowHighDb = PreCheckWindow.DefaultHighDb)
    {
        var record = new PreCheckRecord
        {
            Name = $"{check.Template.Name} {session.StartedAt.ToLocalTime():yyyy-MM-dd HHmm}",
            TemplateName = check.Template.Name,
            SessionId = session.Id,
            PerformedAt = session.StartedAt == default ? DateTimeOffset.UtcNow : session.StartedAt,
            Operator = session.Operator,
            SoftwareVersion = session.SoftwareVersion,
            WindowLowDb = windowLowDb,
            WindowHighDb = windowHighDb
        };
        foreach (var planned in check.Points)
        {
            var setup = setups.TryGetValue(planned.SetupId, out var s) ? s : null;
            var measured = session.Points.FirstOrDefault(p => p.Segment == planned.Segment &&
                                                              Math.Abs(p.FrequencyHz - planned.FrequencyHz) <= planned.FrequencyHz * 1e-9);
            double? field = measured?.FieldVm is { } f && f > 0 && double.IsFinite(f) ? f : null;
            double? deviation = field is { } v && planned.TargetValue > 0 ? 20 * Math.Log10(v / planned.TargetValue) : null;
            var why = measured is null ? "not reached (the check stopped before it)"
                : measured.Verdict is PointVerdict.Fail or PointVerdict.Inconclusive ? $"forward power {measured.Verdict.ToString().ToLowerInvariant()} against the calibration"
                : field is null ? "no field reading — is the probe on and in the field?"
                : deviation < -windowLowDb ? $"more than {windowLowDb:0.#} dB below the target"
                : deviation > windowHighDb ? $"more than {windowHighDb:0.#} dB above the target"
                : "";
            record.Points.Add(new PreCheckPoint(planned.FrequencyHz, planned.Segment, planned.SetupId, setup?.Name ?? planned.SetupId,
                setup?.ContentHash() ?? "", planned.TargetValue, field, measured?.MeasuredForwardW ?? 0, deviation, why.Length == 0, why));
        }
        return record;
    }
}
