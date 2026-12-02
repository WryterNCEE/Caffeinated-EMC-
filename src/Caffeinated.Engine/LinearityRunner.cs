using Caffeinated.Core;
using Caffeinated.Drivers;

namespace Caffeinated.Engine;

public sealed record LinearityProgress(int Index, int Total, string SetupName, double FrequencyHz, double DriveDbm, double ForwardW, double DeviationDb);

public sealed class LinearityOptions
{
    /// <summary>D.4.2.2: 1 dB steps.</summary>
    public double StepDb { get; set; } = 1.0;

    /// <summary>At the first step, forward power must increase to at least this far above the RF-off floor. If not, the path is dead.</summary>
    public double MinRfResponseDb { get; set; } = 10.0;

    public string Operator { get; set; } = "";
    public string SoftwareVersion { get; set; } = "";
    public Func<string, Task>? OperatorPrompt { get; set; }
    public IProgress<LinearityProgress>? Progress { get; set; }
    public Action<SessionEvent>? EventSink { get; set; }

    /// <summary>One context for each setup that the plan uses, keyed by setup Id. Required.</summary>
    public required IReadOnlyDictionary<string, SetupContext> SetupContexts { get; init; }

    /// <summary>The switch unit of the bench if the setups are routed. The contract is the same as for playback.</summary>
    public ISwitchUnit? SwitchUnit { get; set; }
}

public sealed class LinearityResult
{
    /// <summary>completed · halted-by-watchdog · halted-dead-path · cancelled · bus-fault · refused-by-safety · error</summary>
    public string Outcome { get; set; } = "";
    public string? HaltReason { get; set; }

    /// <summary>One record for each setup that the check measured to the end, passed or failed: a failed record is also evidence. A setup that halted before the end gives no record.</summary>
    public List<LinearityRecord> Records { get; } = new();
    public List<SessionEvent> Events { get; } = new();
}

/// <summary>
/// IEC 61000-4-3:2020 Annex D.4.2, run for the setups that a template uses (roadmap S-3). At the
/// lowest, middle and highest of the test frequencies of each setup, the check steps the generator in
/// 1 dB steps through the forward-power range that the test will make. That range goes from its lowest
/// carrier less the modulation trough to its highest carrier plus the modulation peak (D.4.2.1). The
/// check records the forward power at every step.
/// It never makes more than the peak of the test itself (+1 dB, one step): the drive range comes from
/// the drive and expectation of the plan itself, the watchdog holds every step to the ratings of the
/// amplifier, and a ladder stops at the first reading beyond the range.
/// </summary>
public sealed class LinearityRunner
{
    private readonly IGenerator _generator;
    private readonly IPowerMeter _meter;
    private readonly Watchdog _watchdog;
    private readonly LinearityOptions _options;

    public LinearityRunner(IGenerator generator, IPowerMeter meter, Watchdog watchdog, LinearityOptions options)
    {
        _generator = generator;
        _meter = meter;
        _watchdog = watchdog;
        _options = options;
    }

