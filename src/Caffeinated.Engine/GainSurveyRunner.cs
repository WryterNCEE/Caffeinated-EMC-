using Caffeinated.Core;
using Caffeinated.Drivers;

namespace Caffeinated.Engine;

public sealed record GainSurveyProgress(int Index, int Total, string SetupName, double FrequencyHz,
                                        double ForwardW, double ReflectedW, double GainDb);

public sealed class GainSurveyOptions
{
    // A survey is a LOW-LEVEL measurement. −30 dBm into a ~56 dB chain is less than half a watt. The
    // ceiling prevents that a typing error changes a gain measurement into a field exposure. These
    // are bounds, not suggestions: outside them the survey refuses, it does not clamp.
    public const double DefaultDriveDbm = -30.0;
    public const double MaxDriveDbm = -20.0;
    public const double MinDriveDbm = -60.0;

    /// <summary>The one generator level at which the survey measures every point.</summary>
    public double DriveDbm { get; set; } = DefaultDriveDbm;

    /// <summary>
    /// Forward power must increase by a minimum of this value when RF comes on. A dead path does NOT
    /// read zero. The coupler correction increases the noise floor of the meter by 60 dB, and at a low
    /// drive this reads as some tens of dB of "gain" (bench, 2026-09-21: the survey of a full band with
    /// no route gave numbers that looked plausible). The only true test of a path is if it responds to RF.
    /// </summary>
    public double MinRfResponseDb { get; set; } = 10.0;

    public string Operator { get; set; } = "";
    public string SoftwareVersion { get; set; } = "";

    public Func<string, Task>? OperatorPrompt { get; set; }
    public IProgress<GainSurveyProgress>? Progress { get; set; }
    public Action<SessionEvent>? EventSink { get; set; }

    /// <summary>One context for each setup that the plan uses, with the setup Id as the key. Required.</summary>
    public required IReadOnlyDictionary<string, SetupContext> SetupContexts { get; init; }

    /// <summary>The switch unit of the bench, if the setups are routed. The contract is the same as for playback.</summary>
    public ISwitchUnit? SwitchUnit { get; set; }
}

public sealed class GainSurveyResult
{
    /// <summary>completed · halted-by-watchdog · halted-dead-path · cancelled · bus-fault · refused-by-safety</summary>
    public string Outcome { get; set; } = "";
    public string? HaltReason { get; set; }

    /// <summary>One for each setup that the survey completed. A setup that halted before its end gives NO reference:
    /// a partial reference would silently keep the remaining part of the band on the nominal value.</summary>
    public List<GainReference> References { get; } = new();
    public List<SessionEvent> Events { get; } = new();
}

/// <summary>
/// Measures the real gain of each hardware setup that a plan uses, at the frequencies of the plan,
/// at one low CW level (see <see cref="GainReference"/> for the reason). It sets no field and
/// compares with no expectation. There is no expectation at this time, and that is the purpose of
/// the survey. Thus it runs with only the ABSOLUTE limits of the watchdog (amplifier forward and
/// reflected ratings) and adds the one check that is necessary for a survey: the forward reading
/// must respond to RF.
///
/// The bench discipline is the same as for playback: the meter units checked at rest, the rack routed
/// by Caffeinated EMC with proof that RF is off, RF off at every boundary that a person touches and on
/// every exit path.
/// </summary>
public sealed class GainSurveyRunner
{
    private readonly IGenerator _generator;
    private readonly IPowerMeter _meter;
    private readonly Watchdog _watchdog;
    private readonly GainSurveyOptions _options;

    public GainSurveyRunner(IGenerator generator, IPowerMeter meter, Watchdog watchdog, GainSurveyOptions options)
    {
        _generator = generator;
        _meter = meter;
        _watchdog = watchdog;
        _options = options;
    }

