using Caffeinated.Core;
using Caffeinated.Drivers;

namespace Caffeinated.Engine;

public sealed record CalPointProgress(
    int Index, int Total, double FrequencyHz,
    LevelingResult Leveling, double ForwardW, double? SaturationDropDb, bool SaturationOk)
{
    /// <summary>The reflected power at the level-setting drive (null = no reflected sensor on the path).</summary>
    public double? ReflectedW { get; init; }
}

public sealed class CalibrationOptions
{
    public double ToleranceDb { get; set; } = 0.2;

    /// <summary>
    /// The saturation check that the run does at every point (IEC 61000-4-3 6.3.2 step 5): step the
    /// drive DOWN, and forward power must decrease by an amount that is in the window. Null or
    /// disabled = no check (the reference point of ISO 11452-2, a peak-conserving method, makes no
    /// check necessary). The table records it.
    /// </summary>
    public LinearityCheck? SaturationCheck { get; set; } = new();

    public double StartLevelDbm { get; set; } = -30;

    /// <summary>
    /// Forward power must read a minimum of this much more than the RF-off floor before the run
    /// records a point. A meter that does not measure the path levels nothing, but the probe still
    /// reads a field. Thus, without this, the table would record a noise floor as "forward power".
    /// </summary>
    public double MinRfResponseDb { get; set; } = 10.0;
    /// <summary>
    /// Constant-power level setting (IEC 61000-4-3 6.3.3; roadmap S-13): the forward power to apply
    /// at each frequency. It is the power of the reference position, from its table. The run levels
    /// it on the power meter, then measures the field that it makes HERE and records that field as
    /// the achieved level of the point. The uniform-field combination then scales every position by
    /// the field that it made. Null: constant field. The loop levels the probe to the target at this
    /// position.
    /// </summary>
    public IReadOnlyDictionary<double, double>? ConstantForwardPowerW { get; set; }

    /// <summary>The table that gives the constant power, for the record.</summary>
    public string ConstantPowerReference { get; set; } = "";

    /// <summary>The content hashes of the correction tables and switch paths that the setup names now (<see cref="CalDependencies.Of"/>). The run writes them into the table.</summary>
    public IReadOnlyDictionary<string, string>? Dependencies { get; set; }

    public IProgress<CalPointProgress>? Progress { get; set; }
    public Action<string, string>? EventSink { get; set; }

    /// <summary>
    /// The switch unit of the bench, if the setup is routed. A calibration through the incorrect
    /// path is worse than no calibration: it would be a fully self-consistent table for an amplifier
    /// that is not the amplifier that the test will use.
    /// </summary>
    public ISwitchUnit? SwitchUnit { get; set; }
}

public sealed class CalibrationResult
{
    public required CalTable Table { get; init; }
    public List<string> Issues { get; } = new();
    public bool Complete => Issues.Count == 0;

    /// <summary>Set when the watchdog stopped the calibration. The points before the stop are valid.</summary>
    public string? HaltReason { get; set; }
    public bool Halted => HaltReason is not null;

    /// <summary>The frequencies where the saturation check failed (IEC 61000-4-3 6.3.2 step 5). It is
    /// permitted to save the table only with a recorded reason (<see cref="CalTable.SaturationOverride"/>).</summary>
    public List<double> SaturationFailures { get; } = new();
}

/// <summary>
/// Uniformity-calibration engine (P2 core): at each frequency, the loop levels on the
/// field probe until the field is at the target. Then the engine records the values that
/// were necessary: generator level, forward power, and *measured* headroom. A hash binds the
/// output CalTable to the setup, and the table is exactly the input of playback mode:
/// Caffeinated EMC makes its own ground truth and does not import that of EMC32.
/// RF is off on every exit path.
/// </summary>
public sealed class CalibrationRunner
{
    private readonly IGenerator _generator;
    private readonly IPowerMeter _meter;
    private readonly IFieldProbe _probe;
    private readonly HardwareSetup _setup;
    private readonly double _maxDriveDbm;
    private readonly CalibrationOptions _options;
    private readonly PathCorrections _corrections;
    private readonly Watchdog _watchdog;

