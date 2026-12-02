using System.Globalization;
using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Sunol;
using Caffeinated.Drivers.Virtual;

namespace Caffeinated.Engine;

/// <summary>
/// The mast and turntable that a run moves automatically, if its template lists prescan positions. The window or
/// caffeinated-emissions opens it on the channels of the station for the full time of the run. Every move is the bounded
/// GOTO of <see cref="Sc99vMover"/> with all its checks: the range of the template (the mast in 1–4 m), the controller's
/// soft limits, continuous rotation off, nothing already in motion. The mover monitors the full move and stops it with ST
/// on each error or on cancellation. A refused or failed move stops the run. Nothing moves before the operator confirmed,
/// at the start of the run, that the chamber is clear for the full run.
/// </summary>
public interface IEmissionsPositioner : IDisposable
{
    bool HasMast { get; }
    bool HasTurntable { get; }

    /// <summary>The channels by name and address, for the record ("mast '3 m' at visa://…; turntable 'Turntable' at …").</summary>
    string Describe();

    /// <summary>
    /// The positions that the controller would refuse, read before anything moves: a height outside the soft limits of
    /// the mast, or outside its vertical limits (VL/VU) when the run measures a vertical polarisation; an angle outside
    /// the soft limits of the turntable; a turntable with continuous rotation on. Empty = the moves are possible.
    /// </summary>
    IReadOnlyList<string> Check(IReadOnlyList<double> heightsM, IReadOnlyList<double> anglesDeg, IReadOnlyList<string> polarizations);

    /// <summary>Turns the antenna to "H" or "V" and waits until the mast reports that polarisation.</summary>
    void SetPolarization(string polarization, CancellationToken cancel);

    /// <summary>
    /// Moves the mast to <paramref name="heightM"/> and returns the read-back of the height, m. <paramref name="whileMoving"/>
    /// gets each height that the mover reads during the move (m), on the thread of the move. A continuous prescan reads
    /// the receiver there.
    /// </summary>
    double MoveMast(double heightM, CancellationToken cancel, Action<double>? whileMoving = null);

    /// <summary>Turns the turntable to <paramref name="deg"/> and returns the read-back of the angle; <paramref name="whileMoving"/> gets each angle during the move.</summary>
    double MoveTurntable(double deg, CancellationToken cancel, Action<double>? whileMoving = null);

    /// <summary>
    /// Moves the mast and turns the turntable at the same time (two controllers, two channels, each with its own bounded
    /// GOTO that the mover monitors as always). Returns the read-back of each. The method does not move an axis that is
    /// null. A failure on one axis stops the two axes (the method cancels the move of the other axis, which sends ST).
    /// The approach to the position of a final, and to the first position of a prescan, takes the time of the longer of
    /// the two moves, and not the sum of the two.
    /// </summary>
    (double? MastM, double? TurntableDeg) MoveTo(double? heightM, double? deg, CancellationToken cancel);

    /// <summary>The position of the mast (with its antenna) and of the turntable now, read-only, for the record of a final; "" if nothing answers.</summary>
    string ReadPosition();

    /// <summary>The mast height (m) and turntable angle (°) now, read-only; null for an axis that is not set up or does not answer.</summary>
    (double? MastM, double? TurntableDeg) ReadPositions();

    /// <summary>The polarisation of the antenna now, "H" or "V", read-only; null without a mast, or if the mast does not answer.</summary>
    string? ReadPolarization() => null;

    /// <summary>Each position that the mover reads while an axis moves (a window shows it): the axis and the reading of the controller (cm or °).</summary>
    event Action<Sc99vAxis, double>? PositionRead;

    /// <summary>At the end of the run: puts back the controller settings that the run changed (the speed). "" if all settings are as found. If not, the settings that are not; never throws.</summary>
    string Release() => "";
}

/// <summary>
/// A failure of the mast or turntable: a runaway, a limit that tripped, a move that timed out, a stop that was not
/// confirmed. It always stops the run (if the run skipped a final for it, the next GOTO would go to a controller in that
/// state). An error of the receiver can cause the loss of a single final; this failure never causes only that.
/// </summary>
public sealed class PositionerFaultException(Exception inner) : Exception(inner.Message, inner);

/// <summary>
/// The positioner of the run. It marks every failure as a failure of the positioner
/// (<see cref="PositionerFaultException"/>). After a pause by the operator (<see cref="Paused"/>) it makes no move until
/// the operator said that the chamber is clear again. The caller can read while an axis moves (the receiver, read live
/// during an automatic maximisation). A failure of that reading stays a failure of the caller after the move stopped at
/// rest. The mover reads its stop back, and a stop that it could not read back is a failure of the positioner, for any
/// cause. Dispose does not close the positioner: its owner closes it.
/// </summary>
public sealed class FaultMarkingPositioner(IEmissionsPositioner inner, Func<string, bool> chamberClear) : IEmissionsPositioner
{
    /// <summary>The operator paused the run (maximisation by hand, selection of finals): the next move asks first.</summary>
    public bool Paused { get; set; }

