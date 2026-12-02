using System.Globalization;
using Caffeinated.Core;
using Caffeinated.Drivers.Virtual;

namespace Caffeinated.Drivers.Sunol;

/// <summary>The positioner that a controller channel drives. Each channel is its own GPIB device (SC110V manual p.14, 3.5.1).</summary>
public enum Sc99vAxis
{
    /// <summary>The antenna mast: positions in cm (manual p.14, 3.3), and P? reads the polarisation.</summary>
    Tower,
    /// <summary>The turntable: positions in degrees.</summary>
    Turntable
}

/// <summary>The content of the controller's standard event register, bit by bit (manual p.18–19). A read clears it (p.15).</summary>
[Flags]
public enum Sc99vEvents
{
    None = 0,
    /// <summary>B2: the GPIB parser overflowed with commands.</summary>
    QueryError = 1 << 2,
    /// <summary>B3: the positioner does not respond to motion commands, or a hard limit blocks it (LCD E1).</summary>
    HardLimitOrNoResponse = 1 << 3,
    /// <summary>B4: the motion was not achieved because of a soft or vertical limit (LCD E5/E6).</summary>
    StoppedBySoftLimit = 1 << 4,
    /// <summary>B5: a command was invalid.</summary>
    CommandError = 1 << 5,
    /// <summary>B7: the controller was powered up or reset since the register was last read.</summary>
    PowerOn = 1 << 7
}

/// <summary>One read-only look at one controller channel.</summary>
public sealed record PositionerStatus(
    Sc99vAxis Axis,
    string Idn,
    double Position,
    string Polarization,
    bool Moving,
    bool Increasing,
    double LowerLimit,
    double UpperLimit,
    Sc99vEvents Events)
{
    /// <summary>"cm" for the tower, "°" for the turntable — the controller's own units (manual p.14, 3.3).</summary>
    public string Unit => Sc99vPositioner.UnitOf(Axis);

    /// <summary>The mast height in metres; null for a turntable.</summary>
    public double? HeightM => Axis == Sc99vAxis.Tower ? Position / 100 : null;

    /// <summary>The optional set-up reads (continuous rotation, tolerance, over-shoot correction, vertical limits).</summary>
    public PositionerSetup? Setup { get; init; }

    public override string ToString()
    {
        var sep = Unit == "°" ? "" : " ";
        var where = Axis == Sc99vAxis.Tower
            ? $"height {HeightM!.Value.ToString("F2", CultureInfo.InvariantCulture)} m"
            : $"angle {Position.ToString("F2", CultureInfo.InvariantCulture)}°";
        var pol = Polarization.Length > 0 ? $", antenna {Polarization}" : "";
        var motion = Moving ? $", MOVING {(Increasing ? "up" : "down")}" : ", stopped";
        // continuous rotation sets the soft limits to off (§3.4): the text says this together with the limits, not after them
        var limits = Setup?.ContinuousRotation == true
            ? $", CONTINUOUS ROTATION ON — soft limits {Sc99vPositioner.Format(LowerLimit)} to {Sc99vPositioner.Format(UpperLimit)}{sep}{Unit} NOT enforced"
            : $", soft limits {Sc99vPositioner.Format(LowerLimit)} to {Sc99vPositioner.Format(UpperLimit)}{sep}{Unit}";
        var setup = Setup is { } s ? s.Describe(Unit) : "";
        var events = Events == Sc99vEvents.None ? "" : $", events: {Sc99vPositioner.Describe(Events)}";
        return where + pol + motion + limits + setup + events;
    }
}

