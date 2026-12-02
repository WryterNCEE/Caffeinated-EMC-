using System.Text.Json.Serialization;

namespace Caffeinated.Core;

/// <summary>
/// The test signal during each dwell. Two standards interpret the same "80 % AM" differently.
/// IEC 61000-4-3 holds the CARRIER at the calibrated level, and thus the modulation peak increases
/// (1+m)² = +5,1 dB above it. The 1,8 level-setting factor is there for that. ISO 11452-1
/// (Annex C, constant peak test level) makes the calibrated level the PEAK of the modulated
/// signal. Thus the carrier is decreased by 20·log(1+m) = 5,1 dB when modulation goes on, and no
/// headroom is necessary. <see cref="PeakConserving"/> selects the second interpretation. Pulse
/// modulation (ISO 11452-1: 577 µs on in a 4 600 µs period — 217 Hz, 12,5 % duty; IEC 60601-1-2
/// Table 9: an 18 Hz or 217 Hz square wave at 50 % duty) gates the carrier, and the level of the
/// carrier IS the peak. FM (IEC 60601-1-2 Table 9 at 450 MHz: ±5 kHz deviation, 1 kHz sine) keeps the
/// envelope constant, and thus it also needs no headroom. Caffeinated EMC verifies forward power CW at
/// every point, for any signal that follows.
/// </summary>
public sealed class Modulation
{
    public bool Enabled { get; set; } = true;

    /// <summary>"AM", "PM" (pulse) or "FM". Templates from before pulse existed have "AM".</summary>
    public string Kind { get; set; } = "AM";
    public double DepthPercent { get; set; } = 80;
    /// <summary>The frequency of the modulating sine, for AM and for FM.</summary>
    public double RateHz { get; set; } = 1000;
    /// <summary>FM only: peak frequency deviation (IEC 60601-1-2 Table 9: ±5 kHz).</summary>
    public double DeviationHz { get; set; } = 5000;

    /// <summary>ISO 11452-1 Annex C: the calibrated level is the modulated peak. The runner decreases
    /// the carrier by <see cref="CarrierOffsetDb"/> for the dwell. Off = the held carrier of IEC 61000-4-3.</summary>
    public bool PeakConserving { get; set; }

    public double PulseOnUs { get; set; } = 577;
    public double PulsePeriodUs { get; set; } = 4600;

    [JsonIgnore] public bool IsPulse =>
        Enabled && (Kind.Equals("PM", StringComparison.OrdinalIgnoreCase) || Kind.Equals("Pulse", StringComparison.OrdinalIgnoreCase));
    [JsonIgnore] public bool IsFm => Enabled && Kind.Equals("FM", StringComparison.OrdinalIgnoreCase);
    [JsonIgnore] public bool IsAm => Enabled && !IsPulse && !IsFm;

    /// <summary>The peak envelope power relative to the CW carrier that the cal set. The amplifier and
    /// the path must survive it: (1+m)² with the carrier held, 1 if the peak is the calibrated level
    /// or the carrier is only gated.</summary>
    [JsonIgnore] public double PeakPowerFactor => IsAm && !PeakConserving ? Rf.AmPeakPowerFactor(DepthPercent) : 1.0;
    [JsonIgnore] public double PeakHeadroomDb => 10.0 * Math.Log10(PeakPowerFactor);

    /// <summary>The dB by which the carrier moves for the modulated dwell: −20·log(1+m) for peak-conserving AM, 0 for all others.</summary>
    [JsonIgnore] public double CarrierOffsetDb => IsAm && PeakConserving ? Rf.AmPeakConservingOffsetDb(DepthPercent) : 0.0;

    [JsonIgnore] public double PulseDutyCycle =>
        IsPulse && PulsePeriodUs > 0 ? Math.Clamp(PulseOnUs / PulsePeriodUs, 0.0, 1.0) : 1.0;

    /// <summary>
    /// One full cycle of the modulation, in seconds (0 for CW): the pulse period, or one period of
    /// the AM/FM sine. A dwell shorter than this never shows the EUT the full signal (an 18 Hz
    /// pulse is 56 ms, a 1 Hz on/off pulse is a full second), and the plan refuses it.
    /// </summary>
    [JsonIgnore] public double CycleSeconds =>
        !Enabled ? 0 : IsPulse ? Math.Max(PulsePeriodUs, 0) / 1e6 : RateHz > 0 ? 1.0 / RateHz : 0;