    /// <param name="watchdog">The amplifier limits for this path (<see cref="SetupContext.NewWatchdog"/>).
    /// Calibration is the one mode where software INCREASES power on its own decision. Thus it is
    /// never without a guard: if the caller supplies no watchdog, the conservative reflected default applies.</param>
    public CalibrationRunner(IGenerator generator, IPowerMeter meter, IFieldProbe probe,
        HardwareSetup setup, double maxDriveDbm, CalibrationOptions? options = null,
        PathCorrections? corrections = null, Watchdog? watchdog = null)
    {
        _generator = generator;
        _meter = meter;
        _probe = probe;
        _setup = setup;
        _maxDriveDbm = maxDriveDbm;
        _options = options ?? new CalibrationOptions();
        _corrections = corrections ?? PathCorrections.None;
        _watchdog = watchdog ?? new Watchdog(SetupContext.DefaultMaxReflectedW);
    }

    private double ReadForward(double hz) => _corrections.ForwardW(_meter.ReadChannelW(_setup.ForwardChannel), hz);

    // channel 0 = no reflected-power sensor in this path
    private double ReadReflected(double hz) => _setup.ReflectedChannel == 0 ? 0.0
        : _corrections.ReflectedW(_meter.ReadChannelW(_setup.ReflectedChannel), hz);