    private void Clear(string next)
    {
        if (!Paused) return;
        if (!chamberClear(next)) throw new OperationCanceledException("the operator did not confirm that the chamber is clear, so the mast and turntable did not move again");
        Paused = false;
    }

    private static T Guard<T>(Func<T> act)
    {
        try { return act(); }
        catch (Exception ex) when (ex is not OperationCanceledException and not PositionerFaultException) { throw new PositionerFaultException(ex); }
    }
    private static void Guard(Action act) => Guard(() => { act(); return 0; });

    public bool HasMast => inner.HasMast;
    public bool HasTurntable => inner.HasTurntable;
    public string Describe() => inner.Describe();
    public IReadOnlyList<string> Check(IReadOnlyList<double> heightsM, IReadOnlyList<double> anglesDeg, IReadOnlyList<string> polarizations) => Guard(() => inner.Check(heightsM, anglesDeg, polarizations));
    public void SetPolarization(string polarization, CancellationToken cancel) { Clear($"the antenna turns to {polarization}"); Guard(() => inner.SetPolarization(polarization, cancel)); }
    public double MoveMast(double heightM, CancellationToken cancel, Action<double>? whileMoving = null)
    {
        Clear($"the mast moves to {heightM:0.##} m");
        return Watched(whileMoving, w => inner.MoveMast(heightM, cancel, w));
    }
    public double MoveTurntable(double deg, CancellationToken cancel, Action<double>? whileMoving = null)
    {
        Clear($"the turntable turns to {deg:0.#}°");
        return Watched(whileMoving, w => inner.MoveTurntable(deg, cancel, w));
    }

    /// <summary>A move with the reading of the caller: if the move stopped at rest, the exception that the reading threw is thrown again without a change.</summary>
    private static double Watched(Action<double>? whileMoving, Func<Action<double>?, double> move)
    {
        Exception? own = null;
        Action<double>? watched = whileMoving is null ? null : at =>
        {
            try { whileMoving(at); }
            catch (Exception ex) { own ??= ex; throw; }
        };
        try { return Guard(() => move(watched)); }
        catch (PositionerFaultException fault) when (own is not null && fault.InnerException is not SafetyException)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(own);
            throw;
        }
    }
    public (double? MastM, double? TurntableDeg) MoveTo(double? heightM, double? deg, CancellationToken cancel)
    {
        Clear("the mast and turntable move to the position of the next final");
        return Guard(() => inner.MoveTo(heightM, deg, cancel));
    }
    public string Release() => inner.Release();
    public string ReadPosition() => Guard(inner.ReadPosition);
    public (double? MastM, double? TurntableDeg) ReadPositions() => Guard(inner.ReadPositions);
    public string? ReadPolarization() => Guard(inner.ReadPolarization);
    public event Action<Sc99vAxis, double>? PositionRead { add => inner.PositionRead += value; remove => inner.PositionRead -= value; }
    public void Dispose() { }
}

/// <summary>The Sunol SC99V channels of the station as the positioner of a run: a mast, and the turntable if the template gives it a range.</summary>
public sealed class Sc99vRunPositioner : IEmissionsPositioner
{
    private readonly Sc99vMover? _mast, _turntable;
    private readonly string _mastName, _turntableName, _mastUri, _turntableUri;

    private Sc99vRunPositioner(Sc99vMover? mast, string mastName, string mastUri, Sc99vMover? turntable, string turntableName, string turntableUri)
    {
        (_mast, _mastName, _mastUri, _turntable, _turntableName, _turntableUri) = (mast, mastName, mastUri, turntable, turntableName, turntableUri);
        if (_mast is not null) _mast.PositionRead += p => PositionRead?.Invoke(Sc99vAxis.Tower, p);
        if (_turntable is not null) _turntable.PositionRead += p => PositionRead?.Invoke(Sc99vAxis.Turntable, p);
    }

