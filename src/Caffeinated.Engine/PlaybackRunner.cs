using Caffeinated.Core;
using Caffeinated.Drivers;

namespace Caffeinated.Engine;

/// <summary>Live progress for UIs: one report for each completed point.</summary>
public sealed record PlaybackProgress(
    int Index,
    int Total,
    PlannedPoint Point,
    double ForwardW,
    double ReflectedW,
    PointVerdict Verdict)
{
    /// <summary>The CW reading of the witness probe in V/m; null = no probe or no reading.</summary>
    public double? FieldVm { get; init; }

    /// <summary>The reading of the EUT monitors during the dwell (NotMonitored if the template has none).</summary>
    public EutVerdict Eut { get; init; } = EutVerdict.NotMonitored;

    /// <summary>The generator drive at which the point ran (after levelling), dBm.</summary>
    public double? DriveDbm { get; init; }
}

public sealed class PlaybackOptions
{
    /// <summary>Forward power can drift this far (dB) from the cal expectation before the point is Degraded.</summary>
    public double ForwardToleranceDb { get; set; } = 1.0;

    /// <summary>
    /// The software levelling window (dB): substitution stops the adjustment of the drive when
    /// forward power is this near to that of the calibration. IEC 61000-4-3 Annex J lists it as an
    /// uncertainty contribution of the level setting and of the test.
    /// </summary>
    public double LevellingToleranceDb { get; set; } = 0.2;

    /// <summary>The runner calls it at position/segment boundaries; it completes after the operator acts (§4b.5).</summary>
    public Func<string, Task>? OperatorPrompt { get; set; }

    /// <summary>The same prompt with the point that it is for (its position and band draw the picture). If it is set, the runner uses it and not <see cref="OperatorPrompt"/>.</summary>
    public Func<PlaybackWhere, string, Task>? PositionPrompt { get; set; }

    /// <summary>Live progress for each point (Progress&lt;T&gt; marshals to the UI thread).</summary>
    public IProgress<PlaybackProgress>? Progress { get; set; }

    /// <summary>Where each point is, as it occurs: prompt, setting, RF on and verified, the dwell, the judging (the Now panel; <see cref="PlaybackWhere"/>).</summary>
    public IProgress<PlaybackWhere>? Where { get; set; }

    /// <summary>Every session event when the run logs it: the live event feed of the UI.</summary>
    public Action<SessionEvent>? EventSink { get; set; }

    /// <summary>Every recorded point, immediately: the feed of the crash-safe journal (§8.1).</summary>
    public Action<PointResult>? PointSink { get; set; }

    /// <summary>Every threshold that the search records, immediately. It goes into the journal the same as a point.</summary>
    public Action<ThresholdResult>? ThresholdSink { get; set; }

    /// <summary>
    /// One time, when the header of the session is complete: start time, setup hash, readiness
    /// notes and the instrument manifest. That is after every instrument answered and before the
    /// first point. The journal keeps it so that a record recovered after a crash contains them (R-9).
    /// </summary>
    public Action<TestSession>? HeaderSink { get; set; }

    /// <summary>
    /// EUT monitor channels (P1.5, §10), sampled one time for each dwell. The runner owns their
    /// lifecycle: Start after instrument connect, Dispose on every exit path.
    /// </summary>
    public IReadOnlyList<IMonitorChannel> Monitors { get; set; } = Array.Empty<IMonitorChannel>();

    /// <summary>
    /// Watchdog v1 (P1): read the generator error queue after every point and log its
    /// contents. The bench SML03 accumulates "Output unleveled; OPU3" errors. When the run
    /// shows them for each point, a mystery becomes evidence.
    /// </summary>
    public bool PollGeneratorErrors { get; set; } = true;

    /// <summary>
    /// One context for each hardware setup that the plan uses, keyed by setup Id (§8.1 band-segment
    /// swaps). When the <see cref="PlannedPoint.SetupId"/> of a point changes, the runner sets RF
    /// to off, loads the meter channels, path corrections and amplifier limits of that setup, and
    /// says so in the operator prompt. Null = a single-setup run on the setup of the constructor.
    /// </summary>
    public IReadOnlyDictionary<string, SetupContext>? SetupContexts { get; set; }

    /// <summary>
    /// The switch unit of the bench, if the setups are routed (<see cref="HardwareSetup.IsRouted"/>).
    /// The runner connects it, sets the paths of the first setup before the first point and the
    /// paths of the next setup at every band boundary. RF is always off for this, and the runner
    /// always logs it. Without it a rack stays on the path that the last software set, whatever
    /// that path is. The bench measured this as a dead low band, because a full EMC32 80M–3GHz run
    /// stops on the 1–3 GHz path.
    /// </summary>
    public ISwitchUnit? SwitchUnit { get; set; }

    /// <summary>
    /// An independent field probe: the WITNESS. Playback is open-loop by design (it plays a
    /// cal table back and trusts it). A probe in the chamber says what that level really
    /// produced, for each point, CW, recorded as <see cref="PointResult.FieldVm"/>. It never steers
    /// the level and never changes a verdict. A witness that is not ready stops the run before
    /// RF: an operator who set up a witness wants its numbers, not a sweep without them.
    /// </summary>
    public IFieldProbe? FieldProbe { get; set; }

    /// <summary>
    /// The clock the dwells are timed by: the watched dwell's samples and its end, and the threshold search's dwells.
    /// The PC's own clock unless a test supplies one it moves by hand, so a test of the dwell watch says what
    /// happened at second 2 of a 4 s dwell however loaded the PC running it is. Every trip, cut and read-back
    /// is the same on either clock; only the waiting between samples comes from here.
    /// </summary>
    public TimeProvider Time { get; set; } = TimeProvider.System;
}

