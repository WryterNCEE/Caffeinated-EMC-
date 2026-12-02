using System.Globalization;
using Caffeinated.Core;

namespace Caffeinated.Drivers;

public sealed class ScpiException : Exception
{
    public ScpiException(string message) : base(message) { }
}

/// <summary>
/// The SCPI base, with the guard discipline that the bench taught:
/// a reply proves nothing unless the error queue stayed clean. The NRVD rejects
/// queries and keeps a stale value readable.
///
/// Every command runs through the bus recovery ladder (design-plan §8.2):
/// timeout → device clear → one retry → <see cref="BusFaultException"/>. The clear comes
/// BEFORE the retry on purpose. A retry that comes first can read the late reply to the
/// attempt that timed out, and after that every reply is one behind. The error-queue guard
/// would then read a measurement as an error or, which is worse, a value as the answer to a
/// different question. Only bus-class failures (timeout, transport) go up the ladder. An instrument
/// that answers and rejects a command (ScpiException) is a dialect problem, not a bus problem.
/// </summary>
public abstract class ScpiInstrument : IDisposable, IBusRecoverySource
{
    protected readonly ITransport Transport;
    public DeviceProfile Profile { get; }

    /// <summary>
    /// Held for each transport transaction (one write, one query, one clear) and released
    /// between them. Thus RF KILL on a different thread (<see cref="ScpiGenerator.EmergencyRfOff"/>)
    /// gets the connection after a maximum of one transaction, never after a full recovery ladder.
    /// </summary>
    protected readonly object IoLock = new();
    public int QueryTimeoutMs { get; set; }

    public event Action<string, string>? BusRecovery;

    protected ScpiInstrument(DeviceProfile profile, ITransport transport)
    {
        Profile = profile;
        Transport = transport;
        QueryTimeoutMs = profile.QueryTimeoutMs;
    }

    public virtual void Connect()
    {
        Transport.Open();
        if (Profile.DrainErrorQueueOnConnect)
            DrainErrors(); // stale errors (SML03 "Output unleveled") must not be blamed on the commands of this program

        // device-pack personality: connect-time setup commands ("@ms@" prefix = wait first)
        foreach (var cmd in Profile.InitCommands())
        {
            var c = cmd;
            if (c.StartsWith('@'))
            {
                var end = c.IndexOf('@', 1);
                if (end > 1 && int.TryParse(c[1..end], out var waitMs))
                {
                    Thread.Sleep(waitMs);
                    c = c[(end + 1)..];
                }
            }
            if (c.Length > 0) Send(c);
        }
    }

    /// <summary>Pre-488.2 instruments (noIdn quirk) are never asked: the timeout would go up the ladder for no result.</summary>
    public string Identify()
    {
        if (Profile.NoIdn) return $"{Profile.Name} ({Profile.Model}, no *IDN? — pre-488.2)";
        var idn = RawQuery("*IDN?");

        // Bench, 2026-09-21: the NRVD answers *IDN? correctly and then shows -400 "Query error"
        // at the next error-queue read. Connect() drains BEFORE the identify, so that -400 was
        // blamed on the first guarded read of the run. The old playback runner made that read
        // with RF already keyed. An identify must keep the queue as clean as it found it.
        IdentifyErrors = DrainErrors();
        return idn;
    }

    /// <summary>What the last <see cref="Identify"/> left in the error queue: evidence, not noise.</summary>
    public IReadOnlyList<string> IdentifyErrors { get; private set; } = Array.Empty<string>();

    /// <summary>Setter: no reply is expected; the driver settles afterwards as the profile quirk says.</summary>
    /// <param name="underLock">Runs with the I/O lock held, immediately before the bytes go out, on the
    /// first attempt and also on the retry of the ladder. An exception that it throws stops the write.</param>
    protected void Send(string command, Action? underLock = null)
    {
        WithRecovery(command, () => { lock (IoLock) { underLock?.Invoke(); Transport.Write(command); } return ""; });
        if (Profile.SettleMs > 0) Thread.Sleep(Profile.SettleMs);
    }

    protected string RawQuery(string command) =>
        WithRecovery(command, () => { lock (IoLock) return Transport.Query(command, QueryTimeoutMs); });