/// <summary>
/// The set-up of a channel as the optional reads found it (SC110V manual p.23). Each is null if the controller did
/// not answer that mnemonic (<see cref="NotAnswered"/>) or if it does not apply to the axis.
/// </summary>
public sealed record PositionerSetup(
    bool? ContinuousRotation,
    double? Tolerance,
    bool? OvershootCorrection,
    (double Lower, double Upper)? VerticalLimits,
    IReadOnlyList<string> NotAnswered,
    int? Speed = null)
{
    /// <summary>", vertical 100 to 400 cm, tolerance 1 cm, over-shoot correction on, speed 3 of 0–3; not answered: CR" — the parts that are available.</summary>
    public string Describe(string unit)
    {
        var sep = unit == "°" ? "" : " ";
        var parts = new List<string>();
        if (ContinuousRotation == false) parts.Add("continuous rotation off");
        if (VerticalLimits is { } v) parts.Add($"vertical antenna {Sc99vPositioner.Format(v.Lower)} to {Sc99vPositioner.Format(v.Upper)}{sep}{unit}");
        if (Tolerance is { } t) parts.Add($"tolerance {Sc99vPositioner.Format(t)}{sep}{unit}");
        if (OvershootCorrection is { } o) parts.Add($"over-shoot correction {(o ? "on" : "off")}");
        if (Speed is { } sp) parts.Add($"speed {sp} of 0–3");
        if (NotAnswered.Count > 0) parts.Add($"not answered: {string.Join(", ", NotAnswered)}");
        return parts.Count == 0 ? "" : ", " + string.Join(", ", parts);
    }
}

/// <summary>
/// One channel (tower or turntable) of the lab's Sunol Sciences SC99V positioner controller, READ-ONLY.
///
/// No SC99V programming manual was found. The commands are the commands of the SC110V manual (Sunol Sciences,
/// "Motion Controller Model SC110V", SC110V-Ed.03, the lab's copy), which is the same family: a third-party copy of
/// that command list has the title "SC99V_GPIB".
/// Each query below gives the manual page. The lab's unit was not seen to answer any of them; docs/emissions-scan.md
/// lists them for the first rack check.
///
/// Dialect (p.14, 3.5.2): a bare mnemonic READS ("CP", "UL"), and a mnemonic with a number after it WRITES ("CP 125").
/// Thus a typing error here is not a harmless query. <see cref="Queries"/> holds the only strings that this class
/// sends, and a test makes sure of this. In particular, "CP" with a number after it would redefine the position
/// while nothing moves, and the controller would then disagree with its hard limits (p.20, 4.1). Nothing in
/// Caffeinated EMC sends it.
///
/// The guard (invariant 2): the controller has no SYST:ERR?. Its error report is the standard event register,
/// <c>*ESR?</c> (p.15, bits p.18), and a read clears it. Every reply here counts only after *ESR? was read and
/// shows no command error or query error. *ESR? also contains the positioner events (a hard limit, a soft limit, a
/// power cycle). These are kept in <see cref="Events"/> and are not read as a rejected query.
/// </summary>
public class Sc99vPositioner : ScpiInstrument
{
    // ---- IEEE 488.2 common queries (manual p.15–16) ----
    public const string IdnQuery = "*IDN?";            // p.15: four fields, for example "SC,104V,0,02"
    public const string EventQuery = "*ESR?";          // p.15: 0–255, cleared when read; bits p.18
    public const string StalledQuery = "*OPC?";        // p.15 / p.23: 1 = stalled, 0 = in motion
    public const string StatusByteQuery = "*STB?";     // p.16: B0 = in motion, B3 = direction (1 = increasing) (p.17)

    // ---- device reads (manual p.23; a bare mnemonic is a read, p.14) ----
    public const string PositionQuery = "CP";          // p.23: current position, cm (tower) or degrees (p.14, 3.3)
    public const string PolarizationQuery = "P?";      // p.23: 0 = vertical, 1 = horizontal (tower)
    public const string UpperLimitQuery = "UL";        // p.23: upper soft limit, whole number
    public const string LowerLimitQuery = "LL";        // p.23: lower soft limit, whole number