    public string Describe() => Invariant.Run(DescribeHere);

    private string DescribeHere()
    {
        if (!Enabled) return "CW";
        if (IsPulse)
            return $"PM {Time(PulseOnUs)} on / {Time(PulsePeriodUs)} period" +
                   (PulsePeriodUs > 0 ? $" ({Hz(1e6 / PulsePeriodUs)}, {PulseDutyCycle * 100:0.#} %)" : "");
        if (IsFm) return $"FM ±{Hz(DeviationHz)} deviation, {Hz(RateHz)} sine";
        return $"AM {DepthPercent:0.#} % {Hz(RateHz)}" +
               (PeakConserving ? $", peak-conserving (carrier −{-CarrierOffsetDb:0.0} dB)" : "");
    }

    // a slow pulse shows as milliseconds or seconds, not 27777.8 µs
    private static string Time(double us) =>
        us >= 1e6 ? $"{us / 1e6:0.###} s" : us >= 1000 ? $"{us / 1000:0.###} ms" : $"{us:0.#} µs";
    private static string Hz(double hz) =>
        hz >= 1e6 ? $"{hz / 1e6:0.###} MHz" : hz >= 1000 ? $"{hz / 1000:0.###} kHz" : $"{hz:0.##} Hz";

    /// <summary>The reasons why this signal cannot be run, in words; empty if it can.</summary>
    public IReadOnlyList<string> Problems() => Invariant.Run(ProblemsHere);

    private IReadOnlyList<string> ProblemsHere()
    {
        var list = new List<string>();
        if (!Enabled) return list;
        if (IsPulse)
        {
            if (!(PulseOnUs > 0)) list.Add($"pulse on-time must be positive ({PulseOnUs} µs)");
            if (!(PulsePeriodUs > PulseOnUs) || !double.IsFinite(PulsePeriodUs))
                list.Add($"pulse period ({PulsePeriodUs} µs) must be longer than the on-time ({PulseOnUs} µs)");
        }
        else if (IsFm)
        {
            if (!(DeviationHz > 0) || !double.IsFinite(DeviationHz)) list.Add($"FM deviation must be positive ({DeviationHz} Hz)");
            if (!(RateHz > 0) || !double.IsFinite(RateHz)) list.Add($"FM rate must be positive ({RateHz} Hz)");
        }
        else
        {
            if (!(DepthPercent > 0) || DepthPercent > 100) list.Add($"AM depth must be between 0 and 100 % ({DepthPercent})");
            if (!(RateHz > 0)) list.Add($"AM rate must be positive ({RateHz} Hz)");
        }
        return list;
    }

    /// <summary>The same signal (a band whose modulation is equal to the modulation of the template does not need to be armed again).</summary>
    public bool SameAs(Modulation other) =>
        Enabled == other.Enabled && (!Enabled ||
        (IsPulse == other.IsPulse && IsFm == other.IsFm && (
            IsPulse ? PulseOnUs == other.PulseOnUs && PulsePeriodUs == other.PulsePeriodUs
            : IsFm ? DeviationHz == other.DeviationHz && RateHz == other.RateHz
            : DepthPercent == other.DepthPercent && RateHz == other.RateHz && PeakConserving == other.PeakConserving)));

    public Modulation Clone() => (Modulation)MemberwiseClone();

    public static Modulation Cw() => new() { Enabled = false };
    /// <summary>IEC 61000-4-3: 80 % 1 kHz, carrier held at the calibrated level.</summary>
    public static Modulation Iec61000_4_3() => new();
    /// <summary>ISO 11452-1: 80 % 1 kHz with the calibrated level as the peak.</summary>
    public static Modulation Iso11452Am() => new() { PeakConserving = true };
    /// <summary>ISO 11452-1:2015 pulse (and the OEM test plans built on it): 577 µs on in a
    /// 4 600 µs period — 217 Hz, 12,5 %, the GSM-like burst.</summary>
    public static Modulation Iso11452Pulse() => new() { Kind = "PM" };
    /// <summary>ISO 11452-1:2025 §5.4 c) pulse type 2, "similar to radar": 3 µs on in a 3 333 µs period.</summary>
    public static Modulation Iso11452PulseType2() => new() { Kind = "PM", PulseOnUs = 3, PulsePeriodUs = 3333 };
    /// <summary>ISO 11452-1:2025 §5.4 d) pulse type 3, "similar to digital mobile services": 500 µs on in a 1 000 µs period.</summary>
    public static Modulation Iso11452PulseType3() => new() { Kind = "PM", PulseOnUs = 500, PulsePeriodUs = 1000 };