    /// <summary>Called after every device clear: the parser of the instrument was reset, so a driver that keeps state in the parser sends that state again here.</summary>
    protected virtual void OnCleared() { }

    /// <summary>A recovery note for the session log from a derived driver.</summary>
    protected void Report(string type, string detail) => BusRecovery?.Invoke(type, detail);

    /// <summary>
    /// An optional query with NO recovery ladder: silence only means "no answer" (error-queue
    /// drains on instruments that have no SYST:ERR?, legacy probes). Bus faults show on
    /// the next real command.
    /// </summary>
    protected string? TryQuery(string command)
    {
        try { lock (IoLock) return Transport.Query(command, QueryTimeoutMs); }
        catch (TimeoutException)
        {
            // a reply that missed its deadline can still arrive, and would then be read as the
            // answer to the NEXT query. Clear it now (a pre-488.2 unit has no device clear), unless
            // this is the ladder's own drain: the ladder cleared immediately before and must stay bounded
            if (!Profile.NoIdn && !_recovering)
            {
                try { lock (IoLock) Transport.Clear(); OnCleared(); }
                catch (Exception ex) when (IsBusFailure(ex)) { /* the next real command goes up the ladder */ }
            }
            return null;
        }
    }

    private static bool IsBusFailure(Exception ex) => ex is TimeoutException or TransportException;

    /// <summary>True while the ladder clears and drains: its drain must not clear a second time.</summary>
    private bool _recovering;

    /// <summary>The §8.2 ladder. Bounded: a maximum of one clear and one retry for each command, always.</summary>
    private T WithRecovery<T>(string command, Func<T> operation)
    {
        try { return operation(); }
        catch (Exception first) when (IsBusFailure(first))
        {
            string stale;
            try
            {
                _recovering = true;
                lock (IoLock) Transport.Clear();
                OnCleared();
                // the guard must not blame the retry for errors that the interrupted exchange left
                // (for example -410 Query INTERRUPTED); pre-488.2 units have no queue
                var drained = Profile.NoIdn ? new List<string>() : DrainErrors();
                stale = drained.Count == 0 ? "" : $"; cleared {drained.Count} stale error(s): {string.Join(" | ", drained)}";
            }
            catch (Exception clearFailure) when (IsBusFailure(clearFailure))
            {
                BusRecovery?.Invoke("bus.retry", $"{Profile.Name}: '{command}' failed ({first.Message}); device clear failed too");
                throw new BusFaultException(Profile.Name, command,
                    $"{first.Message}; the device clear also failed ({clearFailure.Message})", clearFailure);
            }
            finally { _recovering = false; }

            BusRecovery?.Invoke("bus.retry",
                $"{Profile.Name}: '{command}' failed ({first.Message}) — device clear sent{stale}, retrying once");
            try
            {
                var result = operation();
                BusRecovery?.Invoke("bus.recovered", $"{Profile.Name}: '{command}' answered after device clear + retry");
                return result;
            }
            catch (Exception second) when (IsBusFailure(second))
            {
                throw new BusFaultException(Profile.Name, command,
                    $"there was still no answer after device clear + one retry ({second.Message})", second);
            }
        }
    }

    /// <summary>A reply is valid only if the error queue stayed clean, and said so.</summary>
    public string GuardedQuery(string command)
    {
        var reply = RawQuery(command);
        var errors = PollErrors();
        if (errors.Count == 0 && _errorAskRecovered)
        {
            // It was necessary to clear the error queue and ask it a second time, and it then said "no error". A
            // read of the queue empties it: it is possible that the entry that this read left was in the reply
            // that came too late and was cleared. Thus that "no error" proves nothing. The reading is taken again,
            // once, and checked again. If a check must be recovered twice, the bus is not reliable.
            reply = RawQuery(command);
            errors = PollErrors();
            if (errors.Count == 0 && _errorAskRecovered)
                throw new BusFaultException(Profile.Name, "SYST:ERR?", $"the error check for '{command}' used a device clear two times — the program cannot confirm that the reading is correct");
        }
        // any entry in the error queue rejects the reply, unless the instrument names it an advisory of its own (the MXE's
        // "+1066, Align 20 Hz to 30 MHz required", which stopped a run on 2026-10-22). Positive codes are NOT advisories in
        // general: SCPI gives them to device-specific errors (those of an R&S generator or power meter). Thus a positive
        // code does not let the reply of any other instrument through
        var rejections = NoteAdvisories(errors);
        if (rejections.Count > 0)
            throw new ScpiException($"{Profile.Name} rejected '{command}': {rejections[0]}");
        return reply;
    }