    // ---- optional reads (manual p.23; set-up items L.7–L.12 p.9, A.9–A.10 p.11, continuous rotation §3.4 p.13) ----
    // The SC110V has them; it is possible that an older SC99V does not. Each is asked without the bus ladder. A command
    // error or no reply means "not on this controller" (OptionalRead), never a failed check.
    public const string ContinuousRotationQuery = "CR"; // turntable: 0 = continuous rotation ON (limits off), 1 = off (limits on) — footnote p.23
    public const string ToleranceQuery = "TOL";          // 0, 1 or 2 cm/° of under-shoot that the controller accepts on GOTO (L.12, p.9)
    public const string OvershootQuery = "OSC";          // over-shoot correction: 1 = enabled, 0 = disabled (L.11, p.9)
    public const string VerticalUpperQuery = "VU";       // tower: the highest mast position for a vertical antenna, whole cm (L.8)
    public const string VerticalLowerQuery = "VL";       // tower: the lowest mast position for a vertical antenna, whole cm (L.7)
    public const string SpeedQuery = "SP";               // the speed setting, 0 (slowest) to 3 (set-up p.9): a bare SP reads it; the mover writes it only if a speed is set (item 14 of 2026-10-23)

    /// <summary>The optional reads, by axis: continuous rotation is only for a turntable (§3.4), vertical limits are only for a tower (L.7–L.8), and the speed is for the two.</summary>
    public static IReadOnlyList<string> OptionalQueriesFor(Sc99vAxis axis) => axis == Sc99vAxis.Tower
        ? new[] { ToleranceQuery, OvershootQuery, VerticalLowerQuery, VerticalUpperQuery, SpeedQuery }
        : new[] { ToleranceQuery, OvershootQuery, ContinuousRotationQuery, SpeedQuery };

    /// <summary>All that this read-only driver is permitted to put on the wire. A test makes sure that it sends exactly these.</summary>
    public static readonly IReadOnlyList<string> Queries = new[]
    {
        IdnQuery, EventQuery, StalledQuery, StatusByteQuery, PositionQuery, PolarizationQuery, UpperLimitQuery, LowerLimitQuery,
        ContinuousRotationQuery, ToleranceQuery, OvershootQuery, VerticalUpperQuery, VerticalLowerQuery, SpeedQuery
    };

    public Sc99vAxis Axis { get; }

    public Sc99vPositioner(DeviceProfile profile, ITransport transport, Sc99vAxis axis) : base(profile, transport) => Axis = axis;

    private Sc99vEvents _events;

    /// <summary>Every positioner event (*ESR? bits 3, 4, 7) seen since the last <see cref="TakeEvents"/>.</summary>
    public Sc99vEvents Events => _events;

    /// <summary>Gives the events that were seen until now, and discards them.</summary>
    public Sc99vEvents TakeEvents()
    {
        var e = _events;
        _events = Sc99vEvents.None;
        return e;
    }

    /// <summary>
    /// Opens the connection and reads the event register one time. Thus the first query of this program does
    /// not get the blame for the content that an earlier program left there (the events are kept). The base
    /// class would drain SYST:ERR? (this controller does not have it) and send init commands. A profile that
    /// asks for those is refused.
    /// </summary>
    public override void Connect()
    {
        if (Profile.InitCommands().Count > 0)
            throw new SafetyException($"{Profile.Name}: the positioner driver sends no init commands. Remove the init quirks from the profile ({string.Join(", ", Profile.InitCommands())})");
        if (Profile.DrainErrorQueueOnConnect)
            throw new SafetyException($"{Profile.Name}: the SC99V has no SYST:ERR? queue. Remove the drainErrorQueueOnConnect quirk");
        Transport.Open();
        _events |= ReadEventRegister() & ~(Sc99vEvents.CommandError | Sc99vEvents.QueryError);
    }

    /// <summary>
    /// A query whose reply counts only if *ESR? after it shows no command error or query error. The two go
    /// through the bus-recovery ladder. A reply that never comes is a bus fault, never a reading.
    /// </summary>
    protected string Ask(string query)
    {
        var reply = RawQuery(query);
        CheckEvents(query);
        return reply.Trim();
    }