    public async Task<CalibrationResult> RunAsync(
        FrequencyList frequencies, double targetFieldVm, string calName, string probeSerial,
        CancellationToken ct = default)
    {
        Invariant.ForThisFlow(); // the table and its events have the same text on each PC (R-4)
        void Log(string type, string detail) => _options.EventSink?.Invoke(type, detail);

        var table = new CalTable
        {
            SaturationCheck = _options.SaturationCheck is { Enabled: true } sat ? sat.Clone() : null,
            Name = calName,
            SetupHash = _setup.ContentHash(),
            Dependencies = _options.Dependencies is { } deps ? new Dictionary<string, string>(deps, StringComparer.Ordinal) : new(StringComparer.Ordinal),
            ProbeSerial = probeSerial,
            TargetDescription = _options.ConstantForwardPowerW is null ? $"{targetFieldVm:F1} V/m"
                : $"constant power from '{_options.ConstantPowerReference}' (field measured) for {targetFieldVm:F1} V/m",
            CalLevel = targetFieldVm, // the level from which playback scales
            PerformedAt = DateTimeOffset.UtcNow
        };
        var result = new CalibrationResult { Table = table };

        // the loop monitors the FIELD; this guard monitors the POWER. A probe can read low (incorrect
        // position, incorrect axis, discharged battery). Without the guard, nothing would stop such a
        // probe when it moves the drive up step by step.
        var guardHz = 0.0;
        var loop = new LevelingLoop(_generator, _probe.ReadVm, LeveledKind.FieldStrength, _maxDriveDbm)
        {
            ToleranceDb = _options.ToleranceDb,
            Guard = () =>
            {
                _watchdog.Feed(ReadForward(guardHz), ReadReflected(guardHz));
                return _watchdog.State < TripLevel.RfOff;
            }
        };
        // constant power: the same guard, but the loop monitors the forward power and not the field
        var powerLoop = new LevelingLoop(_generator, () => ReadForward(guardHz), LeveledKind.ForwardPower, _maxDriveDbm)
        {
            ToleranceDb = _options.ToleranceDb,
            Guard = loop.Guard
        };
        var constantPower = _options.ConstantForwardPowerW;
        bool TryReferenceW(double hz, out double w)
        {
            w = 0;
            if (constantPower is null) return false;
            foreach (var (f, p) in constantPower)
                if (Math.Abs(f - hz) <= 0.5) { w = p; return true; } // the same frequency list, accurate to the hertz
            return false;
        }
        if (constantPower is not null)
            Log("cal.constant-power", $"constant-power level setting: each frequency gets the forward power of '{_options.ConstantPowerReference}', " +
                                      "levelled on the power meter; the field it makes here is recorded (IEC 61000-4-3 6.3.3)");

        void OnTripped(TripLevel tripLevel, string reason)
        {
            // set RF to off at the trip, then record the trip
            if (tripLevel >= TripLevel.RfOff) RfSafety.CutOnTrip(_generator, Log, tripLevel, reason);
            else Log($"watchdog.{tripLevel}", reason);
        }
        _watchdog.Tripped += OnTripped;

        Log("cal.start", $"'{calName}': {frequencies.PointsHz.Count} points → {targetFieldVm:F1} V/m, " +
                         (_options.SaturationCheck is { Enabled: true } sc ? sc.Describe() : "no saturation check"));

        double? inFlightHz = null;

        // the one start sequence that every run uses (E-14): the §8.2 recovery rungs of every instrument,
        // the probe included, go to the cal log. The session releases its subscriptions at the end
        using var bench = new BenchSession(_generator, _meter, Log, "the calibration", _options.SwitchUnit, _probe);
        try
        {
            // a calibration is CW by definition: never keep the modulation of a previous run or of a
            // front-panel user (a probe reads an AM field differently from a CW field). The session sets
            // it to off AND reads it back, pulse included if the generator has the option. RF is off and
            // the level is parked
            bench.Start(Modulation.Cw());
            foreach (var identity in bench.Identities) Log("cal.instrument", identity);

            // RF is off and the bench is at rest before the run trusts anything: the route, then the unit
            // of the meter on it (an incorrect unit makes the power guard of a loop that INCREASES power
            // blind)
            bench.EnterSetup(_setup, runStart: true);

            // the loop levels on this probe: a probe that is not ready answers NaN, and a loop
            // that gets NaN levels nothing. Give the reason now, and do not fail every point.
            if (!_probe.IsReady)
                throw new SafetyException(
                    "The field probe is not ready (LSProbe: laser off or in its start sequence, or no calibration data for " +
                    "the serial number of this probe). The calibration did not key RF.");
            if (_setup.ReflectedChannel == 0)
                Log("reflected.unmonitored",
                    $"setup '{_setup.Name}' has no reflected-power channel — forward-power limits still guard the loop");

            var level = _options.StartLevelDbm;
            var index = 0;

            // the reading of the forward channel with RF off: the reference for "responds to RF"
            double floorW = 0;
            if (frequencies.PointsHz.Count > 0)
            {
                _generator.SetLevelDbm(Math.Min(level, _maxDriveDbm));
                _generator.SetFrequencyHz(frequencies.PointsHz[0]);
                floorW = Math.Max(ReadForward(frequencies.PointsHz[0]), 0.0);
                Log("cal.floor", $"forward reads {LinkedPowerEntry.Both(Math.Max(floorW, 1e-15))} with RF off");
            }

            void Halt(double atHz)
            {
                result.HaltReason = $"{atHz / 1e6:F3} MHz: {_watchdog.TripReason}";
                result.Issues.Add($"HALTED by the watchdog at {result.HaltReason}");
                Log("cal.halted", $"watchdog stopped the calibration at {result.HaltReason} — " +
                                  $"{table.Points.Count} point(s) before it are valid");
            }

            foreach (var hz in frequencies.PointsHz)
            {
                ct.ThrowIfCancellationRequested();
                index++;
                inFlightHz = hz;
                guardHz = hz;

                // constant power must have the power of the reference at THIS frequency. The run finds it before it keys RF
                var referenceW = 0.0;
                if (constantPower is not null && !TryReferenceW(hz, out referenceW))
                {
                    result.Issues.Add($"{hz / 1e6:F3} MHz: '{_options.ConstantPowerReference}' has no point here — calibrate with the same frequencies");
                    Log("cal.point.failed", $"{hz / 1e6:F3} MHz: no reference power in '{_options.ConstantPowerReference}'");
                    continue;
                }

                // level BEFORE RF: if the run keyed RF first, the generator would radiate the level
                // that it had before (the last test of EMC32, a front-panel setting) until the first
                // command of the loop arrives
                _generator.SetLevelDbm(Math.Min(level, _maxDriveDbm));
                _generator.SetFrequencyHz(hz);
                // if the generator refused a FREQ or POW, the point would be calibrated at the value that the
                // generator holds. The run asks before RF, and a refusal stops the calibration here. The points
                // before it are valid
                if (_generator is ScpiGenerator scpi)
                {
                    var (rejected, notes) = scpi.CheckSetters();
                    foreach (var note in notes) Log("gen.error", $"{hz / 1e6:F3} MHz: {note}");
                    if (rejected.Count > 0)
                    {
                        result.HaltReason = $"{hz / 1e6:F3} MHz: the generator refused a setting — {string.Join("; ", rejected)}";
                        result.Issues.Add($"HALTED: {result.HaltReason} (RF was not keyed at this point; {table.Points.Count} point(s) before it are valid)");
                        Log("gen.rejected", result.HaltReason + " — RF was not keyed; the calibration halts");
                        break;
                    }
                }
                // the probe compensates its reading for ONE frequency: this frequency, from now on.
                // The run tells the probe before it keys RF, so that the probe never makes a reading with the old frequency.
                _probe.SetFrequencyHz(hz);
                ct.ThrowIfCancellationRequested();
                _generator.SetRf(true);

                // start from the level of the previous point: adjacent points are near
                var leveled = constantPower is null ? loop.Run(targetFieldVm, level, ct) : powerLoop.Run(referenceW, level, ct);
                level = leveled.FinalLevelDbm;
                var unit = constantPower is null ? "V/m" : "W";

                if (leveled.Aborted) { Halt(hz); break; }

                if (!leveled.Converged)
                {
                    var why = leveled.CeilingLimited
                        ? $"generator ceiling {_maxDriveDbm:F1} dBm reached at {leveled.AchievedValue:F2} {unit}"
                        : $"did not converge ({leveled.AchievedValue:F2} {unit} after {leveled.Iterations} iterations)";
                    result.Issues.Add($"{hz / 1e6:F3} MHz: {why}");
                    table.FailedFrequenciesHz.Add(hz);   // the table records the gap: interpolation will not go across it
                    Log("cal.point.failed", $"{hz / 1e6:F3} MHz: {why}");
                    // do not use a failed level (possibly as high as the ceiling) at the next frequency,
                    // where the amplifier can have more gain
                    level = _options.StartLevelDbm;
                    _generator.SetLevelDbm(Math.Min(level, _maxDriveDbm));
                    continue; // the table gets no point here: refuse clearly, never invent a point
                }

                // the field at this position: the last reading of the loop (constant field), or the reading
                // of the probe at the reference power (constant power). No reading stays no reading, never an estimate
                var achievedVm = leveled.AchievedValue;
                if (constantPower is not null)
                {
                    achievedVm = _probe.ReadVm();
                    if (!double.IsFinite(achievedVm) || achievedVm <= 0)
                    {
                        result.Issues.Add($"{hz / 1e6:F3} MHz: the probe gave no reading at the reference power");
                        table.FailedFrequenciesHz.Add(hz);
                        Log("cal.point.failed", $"{hz / 1e6:F3} MHz: no field reading at {referenceW:G4} W");
                        continue;
                    }
                }

                var forwardW = ReadForward(hz);
                // the probe read its field, but a forward reading that is not more than the
                // RF-off floor is not a forward power: a record of it would give playback an
                // expectation of noise. Stop: every later point would read the same.
                var responseDb = forwardW > 0 && floorW > 0 ? 10.0 * Math.Log10(forwardW / floorW)
                               : forwardW > 0 ? double.PositiveInfinity : double.NegativeInfinity;
                if (!double.IsFinite(forwardW) || responseDb < _options.MinRfResponseDb)
                {
                    result.HaltReason =
                        $"{hz / 1e6:F3} MHz: the field reached {achievedVm:F2} V/m but forward power reads " +
                        $"{LinkedPowerEntry.Both(Math.Max(forwardW, 1e-15))} against {LinkedPowerEntry.Both(Math.Max(floorW, 1e-15))} with RF off " +
                        $"(needs +{_options.MinRfResponseDb:0.#} dB) — the meter is not looking at this path's forward coupler. " +
                        "Check the meter channel and the coupler cable; nothing was recorded for this point";
                    result.Issues.Add($"HALTED: {result.HaltReason}");
                    Log("cal.deadpath", result.HaltReason);
                    break;
                }
                // reflected power at the level-setting drive, together with forward (ISO 11452-1 6.2.2); no value if the path has no sensor
                double? reflectedW = _setup.ReflectedChannel != 0 ? ReadReflected(hz) : null;
                var drop = MeasureSaturationDrop(level, forwardW, hz, Log);
                if (_watchdog.State >= TripLevel.RfOff) { Halt(hz); break; }
                var saturationOk = drop is not { } d || _options.SaturationCheck is not { Enabled: true } chk || chk.Accepts(d);
                if (!saturationOk) result.SaturationFailures.Add(hz);

                // the last reading of the field by the probe. With it, a uniform-field combination can scale
                // this position by the field that it really made, and not by its target. The table claims no
                // headroom above the calibrated level: the test runs at E_L/1,8 or less (S-4).
                table.Points.Add(new CalPoint(hz, level, forwardW, 0, AchievedLevel: achievedVm, SaturationDropDb: drop,
                                              ReflectedPowerW: reflectedW));
                _options.Progress?.Report(new CalPointProgress(
                    index, frequencies.PointsHz.Count, hz, leveled, forwardW, drop, saturationOk) { ReflectedW = reflectedW });
            }

            Log("cal.end", $"'{calName}': {table.Points.Count}/{frequencies.PointsHz.Count} points recorded" +
                           (result.Complete ? "" : $", {result.Issues.Count} FAILED"));
        }
        catch (Exception ex) when (ex is BusFaultException or TransportException)
        {
            // a calibration that the bus interrupted is not a calibration: log it and let the
            // caller refuse to save. A table that is not complete must never replace a good table
            Log("bus.fault", inFlightHz is { } hz ? $"{ex.Message} (at {hz / 1e6:F3} MHz)" : ex.Message);
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // the caller refuses to save on each exception; the log gives the reason and the frequency
            Log("cal.error", $"{ex.GetType().Name}: {ex.Message}" + (inFlightHz is { } hz ? $" (at {hz / 1e6:F3} MHz)" : ""));
            throw;
        }
        finally
        {
            RfSafety.OffOrEscalate(_generator, Log, "end of calibration");
            _watchdog.Tripped -= OnTripped;
        }

        await Task.CompletedTask;
        return result;
    }

