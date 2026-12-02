using System.Diagnostics;
using System.Globalization;
using Caffeinated.Core;

namespace Caffeinated.Drivers.Sunol;

/// <summary>
/// The positions to which one axis is permitted to go, in the controller's units (cm for the tower, degrees for the
/// turntable), and how near to the target is counted as arrived.
/// </summary>
public sealed record PositionerRange(double Min, double Max, double Tolerance)
{
    /// <summary>
    /// The distance that a positioner is permitted to go past the range before it is counted as a runaway. The lab's
    /// turntable overshoots its target by a degree or two at speed 3 and is moved back (2026-10-21: GOTO 0 stopped at
    /// −1.25°, and GOTO 359 one time continued to 380 before the mover watched the position). The controller's own soft
    /// limits continue to limit every move.
    /// </summary>
    public double Overshoot { get; init; }

    /// <summary>The number of times that a move is sent again when it came to rest before or past its target. This corrects the controller's overshoot.</summary>
    public const int Corrections = 2;
    /// <summary>The travel of the mast that contains this range (the unit of the range is cm; the travel is in m): the travel of the station, or 1–4 m if there is none. The travel of the turntable is not examined.</summary>
    public MastTravel Travel { get; init; } = MastTravel.Default;

    /// <summary>
    /// The range for <paramref name="axis"/> from the template. The mast: the range of the template (1–4 m if there is
    /// none), inside the <paramref name="travel"/> of the station (the Channels of the Positioner tab; 1–4 m until the
    /// station gives one). A template that asks for more than the travel of the mast is refused here, before anything
    /// moves. The turntable: only the range of the template. A template without a range never turns the turntable.
    /// </summary>
    public static PositionerRange For(Sc99vAxis axis, EmissionsPositionerLimits? limits, MastTravel? travel = null)
    {
        if (limits is not null && limits.Problems() is { Count: > 0 } problems)
            throw new SafetyException($"the template has positioner limits that the program cannot use: {string.Join("; ", problems)}");
        if (axis == Sc99vAxis.Tower)
        {
            var tv = travel ?? MastTravel.Default;
            if (tv.Problem() is { } bad) throw new SafetyException($"the station's {bad} (the Positioner tab's Channels)");
            var l = limits ?? new EmissionsPositionerLimits();
            if (!tv.Contains(l.MastMinM, l.MastMaxM))
                throw new SafetyException($"the template's mast range {l.MastMinM.ToString("G4", CultureInfo.InvariantCulture)}–{l.MastMaxM.ToString("G4", CultureInfo.InvariantCulture)} m " +
                                          $"is outside this mast's travel, {tv.Text} (the Positioner tab's Channels); nothing was sent. Decrease the mast range of the template, or set the mast's travel to the travel that the mast has");
            return new PositionerRange(l.MastMinM * 100, l.MastMaxM * 100, 2) { Overshoot = OvershootFor(axis), Travel = tv };
        }
        if (limits?.TurntableMinDeg is not { } lo || limits.TurntableMaxDeg is not { } hi)
            throw new SafetyException("the template gives no turntable range (Positioner.TurntableMinDeg / TurntableMaxDeg). Caffeinated EMC does not turn the turntable without a turntable range");
        return new PositionerRange(lo, hi, 1) { Overshoot = OvershootFor(axis) };
    }

    /// <summary>The overshoot that is permitted past the range: 10 cm on the mast, 25° on the turntable (the turntable of the lab turned 21° past 359 at speed 3).</summary>
    public static double OvershootFor(Sc99vAxis axis) => axis == Sc99vAxis.Tower ? 10 : 25;

    public bool Contains(double v) => v >= Min && v <= Max;

    /// <summary>The distance of a position outside the range; 0 if the position is inside.</summary>
    public double Excess(double v) => v < Min ? Min - v : v > Max ? v - Max : 0;
}

