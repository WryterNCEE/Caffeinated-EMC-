using Caffeinated.Core;
using Caffeinated.Drivers;

namespace Caffeinated.Engine;

/// <summary>
/// The start of every run that keys RF (roadmap E-14). It is one sequence for the playback, the
/// calibration, the gain survey and the linearity check. Before, these had four versions of it, and
/// the versions became different. (One identified nothing. One never read its modulation back. One
/// checked the units of the meter before routing and one after. One did not hear the bus recovery
/// of its probe.)
/// <list type="number">
/// <item><see cref="Start"/>: connect and identify every instrument (the log gets the identify
/// errors). Set RF to off, park the level, arm the first signal of the run OFF and read it back.
/// Connect the switch unit with proof that RF is off, and identify it.</item>
/// <item><see cref="EnterSetup"/>, at every hardware setup that the run enters: set RF to off, set
/// the route with proof (the session refuses a routed setup with no switch unit), then check the
/// units of the meter at rest on THAT path.</item>
/// <item><see cref="Dispose"/>: release every subscription that this class made.</item>
/// </list>
/// The bus-recovery events of every instrument go to the log of the run. The steps that each run
/// does around these stay with that run: its prompts, its RF-off floor reading, its watchdog
/// handler, its exit through <see cref="RfSafety.OffOrEscalate"/>.
/// </summary>
public sealed class BenchSession : IDisposable
{
    private readonly IGenerator _generator;
    private readonly IPowerMeter _meter;
    private readonly IFieldProbe? _probe;
    private readonly ISwitchUnit? _switchUnit;
    private readonly Action<string, string> _log;
    private readonly string _who;
    private readonly List<IBusRecoverySource> _busSources = new();
    private readonly Action<string, string> _switchLog;

    /// <param name="who">The name of the work that is running, for the words of the proof ("the run", "calibration", "the survey").</param>
    public BenchSession(IGenerator generator, IPowerMeter meter, Action<string, string> log, string who,
                        ISwitchUnit? switchUnit = null, IFieldProbe? probe = null)
    {
        _generator = generator;
        _meter = meter;
        _probe = probe;
        _switchUnit = switchUnit;
        _log = log;
        _who = who;
        _switchLog = log; // one delegate, so that Dispose removes exactly the delegate that the constructor added
        foreach (var source in new object?[] { generator, meter, probe, switchUnit }.OfType<IBusRecoverySource>())
        {
            source.BusRecovery += OnBus;
            _busSources.Add(source);
        }
        if (switchUnit is not null) switchUnit.Log += _switchLog;
    }

    private void OnBus(string type, string detail) => _log(type, detail);

    /// <summary>The identity of each instrument, in the order of the queries: generator, meter, switch unit, probe.</summary>
    public List<string> Identities { get; } = new();

    /// <summary>
    /// Connects and identifies the instruments. Sets RF to off and parks the level at
    /// <see cref="RfSafety.ParkLevelDbm"/>. Configures <paramref name="armed"/> OFF and reads it back
    /// (CW for a calibration, a survey or a linearity check). Connects the switch unit with proof and
    /// identifies it. Connects the probe and, if the probe is a SCPI instrument, identifies it.
    /// </summary>
    public void Start(Modulation armed)
    {
        _generator.Connect();
        _meter.Connect();
        Identify(_generator.Identify(), _generator);
        Identify(_meter.Identify(), _meter);

        _generator.SetRf(false);
        _generator.SetLevelDbm(RfSafety.ParkLevelDbm); // the level that a different program set does not stay
        _generator.ConfigureModulation(armed);

        if (_switchUnit is not null)
        {
            _switchUnit.Connect(Proof());
            Identify(_switchUnit.Identify(), _switchUnit);
        }
        if (_probe is not null)
        {
            _probe.Connect();
            if (_probe is ScpiInstrument probeInstrument)
            {
                var identity = probeInstrument.Identify();
                Identify(identity, probeInstrument);
                // caffeinated-probe --sim gives an invented, steady field so that a person can try the Caffeinated EMC
                // side with no probe on the bench. If it stays running, a calibration "converges" at its start
                // level, and each point of a test gets a witness field that nobody measured: never with real RF
                if (identity.Contains(SimulatedProbeMark, StringComparison.OrdinalIgnoreCase) &&
                    _generator is ScpiInstrument { Profile.TouchesHardware: true })
                    throw new SafetyException(
                        $"the field probe identifies itself as simulated ({identity.Trim()}) and the generator is real — its readings " +
                        $"are not measurements, and {_who} will not level or record against them. Start caffeinated-probe on the COM port of the probe, without --sim.");
            }
        }
    }