    private readonly List<string> _advisories = new();

    /// <summary>
    /// If an error-queue entry is this instrument's own advisory and not an error. An advisory is a condition that the
    /// instrument reports and that does not make the reply invalid (kept for <see cref="TakeAdvisories"/>). There are
    /// none, unless a driver names its own.
    /// </summary>
    protected virtual bool IsAdvisory(string entry) => false;

    /// <summary>The entries that are errors; the advisories among them (<see cref="IsAdvisory"/>) are kept for <see cref="TakeAdvisories"/>.</summary>
    protected List<string> NoteAdvisories(List<string> entries)
    {
        var rejections = new List<string>();
        foreach (var e in entries)
        {
            if (!IsAdvisory(e)) rejections.Add(e);
            else NoteAdvisory(e);
        }
        return rejections;
    }

    /// <summary>Keeps an entry for <see cref="TakeAdvisories"/> (one time).</summary>
    protected void NoteAdvisory(string entry)
    {
        if (!_advisories.Contains(entry)) _advisories.Add(entry);
    }

    /// <summary>The instrument's own advisories seen after the last time this was asked (positive error-queue codes: an alignment that is due…). Each is given one time and then removed.</summary>
    public IReadOnlyList<string> TakeAdvisories()
    {
        var a = _advisories.ToList();
        _advisories.Clear();
        return a;
    }

    /// <summary>The last <see cref="PollErrors"/> got its first answer only after a device clear.</summary>
    private bool _errorAskRecovered;

    /// <summary>
    /// The error queue, ASKED: its first read goes through the bus ladder the same as any other query, so
    /// a queue that stays silent is a bus fault, never "no error". <see cref="DrainErrors"/> reads
    /// silence as an empty queue. That is correct when it clears stale entries and incorrect for a
    /// check: a reading whose error check timed out is a reading that nobody checked (invariant 2). And a
    /// generator that stopped its answers must not continue to be "set" frequency after frequency.
    /// A pre-488.2 instrument has no queue to ask.
    /// </summary>
    public List<string> PollErrors(int max = 10)
    {
        if (Profile.NoIdn) return DrainErrors(max);
        var list = new List<string>();
        for (var i = 0; i < max; i++)
        {
            var e = i == 0 ? AskErrorQueue() : TryQuery("SYST:ERR?");
            if (e is null || e.StartsWith("0,") || e.StartsWith("+0,")) break;
            list.Add(e);
        }
        return list;
    }

    /// <summary>
    /// The first read of a check: timeout, device clear, one retry, bus fault. This is the ladder, done
    /// manually. <see cref="WithRecovery"/> drains the queue after its clear and calls what it finds "stale".
    /// Here that is the same entry that the check asks for (the -114 that a rejected query left), and the
    /// retry would then read "No error" for a reading that the instrument refused.
    /// </summary>
    private string AskErrorQueue()
    {
        const string ask = "SYST:ERR?";
        _errorAskRecovered = false;
        try { lock (IoLock) return Transport.Query(ask, QueryTimeoutMs); }
        catch (Exception first) when (IsBusFailure(first))
        {
            try { lock (IoLock) Transport.Clear(); OnCleared(); }
            catch (Exception clearFailure) when (IsBusFailure(clearFailure))
            {
                BusRecovery?.Invoke("bus.retry", $"{Profile.Name}: '{ask}' failed ({first.Message}); device clear failed too");
                throw new BusFaultException(Profile.Name, ask, $"{first.Message}; the device clear also failed ({clearFailure.Message})", clearFailure);
            }
            BusRecovery?.Invoke("bus.retry", $"{Profile.Name}: '{ask}' failed ({first.Message}) — device clear sent, asking once more");
            try
            {
                string reply;
                lock (IoLock) reply = Transport.Query(ask, QueryTimeoutMs);
                BusRecovery?.Invoke("bus.recovered", $"{Profile.Name}: '{ask}' answered after device clear + retry");
                _errorAskRecovered = true;
                return reply;
            }
            catch (Exception second) when (IsBusFailure(second))
            {
                throw new BusFaultException(Profile.Name, ask, $"there was still no answer after device clear + one retry ({second.Message})", second);
            }
        }
    }

