using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Caffeinated.Drivers.Virtual;

/// <summary>
/// One channel of the simulated Sunol SC99V controller (design-plan §1.5 sim-twin rule): a tower or a turntable
/// on its own GPIB address. It uses the dialect of the SC110V manual (SC110V-Ed.03): capital mnemonics, and one
/// string can contain more than one mnemonic, with spaces between them (p.14). A mnemonic alone reads, and a
/// mnemonic with a number writes. A reply is a number and a line feed. The channel has the IEEE 488.2 common
/// commands of p.15–16, with the *ESR? bits of p.18.
///
/// It keeps the position and moves it at a rate that the speed sets (SP 0–3, p.9): GOTO goes to a target, UP/CW and
/// DN/CC go to the soft limit, ST stops. The channel refuses a move to a position past a soft limit with E5
/// (*ESR? bit 4, p.22). If something pushes a positioner past its hard limit, it stops there with E1 (bit 3). A
/// stuck motor stops with E1 after the 5–6 s safety time-out of the manual (p.10). PV/PH turn the antenna (tower
/// only). The channel refuses them with E6 while the mast is outside the vertical limits (VL–VU). It also refuses
/// with E6 a GOTO to a position outside these limits while the antenna is vertical. The channel answers the set-up
/// reads of p.23: CR (turntable only; continuous rotation on removes the soft limits, §3.4), TOL, OSC, VU/VL
/// (tower only). A mnemonic in <see cref="VirtualSc99vChannel.Unsupported"/> is a command error with no reply. It
/// is possible that an older SC99V gives the same.
///
/// Assumptions to confirm on the rack (docs/emissions-scan.md): the *IDN? reply of the SC99V (the twin says
/// "SC,99V,0,SIM"); CP answers with two decimals; a turntable rejects P?, PV and PH as a command error; the
/// speeds (tower 2.5/5/7.5/10 cm/s, turntable 1.5/3/4.5/6 °/s) and a 4 s polarisation turn; a rejected query
/// sends no reply at all.
/// </summary>
public sealed class VirtualSc99vChannel
{
    public VirtualSc99vChannel(bool tower)
    {
        IsTower = tower;
        if (tower) { Position = 100; LowerLimit = 100; UpperLimit = 400; HardLower = 95; HardUpper = 405; }
        else { Position = 0; LowerLimit = -180; UpperLimit = 360; HardLower = -200; HardUpper = 380; }
    }

    public bool IsTower { get; }
    public string Idn { get; set; } = "SC,99V,0,SIM";

    // ---- state ----
    public double Position { get; set; }
    public double LowerLimit { get; set; }
    public double UpperLimit { get; set; }
    public double HardLower { get; set; }
    public double HardUpper { get; set; }
    /// <summary>The highest mast position (cm) at which the antenna is permitted to turn to vertical (VU, p.23).</summary>
    public double VerticalUpper { get; set; } = 400;
    /// <summary>The lowest mast position (cm) at which the antenna is permitted to be vertical (VL, p.23; set-up L.7).</summary>
    public double VerticalLower { get; set; } = 100;
    /// <summary>Turntable only: continuous rotation ON = the limits off (§3.4). The soft limits do not hold GOTO. CR answers 0 if it is on and 1 if it is off.</summary>
    public bool ContinuousRotation { get; set; }
    /// <summary>TOL (0–2, set-up L.12): the under-shoot that the controller accepts as an arrival.</summary>
    public double Tolerance { get; set; } = 1;
    /// <summary>OSC (set-up L.11): over-shoot correction on.</summary>
    public bool OvershootCorrection { get; set; } = true;
    /// <summary>GOTO stops this far before its target. This is the under-shoot that TOL lets the controller accept.</summary>
    public double StopsShortBy { get; set; }

    /// <summary>
    /// A GOTO from far away goes this far past its target and stays there (the lab's turntable at speed 3: −1.25° for
    /// GOTO 0, 380 for GOTO 359). A GOTO from near the target (not more than four times this distance) stops exactly
    /// on the target, as a correction does.
    /// </summary>
    public double OvershootBy { get; set; }
    /// <summary>The mnemonics that this controller does not have (an older SC99V): it answers them with a command error and no reply.</summary>
    public HashSet<string> Unsupported { get; } = new(StringComparer.Ordinal);
    public int Speed { get; set; } = 3;
    /// <summary>"H" or "V" (tower only).</summary>
    public string Polarization { get; set; } = "H";

    /// <summary>The target to which the positioner moves; null when the positioner is stalled.</summary>
    public double? Target { get; private set; }
    public bool Moving => (Target is not null && Clock() >= _startAt) || _polarizationDone is not null;
    public bool Increasing { get; private set; } = true;
    public int Esr { get; set; } = 128; // B7 power on: the controller came on a short time before

    /// <summary>True after something sent "CP n": the command redefines the position and nothing moves (manual p.20). Caffeinated EMC must never do this.</summary>
    public bool PositionRedefined { get; private set; }