    /// <summary>A square-wave pulse given as a rate and a duty cycle: IEC 60601-1-2 Table 9 is
    /// 18 Hz or 217 Hz at 50 %. Held to the microsecond so that the same signal compares equal.</summary>
    public static Modulation Pulse(double rateHz, double dutyPercent)
    {
        var period = Math.Round(1e6 / rateHz, 3);
        return new() { Kind = "PM", PulsePeriodUs = period, PulseOnUs = Math.Round(period * dutyPercent / 100.0, 3) };
    }

    /// <summary>FM with a sine (IEC 60601-1-2 Table 9 at 450 MHz: ±5 kHz, 1 kHz).</summary>
    public static Modulation Fm(double deviationHz, double rateHz) => new() { Kind = "FM", DeviationHz = deviationHz, RateHz = rateHz };
}

/// <summary>
/// How the level is set at each test frequency (roadmap S-1). IEC 61000-4-3 8.3 says forward power
/// should be the reference parameter for the test; ISO 11452-2 8.3.1 and ISO 11452-1 6.2.2 say
/// substitution shall use it. Thus the default levels the generator on the power meter to the forward
/// power that the calibration recorded. The playback of the recorded generator level stays as a deliberate,
/// recorded selection. It also occurs in all cases when the forward power of a cal table was computed
/// and not measured, because then there is no measured power to level to.
/// </summary>
public enum PlaybackLevelling
{
    ForwardPower,
    GeneratorLevel
}

/// <summary>The positions of the template at which a band runs, by polarisation (ISO 11452-2 8.1: vertical from 80 MHz, horizontal from 400 MHz).</summary>
public enum BandPolarisations
{
    Both,
    VerticalOnly,
    HorizontalOnly
}

/// <summary>How the frequencies of a band are selected.</summary>
public enum FrequencyStepping
{
    /// <summary>Each frequency is a fixed percentage above the frequency before it (IEC 61000-4-3 8.4: at most 1 %).</summary>
    Logarithmic,
    /// <summary>Fixed steps in hertz (ISO 11452-1 4.6 Table 2 permits the two types).</summary>
    Linear,
    /// <summary>Named frequencies only: the spot frequencies that a product standard lists (IEC 60601-1-2 Table 9, CISPR 35 Table 1 item 1.3).</summary>
    List
}

/// <summary>
/// A frequency band bound to one hardware setup + cal table. A full 80 MHz–3 GHz
/// run crosses amplifier/antenna boundaries: with segments, one test spans them (§8.1).
/// </summary>
public sealed class BandSegment
{
    public string Name { get; set; } = "";
    public double StartHz { get; set; }
    public double StopHz { get; set; }
    public double StepPercent { get; set; } = 1.0;

    /// <summary>Log steps (the default, and every template from before this existed), linear steps, or a list.</summary>
    public FrequencyStepping Stepping { get; set; } = FrequencyStepping.Logarithmic;
    /// <summary>Linear stepping only: the step, in hertz.</summary>
    public double StepHz { get; set; } = 1e6;
    /// <summary>List stepping only: the frequencies, in hertz. Start and stop are ignored.</summary>
    public List<double> SpotFrequenciesHz { get; set; } = new();

    /// <summary>The polarisations at which this band runs: a position that ends with "/ H" is horizontal, any other position is vertical.</summary>
    public BandPolarisations Polarisations { get; set; } = BandPolarisations.Both;

    /// <summary>True if this band runs at a position of that polarisation.</summary>
    public bool RunsAt(bool horizontal) => Polarisations switch
    {
        BandPolarisations.VerticalOnly => !horizontal,
        BandPolarisations.HorizontalOnly => horizontal,
        _ => true
    };

    /// <summary>The frequencies that this band runs, in order. Throws <see cref="ArgumentException"/> for a
    /// range, step or list that cannot be run; the plan reports it as an error.</summary>
    public FrequencyList Frequencies() => Stepping switch
    {
        FrequencyStepping.Linear => FrequencyList.LinearSteps(Name, StartHz, StopHz, StepHz),
        FrequencyStepping.List => FrequencyList.Spots(Name, SpotFrequenciesHz),
        _ => FrequencyList.LogSteps(Name, StartHz, StopHz, StepPercent)
    };