    public List<string> DrainErrors(int max = 10)
    {
        var list = new List<string>();
        for (var i = 0; i < max; i++)
        {
            var e = TryQuery("SYST:ERR?");
            if (e is null || e.StartsWith("0,") || e.StartsWith("+0,")) break;
            list.Add(e);
        }
        return list;
    }

    protected static double ParseNumber(string reply, string context)
    {
        // 0,"No error" is an error-queue entry that arrived late and was read as the answer of this query
        // (the reply that missed its deadline). It must not become the reading 0
        if (reply.Contains('"'))
            throw new ScpiException($"{context}: '{reply.Trim()}' is an error-queue entry, not a reading — a late reply came as the answer to this query");
        var token = reply.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? reply;
        if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            throw new ScpiException($"{context}: the program could not read '{reply}' as a number");
        return value;
    }

    protected static string Num(double value) => value.ToString("G17", CultureInfo.InvariantCulture);

    public void Dispose() => Transport.Dispose();
}

public interface IGenerator : IDisposable
{
    void Connect();
    string Identify();
    void SetFrequencyHz(double hz);
    void SetLevelDbm(double dbm);
    void SetRf(bool on);

    /// <summary>
    /// Arm the signal of a template (AM depth and rate, or pulse timing) and keep it OFF: the
    /// runner verifies CW and sets it to on for each dwell with <see cref="SetModulation"/>. For pulse,
    /// the profile must declare a pulse modulator (quirk pulseModulator=true). If it does not, pulse is
    /// refused, because a generator without the option would run the "pulsed" band CW.
    /// </summary>
    void ConfigureModulation(Modulation modulation);

    /// <summary>
    /// Modulation on/off with no change to depth or rate. The substitution method verifies
    /// forward power UNMODULATED (a power meter reads an AM carrier 1.2–5 dB high, and the amount
    /// depends on the sensor, so a modulated reading cannot be compared with a CW cal). Then it
    /// modulates for the dwell. Thus the runner toggles this at every point.
    /// </summary>
    void SetModulation(bool on);

    /// <summary>Read and clear the error queue of the instrument (watchdog v1 SYST:ERR? poll, §12.6/P1).</summary>
    List<string> DrainErrors(int max = 10);

    /// <summary>The same, as a CHECK: a queue that does not answer is a bus fault, not an empty queue (<see cref="ScpiInstrument.PollErrors"/>).</summary>
    List<string> PollErrors(int max = 10) => DrainErrors(max);

    /// <summary>Reads back the RF output state: true = on, false = off, null = this generator cannot be asked.</summary>
    bool? QueryRfOn() => null;

    /// <summary>
    /// RF KILL from a different thread while a run owns the connection: RF OFF goes out before the next
    /// transaction of the run, and the connection is latched so that it never keys RF again.
    /// </summary>
    void EmergencyRfOff() => SetRf(false);
}

/// <summary>
/// A SCPI generator that uses the command set proven on the SML03 (FREQ/POW/OUTP/AM:STAT verified
/// on the bench 2026-07-06; AM:DEPT / AM:INT:FREQ to be verified again at P1 first RF run).
/// </summary>
public sealed class ScpiGenerator : ScpiInstrument, IGenerator
{
    public ScpiGenerator(DeviceProfile profile, ITransport transport) : base(profile, transport) { }

    public void SetFrequencyHz(double hz)
    {
        // NaN also compares false against the band limits: without this check, "FREQ NaN" reaches the wire
        if (!double.IsFinite(hz) || hz <= 0)
            throw new SafetyException($"{Profile.Name}: the program refuses a frequency that is not a positive number ({hz})");
        var limits = Profile.Limits;
        if (limits.MinFrequencyHz is { } lo && hz < lo || limits.MaxFrequencyHz is { } hi && hz > hi)
            throw new SafetyException($"{Profile.Name}: {hz:G6} Hz is outside the band of the device profile");
        Send($"FREQ {Num(hz)}");
    }