/// <summary>How a move is watched: how frequently, for what maximum time, and how Caffeinated EMC waits (a test steps a clock as an alternative).</summary>
public sealed record PositionerTiming(TimeSpan Poll, TimeSpan MinimumTimeout, double SlowestRatePerS, Action<TimeSpan> Sleep)
{
    public static PositionerTiming For(Sc99vAxis axis) =>
        new(TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(30), axis == Sc99vAxis.Tower ? 1.0 : 0.5, Thread.Sleep);

    /// <summary>
    /// The time that a positioner can read "stalled" before its target until the move is a failure. This is the
    /// controller's own 5–6 s safety time-out for a motor that does not turn (SC110V manual p.10), plus a small quantity.
    /// In this time, a stalled reading is a mast that did not start yet, or a controller whose *OPC? was ahead of the
    /// motor.
    /// </summary>
    public TimeSpan StallTime { get; init; } = TimeSpan.FromSeconds(6);

    /// <summary>
    /// The time that the position must stay the same before a move is counted as ended (arrived, or stalled). The *OPC?
    /// of the lab's SC110V gives no reliable data about motion. Thus rest is read from the position: at 22°/s, a
    /// turntable that continues to turn moves 2° between polls, and a stopped turntable does not move.
    /// </summary>
    public TimeSpan SettleTime { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// The time that the antenna boom takes to turn after the controller says that the turn is complete. The lab's
    /// SC110V answers P? with the new polarisation 0.1 s after PV/PH, while the boom continues to turn (chamber
    /// 2026-10-22: a scan started 0.7 s after PH, on an antenna that turned). A turn is counted as complete when this
    /// time is gone after P? first said so. The twin's own boom takes 4 s before P? says so, thus a rehearsal gives
    /// zero here.
    /// </summary>
    public TimeSpan AntennaTurn { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>The time that a move of <paramref name="distance"/> is permitted to take before it is stopped as stuck.</summary>
    public TimeSpan TimeoutFor(double distance) => MinimumTimeout + TimeSpan.FromSeconds(Math.Abs(distance) / SlowestRatePerS);
}

/// <summary>The result of a move.</summary>
public sealed record PositionerMove(Sc99vAxis Axis, double From, double Target, double Reached, TimeSpan Took)
{
    /// <summary>How near to the target was counted as arrived: the tolerance of Caffeinated EMC, or the controller's TOL if that is larger.</summary>
    public double Tolerance { get; init; }

    /// <summary>A jog that its release stopped (ST, read back) before it got to the edge to which it was sent.</summary>
    public bool Released { get; init; }

    /// <summary>The number of times that the target was sent again because the positioner came to rest near the target and not at it (the controller's overshoot).</summary>
    public int Corrections { get; init; }
}

/// <summary>
/// The SC99V channel with motion: GOTO a position, PH/PV the antenna, ST. The manual jog of the Emissions window uses
/// it (an operator at the controls), and no run uses it: automatic maximisation must have a safety review first
/// (people work in the chamber). Read-only use is <see cref="Sc99vPositioner"/>.
///
/// Every move:
/// - is refused before anything is sent if its target is outside the <see cref="PositionerRange"/> (the range of the
///   template, inside 1–4 m for the mast) or outside the controller's own soft limits, or while the positioner
///   already moves. It is also refused for a turntable with continuous rotation on (its soft limits are then off,
///   §3.4), or for a turntable that does not answer CR;
/// - is counted as arrived in the tolerance of Caffeinated EMC, or in the controller's TOL if that is larger (the
///   controller accepts that much under-shoot itself, set-up L.12);
/// - is watched (CP, *OPC?, *ESR? at each poll) and stopped with ST (read back with *OPC?) on any error: a rejected
///   command, a hard-limit or soft-limit event, a position outside the range, a bus fault, a timeout, a cancellation.
///
/// It sends only <see cref="Commands"/> (a test makes sure of this). It never sends UP/DN (they run to a limit). It
/// never sends a limit write or a position write: "CP n" would redefine the position without a move (manual p.20).
/// It sends the speed (<c>SP 0–3</c>, set-up p.9) only if <see cref="Speed"/> is set, and it writes the speed and
/// reads it back before the move.
/// </summary>
public sealed class Sc99vMover : Sc99vPositioner
{
    // motion commands, SC110V manual p.23
    public const string Stop = "ST";       // stops motion
    public const string GoTo = "GOTO";     // GOTO nn.nn: moves to nn.nn
    public const string Vertical = "PV";   // rotates the antenna to vertical
    public const string Horizontal = "PH"; // rotates the antenna to horizontal
    public const string SpeedCommand = SpeedQuery; // SP n: the speed setting 0–3 (a bare SP reads it)

    /// <summary>The mnemonics that this class is permitted to send (with the read-only <see cref="Sc99vPositioner.Queries"/>).</summary>
    public static readonly IReadOnlyList<string> Commands = Queries.Concat(new[] { Stop, GoTo, Vertical, Horizontal }).ToArray();

    public PositionerRange Range { get; }
    public PositionerTiming Timing { get; }

    /// <summary>
    /// The controller's speed setting at which this axis moves, 0 (slowest) to 3 (fastest). If it is set, the mover writes
    /// it (<c>SP n</c>) and reads it back before every move. Null does not change the controller. The value comes from the
    /// positioner limits of the template, or if there is none, from the setting of the Positioner tab for the station
    /// (the lab's list of 2026-10-23, item 14: "template and positioner settings for moving speed of mast and TT"). The
    /// twin moves the tower at 2.5/5/7.5/10 cm/s and the turntable at 1.5/3/4.5/6 °/s for 0–3. The rates of the lab's
    /// controller are a rack check.
    /// </summary>
    public int? Speed { get; set; }

    /// <summary>The speed setting that the controller had before this mover first wrote one (null: the mover wrote none yet, or the controller did not answer SP).</summary>
    private int? _speedFound;
    private bool _speedWritten;

    /// <summary>
    /// Sets the controller's speed setting back to the value that this mover found, and reads it back (TDK and the front
    /// panel then move at the speed that they had before). Gives "" if nothing was changed or the setting is back. If
    /// not, it gives the text of what stays incorrect. Never throws.
    /// </summary>
    public string RestoreSpeed()
    {
        if (!_speedWritten || _speedFound is not { } was || Speed == was) return "";
        try
        {
            Send($"{SpeedCommand} {was.ToString(CultureInfo.InvariantCulture)}");
            CheckEvents(SpeedCommand);
            return ReadSpeed() == was ? "" : $"{Profile.Name}: the speed setting did not go back to {was} (it was {Speed} for the run). Set the speed setting at the controller";
        }
        catch (Exception ex) { return $"{Profile.Name}: the program could not set the speed setting back to {was} ({ex.Message}). Set the speed setting at the controller"; }
    }

    public Sc99vMover(DeviceProfile profile, ITransport transport, Sc99vAxis axis, PositionerRange range, PositionerTiming? timing = null)
        : base(profile, transport, axis)
    {
        if (!(range.Min < range.Max) || !double.IsFinite(range.Min) || !double.IsFinite(range.Max))
            throw new SafetyException($"{profile.Name}: {range.Min}–{range.Max} is not a range in which the positioner can move");
        // the hard bound of the mast is its travel, from the equipment set-up of the station (1–4 m until the station gives one): a range never makes it wider
        if (axis == Sc99vAxis.Tower && !range.Travel.Contains(range.Min / 100, range.Max / 100))
            throw new SafetyException($"{profile.Name}: the mast moves only within its travel, {range.Travel.Text} (the Positioner tab's Channels)");
        Range = range;
        Timing = timing ?? PositionerTiming.For(axis);
    }

    /// <summary>Moves to <paramref name="target"/> (cm for the tower, degrees for the turntable) and waits until it is there.</summary>
    public PositionerMove MoveTo(double target, CancellationToken cancel = default)
    {
        var unit = UnitOf(Axis);
        // a target that is past the range by no more than the tolerance is the edge of the range. The prescan position of
        // a final is the mast as it read at the limit (400.02 cm at the 400 cm range: chamber 2026-10-22, three runs
        // refused), not a move past the limit
        if (double.IsFinite(target) && !Range.Contains(target) && Range.Excess(target) <= Range.Tolerance) target = Math.Clamp(target, Range.Min, Range.Max);
        if (!double.IsFinite(target) || !Range.Contains(target))
            throw new SafetyException($"{Profile.Name}: {Format(target)} {unit} is outside the permitted range of {Format(Range.Min)}–{Format(Range.Max)} {unit}; nothing was sent");
        cancel.ThrowIfCancellationRequested();

        if (Moving())
            throw new SafetyException($"{Profile.Name} is already in motion; nothing was sent. Something other than Caffeinated EMC moves it (possibly the front panel or TDK)");
        // continuous rotation sets the controller's limits to off (manual §3.4). The controller would not enforce the soft
        // limits that are read below, and the angle wraps 359.99 → 0. Thus a GOTO can go the long way around the cables of
        // the EUT. The mover does not turn such a turntable. It also does not turn a turntable that cannot tell (no CR):
        // there is no proof that its limits are on
        if (Axis == Sc99vAxis.Turntable)
        {
            switch (ReadContinuousRotation())
            {
                case true:
                    throw new SafetyException($"{Profile.Name}: continuous rotation is ON (CR 0). This sets the controller's soft limits to off, and Caffeinated EMC does not turn the turntable in this condition; nothing was sent. Set continuous rotation to off at the controller (limits on)");
                case null:
                    throw new SafetyException($"{Profile.Name} does not answer CR. Thus Caffeinated EMC does not know if continuous rotation is off (continuous rotation sets the soft limits to off), and it does not turn the turntable; nothing was sent");
            }
        }
        // the distance before the target that the controller itself calls "arrived" (TOL 0–2, set-up L.12). Caffeinated EMC
        // accepts at least that. If not, it would call a move that the controller completed a failure
        var controllerTolerance = ReadTolerance();
        var tolerance = Math.Max(Range.Tolerance, controllerTolerance ?? 0);
        var (lower, upper) = ReadSoftLimits();
        if (target < lower || target > upper)
            throw new SafetyException($"{Profile.Name}: {Format(target)} {unit} is outside the controller's own soft limits {Format(lower)}–{Format(upper)} {unit}; nothing was sent");
        var from = ReadPosition();
        if (TakeEvents() is var stale && stale.HasFlag(Sc99vEvents.HardLimitOrNoResponse))
            throw new SafetyException($"{Profile.Name} reports {Describe(stale)}; nothing was sent. Clear this event at the controller first");
        // the speed, if one is set: the mover writes it and reads it back before the move. If a controller refuses it (an
        // older controller without the mnemonic), the move is refused with the reason, and nothing moves
        if (Speed is { } speed)
        {
            if (speed is < 0 or > 3) throw new SafetyException($"{Profile.Name}: speed {speed} is not one of the controller's 0–3; nothing was sent");
            if (!_speedWritten) _speedFound = ReadSpeed();
            _speedWritten = true;
            Send($"{SpeedCommand} {speed.ToString(CultureInfo.InvariantCulture)}");
            CheckEvents(SpeedCommand);
            var back = Ask(SpeedCommand);
            if (!int.TryParse(back, NumberStyles.Integer, CultureInfo.InvariantCulture, out var now) || now != speed)
                throw new ScpiException($"{Profile.Name}: the speed reads back '{back}' where {speed} was set; nothing moved");
        }

        var clock = Stopwatch.StartNew();
        var elapsed = TimeSpan.Zero;
        var timeout = Timing.TimeoutFor(target - from);
        // the lab's SC110V (2026-10-21): *OPC? is not a motion flag. It answered "stalled" for a moment after GOTO before
        // the mast started to move, and 1 or 0 at random while the turntable turned at full speed. A driver that used it
        // as a motion flag reported "stopped at 100.08 cm, not at 400" during the move up. It also reported the turntable
        // as arrived at 358.25° while the turntable continued to turn (it overshot to 380). Thus only the position
        // decides. Arrived means in tolerance AND at rest for the settle time. A positioner that stalled before (or
        // past) the target gets the target again, up to two times: the controller overshoots a degree or two at speed
        // and does not come back by itself. This is a failure only after the position did not change for the
        // controller's own stall time after the last try.
        //
        // The range watch catches a runaway, not an overshoot. A position can be past the range by the overshoot
        // allowance of the axis, and by no more than at its start (a turntable that was jogged to −20° is moved back in)
        var lastProgress = TimeSpan.Zero;
        var lastAt = from;
        var restSince = TimeSpan.Zero;
        var allowedExcess = Range.Excess(from) + Range.Overshoot + Range.Tolerance;
        var corrections = 0;
        try
        {
            Send($"{GoTo} {target.ToString("0.##", CultureInfo.InvariantCulture)}");
            CheckEvents(GoTo);
            ThrowOnEvents("GOTO");
            while (true)
            {
                Timing.Sleep(Timing.Poll);
                // the time of the poll, or the time of the clock if the loop ran slower. A receiver read in PositionRead (a
                // live peek, a 28,801-point trace) makes each poll longer, and the timeout, stall and settle times are real
                // seconds
                elapsed = elapsed + Timing.Poll > clock.Elapsed ? elapsed + Timing.Poll : clock.Elapsed;
                cancel.ThrowIfCancellationRequested();
                var at = ReadPosition();
                PositionRead?.Invoke(at);
                if (Range.Excess(at) > allowedExcess)
                    throw new SafetyException($"{Profile.Name} is at {Format(at)} {unit}, outside the permitted range of {Format(Range.Min)}–{Format(Range.Max)} {unit} by more than the permitted overshoot of {Format(Range.Overshoot)} {unit}");
                if (Math.Abs(at - lastAt) > RestJitter) { lastAt = at; lastProgress = elapsed; restSince = elapsed; }
                ThrowOnEvents("the move");
                var atRest = elapsed - restSince >= Timing.SettleTime;
                if (atRest && Math.Abs(at - target) <= tolerance) break;
                if (atRest && elapsed - lastProgress >= Timing.StallTime)
                {
                    if (corrections < PositionerRange.Corrections && Math.Abs(at - target) <= Range.Overshoot + Range.Tolerance)
                    {
                        // the positioner came to rest near the target and not at it (the controller's overshoot, or TOL): the target is sent again from this near position
                        corrections++;
                        Send($"{GoTo} {target.ToString("0.##", CultureInfo.InvariantCulture)}");
                        CheckEvents(GoTo);
                        ThrowOnEvents("GOTO");
                        lastProgress = elapsed;
                        restSince = elapsed;
                        continue;
                    }
                    throw new ScpiException($"{Profile.Name} stopped at {Format(at)} {unit}, not at {Format(target)} {unit} (tolerance {Format(tolerance)}" +
                                            (controllerTolerance is { } ct ? $": Caffeinated EMC's {Format(Range.Tolerance)}, the controller's TOL {Format(ct)})" : $", Caffeinated EMC's own: the controller does not answer TOL)") +
                                            $" — no motion for {Timing.StallTime.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture)} s" + (corrections > 0 ? $" after {corrections} correction(s)" : ""));
                }
                if (elapsed > timeout)
                    throw new SafetyException($"{Profile.Name} did not get to {Format(target)} {unit} in {timeout.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture)} s (it is at {Format(at)} {unit})");
            }
        }
        catch (Exception ex)
        {
            throw Stopped(ex);
        }
        var reached = ReadPosition();
        return new PositionerMove(Axis, from, target, reached, clock.Elapsed) { Tolerance = tolerance, Corrections = corrections };
    }

    /// <summary>A position that changes by no more than this between polls did not move (the lab's mast reads 400.02 then 399.97 at rest).</summary>
    public const double RestJitter = 0.1;

    /// <summary>Each position that is read while a move is watched, on the thread that does the move (a window shows the axis travel).</summary>
    public event Action<double>? PositionRead;

    /// <summary>
    /// A jog button that is held: GOTO <paramref name="edge"/> (the end of the permitted range in the held direction,
    /// inside the controller's soft limits), until <paramref name="release"/> fires. Then ST, read back. Every check of
    /// <see cref="MoveTo"/> applies. A jog is a bounded GOTO, never UP/DN/CW/CC: those continue to the controller's soft
    /// limit. Thus, after a lost connection or a missed release, the positioner would continue to move. This jog stops
    /// at the edge in the worst case. Returns the position where it stopped; <see cref="PositionerMove.Released"/>
    /// tells that the release stopped it.
    /// </summary>
    public PositionerMove Jog(double edge, CancellationToken release)
    {
        var from = ReadPosition();
        var clock = Stopwatch.StartNew();
        try { return MoveTo(edge, release); }
        catch (OperationCanceledException) when (release.IsCancellationRequested)
        {
            // the release got to MoveTo, and MoveTo sent ST and read it back (a stop that is not read back is a
            // SafetyException, never a cancel). Or the release came before the GOTO and nothing moved
            return new PositionerMove(Axis, from, edge, ReadPosition(), clock.Elapsed) { Released = true };
        }
    }

    /// <summary>Turns the antenna to "H" or "V" and waits until P? says so (tower only).</summary>
    public void SetPolarization(string polarization, CancellationToken cancel = default)
    {
        if (Axis != Sc99vAxis.Tower) throw new SafetyException($"{Profile.Name} is a turntable: it has no antenna to turn");
        var to = polarization.Trim().ToUpperInvariant() switch
        {
            "H" => Horizontal,
            "V" => Vertical,
            _ => throw new SafetyException($"'{polarization}' is not a polarisation (H or V)")
        };
        var wanted = polarization.Trim().ToUpperInvariant();
        if (ReadPolarization() == wanted) return;
        if (Moving()) throw new SafetyException($"{Profile.Name} is already in motion; nothing was sent");
        TakeEvents();
        var elapsed = TimeSpan.Zero;
        var reachedAt = (TimeSpan?)null;
        try
        {
            Send(to);
            CheckEvents(to);
            ThrowOnEvents(to);
            // P? decides, not *OPC? (the lab's SC110V answers that at random while something moves). The antenna is
            // turned when P? said so for the settle time plus the boom's own turn time. The turn time is added
            // because the lab's controller says so immediately
            while (true)
            {
                Timing.Sleep(Timing.Poll);
                elapsed += Timing.Poll;
                cancel.ThrowIfCancellationRequested();
                var there = ReadPolarization() == wanted;
                ThrowOnEvents(to);
                if (there && reachedAt is null) reachedAt = elapsed;
                if (!there) reachedAt = null;
                if (reachedAt is { } since && elapsed - since >= Timing.SettleTime + Timing.AntennaTurn) return;
                if (elapsed > Timing.MinimumTimeout + Timing.AntennaTurn) throw new SafetyException($"{Profile.Name}: the antenna did not turn to {polarization} in {((Timing.MinimumTimeout + Timing.AntennaTurn).TotalSeconds).ToString("F0", CultureInfo.InvariantCulture)} s");
            }
        }
        catch (Exception ex)
        {
            throw Stopped(ex);
        }
    }

    /// <summary>
    /// STOP when no move of Caffeinated EMC is in progress (it is possible that the positioner moves for a different
    /// reason): opens the channel, sends ST and reads the stop back. True if *OPC? says stalled. Nothing else is sent.
    /// </summary>
    public static bool StopChannel(string uri, Sc99vAxis axis, Virtual.VirtualBench? bench = null)
    {
        // a stop never uses the range; it is only necessary that the mover has one
        var range = axis == Sc99vAxis.Tower ? PositionerRange.For(Sc99vAxis.Tower, null) : new PositionerRange(0, 1, 1);
        using var m = new Sc99vMover(ProfileFor(axis, uri), TransportFactory.Create(uri, bench), axis, range);
        m.Connect();
        return m.StopAndVerify();
    }

    /// <summary>Sends ST, then reads the position until it stays the same for the settle time. True if the stop was read back.</summary>
    public bool StopAndVerify()
    {
        Send(Stop);
        return CameToRest();
    }

    /// <summary>The maximum time that a stopped axis is permitted to coast before it must be at rest (the turntable overshoots approximately 20° at speed 3).</summary>
    private static readonly TimeSpan StopCoast = TimeSpan.FromSeconds(15);

    /// <summary>
    /// The position stays the same (in <see cref="RestJitter"/>) for the settle time, in less than <see cref="StopCoast"/>.
    /// The *OPC? of the rack answers 1 or 0 at random while the turntable turns (2026-10-21), thus it is not proof of a stop.
    /// </summary>
    private bool CameToRest()
    {
        var clock = Stopwatch.StartNew();
        var elapsed = TimeSpan.Zero;
        var last = ReadPosition();
        var stillSince = TimeSpan.Zero;
        while (elapsed < StopCoast)
        {
            Timing.Sleep(Timing.Poll);
            elapsed = elapsed + Timing.Poll > clock.Elapsed ? elapsed + Timing.Poll : clock.Elapsed;
            var at = ReadPosition();
            if (Math.Abs(at - last) > RestJitter) { last = at; stillSince = elapsed; continue; }
            if (elapsed - stillSince >= Timing.SettleTime) return true;
        }
        return false;
    }

    /// <summary>
    /// The positioner moves now: *OPC? says so, or the position changes by more than <see cref="RestJitter"/> in the settle
    /// time (*OPC? alone can say "stalled" in the middle of a turn; with one poll between two reads, a turntable that is
    /// slow or that decreases its speed reads as at rest).
    /// </summary>
    private bool Moving()
    {
        if (ReadMoving()) return true;
        var a = ReadPosition();
        for (var waited = TimeSpan.Zero; waited < Timing.SettleTime; waited += Timing.Poll)
        {
            Timing.Sleep(Timing.Poll);
            if (Math.Abs(ReadPosition() - a) > RestJitter) return true;
        }
        return false;
    }

    private void ThrowOnEvents(string what)
    {
        var e = Events & (Sc99vEvents.HardLimitOrNoResponse | Sc99vEvents.StoppedBySoftLimit);
        if (e != Sc99vEvents.None) throw new SafetyException($"{Profile.Name}: {what}: {Describe(e)}");
    }

    /// <summary>
    /// Any failure during a move: ST, read back, and the original reason together with the result of the stop. A stop
    /// that is not read back is a <see cref="SafetyException"/> for every reason (a cancel or a refused reading
    /// included). Thus no caller thinks that the positioner is at rest.
    /// </summary>
    private Exception Stopped(Exception reason)
    {
        string stop;
        var atRest = false;
        try { stop = (atRest = StopAndVerify()) ? "Caffeinated EMC sent ST and read back the stop (the positioner is at rest)" : "Caffeinated EMC sent ST, but the position still changes. Use the controller's front panel"; }
        catch (Exception ex) { stop = $"Caffeinated EMC could not confirm ST ({ex.Message}). Use the controller's front panel"; }
        var message = $"{reason.Message} — {stop}";
        if (!atRest) return new SafetyException(message, reason);
        return reason switch
        {
            OperationCanceledException => new OperationCanceledException($"the move was cancelled — {stop}", reason),
            BusFaultException bus => new BusFaultException(Profile.Name, bus.Command, stop, bus),
            ScpiException => new ScpiException(message),
            _ => new SafetyException(message)
        };
    }
}
