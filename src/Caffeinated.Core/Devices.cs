namespace Caffeinated.Core;

public enum DeviceClass
{
    Generator,
    PowerMeter,
    FieldProbe,
    SwitchUnit,
    Amplifier,
    Monitor,
    /// <summary>An EMI receiver or spectrum analyzer for emissions (the Keysight N9038A MXE). Read-only until now.</summary>
    EmiReceiver,
    /// <summary>An antenna mast or turntable controller for emissions (the Sunol SC99V): one GPIB address for each axis.</summary>
    Positioner
}

/// <summary>The Physical/Virtual state that is familiar from EMC32 (design-plan §1.1/§1.5).</summary>
public enum DeviceMode
{
    Physical,
    Virtual
}

/// <summary>
/// The safety limits of each profile. Because amplifiers are swapped, these are a
/// safety feature and not a configuration convenience: the incorrect profile must
/// not be able to authorize levels that cause damage.
/// </summary>
public sealed class SafetyLimits
{
    public double? MaxForwardPowerW { get; set; }
    public double? MaxReflectedPowerW { get; set; }
    public double? MaxDriveDbm { get; set; }
    public double? MinFrequencyHz { get; set; }
    public double? MaxFrequencyHz { get; set; }
}

/// <summary>
/// One instrument as data: identity, transport, limits, and quirks.
/// Model-specific behavior is here (design-plan §8.2), never in different places in the driver code.
/// </summary>
public sealed class DeviceProfile : SavedObject
{
    public const int CurrentSchema = 1;
    public int Schema { get; set; } = CurrentSchema;

    public string Id { get; set; } = Guid.NewGuid().ToString("n");
    public string Name { get; set; } = "";
    public DeviceClass Class { get; set; }
    public string Model { get; set; } = "";
    public string SerialNumber { get; set; } = "";
    public DeviceMode Mode { get; set; } = DeviceMode.Virtual;

    /// <summary>visa://GPIB0::20::INSTR · prologix://COM7?addr=20 · virtual://nrvd (§11.5)</summary>
    public string TransportUri { get; set; } = "virtual://";

    public SafetyLimits Limits { get; set; } = new();

    /// <summary>
    /// The date on which the calibration of the instrument runs out (ISO/IEC 17025 6.4.13 e: the
    /// equipment record holds the calibration date and the due date). A plan that uses the instrument
    /// after this date gets a warning, and the record prints it. Null: not recorded.
    /// </summary>
    public DateOnly? CalibrationDue { get; set; }

    /// <summary>The number or reference of the calibration certificate, for the record.</summary>
    public string CalibrationCertificate { get; set; } = "";

    /// <summary>"due 2026-12-31 (cert 1234)", "due date not recorded".</summary>
    public string DescribeCalibration() =>
        (CalibrationDue is { } due ? $"due {due:yyyy-MM-dd}" : "due date not recorded") +
        (CalibrationCertificate.Trim().Length > 0 ? $" (certificate {CalibrationCertificate.Trim()})" : "");

    /// <summary>Quirk knowledge as data: settle times, dialects, connect behavior.</summary>
    public Dictionary<string, string> Quirks { get; set; } = new();

    /// <summary>
    /// Switch units only: the register map, wire template and named paths (see
    /// <see cref="SwitchUnitMap"/>). It is structured, thus it cannot be in the string quirks.
    /// </summary>
    public SwitchUnitMap? SwitchMap { get; set; }

    /// <summary>
    /// The text that *IDN? must contain before a switch unit is driven (quirk "expectIdn"). A relay
    /// panel has no error queue that can say "wrong box" — the identity check is the only guard
    /// against a replay of relay bytes to any instrument that is on that address.
    /// </summary>
    public string? ExpectedIdn =>
        Quirks.TryGetValue("expectIdn", out var s) && s.Length > 0 ? s : null;

    public int SettleMs =>
        Quirks.TryGetValue("settleMs", out var s) && int.TryParse(s, out var v) ? v : 50;