    /// <summary>
    /// Opens the channels of the station for the run: the mast at <paramref name="mast"/> (null = none), and the turntable
    /// at <paramref name="turntable"/> only if the template gives it a range. The template is the one source of a
    /// turntable range. Connects to each (one read of its event register) and moves nothing. The ranges are those of the
    /// template, the same as the manual jog uses. The speed of each mover (0–3, written and read back before every move)
    /// is the speed that the template gives for that axis. If the template gives none, it is the
    /// <paramref name="mastSpeed"/> / <paramref name="turntableSpeed"/> of the station; null = the controller as it is.
    /// </summary>
    public static Sc99vRunPositioner Open(EmissionsTemplate template, (string Uri, string Name)? mast, (string Uri, string Name)? turntable,
                                          VirtualBench? bench = null, PositionerTiming? mastTiming = null, PositionerTiming? turntableTiming = null,
                                          int? mastSpeed = null, int? turntableSpeed = null, MastTravel? mastTravel = null)
    {
        Sc99vMover? m = null, t = null;
        try
        {
            if (mast is { } mc)
            {
                var profile = Sc99vPositioner.ProfileFor(Sc99vAxis.Tower, mc.Uri);
                if (mc.Name.Length > 0) profile.Name = $"mast '{mc.Name}'";
                m = new Sc99vMover(profile, TransportFactory.Create(mc.Uri, bench), Sc99vAxis.Tower, PositionerRange.For(Sc99vAxis.Tower, template.Positioner, mastTravel), mastTiming)
                {
                    Speed = template.Positioner?.MastSpeed ?? mastSpeed,
                };
                m.Connect();
            }
            if (turntable is { } tc && template.Positioner is { TurntableMinDeg: not null, TurntableMaxDeg: not null })
            {
                var profile = Sc99vPositioner.ProfileFor(Sc99vAxis.Turntable, tc.Uri);
                if (tc.Name.Length > 0) profile.Name = $"turntable '{tc.Name}'";
                t = new Sc99vMover(profile, TransportFactory.Create(tc.Uri, bench), Sc99vAxis.Turntable, PositionerRange.For(Sc99vAxis.Turntable, template.Positioner), turntableTiming)
                {
                    Speed = template.Positioner?.TurntableSpeed ?? turntableSpeed,
                };
                t.Connect();
            }
        }
        catch
        {
            m?.Dispose();
            t?.Dispose();
            throw;
        }
        return new Sc99vRunPositioner(m, mast?.Name ?? "", mast?.Uri ?? "", t, turntable?.Name ?? "", turntable?.Uri ?? "");
    }

    public bool HasMast => _mast is not null;
    public bool HasTurntable => _turntable is not null;

    public event Action<Sc99vAxis, double>? PositionRead;

    public string Describe() => string.Join("; ", new[]
    {
        _mast is null ? null : $"mast '{_mastName}' at {_mastUri}",
        _turntable is null ? null : $"turntable '{_turntableName}' at {_turntableUri}"
    }.OfType<string>());

    private static string M(double cm) => (cm / 100).ToString("0.##", CultureInfo.InvariantCulture);
    private static string List(IEnumerable<double> v) => string.Join(", ", v.Select(x => x.ToString("G4", CultureInfo.InvariantCulture)));

    public IReadOnlyList<string> Check(IReadOnlyList<double> heightsM, IReadOnlyList<double> anglesDeg, IReadOnlyList<string> polarizations)
    {
        var problems = new List<string>();
        if (_mast is { } mast && heightsM.Count > 0)
        {
            var (lower, upper) = mast.ReadSoftLimits();
            var outside = heightsM.Where(h => h * 100 < lower || h * 100 > upper).ToList();
            if (outside.Count > 0)
                problems.Add($"{mast.Profile.Name}: the controller's soft limits are {M(lower)}–{M(upper)} m, and the prescan height(s) {List(outside)} m are outside them");
            // the controller keeps a vertical antenna between VL and VU (E6 outside): the check finds a height that the controller would refuse now, and not when the antenna is up the mast
            if (polarizations.Any(p => p.Trim().Equals("V", StringComparison.OrdinalIgnoreCase)) && mast.ReadVerticalLimits() is { } v)
            {
                var outsideV = heightsM.Where(h => h * 100 < v.Lower || h * 100 > v.Upper).ToList();
                if (outsideV.Count > 0)
                    problems.Add($"{mast.Profile.Name}: the antenna can be vertical only between {M(v.Lower)} and {M(v.Upper)} m (the controller's VL/VU), and the run measures the V polarisation — " +
                                 $"the prescan height(s) {List(outsideV)} m are outside that range. Change the heights, or change the vertical limits of the controller");
            }
        }
        if (_turntable is { } table && anglesDeg.Count > 0)
        {
            switch (table.ReadContinuousRotation())
            {
                case true: problems.Add($"{table.Profile.Name}: continuous rotation is ON (CR 0), so the controller's soft limits are off — first set continuous rotation to off at the controller"); break;
                case null: problems.Add($"{table.Profile.Name} does not answer CR, so Caffeinated EMC does not know if continuous rotation is off — the run does not turn the turntable"); break;
            }
            var (lower, upper) = table.ReadSoftLimits();
            var outside = anglesDeg.Where(a => a < lower || a > upper).ToList();
            if (outside.Count > 0)
                problems.Add($"{table.Profile.Name}: the controller's soft limits are {Sc99vPositioner.Format(lower)}–{Sc99vPositioner.Format(upper)}°, and the prescan angle(s) {List(outside)}° are outside them");
        }
        return problems;
    }

