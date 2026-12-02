using Caffeinated.Core;
using Caffeinated.Drivers;

namespace Caffeinated.Engine;

public sealed record LevelingResult(
    bool Converged,
    double FinalLevelDbm,
    double AchievedValue,
    int Iterations,
    bool CeilingLimited)
{
    /// <summary>The <see cref="LevelingLoop.Guard"/> told the loop to stop (a watchdog trip). This is not a convergence failure.</summary>
    public bool Aborted { get; init; }
}

/// <summary>
/// Closed-loop leveling on an abstract quantity (§11.1: V/m today, mA for BCI later,
/// W for substitution). The loop makes the correction in the dB domain: field/EMF/current are
/// amplitude quantities (20·log), power is a power quantity (10·log). Thus one loop is sufficient
/// for every standard. The loop obeys the profile ceiling of the generator *before* it sends a
/// command. If the level gets to the ceiling, the loop reports it and never accepts it silently.
/// </summary>
public sealed class LevelingLoop
{
    private readonly IGenerator _generator;
    private readonly Func<double> _readActual;
    private readonly LeveledKind _kind;
    private readonly double _maxDriveDbm;

    public double ToleranceDb { get; init; } = 0.2;
    public int MaxIterations { get; init; } = 12;

    /// <summary>The loop clamps the correction of each step to this value (a first reading that is far off must not cause a sudden large step into the amplifier).</summary>
    public double MaxStepDb { get; init; } = 6.0;

    /// <summary>
    /// The loop calls this after every level change, before it trusts the read-back. It returns false
    /// to stop the increase. This protects the loop from its own sensor. A probe can read low
    /// (incorrect position, incorrect axis, a dead battery that reads noise). Without the guard, such a
    /// probe would move the drive step by step to the ceiling. The guard monitors the POWER and the
    /// loop monitors the field.
    /// </summary>
    public Func<bool>? Guard { get; init; }

    public LevelingLoop(IGenerator generator, Func<double> readActual, LeveledKind kind, double maxDriveDbm)
    {
        _generator = generator;
        _readActual = readActual;
        _kind = kind;
        _maxDriveDbm = maxDriveDbm;
    }

    private double DbFactor => _kind == LeveledKind.ForwardPower ? 10.0 : 20.0;

    /// <summary>Adjusts the generator until the read-back reaches <paramref name="target"/>.</summary>
    public LevelingResult Run(double target, double startLevelDbm, CancellationToken ct = default)
    {
        var level = Math.Min(startLevelDbm, _maxDriveDbm);
        var ceilingLimited = false;
        double actual = 0;

        for (var i = 1; i <= MaxIterations; i++)
        {
            ct.ThrowIfCancellationRequested();
            _generator.SetLevelDbm(level);
            if (Guard is not null && !Guard())
                return new LevelingResult(false, level, actual, i, ceilingLimited) { Aborted = true };
            actual = _readActual();

            // dead reading: never try to correct for it. The test is !(> 0) on purpose. A probe that is off, in
            // start-up or outside its calibrated range answers NaN (the LSProbe does), and
            // "NaN <= 0" is FALSE. NaN would go through the dB math into SetLevelDbm(NaN) with no check.
            if (!(actual > 0) || double.IsInfinity(actual))
                return new LevelingResult(false, level, actual, i, ceilingLimited);

            var errorDb = DbFactor * Math.Log10(target / actual);
            if (Math.Abs(errorDb) <= ToleranceDb)
                return new LevelingResult(true, level, actual, i, ceilingLimited);
            // no passes remain: the loop reports the level that the generator is AT and the reading that
            // it made there. It never reports a next step that it calculated and did not send (playback
            // records the level as the drive that the run used, and runs a peak-conserving dwell from it)
            if (i == MaxIterations) break;

            var step = Math.Clamp(errorDb, -MaxStepDb, MaxStepDb);
            var next = level + step;
            if (next > _maxDriveDbm)
            {
                next = _maxDriveDbm;
                ceilingLimited = true;
                if (Math.Abs(next - level) < 0.01) // the level is already at the ceiling and the reading is still less than the target
                    return new LevelingResult(false, level, actual, i, true);
            }
            level = next;
        }

        return new LevelingResult(false, level, actual, MaxIterations, ceilingLimited);
    }
}