    public void SetLevelDbm(double dbm)
    {
        // NaN compares false against every maximum: without this check, "POW NaN" reaches the wire
        if (!double.IsFinite(dbm))
            throw new SafetyException($"{Profile.Name}: the program refuses a drive level that is not a number ({dbm})");
        if (Profile.Limits.MaxDriveDbm is { } max && dbm > max)
            throw new SafetyException(
                $"{Profile.Name}: the requested drive {dbm:F2} dBm is more than the maximum drive of the device profile ({max:F2} dBm)");
        Send($"POW {Num(dbm)}");
    }

    public void SetRf(bool on)
    {
        if (!on) { Send("OUTP OFF"); return; }
        // The latch is read INSIDE the locked write. When it was read before the write, a kill could set
        // the latch and send its RF OFF between the read and the write, and this RF ON then followed. Also,
        // the retry of the ladder for an RF ON that failed on the bus sent it again after the kill and did
        // not read the latch again.
        Send("OUTP ON", underLock: () =>
        {
            if (_killed)
                throw new SafetyException($"{Profile.Name}: RF KILL was pressed — this connection will not set RF to ON again");
        });
    }

    private volatile bool _killed;

    public bool? QueryRfOn()
    {
        var reply = RawQuery("OUTP?").Trim();
        return reply.ToUpperInvariant() switch
        {
            "1" or "ON" => true,
            "0" or "OFF" => false,
            _ => throw new ScpiException($"{Profile.Name}: the answer to OUTP? was '{reply}', not 0 or 1")
        };
    }

    /// <summary>
    /// RF KILL while a run owns this connection. Takes the I/O lock between two transactions of the
    /// run, never inside one. Thus the wait is a maximum of the timeout of one transaction, not a
    /// recovery ladder. Then it latches, so that the run thread cannot key RF again, whatever the thread
    /// does next. The run's own exit path still reads back the state and parks the level.
    /// </summary>
    public void EmergencyRfOff()
    {
        _killed = true;
        var wait = TimeSpan.FromMilliseconds(QueryTimeoutMs + 1000);
        if (!Monitor.TryEnter(IoLock, wait))
            throw new TimeoutException($"{Profile.Name}: the connection was busy for {wait.TotalMilliseconds:0} ms — the program did not send RF OFF");
        try { Transport.Write("OUTP OFF"); }
        finally { Monitor.Exit(IoLock); }
    }

    // what SetModulation toggles: PULM if a pulse is armed, FM if FM is armed, AM in all other cases. Also,
    // if this connection ever set PULM to on, so that a later AM/CW band sets it to off again
    private bool _pulseArmed;
    private bool _pulseTouched;
    private bool _fmArmed;

    /// <summary>Sets FM to off on a generator that has FM: whatever this connection did, it is possible that a different program left FM on.</summary>
    private void FmOff()
    {
        if (Profile.HasFmModulator) Send("FM:STAT OFF");
        _fmArmed = false;
    }

    /// <summary>
    /// A SCPI error that means that the instrument did NOT accept a setting: the negative codes of the standard (-1xx
    /// command errors, -2xx execution errors, for example -222 "Data out of range" and -241 "Hardware missing"). A positive
    /// code is the instrument's own note about its state (the SML03's 110 "Output unleveled"): evidence, not a refusal.
    /// </summary>
    public static bool IsRejection(string error) => error.TrimStart().StartsWith('-');

    /// <summary>
    /// The error queue after a group of setters, divided in two: what was refused (the instrument did not accept the
    /// setting) and what the instrument only noted. A queue that does not answer is a bus fault (PollErrors), never "no error".
    /// </summary>
    public (List<string> Rejected, List<string> Notes) CheckSetters()
    {
        var errors = PollErrors();
        return (errors.Where(IsRejection).ToList(), errors.Where(e => !IsRejection(e)).ToList());
    }

    public void ConfigureModulation(Modulation modulation)
    {
        ArmModulation(modulation);
        // armed, then ASKED: with a depth or rate that the generator refused (-222), or a modulator that it does not
        // have (-241), the band would run CW under a modulated name. A rejection stops the arming here.
        var (rejected, _) = CheckSetters();
        if (rejected.Count > 0)
            throw new ScpiException($"{Profile.Name} refused the modulation {modulation.Describe()}: {string.Join("; ", rejected)} — the band cannot run as it is specified");
    }