/// <summary>
/// Executes a validated sweep plan in playback mode (substitution): it sets the
/// generator from the cal table, monitors forward/reflected power, dwells and records.
/// RF is off at every boundary that a person touches and after every exit path.
/// </summary>
public sealed class PlaybackRunner
{
    private readonly IGenerator _generator;
    private readonly IPowerMeter _meter;
    private readonly HardwareSetup _setup;
    private readonly Watchdog _watchdog;
    private readonly PlaybackOptions _options;
    private readonly PathCorrections _corrections;
    private readonly System.Collections.Concurrent.ConcurrentQueue<(string Note, double Hz, string? Position, bool Fail)> _marks = new();
    /// <summary>The current point, so that a mark gets the stamp of the point at which the operator pressed it (set at the top of each point; null position = before the first point).</summary>
    private (double Hz, string? Position) _inFlight;

    public PlaybackRunner(IGenerator generator, IPowerMeter meter, HardwareSetup setup,
                          Watchdog watchdog, PlaybackOptions? options = null,
                          PathCorrections? corrections = null)
    {
        _generator = generator;
        _meter = meter;
        _setup = setup;
        _watchdog = watchdog;
        _options = options ?? new PlaybackOptions();
        _corrections = corrections ?? PathCorrections.None;
    }

    /// <summary>
    /// Manual EUT-event marking (P1). Any thread can call it at any time during a run.
    /// The runner records the mark at the next point boundary, with the stamp of the frequency
    /// that was in effect when the mark arrived. Marks are observations: they never change a verdict.
    /// </summary>
    public void Mark(string note) =>
        _marks.Enqueue((string.IsNullOrWhiteSpace(note) ? "EUT event observed" : note.Trim(), _inFlight.Hz, _inFlight.Position, false));

    /// <summary>
    /// The operator saw the EUT fail: the current point gets the verdict Fail (as a FailPoint monitor channel would
    /// give it). The threshold search does NOT follow. It judges recovery from the monitors, and the monitors saw
    /// nothing: a "threshold" from it would be a threshold that nobody observed. If the operator presses a mark after
    /// its point got its verdict (during the search, the generator poll or the next position prompt), the runner notes
    /// the mark with its stamp, and the record of that point does not change. Any thread can call it during a run.
    /// </summary>
    public void MarkFail(string note) =>
        _marks.Enqueue((string.IsNullOrWhiteSpace(note) ? "EUT failed (operator)" : note.Trim(), _inFlight.Hz, _inFlight.Position, true));