    // ---- faults ----
    /// <summary>The motor does not turn: after 5–6 s in which the position does not change, the controller stops with E1 (p.10).</summary>
    public bool Stuck { get; set; }
    /// <summary>GOTO goes past its target to the soft limit (a controller fault: a driver must monitor the position to catch it).</summary>
    public bool OverrunsTarget { get; set; }
    /// <summary>The controller accepts ST and does nothing: the axis continues to its target (a driver must read back a stop and must not believe it).</summary>
    public bool IgnoresStop { get; set; }

    /// <summary>
    /// The seconds after GOTO before the positioner starts to move. During this time *OPC? answers stalled and the
    /// position does not change. The lab's SC110V does this (2026-10-21: the first poll after GOTO 400 read stalled
    /// at 100.08 cm).
    /// </summary>
    public double StartDelayS { get; set; }
    private double _startAt;

    /// <summary>
    /// *OPC? answers 1 (stalled) each second time while the positioner moves. The lab's SC110V did this when it turned
    /// at full speed (2026-10-21: 1, 0, 1, 1, 0 … while the position increased 2.5° for each poll). A driver must not
    /// believe it.
    /// </summary>
    public bool OpcUnreliable { get; set; }
    private int _opcAsked;

    // ---- time ----
    /// <summary>The seconds since a fixed moment. The default is real time. A test sets it so that the test itself moves the clock in steps.</summary>
    public Func<double> Clock { get; set; } = RealClock();
    /// <summary>A rehearsal runs the twin faster than real time: positions change <c>TimeScale</c> times as fast.</summary>
    public double TimeScale { get; set; } = 1;

    public static readonly double[] TowerRatesCmS = { 2.5, 5, 7.5, 10 };
    public static readonly double[] TurntableRatesDegS = { 1.5, 3, 4.5, 6 };
    public const double PolarizationTurnS = 4;
    public double Rate => (IsTower ? TowerRatesCmS : TurntableRatesDegS)[Math.Clamp(Speed, 0, 3)] * TimeScale;

    private double _last = double.NaN;
    private double? _polarizationDone;
    private string _polarizationTo = "";
    private double _stuckSince;

    private static Func<double> RealClock()
    {
        var sw = Stopwatch.StartNew();
        return () => sw.Elapsed.TotalSeconds;
    }

    /// <summary>Updates the position to the present time.</summary>
    public void Advance()
    {
        var now = Clock();
        var dt = double.IsNaN(_last) ? 0 : Math.Max(0, now - _last);
        _last = now;
        if (_polarizationDone is { } done && now >= done)
        {
            Polarization = _polarizationTo;
            _polarizationDone = null;
        }
        if (Target is not { } target) return;
        if (now < _startAt) return; // the positioner did not start yet
        if (Stuck)
        {
            if (now - _stuckSince >= 5.5) { Target = null; Esr |= 8; }
            return;
        }
        var step = Rate * dt;
        var next = Increasing ? Math.Min(Position + step, target) : Math.Max(Position - step, target);
        if (next >= HardUpper || next <= HardLower)
        {
            Position = Math.Clamp(next, HardLower, HardUpper);
            Target = null;
            Esr |= 8; // E1: a hard limit blocks the positioner
            return;
        }
        Position = next;
        if (Position == target) Target = null;
    }

    private void Start(double target)
    {
        if (Math.Abs(target - Position) < 1e-9) { Target = null; return; }
        Increasing = target > Position;
        Target = target;
        _startAt = Clock() + StartDelayS / TimeScale;
        _stuckSince = _startAt;
    }

    private static readonly Regex Token = new(@"^(\*?[A-Z]+\??)(-?\d+(\.\d+)?)?$", RegexOptions.CultureInvariant);