    private void ArmModulation(Modulation modulation)
    {
        if (modulation.IsPulse)
        {
            if (!Profile.HasPulseModulator)
                throw new SafetyException(
                    $"{Profile.Name}: the program refuses pulse modulation — the device profile does not include a pulse modulator " +
                    "(add the quirk pulseModulator=true after PULM:STAT? answers on this unit)");
            Send("AM:STAT OFF");
            // as R&S documents it for the SML-B3 and the SMR-B14 (see DeviceProfile.PulseSourceCommand):
            // source, polarity and single pulse under PULM/PULSe, then the timing in seconds, armed OFF
            Send(Profile.PulseSourceCommand);
            foreach (var cmd in Profile.PulseInitCommands()) Send(cmd);
            Send(Profile.PulsePeriodCommand(modulation.PulsePeriodUs * 1e-6));
            Send(Profile.PulseWidthCommand(modulation.PulseOnUs * 1e-6));
            Send(Profile.PulseStateCommand(false));
            FmOff();
            _pulseArmed = true;
            _pulseTouched = true;
            VerifyModulationOff();
            return;
        }
        if (modulation.IsFm)
        {
            if (!Profile.HasFmModulator)
                throw new SafetyException(
                    $"{Profile.Name}: the program refuses FM — the device profile does not include an FM modulator " +
                    "(add the quirk fmModulator=true after FM:STAT? answers on this unit)");
            if (Profile.HasPulseModulator || _pulseTouched) Send(Profile.PulseStateCommand(false));
            _pulseArmed = false;
            Send("AM:STAT OFF");
            // as R&S documents it for the SML (§6.17) and the SMR (§6.18, option B5): the internal LF
            // generator as the source, the deviation, the LF frequency (shared with AM), armed OFF
            Send(Profile.FmSourceCommand);
            Send($"FM:DEV {Num(modulation.DeviationHz)}");
            Send($"FM:INT:FREQ {Num(modulation.RateHz)}");
            Send("FM:STAT OFF");
            _fmArmed = true;
            VerifyModulationOff();
            return;
        }
        // it is possible that any source left a generator WITH the pulse option in pulse operation (EMC32,
        // a front panel, a process that was killed in the middle of a dwell): set it to off, whatever this
        // connection did. A generator WITHOUT the option is never sent PULM: an SML03 without B3 would log an
        // error each time.
        if (Profile.HasPulseModulator || _pulseTouched) Send(Profile.PulseStateCommand(false));
        _pulseArmed = false;
        if (modulation.IsAm)
        {
            // internal source: if the source stayed on EXT, the "AM" dwell would modulate from an empty input
            if (Profile.AmSourceCommand is { } source) Send(source);
            Send($"AM:DEPT {Num(modulation.DepthPercent)}");
            Send($"AM:INT:FREQ {Num(modulation.RateHz)}");
        }
        Send("AM:STAT OFF");
        FmOff();
        VerifyModulationOff();
    }

    /// <summary>
    /// Armed means OFF until the dwell: read it back. A calibration is CW by definition, and a
    /// forward-power check against a CW table has a meaning only when it is unmodulated. If the program
    /// relied on the write alone, a pulsed calibration could occur and nobody would see it.
    /// </summary>
    private void VerifyModulationOff()
    {
        var am = RawQuery("AM:STAT?").Trim();
        if (am is not ("0" or "OFF"))
            throw new SafetyException($"{Profile.Name}: the answer to AM:STAT? was '{am}' after the program set AM to off — the program refuses to set RF to ON with an unknown signal");
        if (Profile.HasFmModulator)
        {
            var fm = RawQuery("FM:STAT?").Trim();
            if (fm is not ("0" or "OFF"))
                throw new SafetyException($"{Profile.Name}: the answer to FM:STAT? was '{fm}' after the program set FM to off — the program refuses to set RF to ON with an unknown signal");
        }
        if (!Profile.HasPulseModulator) return;
        var pm = RawQuery(Profile.PulseStateQuery).Trim();
        if (pm is not ("0" or "OFF"))
            throw new SafetyException($"{Profile.Name}: the answer to {Profile.PulseStateQuery} was '{pm}' after the program set pulse modulation to off — the program refuses to set RF to ON with an unknown signal");
    }