    /// <summary>The lowest and highest frequency that the band touches: its range, or the ends of its list.</summary>
    [JsonIgnore] public double LowestHz => Stepping == FrequencyStepping.List
        ? SpotFrequenciesHz.Where(double.IsFinite).DefaultIfEmpty(0).Min() : StartHz;
    [JsonIgnore] public double HighestHz => Stepping == FrequencyStepping.List
        ? SpotFrequenciesHz.Where(double.IsFinite).DefaultIfEmpty(0).Max() : StopHz;

    /// <summary>The frequencies of the band in words, for the editor and the report.</summary>
    public string DescribeFrequencies()
    {
        string M(double hz) => (hz / 1e6).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        return Stepping switch
        {
            FrequencyStepping.Linear => $"{M(StartHz)}–{M(StopHz)} MHz in {M(StepHz)} MHz linear steps",
            FrequencyStepping.List => SpotFrequenciesHz.Count == 0 ? "no spot frequencies"
                : $"{SpotFrequenciesHz.Count} spot frequenc{(SpotFrequenciesHz.Count == 1 ? "y" : "ies")}: " +
                  string.Join(", ", SpotFrequenciesHz.OrderBy(f => f).Select(M)) + " MHz",
            _ => $"{M(StartHz)}–{M(StopHz)} MHz in {StepPercent.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)} % log steps"
        };
    }
    public string HardwareSetupId { get; set; } = "";
    public string CalTableName { get; set; } = "";

    /// <summary>
    /// The test level for THIS band, in the unit of the template; null = the TargetValue of the template.
    /// Real templates change it for each band (the most-used 61000-4-3 template of a lab runs 3 / 3 / 1 V/m
    /// across its three subranges). One level for each template would over-test the last band by
    /// 9.5 dB. The scaling warning of the plan names the level at which each segment actually runs.
    /// </summary>
    public double? TargetValue { get; set; }

    /// <summary>
    /// The cal table for horizontal-polarization positions (EMC32 cals contain both polarizations;
    /// the drive levels are different). Empty = the V table is used for both, with a plan warning.
    /// </summary>
    public string CalTableNameH { get; set; } = "";

    /// <summary>
    /// The test signal of this band itself; null = the signal of the template. ISO 11452-2 tests run
    /// AM 80 % 1 kHz up to 800 MHz and pulse 577 µs / 4 600 µs above it: one template, two signals.
    /// </summary>
    public Modulation? Modulation { get; set; }
}

public enum MonitorChannelType
{
    Ping,
    Tcp,
    Serial,
    /// <summary>Webcam ROI monitoring (§10.6). ROIs come from the saved layout of the Rehearse
    /// tab; Target overrides the camera ("0", "demo"; empty = use the saved one).</summary>
    Video
}

/// <summary>The effect of a channel failure on the point in which it occurred (§10.4).</summary>
public enum MonitorPolicy
{
    LogOnly,   // observation: recorded, never changes a verdict
    FailPoint  // an EUT failure fails the point
}

/// <summary>
/// One EUT monitor channel (P1.5: ping / TCP / serial; §10 adds video later).
/// Sampled one time for each dwell; transitions and failures go into the session log.
/// </summary>
public sealed class MonitorChannelConfig
{
    /// <summary>A copy (the deep clone of a template).</summary>
    public MonitorChannelConfig Copy() => new()
    {
        Name = Name, Type = Type, Policy = Policy, Target = Target, Port = Port, TimeoutMs = TimeoutMs, BaudRate = BaudRate,
        PollCommand = PollCommand, ExpectPattern = ExpectPattern, ErrorPattern = ErrorPattern, SilenceTimeoutMs = SilenceTimeoutMs
    };

    /// <summary>Every setting as one line, for change detection.</summary>
    public string Fingerprint() => $"{Name}|{Type}|{Policy}|{Target}|{Port}|{TimeoutMs}|{BaudRate}|{PollCommand}|{ExpectPattern}|{ErrorPattern}|{SilenceTimeoutMs}";

    public string Name { get; set; } = "";
    public MonitorChannelType Type { get; set; } = MonitorChannelType.Ping;
    public MonitorPolicy Policy { get; set; } = MonitorPolicy.LogOnly;