    /// <summary>
    /// The time that a query can take before it is a timeout (quirk "timeoutMs", default
    /// 2000). A timeout starts the bus recovery ladder (§8.2). Thus, for a slow instrument — a
    /// power meter that averages at low level — it is necessary to increase this value, and not
    /// to trip the ladder.
    /// </summary>
    public int QueryTimeoutMs =>
        Quirks.TryGetValue("timeoutMs", out var s) && int.TryParse(s, out var v) && v > 0 ? v : 2000;

    /// <summary>The SML03 collects old errors ("Output unleveled"); drain them at connect (§10.6.6 lesson).</summary>
    public bool DrainErrorQueueOnConnect =>
        Quirks.TryGetValue("drainErrorQueueOnConnect", out var s) && s.Equals("true", StringComparison.OrdinalIgnoreCase);

    /// <summary>Pre-488.2 instruments (TS-RSP on this bench) have no *IDN? — the probe operation must not expect one.</summary>
    public bool NoIdn =>
        Quirks.TryGetValue("noIdn", out var s) && s.Equals("true", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True if commands to this profile can reach a real instrument. The safety gates use this,
    /// never <see cref="Mode"/> alone: Mode can be edited freely in Device List, and a profile that
    /// is marked Virtual with a visa:// or tcp:// transport still drives the real instrument. The
    /// physical rules must apply to it (verified relays only, no EMC32 on the bus).
    /// </summary>
    public bool TouchesHardware => Mode == DeviceMode.Physical || IsHardwareTransport(TransportUri);

    /// <summary>The transport schemes that reach an instrument: visa, tcp, prologix, serial.</summary>
    public static bool IsHardwareTransport(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri)) return false;
        var sep = uri.IndexOf("://", StringComparison.Ordinal);
        return sep > 0 && uri[..sep].ToLowerInvariant() is "visa" or "tcp" or "prologix" or "serial";
    }

    /// <summary>
    /// The AM source command of the generator. It is sent when AM is armed, so that a generator that
    /// was left on external AM (by EMC32 or a front-panel user) cannot run the "AM" dwell as CW.
    /// R&amp;S documents <c>AM:SOUR INT</c> (SMR manual, SOURce:AM subsystem; the SML has the same
    /// command set). Quirk "amSourceCommand" overrides it; "none" sends nothing.
    /// </summary>
    public string? AmSourceCommand => QuirkValue("amSourceCommand") is { } v
        ? (v.Equals("none", StringComparison.OrdinalIgnoreCase) ? null : v)
        : "AM:SOUR INT";

    /// <summary>
    /// The generator has a pulse modulator (quirk "pulseModulator" = true: option SML-B3 on an
    /// SML03, the pulse option of the SMR). It is an option, thus nothing assumes it: a pulsed band is
    /// refused at plan time and PULM is never sent to a profile without it. The alternative is a
    /// "pulsed" band that ran CW with no indication. Set it after PULM:STAT? answers on the unit.
    /// </summary>
    public bool HasPulseModulator =>
        Quirks.TryGetValue("pulseModulator", out var s) && s.Equals("true", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The generator has an FM modulator (quirk "fmModulator" = true). It is standard on the R&amp;S SML
    /// (operating manual §6.17 SOURce:FM) and is option SMR-B5 on the SMR (§6.18). It is declared, never
    /// assumed, the same as the pulse modulator: an FM band on a generator without it is refused at plan
    /// time, and FM commands go only to a profile that has it. For a profile that has it, FM is set to
    /// off and read back before every RF-on — it is possible that another program left it on.
    /// </summary>
    public bool HasFmModulator =>
        Quirks.TryGetValue("fmModulator", out var s) && s.Equals("true", StringComparison.OrdinalIgnoreCase);

    /// <summary>The FM source command (quirk "fmSourceCommand"; R&amp;S: FM:SOUR INT = the internal LF generator).</summary>
    public string FmSourceCommand => QuirkValue("fmSourceCommand") ?? "FM:SOUR INT";

    /// <summary>
    /// How the pulse modulator is driven, as R&S documents it for the SML (option B3: operating
    /// manual §6.26 SOURce:PULM and §6.27 SOURce:PULSe) and the SMR (§6.31 / §6.32, internal
    /// generator = option B14): the source and the state of the modulator are under PULM, and the timing
    /// of the internal generator is under PULSe, in seconds. Quirks override the defaults for a different make —
    /// "pulseSourceCommand", "pulsePeriodCommand" / "pulseWidthCommand" ("{s}" = seconds),
    /// "pulseStateCommand" ("{state}" = ON | OFF) and "pulseInit1".."pulseInitN", which are sent after the
    /// source (default: normal polarity, single pulse — the *RST state, sent again because it is possible
    /// that a front panel changed it).
    /// </summary>
    public string PulseSourceCommand => QuirkValue("pulseSourceCommand") ?? "PULM:SOUR INT";
    public string PulsePeriodCommand(double seconds) =>
        (QuirkValue("pulsePeriodCommand") ?? "PULS:PER {s}").Replace("{s}", Seconds(seconds));
    public string PulseWidthCommand(double seconds) =>
        (QuirkValue("pulseWidthCommand") ?? "PULS:WIDT {s}").Replace("{s}", Seconds(seconds));
    public string PulseStateCommand(bool on) =>
        (QuirkValue("pulseStateCommand") ?? "PULM:STAT {state}").Replace("{state}", on ? "ON" : "OFF");
    /// <summary>Reads back the state of the pulse modulator (quirk "pulseStateQuery"): 0 = off.</summary>
    public string PulseStateQuery => QuirkValue("pulseStateQuery") ?? "PULM:STAT?";
    public IReadOnlyList<string> PulseInitCommands()
    {
        var list = new List<string>();
        for (var i = 1; Quirks.TryGetValue($"pulseInit{i}", out var cmd); i++)
            if (!string.IsNullOrWhiteSpace(cmd)) list.Add(cmd.Trim());
        return list.Count > 0 ? list : new List<string> { "PULM:POL NORM", "PULS:DOUB:STAT OFF" };
    }
    private string? QuirkValue(string key) => Quirks.TryGetValue(key, out var s) && s.Trim().Length > 0 ? s.Trim() : null;
    private static string Seconds(double v) => v.ToString("G17", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// The setup commands at connect time (quirk keys "init1".."initN", sent in order). An
    /// optional "@ms@" prefix gives a wait time before the command is sent — the same convention
    /// that the generic drivers of EMC32 use ("@1000@*CLS;*RST"). This is how a device pack
    /// holds the specific behavior of an instrument: as configuration, not code.
    /// </summary>
    public IReadOnlyList<string> InitCommands()
    {
        var list = new List<string>();
        for (var i = 1; Quirks.TryGetValue($"init{i}", out var cmd); i++)
            if (!string.IsNullOrWhiteSpace(cmd)) list.Add(cmd.Trim());
        return list;
    }

    /// <summary>
    /// What the reply of a meter channel really IS (quirk "meterChNUnit": W | dBm | V).
    /// The URV5-Z4 insertion unit of the NRVD reads volts — units are metadata, never
    /// assumptions (§8.3); the driver converts in one single place.
    /// </summary>
    public string MeterChannelUnit(int channel) =>
        Quirks.TryGetValue($"meterCh{channel}Unit", out var s) && s.Length > 0 ? s.Trim() : "W";

    /// <summary>
    /// The read dialect of each channel for power meters. The NRVD accepts MEAS1? but rejects
    /// MEAS2? — channel dialects are facts that were found on the bench, and they are stored as quirks.
    /// </summary>
    public string MeterChannelDialect(int channel) =>
        Quirks.TryGetValue($"meterCh{channel}Read", out var s) ? s : $"MEAS{channel}?";
}