    public void SetModulation(bool on)
    {
        if (_pulseArmed) { Send(Profile.PulseStateCommand(on)); return; }
        if (_fmArmed) { Send(on ? "FM:STAT ON" : "FM:STAT OFF"); return; }
        Send(on ? "AM:STAT ON" : "AM:STAT OFF");
        if (!on && Profile.HasPulseModulator) Send(Profile.PulseStateCommand(false));
        if (!on && Profile.HasFmModulator) Send("FM:STAT OFF");
    }
}

public interface IPowerMeter : IDisposable
{
    void Connect();
    string Identify();
    /// <summary>Reads one channel in watts. The channel dialect comes from the device profile.</summary>
    double ReadChannelW(int channel);

    /// <summary>
    /// A runner calls this with RF PROVEN OFF, before the first point: does this channel return
    /// a value that agrees with the unit that its profile declares? Throws if not. Meters that
    /// cannot tell (fakes, unknown dialects) accept without a message.
    /// </summary>
    void VerifyUnitAtRest(int channel) { }
}

public sealed class ScpiPowerMeter : ScpiInstrument, IPowerMeter
{
    public ScpiPowerMeter(DeviceProfile profile, ITransport transport) : base(profile, transport) { }

    /// <summary>
    /// Bench, 2026-09-21: the NRVD changed from W to dBm between two runs (front panel, or a
    /// MEAS-class query that changed its configuration). The tool that read it continued to assume
    /// watts, so a noise floor of −63.6 "W" went into a forward-power trip that a negative number can
    /// never exceed. The trip was blind for a full run and nothing said so.
    ///
    /// With RF off a meter reads its noise floor, and it is not possible to confuse the unit of a noise
    /// floor: in watts it is a very small POSITIVE number, in dBm a large NEGATIVE number. If the reply
    /// contradicts the unit quirk of the profile, refuse: every limit downstream depends on it.
    /// </summary>
    public void VerifyUnitAtRest(int channel)
    {
        var dialect = Profile.MeterChannelDialect(channel);
        var raw = ParseNumber(GuardedQuery(dialect), $"{Profile.Name} ch{channel} ({dialect})");
        if (!double.IsFinite(raw))
            throw new SafetyException($"{Profile.Name} channel {channel} gave {raw} with RF off — that is not a reading, and all the power limits depend on it");
        var declared = Profile.MeterChannelUnit(channel).ToUpperInvariant();

        var looksLike = raw switch
        {
            > 0 and < 1e-3 => "W",
            < -20 and > -130 => "DBM",
            _ => "" // a probe that reads volts, or a floor that this rule cannot classify: no opinion
        };
        if (looksLike.Length == 0 || declared == "V" || looksLike == declared) return;

        throw new SafetyException(
            $"{Profile.Name} channel {channel} gave {raw:G5} with RF off — that is a noise floor in " +
            $"{(looksLike == "W" ? "watts" : "dBm")}, but the device profile says that the channel reads " +
            $"{(declared == "W" ? "watts" : declared == "DBM" ? "dBm" : declared)}. The program would calculate all the power limits from an " +
            $"incorrect number. Set the quirk meterCh{channel}Unit to agree with the meter (or set the unit of the meter). Then do the run again.");
    }

    public double ReadChannelW(int channel)
    {
        var dialect = Profile.MeterChannelDialect(channel);
        var reply = GuardedQuery(dialect);
        var raw = ParseNumber(reply, $"{Profile.Name} ch{channel} ({dialect})");
        // "NaN" and "Infinity" parse as numbers: stop them here, at the one conversion point
        if (!double.IsFinite(raw))
            throw new ScpiException($"{Profile.Name} ch{channel} ({dialect}) gave '{reply.Trim()}', not a reading");

        // units are metadata, never assumptions (§8.3): the quirk of the channel declares
        // what the instrument really returns; the conversion occurs here and only here
        return Profile.MeterChannelUnit(channel).ToUpperInvariant() switch
        {
            "W" => raw,
            "DBM" => Rf.DbmToW(raw),
            "V" => raw * raw / 50.0, // URV5-class voltage probe on a 50 Ω line
            var u => throw new ScpiException($"{Profile.Name} ch{channel}: unknown unit quirk '{u}' (use W, dBm, or V)")
        };
    }
}