    public async Task<GainSurveyResult> RunAsync(SweepPlan plan, CancellationToken ct = default)
    {
        Invariant.ForThisFlow(); // the reference and its events have the same text on each PC (R-4)
        // the same gate as playback: if a plan cannot run, the survey also cannot use it (its
        // errors include a route that does not compose and a setup with nothing bound)
        // …but not the error that a linearity record clears: the lab surveys and checks linearity BEFORE the run
        var blocking = plan.Issues.Where(i => i.Severity == IssueSeverity.Error && !LinearityRunner.IsLinearityGap(i)).ToList();
        if (blocking.Count > 0)
            throw new InvalidOperationException(
                "The sweep plan has validation errors:\n  " + string.Join("\n  ", blocking.Select(i => i.Message)));

        var result = new GainSurveyResult();
        void Log(string type, string detail)
        {
            var e = new SessionEvent(DateTimeOffset.UtcNow, type, detail);
            result.Events.Add(e);
            _options.EventSink?.Invoke(e);
        }

        // refused, never clamped: a survey that silently ran at a level different from the requested
        // level would write the incorrect drive into every reference
        var drive = _options.DriveDbm;
        if (!double.IsFinite(drive) || drive < GainSurveyOptions.MinDriveDbm || drive > GainSurveyOptions.MaxDriveDbm)
            throw new ArgumentOutOfRangeException(nameof(GainSurveyOptions.DriveDbm), drive,
                $"survey drive must be {GainSurveyOptions.MinDriveDbm} to {GainSurveyOptions.MaxDriveDbm} dBm");

        // the items to survey: every setup that the plan uses, in plan order, each at its own frequencies
        // one time (positions and polarizations use the same frequencies again through the same chain)
        var bands = plan.Points
            .GroupBy(p => p.SetupId)
            .Select(g => (SetupId: g.Key, Frequencies: g.Select(p => p.FrequencyHz).Distinct().OrderBy(hz => hz).ToList()))
            .ToList();
        foreach (var band in bands)
            if (!_options.SetupContexts.ContainsKey(band.SetupId))
                throw new InvalidOperationException($"Gain survey: no setup context for setup id '{band.SetupId}'");
        var total = bands.Sum(b => b.Frequencies.Count);

        var halted = false;
        void OnTripped(TripLevel level, string reason)
        {
            if (level < TripLevel.RfOff) { Log($"watchdog.{level}", reason); return; }
            halted = true;
            result.HaltReason = reason;
            RfSafety.CutOnTrip(_generator, Log, level, reason); // set RF to off at the trip, then record the trip
        }
        _watchdog.Tripped += OnTripped;
        double? inFlightHz = null;

        Log("survey.start", $"template '{plan.Template.Name}': {bands.Count} setup(s), {total} frequencies, CW at {drive:0.0#} dBm");

        // the one start sequence that every run uses (E-14). The session releases its subscriptions at the end
        using var bench = new BenchSession(_generator, _meter, Log, "the survey", _options.SwitchUnit);
        try
        {
            bench.Start(Modulation.Cw()); // a survey is CW: the reading of a meter is too high for an AM carrier
            foreach (var identity in bench.Identities) Log("survey.instrument", identity);

            if (_options.OperatorPrompt is not null)
                await _options.OperatorPrompt(
                    $"GAIN SURVEY — a low-level CW sweep ({drive:0.0#} dBm at the generator) through each band of " +
                    $"'{plan.Template.Name}'. The antenna radiates during the sweep. Close the chamber. Make sure that no person is in the chamber. " +
                    "Put the amplifier in Operate, with its gain at the setting that you use for tests. Confirm when you are ready.");
            ct.ThrowIfCancellationRequested();

            var index = 0;
            var firstBand = true;
            foreach (var band in bands)
            {
                if (halted) break;
                var bandEvents = result.Events.Count; // the provenance of this band starts here
                var context = _options.SetupContexts[band.SetupId];
                var setup = context.Setup;

                _watchdog.SetLimits(context.MaxReflectedW, context.MaxForwardW);
                Log("segment.setup", context.Describe());
                bench.EnterSetup(setup, runStart: firstBand); // RF is off, the route is set with proof, the units are checked on this path

                if (!firstBand && _options.OperatorPrompt is not null)
                    await _options.OperatorPrompt(
                        $"BAND CHANGE — next: setup '{setup.Name}'" +
                        (setup.IsRouted ? " (Caffeinated EMC set the signal path, RF is off)" : " — change the signal path manually") +
                        ". Make sure that the amplifier for this band is in Operate. Confirm when you are ready.");
                ct.ThrowIfCancellationRequested();
                firstBand = false;

                double ReadForward(double hz) => context.Corrections.ForwardW(_meter.ReadChannelW(setup.ForwardChannel), hz);
                double ReadReflected(double hz) => setup.ReflectedChannel == 0 ? 0.0
                    : context.Corrections.ReflectedW(_meter.ReadChannelW(setup.ReflectedChannel), hz);

                // the reading of this path with no signal in it: the reference for "responds to RF"
                _generator.SetFrequencyHz(band.Frequencies[0]);
                _generator.SetLevelDbm(drive);
                var floorW = Math.Max(ReadForward(band.Frequencies[0]), 0.0);
                Log("survey.floor", $"setup '{setup.Name}': forward reads {LinkedPowerEntry.Both(Math.Max(floorW, 1e-15))} with RF off");

                var reference = new GainReference
                {
                    Name = $"{setup.Name} gain {DateTime.Now:yyyy-MM-dd HHmm}",
                    SetupHash = setup.ContentHash(),
                    SetupName = setup.Name,
                    PerformedAt = DateTimeOffset.UtcNow,
                    Operator = _options.Operator,
                    SoftwareVersion = _options.SoftwareVersion,
                    DriveDbm = drive
                };

                ct.ThrowIfCancellationRequested();
                _generator.SetRf(true);
                foreach (var hz in band.Frequencies)
                {
                    ct.ThrowIfCancellationRequested();
                    index++;
                    inFlightHz = hz;
                    _generator.SetFrequencyHz(hz);

                    var fwd = ReadForward(hz);
                    var refl = ReadReflected(hz);
                    _watchdog.Feed(fwd, refl);
                    if (halted) break;

                    var responseDb = fwd > 0 && floorW > 0 ? 10.0 * Math.Log10(fwd / floorW)
                                   : fwd > 0 ? double.PositiveInfinity : double.NegativeInfinity;
                    if (responseDb < _options.MinRfResponseDb)
                    {
                        halted = true;
                        result.Outcome = "halted-dead-path";
                        result.HaltReason =
                            $"{hz / 1e6:F3} MHz: the forward reading does not respond to RF — {LinkedPowerEntry.Both(Math.Max(fwd, 1e-15))} with RF on " +
                            $"against {LinkedPowerEntry.Both(Math.Max(floorW, 1e-15))} with it off (needs +{_options.MinRfResponseDb:0.#} dB). Nothing is " +
                            "reaching the forward coupler, or the meter is not looking at it. Check, in this order: the signal path " +
                            "(Hardware Setups shows what the switch unit is set to), the amplifier (Operate, not Standby; no fault " +
                            "lamp), then the cables and the forward coupler port. No reference was written for this setup.";
                        Log("survey.deadpath", result.HaltReason);
                        break;
                    }

                    var gainDb = Rf.WToDbm(fwd) - drive;
                    reference.Points.Add(new GainPoint(hz, gainDb, fwd));
                    _options.Progress?.Report(new GainSurveyProgress(index, total, setup.Name, hz, fwd, refl, gainDb));
                }
                _generator.SetRf(false);
                inFlightHz = null;

                if (!halted)
                {
                    // the instruments, the route and the floor reading, as logged, go into the file.
                    // These are the instruments, as connected one time for the survey, and the route, setup and
                    // floor of THIS band. The route of an earlier band is not the provenance of this reference
                    reference.Provenance.AddRange(result.Events
                        .Select((e, i) => (e, i))
                        .Where(x => x.e.Type is "survey.start" or "survey.instrument" or "switch.init" ||
                                    (x.i >= bandEvents && x.e.Type is "switch.route" or "segment.setup" or "survey.floor"))
                        .Select(x => $"{x.e.At.LocalDateTime:yyyy-MM-dd HH:mm:ss}  {x.e.Type}: {x.e.Detail}"));
                    result.References.Add(reference);
                    var gains = reference.Points.Select(p => p.GainDb).ToList();
                    Log("survey.setup.done",
                        $"setup '{setup.Name}': {reference.Points.Count} frequencies, gain {gains.Min():F2} to {gains.Max():F2} dB " +
                        $"(max forward {LinkedPowerEntry.Both(reference.MaxSurveyedForwardW)})");
                }
            }

            if (result.Outcome.Length == 0)
                result.Outcome = halted ? "halted-by-watchdog" : "completed";
        }
        catch (OperationCanceledException)
        {
            result.Outcome = "cancelled";
            Log("survey.cancelled", "operator cancellation");
        }
        catch (Exception ex) when (ex is BusFaultException or TransportException)
        {
            result.Outcome = "bus-fault";
            result.HaltReason = ex.Message;
            Log("bus.fault", inFlightHz is { } hz ? $"{ex.Message} (at {hz / 1e6:F3} MHz)" : ex.Message);
        }
        catch (SafetyException ex) when (ct.IsCancellationRequested)
        {
            result.Outcome = "cancelled";
            Log("survey.cancelled", $"operator cancellation (RF KILL): {ex.Message}");
        }
        catch (SafetyException ex)
        {
            result.Outcome = "refused-by-safety";
            result.HaltReason = ex.Message;
            Log("run.refused", ex.Message);
        }
        catch (ScpiException ex)
        {
            result.Outcome = "instrument-rejected";
            result.HaltReason = ex.Message;
            Log("run.error", ex.Message);
        }
        catch (Exception ex)
        {
            result.Outcome = "error";
            result.HaltReason = ex.Message;
            Log("run.error", $"{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            RfSafety.OffOrEscalate(_generator, Log, "end of survey");
            _watchdog.Tripped -= OnTripped;
            Log("survey.end", $"outcome: {result.Outcome}, references: {result.References.Count}");
        }

        return result;
    }
}