    public async Task<TestSession> RunAsync(SweepPlan plan, TestSession session, CancellationToken ct = default)
    {
        Invariant.ForThisFlow(); // every event that this run records reads the same on any PC (R-4)
        if (!plan.IsRunnable)
            throw new InvalidOperationException(
                "The sweep plan has validation errors:\n  " +
                string.Join("\n  ", plan.Issues.Where(i => i.Severity == IssueSeverity.Error).Select(i => i.Message)));

        void Log(string type, string detail)
        {
            session.Log(type, detail);
            _options.EventSink?.Invoke(session.Events[^1]);
        }

        void RecordThreshold(ThresholdResult threshold)
        {
            session.Thresholds.Add(threshold);
            _options.ThresholdSink?.Invoke(threshold);
        }

        var template = plan.Template;
        var halted = false;
        string? rejectedSetting = null;   // the generator refused a setting: the run halts, and never keys RF on that setting
        // a named handler, so that finally can unsubscribe it. A reused Watchdog must not
        // accumulate handlers that are closed over stale run state
        void OnTripped(TripLevel level, string reason)
        {
            if (level < TripLevel.RfOff) { Log($"watchdog.{level}", reason); return; }
            halted = true;
            RfSafety.CutOnTrip(_generator, Log, level, reason); // RF off at the trip, then the record of it
        }
        _watchdog.Tripped += OnTripped;

        // the one start sequence that every run shares (E-14): the §8.2 recovery rungs of every
        // instrument, the witness probe and the switch unit included, go into the session log, and
        // the run releases every subscription at the end
        using var bench = new BenchSession(_generator, _meter, Log, "the run", _options.SwitchUnit, _options.FieldProbe);
        double? inFlightHz = null;
        var pointRecorded = false; // the point at inFlightHz is already in the record (a fault after it must not say something different)

        session.StartedAt = DateTimeOffset.UtcNow;
        session.SetupHash = _setup.ContentHash();
        // the readiness issues in force at the start: the issues that the operator accepted, kept with the record
        session.PlanIssues = plan.Issues.Select(i => $"{i.Severity}: {i.Message}").ToList();
        Log("run.start", $"template '{template.Name}', {plan.Points.Count} points, " +
                         $"software {session.SoftwareVersion}");
        // the margins that ACTUALLY apply to this run (those of the watchdog and the runner, not those
        // that a template claims). Thus a session shows if someone made the decision to loosen them
        var held = new SafetyMargins
        {
            OverExpectationTripDb = _watchdog.OverExpectationTripDb,
            UnderExpectationHaltDb = _watchdog.UnderExpectationHaltDb,
            ForwardToleranceDb = _options.ForwardToleranceDb
        };
        Log(held.IsLoosened ? "run.margins.loosened" : "run.margins", held.Describe());
        // how the run sets the level during this test (S-1): the record says which method, for each run
        var levelledPoints = plan.Points.Count(p => p.LevelToForwardW is not null);
        Log("run.levelling",
            levelledPoints == plan.Points.Count && levelledPoints > 0
                ? "every point levelled on forward power to the calibration's recorded value (substitution)"
                : levelledPoints == 0
                    ? "the calibrated generator level is replayed at every point, forward power checked (see the plan notes for why)"
                    : $"{levelledPoints} of {plan.Points.Count} points levelled on forward power; the others replay the generator level (see the plan notes)");
        foreach (var issue in plan.Issues)
            Log($"plan.{issue.Severity}", issue.Message);

        try
        {
            // every band that the plan visits must have its own context. If one is missing, that band
            // would run on the meter channels, corrections and amplifier limits of the previous band
            if (_options.SetupContexts is { } contexts &&
                plan.Points.Select(p => p.SetupId).Where(id => id.Length > 0 && !contexts.ContainsKey(id)).Distinct().ToList() is { Count: > 0 } missing)
                throw new SafetyException(
                    $"there is no setup context for {string.Join(", ", missing)} — the run would use the limits of a different band there. The run did not key RF.");

            // connect and identify every instrument (the manifest), with RF off and the level parked.
            // Arm the signal of the first band OFF and read it back. A band with a signal of its own
            // arms again at its first point, before the CW check of that point (ISO 11452-2: AM to
            // 800 MHz, pulse above). Check the identity of the switch unit and put its relays to rest
            // under proof that RF is off: from here the relay registers are KNOWN. The run sets and
            // checks the route and the units of the meter at each setup below. (An incorrect unit
            // makes every power limit blind and gives no sign.)
            var armed = plan.Points.Count > 0 ? plan.Points[0].Modulation : template.Modulation;
            bench.Start(armed);
            session.InstrumentManifest.AddRange(bench.Identities);
            Log("modulation.armed", armed.Describe());

            // ── field-probe witness (connected and identified above) ──
            var witness = _options.FieldProbe;
            var witnessSilenceLogged = false;
            var witnessLostLogged = false;
            if (witness is not null)
            {
                if (!witness.IsReady)
                    throw new SafetyException(
                        "The field probe that is the witness of this run is not ready (LSProbe: laser off or in its start sequence, " +
                        "or no calibration data for the serial number of this probe). The run did not key RF. Device List → the probe → " +
                        "Probe server: Check, Start server, Laser on (first make sure that the fibres are correctly connected). " +
                        "Or unbind it from the hardware setup to run without a witness.");
                Log("probe.witness", "field probe ready — recording V/m (CW) at every point");
            }

            var monitors = new List<IMonitorChannel>();
            var lastVerdicts = new Dictionary<IMonitorChannel, EutVerdict>();
            foreach (var ch in _options.Monitors)
            {
                try { ch.Start(); monitors.Add(ch); Log("monitor.start", $"{ch.Name} ({ch.Policy})"); }
                catch (Exception ex)
                {
                    // the run does not drop it: every point then reads Inconclusive for it, with the reason
                    Log("monitor.start.failed", $"{ch.Name}: {ex.Message}");
                    monitors.Add(new UnavailableChannel(ch.Name, ch.Policy, $"it did not start ({ex.Message})"));
                }
            }

            _options.HeaderSink?.Invoke(session); // every instrument answered: the header is complete

            string? currentPosition = null;
            string? currentSegment = null;
            var index = 0;

            // the setup in force: a plan that crosses an amplifier boundary changes these at
            // the segment boundary (channels, coupler corrections and limits all belong to a band)
            var setup = _setup;
            var corrections = _corrections;
            string? activeSetupId = null;
            var routed = false;
            var nominalDriftExplained = false;
            double? lastLevelDbm = null;

            double ReadForward(double hz) => corrections.ForwardW(_meter.ReadChannelW(setup.ForwardChannel), hz);
            // channel 0 = this bench has no reflected-power sensor in the path: read nothing,
            // and not a channel that is not there
            double ReadReflected(double hz) => setup.ReflectedChannel == 0 ? 0.0
                : corrections.ReflectedW(_meter.ReadChannelW(setup.ReflectedChannel), hz);

            // the dwell under the watchdog's eye: a sample a second (the last slice runs to the dwell's end) through
            // the same reads and the same trip rules as the read that closes it; a trip raises as any feed does.
            // Timed by the options' clock (the PC's, unless a test moves one by hand)
            var time = _options.Time ?? TimeProvider.System;
            async Task DwellWatchedAsync(double dwellS, double hz, bool modulated, double reference, bool referenceIsNominal, CancellationToken token)
            {
                var started = time.GetTimestamp();
                var total = TimeSpan.FromSeconds(dwellS);
                while (true)
                {
                    var left = total - time.GetElapsedTime(started);
                    if (left <= TimeSpan.Zero) break;
                    await Task.Delay(left < TimeSpan.FromSeconds(1) ? left : TimeSpan.FromSeconds(1), time, token);
                    if (total - time.GetElapsedTime(started) <= TimeSpan.FromMilliseconds(50)) break; // the closing read follows at once
                    var f = ReadForward(hz);
                    var r = ReadReflected(hz);
                    if (!modulated) _watchdog.FeedAgainstExpectation(f, r, reference, referenceIsNominal);
                    else
                    {
                        // with modulation the meter reads the modulated power, not the CW that the cal expects. Thus
                        // the OVER trip of the expectation would be false here (a peak-reading meter sees up to +5 dB).
                        // But a reading far UNDER the CW expectation is a dead path with any modulation, and that is
                        // the fault that this sampling is for
                        _watchdog.Feed(f, r);
                        if (f < reference * Math.Pow(10, -_watchdog.UnderExpectationHaltDb / 10))
                            _watchdog.FeedAgainstExpectation(f, r, reference, referenceIsNominal);
                    }
                    if (halted) break; // tripped: RF is already off (OnTripped); the closing read and the halt follow immediately
                }
            }

            void AnnounceReflected()
            {
                if (setup.ReflectedChannel == 0)
                    Log("reflected.unmonitored",
                        $"setup '{setup.Name}' has no reflected-power channel — the watchdog cannot see a mismatch on this " +
                        "path; forward-power limits still apply, and the amplifier's own protection is the VSWR guard");
            }
            if (_options.SetupContexts is null) AnnounceReflected();

            foreach (var point in plan.Points)
            {
                ct.ThrowIfCancellationRequested();
                if (halted) break;
                index++;
                inFlightHz = point.FrequencyHz;
                pointRecorded = false;
                void Where(PlaybackStage stage, double? drive = null, string note = "") =>
                    _options.Where?.Report(new PlaybackWhere(index, plan.Points.Count, point, stage, drive, template.DwellSeconds, note));

                SetupContext? next = null;
                if (point.SetupId.Length > 0 && point.SetupId != activeSetupId)
                    _options.SetupContexts?.TryGetValue(point.SetupId, out next);

                if (point.Position != currentPosition || point.Segment != currentSegment || next is not null)
                {
                    bench.RfOffForOperator(); // the prompt below says that RF is off: read back first
                    lastLevelDbm = null;

                    var swap = "";
                    if (next is not null)
                    {
                        var firstSetup = activeSetupId is null;
                        setup = next.Setup;
                        corrections = next.Corrections;
                        _watchdog.SetLimits(next.MaxReflectedW, next.MaxForwardW);
                        activeSetupId = point.SetupId;
                        Log("segment.setup", next.Describe());
                        AnnounceReflected();

                        // the FIRST setup is also routed: nothing says that the rack is on the path that
                        // this run must have (that assumption cost a bench morning). RF off and proven off
                        // first, because coaxial relays are switched cold. Then check the units of the meter
                        // on this path, because a band can read different channels through a different sensor
                        var routedText = bench.EnterSetup(setup, runStart: firstSetup);
                        routed = true;
                        if (!firstSetup)
                        {
                            var path = string.Join(" → ", setup.Elements.Select(e => e.Name));
                            swap = routedText.Length > 0
                                ? $"BAND CHANGE — {routedText}Make sure that the amplifier for this band is in Operate. Then: "
                                : $"HARDWARE CHANGE — change the signal path to setup '{setup.Name}'" +
                                  (path.Length > 0 ? $" ({path})" : "") + ". RF is off. Then: ";
                        }
                    }
                    else if (!routed)
                    {
                        bench.EnterSetup(setup, runStart: true); // single-setup run
                        routed = true;
                    }

                    if (point.Position != currentPosition || next is not null || currentPosition is null)
                    {
                        var prompt = $"{swap}Set position '{point.Position}', segment '{point.Segment}' " +
                                     $"(from {point.FrequencyHz / 1e6:F2} MHz) — confirm when you are ready";
                        Log("prompt.shown", prompt);
                        Where(PlaybackStage.Prompt, note: prompt);
                        if (_options.PositionPrompt is not null)
                            await _options.PositionPrompt(new PlaybackWhere(index, plan.Points.Count, point, PlaybackStage.Prompt, null, template.DwellSeconds, prompt), prompt);
                        else if (_options.OperatorPrompt is not null) await _options.OperatorPrompt(prompt);
                        // a Stop or RF KILL that arrived while the prompt was open takes effect before RF
                        ct.ThrowIfCancellationRequested();
                        Log("prompt.acknowledged", $"{point.Position} / {point.Segment}");
                    }
                    else Log("segment.next", $"{point.Segment} from {point.FrequencyHz / 1e6:F2} MHz: same position and setup, no prompt");
                    currentPosition = point.Position;
                    currentSegment = point.Segment;
                }
                // the current point, for the marks of the operator: from here (RF comes on at it next), not from the
                // position prompt. A mark that the operator presses while the prompt is open is about the point before, not this one
                _inFlight = (point.FrequencyHz, point.Position);

                // Substitution method: the forward-power check is a CW measurement. A power
                // meter reads an AM carrier high (average power +1.2 dB at 80 %, more on a
                // peak-responding diode sensor) and a pulsed carrier low (the duty cycle). Thus it is not
                // possible to compare either with a CW cal. Verify unmodulated, then modulate for the dwell.
                var mod = point.Modulation;
                var modulated = mod.Enabled;
                if (!mod.SameAs(armed))
                {
                    _generator.ConfigureModulation(mod);
                    armed = mod;
                    Log("modulation.armed", $"{point.Segment}: {mod.Describe()}");
                }
                if (modulated) _generator.SetModulation(false);

                Where(PlaybackStage.Setting);
                // never radiate a frequency above its own calibrated level: for a step DOWN in level,
                // decrease the level before the frequency change; for a step up, change the frequency first
                if (lastLevelDbm is { } previous && point.GeneratorLevelDbm < previous)
                {
                    _generator.SetLevelDbm(point.GeneratorLevelDbm);
                    _generator.SetFrequencyHz(point.FrequencyHz);
                }
                else
                {
                    _generator.SetFrequencyHz(point.FrequencyHz);
                    _generator.SetLevelDbm(point.GeneratorLevelDbm);
                }
                lastLevelDbm = point.GeneratorLevelDbm;

                // the run asks before RF: if the generator refused a FREQ or POW (-222 "Data out of range" and equivalent
                // errors), the point would radiate at the level that the generator holds, not at the level that the
                // calibration says. A refusal records the point as Inconclusive, the run never keys RF, and the run stops.
                // The run logs the notes of the generator itself (a positive code such as 110 "Output unleveled") and the
                // point continues
                if (_options.PollGeneratorErrors && _generator is ScpiGenerator scpi)
                {
                    var (rejected, notes) = scpi.CheckSetters();
                    foreach (var note in notes) Log("gen.error", $"{point.FrequencyHz / 1e6:F3} MHz: {note}");
                    if (rejected.Count > 0)
                    {
                        rejectedSetting = $"{point.FrequencyHz / 1e6:F3} MHz: the generator refused a setting — {string.Join("; ", rejected)}";
                        halted = true;
                        Log("gen.rejected", rejectedSetting + " — RF was not keyed at this point; the run halts (the point is Inconclusive)");
                        var refused = new PointResult(point.FrequencyHz, point.Position, point.Segment,
                            point.GeneratorLevelDbm, point.ExpectedForwardW, 0, 0, PointVerdict.Inconclusive) { Modulation = mod.Describe() };
                        session.Points.Add(refused);
                        pointRecorded = true;
                        _options.PointSink?.Invoke(refused);
                        _options.Progress?.Report(new PlaybackProgress(index, plan.Points.Count, point, 0, 0, PointVerdict.Inconclusive));
                        break;
                    }
                }
                // the witness compensates its reading for ONE frequency: tell it the frequency before the field exists
                witness?.SetFrequencyHz(point.FrequencyHz);
                ct.ThrowIfCancellationRequested();
                _generator.SetRf(true);
                Where(PlaybackStage.Verifying, point.GeneratorLevelDbm);

                var fwd = ReadForward(point.FrequencyHz);
                var refl = ReadReflected(point.FrequencyHz);
                // at the calibrated drive first: a chain that is far from its calibration trips here, before anything moves
                _watchdog.FeedAgainstExpectation(fwd, refl, point.ExpectedForwardW, point.ExpectedIsNominal);

                // ── substitution (S-1): level on the power meter to the forward power that the calibration
                // recorded. The drive can move at most the trip margin of the template from the calibrated
                // drive and never above the generator ceiling. If more is necessary, the chain changed, and
                // the point says so (Degraded); the loop does not chase it. The run records the drive that it used.
                var driveDbm = point.GeneratorLevelDbm;
                var reference = point.ExpectedForwardW;
                var referenceIsNominal = point.ExpectedIsNominal;
                if (point.LevelToForwardW is { } levelTo && !halted)
                {
                    reference = levelTo;
                    referenceIsNominal = false;
                    var margin = _watchdog.OverExpectationTripDb;
                    var ceiling = (_generator as ScpiInstrument)?.Profile.Limits.MaxDriveDbm;
                    var cap = Math.Min(point.GeneratorLevelDbm + margin, ceiling ?? double.PositiveInfinity);
                    var hz = point.FrequencyHz;
                    var loop = new LevelingLoop(_generator, () =>
                    {
                        if (halted) return double.NaN; // a trip during the loop: stop, never chase
                        var f = ReadForward(hz);
                        var r = ReadReflected(hz);
                        _watchdog.Feed(f, r);      // the watchdog holds every step to the absolute limits
                        refl = r;
                        return halted ? double.NaN : f;
                    }, LeveledKind.ForwardPower, cap) { MaxStepDb = margin, ToleranceDb = _options.LevellingToleranceDb, Guard = () => !halted };
                    // already in the window at the calibrated drive: nothing to adjust, no extra reads
                    var firstErrorDb = fwd > 0 && double.IsFinite(fwd) ? 10.0 * Math.Log10(levelTo / fwd) : double.NaN;
                    if (double.IsFinite(firstErrorDb) && Math.Abs(firstErrorDb) > _options.LevellingToleranceDb)
                    {
                        Where(PlaybackStage.Levelling, point.GeneratorLevelDbm);
                        // start from the corrected drive: the reading at the calibrated drive already says how large the error is
                        var start = Math.Min(point.GeneratorLevelDbm + Math.Clamp(firstErrorDb, -margin, margin), cap);
                        var levelled = loop.Run(levelTo, start, ct);
                        driveDbm = levelled.FinalLevelDbm;
                        if (!halted)
                        {
                            fwd = levelled.AchievedValue > 0 && double.IsFinite(levelled.AchievedValue) ? levelled.AchievedValue : ReadForward(hz);
                            _watchdog.FeedAgainstExpectation(fwd, refl, levelTo, false);
                            Log(levelled.Converged ? "level.adjusted" : "level.unreached",
                                levelled.Converged
                                    ? $"{hz / 1e6:F3} MHz: drive {driveDbm - point.GeneratorLevelDbm:+0.00;-0.00} dB from the calibrated {point.GeneratorLevelDbm:F2} dBm for the recorded {levelTo:F2} W"
                                    : $"{hz / 1e6:F3} MHz: forward {fwd:F2} W after {levelled.Iterations} step(s) — the calibrated {levelTo:F2} W was not " +
                                      $"reached within {margin:0.0#} dB of the calibrated drive{(levelled.CeilingLimited ? " (the drive limit stopped it)" : "")}");
                        }
                    }
                }
                lastLevelDbm = driveDbm;

                // the field, CW, adjacent to the CW forward power: what the chamber really made of
                // the level that the cal table asked for. NaN = no reading → null, never zero.
                double? fieldVm = null;
                if (witness is not null && !halted)
                {
                    // the witness is evidence, not the leveller. If a probe stops answering during the run (its TCP server
                    // is gone, the laser dropped), the run logs it one time and continues without its readings. A bus fault
                    // of the generator or the meter still stops the run as before (the engineer's day, 2026-10-27)
                    double read;
                    try { read = witness.ReadVm(); }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        if (!witnessLostLogged)
                            Log("probe.lost", $"{point.FrequencyHz / 1e6:F3} MHz: the field probe stopped answering ({ex.GetBaseException().Message}) — " +
                                              "the run goes on without its readings from here (logged once per run); the points without one say so");
                        witnessLostLogged = true;
                        read = double.NaN;
                    }
                    if (double.IsNaN(read))
                    {
                        if (!witnessSilenceLogged)
                            Log("probe.noreading",
                                $"{point.FrequencyHz / 1e6:F3} MHz: the field probe returned no reading (NaN) — off, starting up, " +
                                "or outside its calibrated range. Recorded as no reading, not as 0 V/m (logged once per run).");
                        witnessSilenceLogged = true;
                    }
                    else fieldVm = read;
                }

                // the measured CW compared with the AM-peak rating, a moment before the modulation goes on (the plan judged
                // the expected forward power; this is the power that the chain really delivers at this point)
                if (modulated && !halted) _watchdog.FeedModulatedPeak(fwd, mod.PeakPowerFactor);
                if (halted)
                {
                    var inconclusive = new PointResult(point.FrequencyHz, point.Position, point.Segment,
                        driveDbm, reference, fwd, refl, PointVerdict.Inconclusive)
                        { Modulation = mod.Describe() };
                    session.Points.Add(inconclusive);
                    _options.PointSink?.Invoke(inconclusive);
                    _options.Progress?.Report(new PlaybackProgress(
                        index, plan.Points.Count, point, fwd, refl, PointVerdict.Inconclusive));
                    break;
                }

                // ISO 11452-1 constant peak: the calibrated level is the modulated PEAK, so the
                // carrier steps DOWN by the offset before the modulation goes on. The CW check above
                // was made at the calibrated level, and the dwell is never more than that level
                var dwellLevelDbm = driveDbm + mod.CarrierOffsetDb;
                if (mod.CarrierOffsetDb != 0) _generator.SetLevelDbm(dwellLevelDbm);
                if (modulated) _generator.SetModulation(true);
                Where(PlaybackStage.Dwelling, dwellLevelDbm);
                // the watchdog monitors the dwell, not only its ends (rule 2): a disconnected cable or an amplifier
                // fault in second 1 of a 10 s dwell trips in second 1, not at the read that closes it. One sample
                // each second, through the same reads as the closing read; the closing read stays the recorded value
                await DwellWatchedAsync(template.DwellSeconds, point.FrequencyHz, modulated, reference, referenceIsNominal, ct);
                Where(PlaybackStage.Judging, dwellLevelDbm);

                // end of dwell: unmodulated, this is the recorded measurement (it includes any
                // drift during the dwell); modulated, it only feeds the limits. The CW reading
                // from before the modulation is the reading that can be compared with the cal
                var dwellFwd = ReadForward(point.FrequencyHz);
                var dwellRefl = ReadReflected(point.FrequencyHz);
                if (modulated) _watchdog.Feed(dwellFwd, dwellRefl);
                else _watchdog.FeedAgainstExpectation(dwellFwd, dwellRefl, reference, referenceIsNominal);
                var fwdEnd = modulated ? fwd : dwellFwd;
                var reflEnd = modulated ? refl : dwellRefl;

                // EUT monitor channels: one sample for each dwell; the run logs transitions, the worst verdict wins
                // watchingOnly: a monitor that never started says "Inconclusive" at every sample, and that belongs
                // in the verdict of every point. But it cannot tell the threshold search anything. When the search
                // counted it, every search stopped with "no threshold" on the word of a camera that never watched
                (EutVerdict Worst, bool FailsPoint) SampleMonitors(bool watchingOnly = false)
                {
                    var worst = monitors.Count == 0 ? EutVerdict.NotMonitored : EutVerdict.Ok;
                    var fails = false;
                    foreach (var ch in monitors)
                    {
                        if (watchingOnly && ch is UnavailableChannel) continue;
                        var s = ch.Sample();
                        if (!lastVerdicts.TryGetValue(ch, out var prev) || prev != s.Verdict)
                            Log($"monitor.{s.Verdict.ToString().ToLowerInvariant()}",
                                $"{ch.Name} @ {point.FrequencyHz / 1e6:F3} MHz: {s.Detail}");
                        lastVerdicts[ch] = s.Verdict;
                        if (EutSeverity(s.Verdict) > EutSeverity(worst)) worst = s.Verdict;
                        if (s.Verdict == EutVerdict.Fail && ch.Policy == MonitorPolicy.FailPoint)
                            fails = true;
                    }
                    return (worst, fails);
                }

                var (eut, eutFailsPoint) = SampleMonitors();
                var monitorsFailed = eut == EutVerdict.Fail;
                var operatorFailed = false;
                // the marks of the operator, each with the stamp of where the operator pressed it: an "EUT failed" mark
                // pressed during the dwell of THIS point fails this point. A mark with a different stamp (before the
                // first point, or after its own point got its verdict: during the search, the generator poll, the
                // position prompt) is noted, and the point that it names stays as recorded
                while (_marks.TryDequeue(out var mark))
                {
                    var here = mark.Hz == point.FrequencyHz && mark.Position == point.Position;
                    var where = mark.Position is null ? "before the first point"
                              : here ? $"at {mark.Hz / 1e6:F3} MHz, {mark.Position}"
                              : $"at {mark.Hz / 1e6:F3} MHz, {mark.Position} — after that point was judged; its record stands";
                    Log(mark.Fail ? "eut.fail.operator" : "eut.observation", $"{mark.Note} ({where})");
                    if (mark.Fail && here) { eut = EutVerdict.Fail; eutFailsPoint = true; operatorFailed = true; }
                }

                var driftDb = Math.Abs(10.0 * Math.Log10(Math.Max(fwdEnd, 1e-12) / reference));
                // The tolerance is that of the template, whatever the source of the expectation: a person
                // selects the margins, and the runner never adjusts them. With a NOMINAL expectation
                // that means honest Degraded verdicts where the real chain is away from the one gain
                // figure of EMC32. That is information, and the run says it one time for each run below.
                var verdict = halted ? PointVerdict.Inconclusive
                            : eutFailsPoint ? PointVerdict.Fail
                            : driftDb <= _options.ForwardToleranceDb ? PointVerdict.Pass
                            : PointVerdict.Degraded;
                if (verdict == PointVerdict.Degraded && referenceIsNominal && !nominalDriftExplained)
                {
                    nominalDriftExplained = true;
                    Log("level.nominal",
                        "Degraded verdicts in this run are measured against a NOMINAL expectation (the cal's forward power was " +
                        "computed, not measured). They show where the real chain differs from that assumption — not that the " +
                        "field is wrong: the field comes from the recorded drive levels. (Said once per run.)");
                }
                if (eutFailsPoint)
                    Log("point.fail",
                        $"{point.FrequencyHz / 1e6:F3} MHz: " +
                        (monitorsFailed && operatorFailed ? "EUT monitor failure (FailPoint policy) and the operator's mark fail this point"
                         : monitorsFailed ? "EUT monitor failure fails this point (FailPoint policy)"
                         : "the operator's mark fails this point (EUT failed, seen by the operator)"));
                if (verdict == PointVerdict.Degraded)
                    Log("level.drift",
                        $"{point.FrequencyHz / 1e6:F3} MHz: forward {fwdEnd:F2} W is {driftDb:F2} dB from cal " +
                        $"{(point.LevelToForwardW is null ? "expectation" : "levelling target")} {reference:F2} W");

                var result = new PointResult(point.FrequencyHz, point.Position, point.Segment,
                    driveDbm, reference, fwdEnd, reflEnd, verdict, eut)
                    { FieldVm = fieldVm, Modulation = mod.Describe() };
                session.Points.Add(result);
                _options.PointSink?.Invoke(result);
                _options.Progress?.Report(new PlaybackProgress(
                    index, plan.Points.Count, point, fwdEnd, reflEnd, verdict) { FieldVm = fieldVm, Eut = eut, DriveDbm = driveDbm });

                // asked, not assumed: this is the one question that the run asks the generator for each point.
                // A generator that does not answer it now also stopped accepting FREQ and POW
                pointRecorded = true;
                if (_options.PollGeneratorErrors)
                    foreach (var err in _generator.PollErrors())
                    {
                        // a refusal here came from the setters of the dwell itself (the carrier offset, the modulation state):
                        // the point stays as recorded, but the run does not continue past a generator that refuses
                        if (ScpiGenerator.IsRejection(err))
                        {
                            rejectedSetting = $"{point.FrequencyHz / 1e6:F3} MHz: the generator refused a setting during the dwell — {err}";
                            halted = true;
                            RfSafety.CutOnTrip(_generator, Log, TripLevel.RfOff, rejectedSetting);
                            Log("gen.rejected", rejectedSetting + " — the run halts");
                        }
                        else Log("gen.error", $"{point.FrequencyHz / 1e6:F3} MHz: {err}");
                    }
                if (halted) break;

                // ── Threshold search (§10.4): the EUT failed here. Decrease the level in steps until
                // it recovers, record the susceptibility threshold, restore the level, continue ──
                // only a failure that the MONITORS saw starts the search: the search judges recovery from them. From the
                // mark of an operator alone every step would read "recovered", and that is a threshold that nobody observed
                var searchable = template.ThresholdSearchEnabled && template.ThresholdStepDb > 0 && template.ThresholdFloorDb > 0;
                if (searchable && operatorFailed && !monitorsFailed && !halted)
                    Log("threshold.skipped",
                        $"{point.FrequencyHz / 1e6:F3} MHz: the failure is the operator's word, which the search cannot re-judge " +
                        "step by step (the monitors saw none) — no search; the point is recorded Fail at test level");
                if (searchable && monitorsFailed && !halted)
                {
                    Log("threshold.search",
                        $"{point.FrequencyHz / 1e6:F3} MHz: EUT failed at test level — searching down " +
                        $"(step {template.ThresholdStepDb:F1} dB, floor −{template.ThresholdFloorDb:F1} dB)");

                    var dbFactor = template.LeveledKind == LeveledKind.ForwardPower ? 10.0 : 20.0;
                    // the level at which this point was tested: the level of the band itself if it has one (a
                    // 9 V/m band of a 28 V/m template recovers near 7 V/m, not near 22)
                    var levelHere = point.TargetValue > 0 ? point.TargetValue : template.TargetValue;
                    // from the carrier at which the dwell really ran: with peak-conserving AM that is
                    // already the offset below the CW level, and the severity counts from there
                    var searchLevel = dwellLevelDbm;
                    var floorLevel = dwellLevelDbm - template.ThresholdFloorDb;
                    var recovered = false;
                    var abandoned = false;   // the monitors became inconclusive: no threshold at all

                    while (searchLevel - template.ThresholdStepDb >= floorLevel - 1e-9)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (halted) break;

                        searchLevel -= template.ThresholdStepDb;
                        _generator.SetLevelDbm(searchLevel);
                        await Task.Delay(TimeSpan.FromSeconds(template.DwellSeconds), time, ct);
                        _watchdog.Feed(ReadForward(point.FrequencyHz), ReadReflected(point.FrequencyHz));
                        // a watchdog trip during the search cuts RF. An EUT that "recovers" now
                        // recovered because the field collapsed, not because it is below the threshold
                        if (halted)
                        {
                            Log("threshold.aborted",
                                $"{point.FrequencyHz / 1e6:F3} MHz: watchdog tripped during search — no threshold recorded");
                            break;
                        }

                        var (worst, _) = SampleMonitors(watchingOnly: true);
                        if (worst == EutVerdict.Inconclusive)
                        {
                            Log("threshold.inconclusive",
                                $"{point.FrequencyHz / 1e6:F3} MHz: monitoring went inconclusive during search — no threshold recorded");
                            abandoned = true;   // not "still failing at the floor": nothing is known below this level
                            break;
                        }
                        if (worst != EutVerdict.Fail)
                        {
                            var severity = dwellLevelDbm - searchLevel;
                            var estimated = levelHere * Math.Pow(10.0, -severity / dbFactor);
                            RecordThreshold(new ThresholdResult(
                                point.FrequencyHz, point.Position, searchLevel, severity, estimated));
                            Log("threshold.found",
                                $"{point.FrequencyHz / 1e6:F3} MHz: EUT recovers {severity:F1} dB below target " +
                                $"(≈ {estimated:F2} target-units, level {searchLevel:F2} dBm)");
                            recovered = true;
                            break;
                        }
                    }

                    if (!recovered && !halted && !abandoned)
                    {
                        RecordThreshold(new ThresholdResult(
                            point.FrequencyHz, point.Position, floorLevel, template.ThresholdFloorDb,
                            levelHere * Math.Pow(10.0, -template.ThresholdFloorDb / dbFactor)));
                        Log("threshold.floor",
                            $"{point.FrequencyHz / 1e6:F3} MHz: still failing at the −{template.ThresholdFloorDb:F1} dB " +
                            "search floor — threshold is below the searched range");
                    }

                    // restore the level before the next point, but never after a trip: RF is off then and stays off
                    if (!halted) _generator.SetLevelDbm(dwellLevelDbm);
                }
            }