public interface IFieldProbe : IDisposable
{
    void Connect();

    /// <summary>
    /// The field strength in V/m, or <see cref="double.NaN"/> for "no reading": the probe is off,
    /// is still in its start sequence, or is outside its calibrated range. NaN is never zero: a caller
    /// that changes it into 0 V/m reports a dead field that can be at full level.
    /// </summary>
    double ReadVm();

    /// <summary>
    /// A probe whose calibration correction depends on frequency must be TOLD the frequency
    /// before it is read (the LSProbe: every field query is compensated for the last
    /// :SYST:FREQ). Probes for which the frequency is not important ignore this.
    /// </summary>
    void SetFrequencyHz(double hz) { }

    /// <summary>False = do not rely on a reading yet (LSProbe: laser not ready, or no calibration data).</summary>
    bool IsReady => true;
}

public sealed class ScpiFieldProbe : ScpiInstrument, IFieldProbe
{
    public ScpiFieldProbe(DeviceProfile profile, ITransport transport) : base(profile, transport) { }

    private string? Quirk(string key) =>
        Profile.Quirks.TryGetValue(key, out var q) && q.Length > 0 ? q : null;

    /// <summary>
    /// The field read is a quirk (`fieldReadCommand`, default "READ?"), so that a different
    /// SCPI probe (for example the LUMILOOP LSProbe through TCP) is a device profile, not new
    /// code (units-are-metadata / quirks-as-data, §8.2). The result is V/m; "NAN" is NaN.
    /// </summary>
    public double ReadVm()
    {
        var cmd = Quirk("fieldReadCommand") ?? "READ?";
        var reply = GuardedQuery(cmd);
        // the LSProbe answers NAN alone when it has no reading (seen live, laser off)
        var first = reply.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        return first.Equals("NAN", StringComparison.OrdinalIgnoreCase)
            ? double.NaN
            : ParseNumber(reply, $"{Profile.Name} field read ({cmd})");
    }

    /// <summary>Quirk `fieldFrequencyCommand`, with "{hz}" replaced by the frequency in Hz. LSProbe: ":SYST:FREQ {hz}".</summary>
    private double? _frequencyHz;

    public void SetFrequencyHz(double hz)
    {
        if (!double.IsFinite(hz) || hz <= 0)
            throw new SafetyException($"{Profile.Name}: the program refuses a probe frequency that is not a positive number ({hz})");
        if (Quirk("fieldFrequencyCommand") is not { } template) return;
        var cmd = template.Replace("{hz}", hz.ToString("F0", CultureInfo.InvariantCulture));
        Send(cmd);
        _frequencyHz = hz;
        // a probe that rejected the frequency that it was told continues to compensate for the OLD frequency:
        // every later reading would be incorrect with no sign of it, so this setter is checked the same as a query
        var errors = PollErrors();
        if (errors.Count > 0) throw new ScpiException($"{Profile.Name} rejected '{cmd}': {errors[0]}");
    }

    /// <summary>
    /// A device clear resets the parser of the probe, and on TCP a clear is a new connection that
    /// possibly does not have the old :SYST:FREQ. In both cases the next reading would be compensated
    /// for a default frequency. Tell the probe the frequency again, before the query is tried again.
    /// </summary>
    protected override void OnCleared()
    {
        if (_frequencyHz is not { } hz || Quirk("fieldFrequencyCommand") is not { } template) return;
        var cmd = template.Replace("{hz}", hz.ToString("F0", CultureInfo.InvariantCulture));
        lock (IoLock) Transport.Write(cmd);
        Report("bus.retry", $"{Profile.Name}: frequency re-sent after the device clear ({cmd})");
    }

    /// <summary>Quirk `fieldReadyQuery` must answer 1. LSProbe: ":MEAS:RDY?". No quirk = always ready.</summary>
    public bool IsReady => Quirk("fieldReadyQuery") is not { } query || GuardedQuery(query).Trim() == "1";
}