    public string? Handle(VirtualInstrument self, string line)
    {
        Advance();
        string? reply = null;
        var parts = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // a line of more than 40 characters, the line feed included, overflows the parser (p.26, E4)
        if (line.TrimEnd('\n').Length + 1 > 40) { Esr |= 4; return null; }
        for (var i = 0; i < parts.Length; i++)
        {
            var m = Token.Match(parts[i]);
            if (!m.Success) { Esr |= 32; return reply; }
            var mnemonic = m.Groups[1].Value;
            string? arg = m.Groups[2].Success ? m.Groups[2].Value : null;
            if (arg is null && i + 1 < parts.Length && double.TryParse(parts[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                arg = parts[++i];
            double? value = arg is null ? null : double.Parse(arg, CultureInfo.InvariantCulture);
            var r = One(mnemonic, value);
            if (r is not null) reply = r;
        }
        return reply;
    }

    private string? One(string mnemonic, double? value)
    {
        string? Error() { Esr |= 32; return null; }
        if (Unsupported.Contains(mnemonic)) return Error();
        switch (mnemonic)
        {
            case "*IDN?": return Idn;
            // the replies have the same padding as those of the lab's SC99V (NI I/O Trace, 2026-10-20: " 0", " 1", CP " 0.00  ")
            case "*OPC?": return Moving && !(OpcUnreliable && ++_opcAsked % 2 == 1) ? " 0" : " 1";
            case "*STB?": return ((Moving ? 1 : 0) | (Increasing ? 8 : 0)).ToString(CultureInfo.InvariantCulture);
            case "*ESR?":
                var e = Esr;
                Esr = 0;
                return e.ToString(CultureInfo.InvariantCulture);
            case "*CLS" or "*RST": Esr = 0; return null;
            case "CP":
                if (value is { } redefine) { Position = redefine; PositionRedefined = true; return null; }
                return " " + Position.ToString("F2", CultureInfo.InvariantCulture) + "  ";
            case "UL" or "WL":
                if (value is { } ul) { UpperLimit = Math.Round(ul); return null; }
                return UpperLimit.ToString("F0", CultureInfo.InvariantCulture);
            case "LL" or "CL":
                if (value is { } ll) { LowerLimit = Math.Round(ll); return null; }
                return LowerLimit.ToString("F0", CultureInfo.InvariantCulture);
            case "SP":
                if (value is { } sp) { if (sp is >= 0 and <= 3) Speed = (int)sp; else Esr |= 32; return null; }
                return Speed.ToString(CultureInfo.InvariantCulture);
            case "ST": if (!IgnoresStop) Target = null; return null;
            case "GOTO":
                if (value is not { } to) return Error();
                // continuous rotation: the limits are off (§3.4). Nothing holds the target to them
                if (!ContinuousRotation && (to > UpperLimit || to < LowerLimit)) { Esr |= 16; return null; } // E5
                // a vertical antenna stays between the vertical limits (L.7–L.8): E6, and nothing moves
                if (IsTower && Polarization == "V" && (to > VerticalUpper || to < VerticalLower)) { Esr |= 16; return null; }
                // a controller that stops before the target does so each time: if GOTO comes again while the position
                // is in that short distance from the target, the controller does not move at all
                if (Math.Abs(to - Position) <= StopsShortBy) return null;
                var aim = to - Math.Sign(to - Position) * StopsShortBy;
                if (OvershootBy > 0 && Math.Abs(to - Position) > 4 * OvershootBy) aim = to + Math.Sign(to - Position) * OvershootBy;
                Start(OverrunsTarget ? (to > Position ? UpperLimit : LowerLimit) : aim);
                return null;
            case "UP" or "CW": if (value is not null) return Error(); Start(UpperLimit); return null;
            case "DN" or "CC": if (value is not null) return Error(); Start(LowerLimit); return null;
            case "P?" when IsTower: return Polarization == "V" ? "0" : "1";
            case "PV" or "PH" when IsTower:
                var to2 = mnemonic == "PV" ? "V" : "H";
                if (to2 == "V" && (Position > VerticalUpper || Position < VerticalLower)) { Esr |= 16; return null; } // E6
                if (to2 != Polarization) { _polarizationTo = to2; _polarizationDone = Clock() + PolarizationTurnS / TimeScale; }
                return null;
            // set-up reads (p.23). Caffeinated EMC never writes them. The twin accepts a write as the controller does
            case "VU" when IsTower:
                if (value is { } vu) { VerticalUpper = Math.Round(vu); return null; }
                return VerticalUpper.ToString("F0", CultureInfo.InvariantCulture);
            case "VL" when IsTower:
                if (value is { } vl) { VerticalLower = Math.Round(vl); return null; }
                return VerticalLower.ToString("F0", CultureInfo.InvariantCulture);
            case "CR" when !IsTower: // §3.4: not applicable to towers
                if (value is { } cr) { if (cr is 0 or 1) ContinuousRotation = cr == 0; else Esr |= 32; return null; }
                return ContinuousRotation ? "0" : "1";
            case "TOL":
                if (value is { } tol) { if (tol is 0 or 1 or 2) Tolerance = tol; else Esr |= 32; return null; }
                return Tolerance.ToString("F0", CultureInfo.InvariantCulture);
            case "OSC":
                if (value is { } osc) { if (osc is 0 or 1) OvershootCorrection = osc == 1; else Esr |= 32; return null; }
                return OvershootCorrection ? "1" : "0";
            default: return Error();
        }
    }
}

/// <summary>
/// The simulated SC99V: two tower channels and a turntable channel, each on its own simulated address. The lab's
/// controller has two masts (GPIB 22 and 30) and a turntable (GPIB 9).
/// </summary>
public sealed class VirtualSc99v
{
    public VirtualSc99vChannel Tower { get; } = new(tower: true);
    /// <summary>The second mast: virtual://sc99v-tower2.</summary>
    public VirtualSc99vChannel Tower2 { get; } = new(tower: true);
    public VirtualSc99vChannel Turntable { get; } = new(tower: false);

    private IEnumerable<VirtualSc99vChannel> All => new[] { Tower, Tower2, Turntable };

    /// <summary>Sets the clock of every channel (tests move it in steps themselves).</summary>
    public Func<double> Clock { set { foreach (var c in All) c.Clock = value; } }

    public double TimeScale { set { foreach (var c in All) c.TimeScale = value; } }

    /// <summary>The simulated addresses of the masts, then the address of the turntable.</summary>
    public static readonly IReadOnlyList<string> TowerUris = new[] { "virtual://sc99v-tower", "virtual://sc99v-tower2" };
    public const string TurntableUri = "virtual://sc99v-turntable";
}