    /// <summary>Reads *ESR? after <paramref name="command"/>: a command or query error rejects it; the positioner events are kept.</summary>
    protected Sc99vEvents CheckEvents(string command)
    {
        var e = ReadEventRegister();
        _events |= e & (Sc99vEvents.HardLimitOrNoResponse | Sc99vEvents.StoppedBySoftLimit | Sc99vEvents.PowerOn);
        if ((e & (Sc99vEvents.CommandError | Sc99vEvents.QueryError)) != 0)
            throw new ScpiException($"{Profile.Name} rejected '{command}': *ESR? {(int)e} ({Describe(e)})");
        return e;
    }

    private Sc99vEvents ReadEventRegister()
    {
        var reply = RawQuery(EventQuery).Trim();
        if (!int.TryParse(reply, NumberStyles.Integer, CultureInfo.InvariantCulture, out var esr) || esr is < 0 or > 255)
            throw new ScpiException($"{Profile.Name}: *ESR? answered '{reply}', not an event register (0–255). It is possible that the reply is for a different query");
        return (Sc99vEvents)esr;
    }

    public string ReadIdentity() => Ask(IdnQuery);

    /// <summary>The current position in the controller's units: cm for the tower, degrees for the turntable.</summary>
    public double ReadPosition() => Number(PositionQuery);

    /// <summary>True while the positioner moves (*OPC? = 0).</summary>
    public bool ReadMoving() => Ask(StalledQuery) switch
    {
        "1" => false,
        "0" => true,
        var r => throw new ScpiException($"{Profile.Name}: *OPC? answered '{r}', not 1 (stalled) or 0 (in motion)")
    };

    /// <summary>The status byte's motion bits (p.16–17): B0 in motion, B3 direction (1 = increasing).</summary>
    public (bool Moving, bool Increasing) ReadMotion()
    {
        var stb = (int)Number(StatusByteQuery);
        return ((stb & 1) != 0, (stb & 8) != 0);
    }

    /// <summary>"V" or "H" (p.23: P? → 0 vertical, 1 horizontal). The tower only: a turntable carries no antenna.</summary>
    public string ReadPolarization()
    {
        if (Axis != Sc99vAxis.Tower)
            throw new ScpiException($"{Profile.Name} is a turntable: it has no antenna polarisation to read");
        return Ask(PolarizationQuery) switch
        {
            "0" => "V",
            "1" => "H",
            var r => throw new ScpiException($"{Profile.Name}: P? answered '{r}', not 0 (vertical) or 1 (horizontal)")
        };
    }

    /// <summary>The controller's own soft limits, in its units (p.23).</summary>
    public (double Lower, double Upper) ReadSoftLimits() => (Number(LowerLimitQuery), Number(UpperLimitQuery));

    /// <summary>One read-only look at everything above, and the optional set-up reads.</summary>
    public PositionerStatus ReadStatus()
    {
        var idn = ReadIdentity();
        var position = ReadPosition();
        var polarization = Axis == Sc99vAxis.Tower ? ReadPolarization() : "";
        var stalled = !ReadMoving();
        var (moving, increasing) = ReadMotion();
        var (lower, upper) = ReadSoftLimits();
        var setup = ReadSetup();
        // two reads with a short time between them: a positioner that started or stopped at that moment is counted as moving
        moving |= !stalled;
        return new PositionerStatus(Axis, idn, position, polarization, moving, increasing, lower, upper, _events) { Setup = setup };
    }

    // ---- optional reads ----

    private readonly HashSet<string> _notAnswered = new(StringComparer.Ordinal);

    /// <summary>The optional mnemonics that this controller refused or did not answer (each is asked one time, then not again).</summary>
    public IReadOnlyCollection<string> NotAnswered => _notAnswered;