    private Sc99vMover Mast => _mast ?? throw new SafetyException("no mast is set up for this run: the run cannot turn the antenna and cannot move the mast");
    private Sc99vMover Turntable => _turntable ?? throw new SafetyException("no turntable is set up for this run (the turntable range of the template and the turntable channel of the station are both necessary)");

    public void SetPolarization(string polarization, CancellationToken cancel) => Mast.SetPolarization(polarization, cancel);

    public double MoveMast(double heightM, CancellationToken cancel, Action<double>? whileMoving = null)
    {
        Action<double>? onRead = whileMoving is null ? null : cm => whileMoving(cm / 100);
        if (onRead is not null) Mast.PositionRead += onRead;
        try { return Mast.MoveTo(Math.Round(heightM * 100, 2), cancel).Reached / 100; }
        finally { if (onRead is not null) Mast.PositionRead -= onRead; }
    }

    public double MoveTurntable(double deg, CancellationToken cancel, Action<double>? whileMoving = null)
    {
        if (whileMoving is not null) Turntable.PositionRead += whileMoving;
        try { return Turntable.MoveTo(Math.Round(deg, 2), cancel).Reached; }
        finally { if (whileMoving is not null) Turntable.PositionRead -= whileMoving; }
    }

    public (double? MastM, double? TurntableDeg) MoveTo(double? heightM, double? deg, CancellationToken cancel)
    {
        if (heightM is null && deg is null) return (null, null);
        if (heightM is null) return (null, MoveTurntable(deg!.Value, cancel));
        if (deg is null) return (MoveMast(heightM.Value, cancel), null);
        // the two axes at the same time, each on its own thread: the first failure cancels the other axis, and the mover of that axis then sends ST
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var token = linked.Token;
        double mastRead = double.NaN, tableRead = double.NaN;
        var mast = Task.Run(() => { try { mastRead = MoveMast(heightM.Value, token); } catch { linked.Cancel(); throw; } }, CancellationToken.None);
        var table = Task.Run(() => { try { tableRead = MoveTurntable(deg.Value, token); } catch { linked.Cancel(); throw; } }, CancellationToken.None);
        try { Task.WaitAll(mast, table); }
        catch (AggregateException ex)
        {
            // the real reason first: the cancellation that came after the failure of the other axis is not the important fact
            var real = ex.InnerExceptions.FirstOrDefault(e => e is not OperationCanceledException) ?? ex.InnerExceptions[0];
            if (real is OperationCanceledException && cancel.IsCancellationRequested) throw new OperationCanceledException(cancel);
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(real).Throw();
        }
        return (mastRead, tableRead);
    }

    public string? ReadPolarization()
    {
        try { return _mast?.ReadPolarization(); }
        catch (Exception) { return null; } // not read: the final continues with the polarisation to which the run turned the antenna
    }

    public (double? MastM, double? TurntableDeg) ReadPositions()
    {
        double? mast = null, table = null;
        try { if (_mast is { } m) mast = m.ReadPosition() / 100; } catch (Exception) { /* not read */ }
        try { if (_turntable is { } t) table = t.ReadPosition(); } catch (Exception) { /* not read */ }
        return (mast, table);
    }

    public string ReadPosition()
    {
        var parts = new List<string>();
        try
        {
            if (_mast is { } m) parts.Add($"mast '{_mastName}' {(m.ReadPosition() / 100).ToString("F2", CultureInfo.InvariantCulture)} m, antenna {m.ReadPolarization()}");
            if (_turntable is { } t) parts.Add($"turntable '{_turntableName}' {t.ReadPosition().ToString("F1", CultureInfo.InvariantCulture)}°");
        }
        catch (Exception) { /* not read: the record contains only the confirmed values */ }
        return string.Join("; ", parts);
    }

    public string Release() => string.Join("; ", new[] { _mast?.RestoreSpeed(), _turntable?.RestoreSpeed() }.Where(n => n is { Length: > 0 }));

    public void Dispose()
    {
        _mast?.Dispose();
        _turntable?.Dispose();
    }
}