            // marks made during the search of the last point or after it still count: the run notes them with their
            // stamp, and the record of the last point does not change (it got its verdict before they arrived)
            while (_marks.TryDequeue(out var lateNote))
                Log(lateNote.Fail ? "eut.fail.operator" : "eut.observation",
                    $"{lateNote.Note} (at {lateNote.Hz / 1e6:F3} MHz, {lateNote.Position} — after the last point was judged; its record stands)");

            session.Outcome = rejectedSetting is not null ? "halted-generator-refused"
                            : halted ? "halted-by-watchdog"
                            : ct.IsCancellationRequested ? "cancelled"
                            : "completed";
            if (rejectedSetting is not null) session.Log("run.halted", rejectedSetting);
        }
        catch (OperationCanceledException)
        {
            session.Outcome = "cancelled";
            Log("run.cancelled", "operator cancellation");
        }
        catch (Exception ex) when (ex is BusFaultException or TransportException)
        {
            // the ladder had no more rungs (or the run could not reach an instrument at all): stop,
            // keep every point that is already recorded, fabricate nothing for the point in flight
            session.Outcome = "bus-fault";
            Log("bus.fault", inFlightHz is not { } hz ? ex.Message
                : pointRecorded ? $"{ex.Message} (after the point at {hz / 1e6:F3} MHz, which is recorded)"
                : $"{ex.Message} (at {hz / 1e6:F3} MHz — that point is not recorded)");
        }
        catch (SafetyException ex) when (ct.IsCancellationRequested)
        {
            // RF KILL latches the generator, so the generator refuses the next RF ON of the run. That
            // is the kill in operation, and the record says so as a cancellation
            session.Outcome = "cancelled";
            Log("run.cancelled", $"operator cancellation (RF KILL): {ex.Message}");
        }
        catch (SafetyException ex)
        {
            // a guard refused (incorrect instrument on the switch address, a route that does not
            // compose, a relay that nobody verified, RF that did not confirm off): that refusal IS
            // the outcome of the session and belongs in its record, not in an error dialog
            session.Outcome = "refused-by-safety";
            Log("run.refused", ex.Message);
        }
        catch (ScpiException ex)
        {
            // an instrument answered and rejected a command: a dialect or configuration problem,
            // recorded as such. The run stops, keeps the points so far and writes the record
            session.Outcome = "instrument-rejected";
            Log("run.error", inFlightHz is { } hz ? $"{ex.Message} (at {hz / 1e6:F3} MHz)" : ex.Message);
        }
        catch (Exception ex)
        {
            // any other exception still ends as a record with a reason, never as a session without an
            // outcome that only an error dialog knew about
            session.Outcome = "error";
            Log("run.error", $"{ex.GetType().Name}: {ex.Message}" + (inFlightHz is { } hz ? $" (at {hz / 1e6:F3} MHz)" : ""));
        }
        finally
        {
            RfSafety.OffOrEscalate(_generator, Log, "end of run");
            // put the generator in a harmless state: a later calibration (or a front-panel user) must
            // not inherit modulation from this run
            if (template.Modulation.Enabled || plan.Points.Any(p => p.Modulation.Enabled))
            {
                try { _generator.SetModulation(false); }
                catch (Exception ex) { Log("am.off.failed", ex.Message); }
            }
            foreach (var ch in _options.Monitors)
            {
                try { ch.Dispose(); } catch { /* the teardown of a channel must never hide the run outcome */ }
            }
            if (_options.Monitors.Count > 0) Log("monitor.stop", $"{_options.Monitors.Count} channel(s) closed");
            _watchdog.Tripped -= OnTripped;
            // the notes made while the run stopped (a stop, a cancel, Windows that closes the session) are also in
            // the record: on those exits nothing else reads the notes
            while (_marks.TryDequeue(out var lastNote))
                Log(lastNote.Fail ? "eut.fail.operator" : "eut.observation", $"{lastNote.Note} (as the run ended)");
            session.EndedAt = DateTimeOffset.UtcNow;
            Log("run.end", $"outcome: {session.Outcome}, points recorded: {session.Points.Count}");
        }

        return session;
    }

    private static int EutSeverity(EutVerdict v) => v switch
    {
        EutVerdict.Fail => 3,
        EutVerdict.Degraded => 2,
        EutVerdict.Inconclusive => 1,
        _ => 0
    };
}