    /// <summary>The text that a simulated probe bridge puts in its *IDN? reply (caffeinated-probe --sim).</summary>
    public const string SimulatedProbeMark = "SIMULATED";

    private void Identify(string identity, object instrument)
    {
        Identities.Add(identity);
        if (instrument is ScpiInstrument scpi)
            foreach (var error in scpi.IdentifyErrors)
                _log("identify.error", $"{scpi.Profile.Name}: *IDN? left '{error}' in the error queue (drained, not blamed on the run)");
    }

    private RfOffProof Proof() => RfSafety.ProveOff(_generator, $"{_who} sent RF OFF to a generator it cannot query");

    /// <summary>
    /// Sets RF to off and READS IT BACK, before a prompt tells a person that RF is off and sends that
    /// person to the antenna, the EUT or the cabling. An RF OFF that the program only wrote proves
    /// nothing: a parser that is stuck accepts the bytes and ignores them
    /// (<see cref="RfSafety.OffOrEscalate"/>). And the prompts say "RF is off". If the generator
    /// still reports RF on after a second command, the run stops here as a refusal and shows no
    /// prompt. If the generator does not answer, the run stops as a bus fault, because it is one.
    /// </summary>
    public void RfOffForOperator()
    {
        _generator.SetRf(false);
        // a pre-488.2 generator answers no query at all: a query would only stop every run at its first prompt
        // as a bus fault. The program sent RF OFF, and the record says that no more is known about it
        if (_generator is ScpiInstrument { Profile.NoIdn: true })
        {
            _log("rf.off.unverified", "RF OFF sent before the prompt; this generator (pre-488.2) cannot be asked for its RF state");
            return;
        }
        var on = _generator.QueryRfOn();
        if (on == true)
        {
            _generator.SetRf(false);
            on = _generator.QueryRfOn();
        }
        if (on == true)
            throw new SafetyException(
                $"the generator still reports RF ON (OUTP? = 1) after two RF OFF commands — {_who} does not ask a person to go to the test setup. " +
                RfSafety.FrontPanel);
    }

    /// <summary>
    /// Enters a hardware setup. Sets RF to off. Sets the route of the setup with proof that RF is off
    /// (the session refuses a routed setup with no switch unit before RF). Checks the units of the
    /// meter at rest on that path. Returns the route that it set, in words, or "" for a setup that is
    /// not routed.
    /// </summary>
    public string EnterSetup(HardwareSetup setup, bool runStart)
    {
        RfOffForOperator(); // a prompt follows a band change, routed or not: set RF to off, and read it back
        var routed = "";
        if (setup.IsRouted)
        {
            if (_switchUnit is null)
                throw new SafetyException(
                    $"Setup '{setup.Name}' is routed through a switch unit, but {_who} did not get a switch unit — " +
                    "the program refuses to key RF into an unknown path");
            _switchUnit.SetPaths(setup.SwitchPaths, Proof(), runStart);
            routed = $"Caffeinated EMC set the signal path for setup '{setup.Name}' ({string.Join(" + ", setup.SwitchPaths)}). RF is off. ";
        }
        _meter.VerifyUnitAtRest(setup.ForwardChannel);
        if (setup.ReflectedChannel != 0) _meter.VerifyUnitAtRest(setup.ReflectedChannel);
        return routed;
    }

    public void Dispose()
    {
        foreach (var source in _busSources) source.BusRecovery -= OnBus;
        _busSources.Clear();
        if (_switchUnit is not null) _switchUnit.Log -= _switchLog;
    }
}