    /// <summary>Ping/Tcp: host name or IP. Serial: COM port ("COM3").</summary>
    public string Target { get; set; } = "";

    /// <summary>Tcp only.</summary>
    public int Port { get; set; }

    /// <summary>Ping/Tcp reply timeout; Serial active-poll reply timeout.</summary>
    public int TimeoutMs { get; set; } = 1000;

    // ── serial ────────────────────────────────────────────────────────────
    public int BaudRate { get; set; } = 9600;

    /// <summary>Optional active poll: written at each sample; the reply is matched against ExpectPattern.</summary>
    public string PollCommand { get; set; } = "";

    /// <summary>The regex that a good reply/line matches (active poll, or passive if set).</summary>
    public string ExpectPattern { get; set; } = "";

    /// <summary>The regex that marks a line as an EUT fault ("ERR|FAULT|reboot"): passive watch.</summary>
    public string ErrorPattern { get; set; } = "";

    /// <summary>Passive watch: no traffic for this time = Fail. 0 = silence is permitted.</summary>
    public int SilenceTimeoutMs { get; set; }
}

/// <summary>
/// The "Test Template" concept of EMC32: what to run, at what level, how to dwell,
/// which positions to prompt. Imported templates have ReviewRequired until a
/// person clears them (design-plan §7.4).
/// </summary>
public sealed class TestTemplate : SavedObject
{
    public const int CurrentSchema = 1;
    public int Schema { get; set; } = CurrentSchema;

    public string Id { get; set; } = Guid.NewGuid().ToString("n");
    public string Name { get; set; } = "";

    /// <summary>The name: the text that a list, the accessibility tree of a combo or a log shows for the template (never "Caffeinated.Core.TestTemplate").</summary>
    public override string ToString() => Name;
    public string Standard { get; set; } = "IEC 61000-4-3";

    public LeveledKind LeveledKind { get; set; } = LeveledKind.FieldStrength;
    public double TargetValue { get; set; } = 10.0;   // in the unit that LeveledKind implies

    public double DwellSeconds { get; set; } = 3.0;
    public Modulation Modulation { get; set; } = new();

    /// <summary>The signal that a band runs with: its own signal if it names one, or if not, the signal of the template.</summary>
    public Modulation ModulationFor(BandSegment segment) => segment.Modulation ?? Modulation;

    public List<BandSegment> Segments { get; set; } = new();

    /// <summary>Operator positions ("Face 1 / V-pol"); each gets a prompt and its own result set.</summary>
    public List<string> Positions { get; set; } = new() { "Face 1 / V" };

    /// <summary>The report templates (Settings → Reports) that are written adjacent to the record when a run of this template closes, by name. Empty = only the report of the record itself.</summary>
    public List<string> ReportTemplates { get; set; } = new();

    /// <summary>EUT monitor channels sampled every dwell (P1.5; §10). Empty = not monitored.</summary>
    public List<MonitorChannelConfig> MonitorChannels { get; set; } = new();

    // ── Threshold search (§10.4): when a monitor reports EUT failure, decrease the level in
    // steps until the EUT recovers and record the susceptibility threshold ──
    public bool ThresholdSearchEnabled { get; set; }
    public double ThresholdStepDb { get; set; } = 1.0;
    /// <summary>The search floor, in dB below the test level: never search for a threshold without an end.</summary>
    public double ThresholdFloorDb { get; set; } = 20.0;

    public bool AllowCalInterpolation { get; set; } = false;
    public bool ReviewRequired { get; set; } = false;

    /// <summary>Level setting during the test: forward power (substitution, the default) or the recorded generator level.</summary>
    public PlaybackLevelling Levelling { get; set; } = PlaybackLevelling.ForwardPower;

    /// <summary>
    /// The source of the numbers of this template: the standard, its edition and the clause or table
    /// (a template made from a product standard has it). The editor shows it and the report prints
    /// it, so that a reviewer can check the levels and frequencies against the text.
    /// </summary>
    public string Source { get; set; } = "";

    /// <summary>
    /// The dB margins that this test runs with: tight defaults, loosened only by a person, for each
    /// template (<see cref="SafetyMargins"/>). Templates saved before this existed load with
    /// the defaults.
    /// </summary>
    public SafetyMargins Margins { get; set; } = new();
}