    /// <summary>
    /// A read that this controller possibly does not have. It is asked WITHOUT the bus ladder (a silence is "not on
    /// this unit", not a bus fault), then *ESR? is read: a command error or query error means the same. In the two
    /// cases the mnemonic is remembered and not asked again. Thus a missing mnemonic costs one timeout, not one for
    /// each move. The positioner events in *ESR? are kept as always.
    /// Null = not answered. A reply that is not what the manual gives is also null (and not remembered: it is possible
    /// that it is a late reply that crossed this one).
    /// </summary>
    protected string? AskOptional(string query)
    {
        if (_notAnswered.Contains(query)) return null;
        var reply = TryQuery(query);
        var e = ReadEventRegister();
        _events |= e & (Sc99vEvents.HardLimitOrNoResponse | Sc99vEvents.StoppedBySoftLimit | Sc99vEvents.PowerOn);
        if (reply is null || (e & (Sc99vEvents.CommandError | Sc99vEvents.QueryError)) != 0)
        {
            _notAnswered.Add(query);
            return null;
        }
        return reply.Trim();
    }

    private double? OptionalNumber(string query) =>
        AskOptional(query) is { } r &&
        double.TryParse(r.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? r,
                        NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v)
            ? v : null;

    /// <summary>
    /// Tells if the turntable turns continuously (CR 0: the controller's limits are OFF, thus the soft limits are not
    /// enforced and the angle wraps 359.99 → 0, §3.4). Null if the controller does not answer CR, or for a tower (§3.4:
    /// not applicable to towers, thus not asked).
    /// </summary>
    public bool? ReadContinuousRotation()
    {
        if (Axis != Sc99vAxis.Turntable) return null;
        return OptionalNumber(ContinuousRotationQuery) switch { 0 => true, 1 => false, _ => null };
    }

    /// <summary>The distance before a GOTO target that the controller accepts as arrived (TOL 0–2, cm or °); null if not answered.</summary>
    public double? ReadTolerance() => OptionalNumber(ToleranceQuery) is { } t && t is >= 0 and <= 2 ? t : null;

    /// <summary>Tells if the controller corrects over-shoot and under-shoot itself (OSC 1/0); null if not answered.</summary>
    public bool? ReadOvershootCorrection() => OptionalNumber(OvershootQuery) switch { 1 => true, 0 => false, _ => null };

    /// <summary>The mast positions between which the antenna is permitted to be vertical (VL, VU; cm); null for a turntable or if not answered.</summary>
    public (double Lower, double Upper)? ReadVerticalLimits()
    {
        if (Axis != Sc99vAxis.Tower) return null;
        var lower = OptionalNumber(VerticalLowerQuery);
        var upper = OptionalNumber(VerticalUpperQuery);
        return lower is { } l && upper is { } u ? (l, u) : null;
    }

    /// <summary>The controller's speed setting, 0 (slowest) to 3 (SP, set-up p.9); null if not answered or not one of them.</summary>
    public int? ReadSpeed() => OptionalNumber(SpeedQuery) is { } s && s is >= 0 and <= 3 && Math.Abs(s - Math.Round(s)) < 1e-9 ? (int)Math.Round(s) : null;

    /// <summary>The optional set-up reads for this axis, with the mnemonics that were not answered.</summary>
    public PositionerSetup ReadSetup()
    {
        var (cr, tol, osc, vertical, speed) = (ReadContinuousRotation(), ReadTolerance(), ReadOvershootCorrection(), ReadVerticalLimits(), ReadSpeed());
        return new(cr, tol, osc, vertical, OptionalQueriesFor(Axis).Where(_notAnswered.Contains).ToList(), speed);
    }

    protected double Number(string query)
    {
        var value = ParseNumber(Ask(query), $"{Profile.Name} {query}");
        if (!double.IsFinite(value)) throw new ScpiException($"{Profile.Name}: {query} answered {value}, not a reading");
        return value;
    }