    public async Task<LinearityResult> RunAsync(SweepPlan plan, CancellationToken ct = default)
    {
        Invariant.ForThisFlow();
        if (!plan.IsRunnable && plan.Issues.Any(i => i.Severity == IssueSeverity.Error && !IsLinearityGap(i)))
            throw new InvalidOperationException(
                "The sweep plan has validation errors:\n  " +
                string.Join("\n  ", plan.Issues.Where(i => i.Severity == IssueSeverity.Error && !IsLinearityGap(i)).Select(i => i.Message)));
        if (!(_options.StepDb > 0) || _options.StepDb > 3)
            throw new ArgumentOutOfRangeException(nameof(LinearityOptions.StepDb), _options.StepDb, "the ladder step must be 0 to 3 dB (D.4.2.2: 1 dB)");

        var result = new LinearityResult();
        void Log(string type, string detail)
        {
            var e = new SessionEvent(DateTimeOffset.UtcNow, type, detail);
            result.Events.Add(e);
            _options.EventSink?.Invoke(e);
        }

        // for each setup: its points, the output range that the check must show as linear for them, and three evaluation frequencies
        var bands = plan.Points.GroupBy(p => p.SetupId).Select(g =>
        {
            var pts = g.ToList();
            var (minW, maxW) = LinearityRecord.OutputRange(pts.Select(p => (p.ExpectedForwardW, p.Modulation)));
            var freqs = pts.Select(p => p.FrequencyHz).Distinct().OrderBy(f => f).ToList();
            var mid = Math.Sqrt(freqs[0] * freqs[^1]);
            var eval = new[] { freqs[0], freqs.MinBy(f => Math.Abs(Math.Log(f / mid))), freqs[^1] }.Distinct().ToList();
            return (SetupId: g.Key, Points: pts, MinW: minW, MaxW: maxW, Eval: eval);
        }).ToList();
        foreach (var band in bands)
            if (!_options.SetupContexts.ContainsKey(band.SetupId))
                throw new InvalidOperationException($"Linearity check: no setup context for setup id '{band.SetupId}'");
        var total = bands.Sum(b => b.Eval.Count);

        var halted = false;
        void OnTripped(TripLevel level, string reason)
        {
            if (level < TripLevel.RfOff) { Log($"watchdog.{level}", reason); return; }
            halted = true;
            result.HaltReason = reason;
            RfSafety.CutOnTrip(_generator, Log, level, reason); // RF off at the trip, then the record of it
        }
        _watchdog.Tripped += OnTripped;
        double? inFlightHz = null;
        var ceiling = (_generator as ScpiInstrument)?.Profile.Limits.MaxDriveDbm;

        Log("linearity.start", $"template '{plan.Template.Name}': {bands.Count} setup(s), {total} frequencies, {_options.StepDb:0.#} dB steps (IEC 61000-4-3 Annex D.4.2)");
        // the one start sequence that every run shares (E-14); the run releases its subscriptions at the end
        using var bench = new BenchSession(_generator, _meter, Log, "the linearity check", _options.SwitchUnit);
        try
        {
            bench.Start(Modulation.Cw()); // the ladder is CW: a meter reads a modulated carrier differently
            foreach (var identity in bench.Identities) Log("linearity.instrument", identity);

            if (_options.OperatorPrompt is not null)
                await _options.OperatorPrompt(
                    $"LINEARITY CHECK (IEC 61000-4-3 Annex D) — CW ladders in {_options.StepDb:0.#} dB steps up to the modulation peak of the test, " +
                    $"at three frequencies of each band of '{plan.Template.Name}'. The antenna radiates at test power during the check. Close the chamber. " +
                    "Make sure that no person is in the chamber. Put the amplifier in Operate, with its gain at the setting that you use for tests. Confirm when you are ready.");
            ct.ThrowIfCancellationRequested();

            var index = 0;
            var firstBand = true;
            foreach (var band in bands)
            {
                if (halted) break;
                var bandEvents = result.Events.Count;
                var context = _options.SetupContexts[band.SetupId];
                var setup = context.Setup;

                _watchdog.SetLimits(context.MaxReflectedW, context.MaxForwardW);
                Log("segment.setup", context.Describe());
                bench.EnterSetup(setup, runStart: firstBand); // RF is off, the route is set under proof, the units are checked on this path
                if (!firstBand && _options.OperatorPrompt is not null)
                    await _options.OperatorPrompt($"BAND CHANGE — next: setup '{setup.Name}'" +
                        (setup.IsRouted ? " (Caffeinated EMC set the signal path, RF is off)" : " — change the signal path manually") +
                        ". Make sure that the amplifier for this band is in Operate. Confirm when you are ready.");
                ct.ThrowIfCancellationRequested();
                firstBand = false;

                double ReadForward(double hz) => context.Corrections.ForwardW(_meter.ReadChannelW(setup.ForwardChannel), hz);
                double ReadReflected(double hz) => setup.ReflectedChannel == 0 ? 0.0
                    : context.Corrections.ReflectedW(_meter.ReadChannelW(setup.ReflectedChannel), hz);

                var record = new LinearityRecord
                {
                    Name = $"{setup.Name} linearity {DateTime.Now:yyyy-MM-dd HHmm}",
                    SetupHash = setup.ContentHash(),
                    SetupName = setup.Name,
                    PerformedAt = DateTimeOffset.UtcNow,
                    Operator = _options.Operator,
                    SoftwareVersion = _options.SoftwareVersion,
                    StepDb = _options.StepDb,
                    RequestedMinW = band.MinW,
                    RequestedMaxW = band.MaxW
                };
                var deadPath = false;

                foreach (var hz in band.Eval)
                {
                    if (halted || deadPath) break;
                    ct.ThrowIfCancellationRequested();
                    index++;
                    inFlightHz = hz;
                    // the drive for the range, from the drive and expectation of the plan itself nearest this frequency
                    var near = band.Points.MinBy(p => Math.Abs(Math.Log(p.FrequencyHz / hz)))!;
                    var gainDb = Rf.WToDbm(near.ExpectedForwardW) - near.GeneratorLevelDbm;
                    var dMin = Rf.WToDbm(band.MinW) - gainDb;
                    var dMax = Rf.WToDbm(band.MaxW) - gainDb;
                    if (ceiling is { } c && dMax > c) { Log("linearity.ceiling", $"{hz / 1e6:F3} MHz: the range needs {dMax:F2} dBm; the generator ceiling {c:F2} dBm ends the ladder there"); dMax = c; }

                    _generator.SetRf(false);
                    _generator.SetLevelDbm(dMin);       // set the lowest step before the frequency changes or RF comes on
                    _generator.SetFrequencyHz(hz);
                    var floorW = Math.Max(ReadForward(hz), 0.0);
                    ct.ThrowIfCancellationRequested();
                    _generator.SetRf(true);

                    var ladder = new LinearityFrequency { FrequencyHz = hz };
                    var drives = new List<double>();
                    for (var d = dMin; d < dMax - 0.01; d += _options.StepDb) drives.Add(d);
                    drives.Add(dMax);
                    foreach (var d in drives)
                    {
                        ct.ThrowIfCancellationRequested();
                        _generator.SetLevelDbm(d);
                        var fwd = ReadForward(hz);
                        _watchdog.Feed(fwd, ReadReflected(hz));
                        if (halted) break;
                        if (ladder.Steps.Count == 0)
                        {
                            var responseDb = fwd > 0 && floorW > 0 ? 10 * Math.Log10(fwd / floorW) : fwd > 0 ? double.PositiveInfinity : double.NegativeInfinity;
                            if (responseDb < _options.MinRfResponseDb)
                            {
                                deadPath = true;
                                result.Outcome = "halted-dead-path";
                                result.HaltReason = $"{hz / 1e6:F3} MHz: forward power does not respond to RF ({LinkedPowerEntry.Both(Math.Max(fwd, 1e-15))} " +
                                                    $"against {LinkedPowerEntry.Both(Math.Max(floorW, 1e-15))} with RF off) — no record was written for '{setup.Name}'";
                                Log("linearity.deadpath", result.HaltReason);
                                break;
                            }
                        }
                        ladder.Steps.Add(new LinearityStep(d, fwd));
                        var dev = ladder.Steps.Count > 1 ? ladder.Steps[^1].GainDb - ladder.Steps[0].GainDb : 0;
                        _options.Progress?.Report(new LinearityProgress(index, total, setup.Name, hz, d, fwd, dev));
                        // never more than one step beyond the peak of the test itself: a chain that gives more
                        // power than planned stops here
                        if (fwd > band.MaxW * Math.Pow(10, _options.StepDb / 10)) { Log("linearity.top", $"{hz / 1e6:F3} MHz: forward {fwd:F2} W passed the test's peak — ladder ended"); break; }
                    }
                    _generator.SetRf(false);
                    _generator.SetLevelDbm(RfSafety.ParkLevelDbm);
                    if (!halted && !deadPath)
                    {
                        record.Frequencies.Add(ladder);
                        Log(ladder.MaxDeviationDb <= record.CriterionDb ? "linearity.frequency" : "linearity.frequency.failed",
                            $"{hz / 1e6:F3} MHz: {ladder.Steps.Count} steps, {ladder.Steps[0].DriveDbm:F2} to {ladder.Steps[^1].DriveDbm:F2} dBm, " +
                            $"gain deviation {ladder.MaxDeviationDb:F2} dB (criterion ±{record.CriterionDb:0.#} dB)");
                    }
                }
                inFlightHz = null;

                if (!halted && !deadPath)
                {
                    record.Provenance.AddRange(result.Events.Select((e, i) => (e, i))
                        .Where(x => x.e.Type is "linearity.start" or "linearity.instrument" or "switch.init" ||
                                    (x.i >= bandEvents && x.e.Type is "switch.route" or "segment.setup" or "linearity.ceiling"))
                        .Select(x => $"{x.e.At.LocalDateTime:yyyy-MM-dd HH:mm:ss}  {x.e.Type}: {x.e.Detail}"));
                    result.Records.Add(record);
                    Log(record.Passed ? "linearity.setup.passed" : "linearity.setup.failed", $"setup '{setup.Name}': {record.Summary}");
                }
                if (deadPath) break;
            }
            if (result.Outcome.Length == 0) result.Outcome = halted ? "halted-by-watchdog" : "completed";
        }
        catch (OperationCanceledException) { result.Outcome = "cancelled"; Log("linearity.cancelled", "operator cancellation"); }
        catch (Exception ex) when (ex is BusFaultException or TransportException)
        {
            result.Outcome = "bus-fault"; result.HaltReason = ex.Message;
            Log("bus.fault", inFlightHz is { } hz ? $"{ex.Message} (at {hz / 1e6:F3} MHz)" : ex.Message);
        }
        catch (SafetyException ex) when (ct.IsCancellationRequested) { result.Outcome = "cancelled"; Log("linearity.cancelled", $"RF KILL: {ex.Message}"); }
        catch (SafetyException ex) { result.Outcome = "refused-by-safety"; result.HaltReason = ex.Message; Log("run.refused", ex.Message); }
        catch (Exception ex) { result.Outcome = "error"; result.HaltReason = ex.Message; Log("run.error", $"{ex.GetType().Name}: {ex.Message}"); }
        finally
        {
            RfSafety.OffOrEscalate(_generator, Log, "end of linearity check");
            _watchdog.Tripped -= OnTripped;
            Log("linearity.end", $"outcome: {result.Outcome}, records: {result.Records.Count}");
        }
        return result;
    }

    /// <summary>The one plan error that this check exists to clear: the check can run a plan that the program refuses only because its record is missing.</summary>
    public static bool IsLinearityGap(PlanIssue issue) => issue.Message.Contains(SweepPlanBuilder.LinearityGapMarker, StringComparison.Ordinal);
}
