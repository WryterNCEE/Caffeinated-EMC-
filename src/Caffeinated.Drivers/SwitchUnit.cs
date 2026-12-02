using Caffeinated.Core;

namespace Caffeinated.Drivers;

/// <summary>
/// Evidence that RF was off immediately before relays move. Coaxial relays are switched cold:
/// EMC32 sends ":POW -60" and ":OUTP1:STAT OFF" before every band-change relay write
/// (capture, 2026-09-21), and Caffeinated EMC does the same. A caller cannot call
/// <see cref="ISwitchUnit.SetPaths"/> without one of these, thus no one can write hot-switching by accident.
/// </summary>
public sealed class RfOffProof
{
    public string Source { get; }
    private RfOffProof(string source) => Source = source;

    /// <summary>Asks the generator. Any reply that is not exactly "0" is a refusal, not a warning.</summary>
    public static RfOffProof FromGenerator(ScpiInstrument generator)
    {
        var reply = generator.GuardedQuery("OUTP?").Trim();
        if (reply != "0")
            throw new SafetyException(
                $"{generator.Profile.Name} gives OUTP? = '{reply}' — the program moves relays only with RF off");
        return new RfOffProof($"{generator.Profile.Name} OUTP? = 0");
    }

    /// <summary>
    /// For benches that have no generator (virtual runs, unit tests, a path that is set from
    /// an editor while nothing is connected). The reason goes into the log together with the route.
    /// </summary>
    public static RfOffProof AssertedByCaller(string reason) => new($"asserted: {reason}");
}

public interface ISwitchUnit : IDisposable
{
    /// <summary>
    /// Identity check, then the init commands of the map. These commands drop every relay to rest, and
    /// that is also a relay move: RF must be proven off first, exactly as for <see cref="SetPaths"/>.
    /// </summary>
    void Connect(RfOffProof rfOff);
    string Identify();

    /// <summary>
    /// Routes the named paths, in sequence. Nothing is sent unless the full route composes
    /// without errors. <paramref name="runStart"/> also sends the run-start commands of the map first.
    /// </summary>
    SwitchRoutePlan SetPaths(IReadOnlyList<string> pathNames, RfOffProof rfOff, bool runStart = false);

    /// <summary>The values that this driver thinks the registers hold (there is no read-back for relays).</summary>
    IReadOnlyDictionary<string, int> Registers { get; }

    /// <summary>(type, detail) for the session log: switch.init, switch.route, switch.write.</summary>
    event Action<string, string>? Log;
}

/// <summary>
/// A register-mapped relay panel. The <see cref="SwitchUnitMap"/> of its profile drives it fully
/// (the TS-RSP is one; nothing here is specific to the TS-RSP). It is NOT a ScpiInstrument, and this
/// is intended: there is no error queue to use as a guard, and the device clear of the bus recovery
/// ladder must never get to a relay panel, because SDC can drop every relay. A failed write is fatal
/// to the route. Without a read-back, "probably fine" is not a state that this driver reports.
/// </summary>
public sealed class RegisterSwitchUnit : ISwitchUnit
{
    private readonly ITransport _transport;
    private readonly SwitchUnitMap _map;
    private readonly Dictionary<string, int> _registers = new(StringComparer.OrdinalIgnoreCase);
    private bool _initialised;

    public DeviceProfile Profile { get; }
    public IReadOnlyDictionary<string, int> Registers => _registers;
    public event Action<string, string>? Log;

    /// <summary>Test seam: the pause is necessary for relays, but not for unit tests.</summary>
    public Action<int> Delay { get; set; } = Thread.Sleep;

    public RegisterSwitchUnit(DeviceProfile profile, ITransport transport)
    {
        Profile = profile;
        _transport = transport;
        _map = profile.SwitchMap
            ?? throw new InvalidOperationException(
                $"{profile.Name}: this profile has no switch map — first apply the device pack for this switch unit");
        if (_map.CommandTemplate.Length == 0)
            throw new InvalidOperationException($"{profile.Name}: the switch map has no command template");
        if (_map.Problems() is { Count: > 0 } problems)
            throw new InvalidOperationException($"{profile.Name}: the program cannot use the relay map — {string.Join("; ", problems)}");
    }