    /// <summary>
    /// The channels that a command line names: "tower=&lt;uri&gt;,turntable=&lt;uri&gt;" (one of them alone is also
    /// permitted; the SC99V has one GPIB address for each channel, TDK uses tower GPIB0::22, turntable GPIB0::9). If
    /// there are several, each has the station's name for it after the kind ("mast 3 m=…,mast 10 m=…,turntable=…").
    /// The alternative is "virtual://sc99v" for the simulated channels. Throws <see cref="ArgumentException"/> with a
    /// sentence for the operator.
    /// </summary>
    public static IReadOnlyList<(Sc99vAxis Axis, string Uri, string Name)> ParseChannels(string value)
    {
        if (value.Trim().Equals("virtual://sc99v", StringComparison.OrdinalIgnoreCase))
            return new[]
            {
                (Sc99vAxis.Tower, VirtualSc99v.TowerUris[0], "mast 1"), (Sc99vAxis.Tower, VirtualSc99v.TowerUris[1], "mast 2"),
                (Sc99vAxis.Turntable, VirtualSc99v.TurntableUri, "turntable")
            };
        var channels = new List<(Sc99vAxis, string, string)>();
        foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = part.IndexOf('=');
            var label = eq > 0 ? part[..eq].Trim() : "";
            var space = label.IndexOf(' ');
            var kind = (space < 0 ? label : label[..space]).ToLowerInvariant();
            var axis = kind switch
            {
                "tower" or "mast" => Sc99vAxis.Tower,
                "turntable" => Sc99vAxis.Turntable,
                _ => throw new ArgumentException($"'{part}' does not identify its channel. Write tower=<uri> or turntable=<uri>. With a name, write \"mast 3 m=<uri>\". The SC99V has one GPIB address for each channel (TDK uses tower=visa://GPIB0::22::INSTR, turntable=visa://GPIB0::9::INSTR)")
            };
            var name = space < 0 ? kind : label[(space + 1)..].Trim();
            var uri = part[(eq + 1)..].Trim();
            if (uri.Length == 0) throw new ArgumentException($"'{part}' gives no address");
            if (channels.Any(c => c.Item1 == axis && c.Item3.Equals(name, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException($"the {(axis == Sc99vAxis.Tower ? "mast" : "turntable")} '{name}' is in the list two times. Give each channel its own name (\"mast 3 m=…,mast 10 m=…\")");
            channels.Add((axis, uri, name));
        }
        if (channels.Count == 0) throw new ArgumentException("no channel is named");
        return channels;
    }

    /// <summary>A profile for one channel: read-only, no init commands, 3 s replies (it answers from a buffer).</summary>
    public static DeviceProfile ProfileFor(Sc99vAxis axis, string uri) => new()
    {
        Name = axis == Sc99vAxis.Tower ? "SC99V tower" : "SC99V turntable",
        Class = DeviceClass.Positioner,
        Model = "Sunol Sciences SC99V",
        TransportUri = uri,
        Mode = DeviceProfile.IsHardwareTransport(uri) ? DeviceMode.Physical : DeviceMode.Virtual,
        Quirks = { ["settleMs"] = "0", ["timeoutMs"] = "3000" }
    };

    public static string UnitOf(Sc99vAxis axis) => axis == Sc99vAxis.Tower ? "cm" : "°";

    public static string Format(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    public static string Describe(Sc99vEvents e)
    {
        var parts = new List<string>();
        if (e.HasFlag(Sc99vEvents.CommandError)) parts.Add("command error");
        if (e.HasFlag(Sc99vEvents.QueryError)) parts.Add("query error (parser overflow)");
        if (e.HasFlag(Sc99vEvents.HardLimitOrNoResponse)) parts.Add("the positioner does not respond or is at a hard limit (E1)");
        if (e.HasFlag(Sc99vEvents.StoppedBySoftLimit)) parts.Add("a soft or vertical limit refused the motion (E5/E6)");
        if (e.HasFlag(Sc99vEvents.PowerOn)) parts.Add("powered up or reset since the last read");
        return parts.Count == 0 ? "none" : string.Join("; ", parts);
    }
}