    /// <summary>
    /// IEC 61000-4-3 6.3.2 step 5, as written: from the drive that made the level-setting field,
    /// decrease the generator by the step of the check (5,1 dB) and measure the decrease of forward
    /// power. In the window (3,1..7,1 dB) the amplifier is sufficiently linear. Outside the window the
    /// system is not suitable for testing at this frequency. Because the step is DOWN, the check never
    /// makes more power than the calibration already made. Null if the method makes no check.
    /// </summary>
    private double? MeasureSaturationDrop(double calLevelDbm, double calForwardW, double hz, Action<string, string> log)
    {
        if (_options.SaturationCheck is not { Enabled: true } check || !(check.StepDb > 0)) return null;
        try
        {
            _generator.SetLevelDbm(calLevelDbm - check.StepDb);
            var fwdDown = ReadForward(hz);
            _watchdog.Feed(fwdDown, ReadReflected(hz));
            var drop = fwdDown > 0 && calForwardW > 0 ? 10.0 * Math.Log10(calForwardW / fwdDown) : double.NaN;
            if (!check.Accepts(drop))
                log("cal.saturation",
                    $"{hz / 1e6:F3} MHz: −{check.StepDb:0.#} dB of drive dropped forward power by {drop:F2} dB, outside " +
                    $"{check.MinDropDb:0.#}..{check.MaxDropDb:0.#} dB — IEC 61000-4-3 6.3.2 step 5: the test system is not suitable " +
                    "for testing at this frequency (the amplifier is saturating at the level-setting power)");
            return double.IsFinite(drop) ? drop : null;
        }
        finally
        {
            _generator.SetLevelDbm(calLevelDbm); // back to the level-setting drive
        }
    }
}