    public void Connect(RfOffProof rfOff)
    {
        ArgumentNullException.ThrowIfNull(rfOff);
        if (Profile.NoIdn && Profile.ExpectedIdn is not null)
            throw new SafetyException(
                $"{Profile.Name}: the quirks noIdn and expectIdn disagree, thus the identity check cannot run — " +
                "remove noIdn (a TS-RSP answers *IDN? when its visa:// address ends in ?termchar=lf)");
        _transport.Open();

        // no error queue will ever say "wrong instrument". The identity is the only guard that
        // prevents the replay of relay bytes to any device that answers on this address
        if (Profile.ExpectedIdn is { } expected)
        {
            var idn = Identify();
            if (!idn.Contains(expected, StringComparison.OrdinalIgnoreCase))
                throw new SafetyException(
                    $"{Profile.Name}: the program expected an instrument with the identity '{expected}', but the identity was '{idn}' — the program sent no relay command");
        }

        foreach (var cmd in _map.InitCommands) Send(cmd);
        _registers.Clear();
        foreach (var cmd in _map.InitCommands)
            if (_map.TryParse(cmd) is { } parsed) _registers[parsed.Register] = parsed.Value;
        _initialised = true;
        Log?.Invoke("switch.init", $"{Profile.Name}: {_map.InitCommands.Count} init command(s) sent, registers known (RF off: {rfOff.Source})");
    }

    public string Identify()
    {
        if (Profile.NoIdn) return $"{Profile.Name} ({Profile.Model})";
        try { return _transport.Query("*IDN?", Profile.QueryTimeoutMs).Trim(); }
        catch (TimeoutException ex)
        {
            // a bus-class failure on which the runners know how to stop a run, with the probable cause
            throw new TransportException(
                $"{Profile.Name}: no answer to *IDN? ({ex.Message}) — a TS-RSP answers without EOI, thus its visa:// address must have ?termchar=lf");
        }
    }

    public SwitchRoutePlan SetPaths(IReadOnlyList<string> pathNames, RfOffProof rfOff, bool runStart = false)
    {
        ArgumentNullException.ThrowIfNull(rfOff);
        if (!_initialised)
            throw new InvalidOperationException($"{Profile.Name}: do Connect() first — the register state is unknown until init is complete");

        var plan = SwitchRouteComposer.Compose(_map, pathNames, _registers, runStart);
        if (!plan.IsSendable)
            throw new SafetyException($"{Profile.Name}: the program refused the route and sent nothing — " + string.Join("; ", plan.Errors));
        if (Profile.TouchesHardware && plan.UnverifiedMoves.Count > 0)
            throw new SafetyException(
                $"{Profile.Name}: the program refused the route and sent nothing — the route would move relay(s) {string.Join(", ", plan.UnverifiedMoves)}, " +
                "and the register and bit of these relay(s) were never verified on this bench");

        Log?.Invoke("switch.route",
            $"{Profile.Name}: {string.Join(" + ", pathNames)} → {(plan.Commands.Count == 0 ? "no change" : string.Join(" ", plan.Commands))} " +
            $"(RF off: {rfOff.Source})" +
            (plan.Assumptions.Count > 0 ? $"; assumed at rest since init: {string.Join(", ", plan.Assumptions)}" : ""));

        foreach (var cmd in plan.Commands)
        {
            Send(cmd); // throws on failure: _registers then continues to describe the last state that WAS written
            if (_map.TryParse(cmd) is { } parsed) _registers[parsed.Register] = parsed.Value;
        }
        return plan;
    }

    private void Send(string command)
    {
        _transport.WriteRaw(command);
        Log?.Invoke("switch.write", command);
        if (_map.InterWriteDelayMs > 0) Delay(_map.InterWriteDelayMs);
    }

    public void Dispose() => _transport.Dispose();
}
