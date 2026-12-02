using System.Globalization;

namespace Caffeinated.Core;

/// <summary>The detectors that an EMI receiver measures with (CISPR 16-1-1 names; the names of TDK are in brackets).</summary>
public enum EmissionsDetector
{
    /// <summary>Peak (PEAK).</summary>
    Peak,
    /// <summary>Quasi-peak (QP).</summary>
    QuasiPeak,
    /// <summary>CISPR average (the MXE's "EMI Average"; TDK's CISPR AVG).</summary>
    CisprAverage,
    /// <summary>Average: the linear (voltage) average of the video signal (the MXE's "Average"; TDK's AVG. Some of the lab's TDK runs use it for FCC 15.35 above 1 GHz).</summary>
    Average,
    /// <summary>RMS: power averaging (the analyzer's average detector with RMS averaging; TDK's RMS). It is available in the analyzer only: the meters have no plain RMS.</summary>
    Rms,
    /// <summary>CISPR RMS-average (the MXE's "RMS Average"; TDK's CISPR RMS — EN 301 908 and equivalent standards).</summary>
    CisprRms,
}

/// <summary>The data that Caffeinated EMC has about each detector: its names and the rules of the MXE for them.</summary>
public static class EmissionsDetectors
{
    /// <summary>"peak", "QP", "CISPR avg", "avg", "RMS", "CISPR RMS": for a short column or the live readout.</summary>
    public static string Short(EmissionsDetector d) => d switch
    {
        EmissionsDetector.QuasiPeak => "QP",
        EmissionsDetector.CisprAverage => "CISPR avg",
        EmissionsDetector.Average => "avg",
        EmissionsDetector.Rms => "RMS",
        EmissionsDetector.CisprRms => "CISPR RMS",
        _ => "peak",
    };

    /// <summary>"quasi-peak", "CISPR average", "average", "RMS", "CISPR RMS-average", "peak".</summary>
    public static string Long(EmissionsDetector d) => d switch
    {
        EmissionsDetector.QuasiPeak => "quasi-peak",
        EmissionsDetector.CisprAverage => "CISPR average",
        EmissionsDetector.Average => "average",
        EmissionsDetector.Rms => "RMS",
        EmissionsDetector.CisprRms => "CISPR RMS",
        _ => "peak",
    };

    /// <summary>
    /// The "EMI detectors" of the MXE (quasi-peak, EMI average, RMS average). The MXE measures a maximum of two at the
    /// same time, and never together with the plain average detector (the EMI Receiver reference, Detector (Meter):
    /// "Average detector and EMI detectors are mutually exclusive").
    /// </summary>
    public static bool IsEmi(EmissionsDetector d) => d is EmissionsDetector.QuasiPeak or EmissionsDetector.CisprAverage or EmissionsDetector.CisprRms;

    /// <summary>The detectors in the sequence in which the editor gives them.</summary>
    public static readonly IReadOnlyList<EmissionsDetector> All = new[]
    {
        EmissionsDetector.QuasiPeak, EmissionsDetector.CisprAverage, EmissionsDetector.Peak,
        EmissionsDetector.Average, EmissionsDetector.CisprRms, EmissionsDetector.Rms,
    };
}

/// <summary>How the program suggests the peaks of the prescan for final measurement.</summary>
public enum EmissionsPeakSelection
{
    /// <summary>
    /// Across the band (the default; the lab, 2026-10-24: "we usually try and grab a few peaks across the band regardless
    /// if it's close to the limit — close to the limit is important, but for consistency"). Each peak that is clearly
    /// above the trace's own noise floor is a candidate. The peaks near the limit come first. The other places are
    /// spread across the band, one for each segment.
    /// </summary>
    AcrossBand,
    /// <summary>Only the peaks nearest to the limit (inside the threshold), as before 2026-10-24.</summary>
    NearLimit,
}

/// <summary>The receiver's RF input coupling for a band (the MXE's Input/Output, RF Coupling).</summary>
public enum EmissionsInputCoupling
{
    /// <summary>AC: a DC block at the input (the MXE's preset). The specification of its amplitude applies from 10 MHz up.</summary>
    Ac,
    /// <summary>DC: the specification applies down to 20 Hz. The voltage at the input must not be more than 200 mV DC. TDK uses DC below 30 MHz (loop antennas).</summary>
    Dc,
}

/// <summary>How the receiver scans a band in the prescan: the MXE's Scan Type (N6141-90001 p.481).</summary>
public enum EmissionsScanType
{
    /// <summary>
    /// Discrete: the receiver steps to each frequency and dwells there for <see cref="EmissionsBand.DwellS"/>. This gives a
    /// measurement at each point, and the dwell catches an intermittent emission (CISPR 16-2-3 6.5.3). TDK's own prescans
    /// on this receiver do this, and it is the default.
    /// </summary>
    Stepped,
    /// <summary>
    /// Smooth: one sweep across the band in <see cref="EmissionsBand.SweepTimeS"/>, as a spectrum analyzer sweeps, with a
    /// point every <see cref="EmissionsBand.StepHz"/> (CISPR 16-2-3 6.5.2). It is much faster: a second for 30 MHz–1 GHz,
    /// compared with a minute and a half for a stepped scan. But the receiver sees an emission only while the sweep
    /// goes through its frequency.
    /// </summary>
    Swept,
    /// <summary>
    /// The Spectrum Analyzer application of the receiver sweeps the band. This is TDK's prescan on this receiver (its
    /// states: Mode Analyzer, <see cref="EmissionsBand.SweepCount"/> sweeps, max hold). It uses the analyzer's own resolution
    /// and video bandwidths (<see cref="EmissionsBand.VbwHz"/>), sweep points every <see cref="EmissionsBand.StepHz"/>, and
    /// the peak detector. The trace holds the maximum of the sweeps. The finals still use the meters of the EMI receiver.
    /// </summary>
    Analyzer
}

/// <summary>How the run moves the positioner through the prescan positions.</summary>
public enum EmissionsPrescanMotion
{
    /// <summary>The run stops at each listed position and does one scan there. The scan is the maximum of the positions, and the run keeps the trace of each position.</summary>
    Positions,
    /// <summary>
    /// The run moves through the listed positions and does not stop. The receiver sweeps again and again with its trace
    /// in max hold during all the movement, as TDK's prescan does. The scan is the content of the max hold at the end.
    /// During the movement, the run samples the position where it first saw each emission at its highest level. A swept
    /// band is necessary: a stepped scan sees each frequency one time, at one position.
    /// </summary>
    Continuous
}

/// <summary>
/// The internal preamp of the MXE that a band uses: the full-band preamp (the full range) or the low-band preamp, which
/// stops at 3.6 GHz. The default is Full (the lab's list of 2026-10-23, item 4: "preamp default to allband").
/// </summary>
public enum EmissionsPreampBand
{
    Full,
    Low
}

/// <summary>A final measurement: at each peak that the prescan found, the run holds this detector for this time and compares the reading with this limit.</summary>
public sealed class EmissionsFinal
{
    public EmissionsDetector Detector { get; set; } = EmissionsDetector.QuasiPeak;
    /// <summary>The limit line (by name) with which the run compares the reading of this detector.</summary>
    public string LimitName { get; set; } = "";
    /// <summary>The time that the detector dwells at the frequency, seconds (CISPR 16-2-3: a minimum of 1 s for quasi-peak).</summary>
    public double DwellS { get; set; } = 1;
}

/// <summary>
/// One frequency range of an emissions test: how the receiver scans it, what corrects the reading, and the limits that
/// the run compares it with. The receiver scans with <see cref="ScanDetector"/> (a peak prescan). Caffeinated EMC selects
/// the peaks from the corrected trace and measures each peak with the <see cref="Finals"/>.
/// </summary>
public sealed class EmissionsBand
{
    public string Name { get; set; } = "";
    public double StartHz { get; set; }
    public double StopHz { get; set; }
    /// <summary>Resolution bandwidth (CISPR: 200 Hz, 9 kHz, 120 kHz, 1 MHz).</summary>
    public double RbwHz { get; set; } = 120e3;
    public double StepHz { get; set; } = 60e3;
    /// <summary>Dwell per step of a stepped prescan, seconds (a swept prescan does not use it).</summary>
    public double DwellS { get; set; } = 0.001;

    /// <summary>Stepped (a dwell at every frequency), swept (one sweep across the band) or the analyzer's sweeps in max hold.</summary>
    public EmissionsScanType ScanType { get; set; } = EmissionsScanType.Stepped;

    /// <summary>The receiver sweeps the band (swept or analyzer) and does not dwell at each step.</summary>
    public bool IsSweeping => ScanType != EmissionsScanType.Stepped;

    /// <summary>
    /// The video bandwidth of an analyzer scan, Hz. With 0 (the default), the analyzer's own coupling sets it. CISPR 32 C.2
    /// tells you to use a video bandwidth that is not narrower than the resolution bandwidth in a prescan (TDK's
    /// 30 MHz–1 GHz state has 30 Hz under 9 kHz).
    /// </summary>
    public double VbwHz { get; set; }

    /// <summary>An analyzer scan at a fixed position: the number of sweeps that go into the max hold (TDK's states: 5). During a movement, the sweeps continue until the positioner completes its travel.</summary>
    public int SweepCount { get; set; } = 5;

    /// <summary>
    /// The time of a swept or analyzer prescan for one sweep across the band, seconds. 0 (the default): the receiver sets
    /// the sweep time. Sweep Time Auto stays on, as TDK's states operate the analyzer. The run records the time that the
    /// receiver selected, and says so if that time is less than the minimum of CISPR 16-2-3 Table 1
    /// (<see cref="MinimumSweepTimeS"/>). The run asks for a time given here as it is (the receiver's own calibrated time
    /// if that is longer). A time below the minimum gets a warning.
    /// </summary>
    public double SweepTimeS { get; set; }

    /// <summary>The minimum time that a sweep across this band is permitted to take: CISPR 16-2-3 Table 1 (peak detector), per CISPR band.</summary>
    public double MinimumSweepTimeS => EmissionsPlan.CisprMinimumScanTimeS(StartHz, StopHz);

    /// <summary>
    /// The sweep time as a reference value: the time of the template, or the minimum of Table 1 if the receiver sets the
    /// time. The time estimates of the plan and the timeouts of the run use it. If the receiver sets the time
    /// automatically, the program knows the real sweep time only after the read-back.
    /// </summary>
    public double EffectiveSweepTimeS => SweepTimeS > 0 ? SweepTimeS : MinimumSweepTimeS;

    /// <summary>
    /// The approximate time of one scan of this band. Stepped: the dwell of each step plus the receiver's own time per
    /// point (<see cref="EmissionsPlan.PointOverheadS"/>). Swept: the sweep plus a second for the trace.
    /// </summary>
    public double EstimatedScanS => ScanType switch
    {
        EmissionsScanType.Swept => EffectiveSweepTimeS + EmissionsPlan.SweepOverheadS,
        EmissionsScanType.Analyzer => EffectiveSweepTimeS * Math.Max(SweepCount, 1) + EmissionsPlan.SweepOverheadS,
        _ => ScanPoints * (Math.Max(DwellS, 0) + EmissionsPlan.PointOverheadS)
    };
    /// <summary>Receiver input attenuation, dB. The program refuses a value below <see cref="EmissionsPlan.MinAttenuationDb"/> unless the template says so.</summary>
    public double AttenuationDb { get; set; } = 10;
    /// <summary>
    /// The receiver's own preamplifier, set to on for the scan and the finals of this band. The receiver corrects its
    /// gain internally, thus no table is listed for it. It gives sensitivity above 1 GHz without an external preamp, as
    /// an alternative to 0 dB of attenuation (chamber 2026-10-22).
    /// </summary>
    public bool InternalPreamp { get; set; }

    /// <summary>
    /// With <see cref="InternalPreamp"/> on: the full-band preamp of the receiver (the default) or its low-band preamp,
    /// which stops at 3.6 GHz on the MXE. The run sends it as <c>:SENSe:POWer:RF:GAIN:BAND FULL|LOW</c> in the two
    /// applications and reads it back. A template that is older than this field reads as Full.
    /// </summary>
    public EmissionsPreampBand InternalPreampBand { get; set; } = EmissionsPreampBand.Full;

    /// <summary>The reference level of TDK's states, dBµV: the level that an analyzer band sweeps under if it names none.</summary>
    public const double DefaultReferenceLevelDbuv = 100;

    /// <summary>
    /// The reference level of an analyzer band, dBµV. This is display scaling, and the MXE clips it to the value that its
    /// attenuation permits (and says so; the run accepts the clipped value and reads it back). Null = TDK's 100 dBµV
    /// (<see cref="DefaultReferenceLevelDbuv"/>). The Analyzer tab of the editor (the lab's list of 2026-10-23, item 7).
    /// </summary>
    public double? ReferenceLevelDbuv { get; set; }
    public EmissionsDetector ScanDetector { get; set; } = EmissionsDetector.Peak;

    /// <summary>
    /// The antenna factor, by name. For a factor imported per polarisation ("&lt;name&gt; (H)", "&lt;name&gt; (V)"), the
    /// run selects the factor of the measured polarisation. A plain factor is for the two polarisations.
    /// </summary>
    public string AntennaFactor { get; set; } = "";
    /// <summary>Cable losses and preamplifier gains, by name: the run applies each of them, with the sign of its kind.</summary>
    public List<string> Factors { get; set; } = new();

    /// <summary>The limit with which the program draws the prescan and selects its peaks (usually the quasi-peak limit).</summary>
    public string ScanLimitName { get; set; } = "";
    public List<EmissionsFinal> Finals { get; set; } = new();

    /// <summary>A maximum of this number of peaks per polarisation go to final measurement.</summary>
    public int MaxPeaks { get; set; } = 10;
    /// <summary>Two peaks that are nearer than this are one emission (the program keeps the stronger peak). 0 = ten resolution bandwidths.</summary>
    public double PeakSpacingHz { get; set; }

    /// <summary>A peak must be this far or more above the trace on the two sides (inside the peak spacing). This is the "peak excursion" of the receiver: noise ripple is not an emission.</summary>
    public double PeakExcursionDb { get; set; } = 6;

    /// <summary>Only peaks that are not more than this number of dB from the scan limit go to final measurement (TDK and the receiver call it the threshold). Without a scan limit, each peak qualifies.</summary>
    public double PeakThresholdDb { get; set; } = 20;

    /// <summary>How the program suggests the peaks: across the band from the noise floor (the default), or only the peaks nearest the limit.</summary>
    public EmissionsPeakSelection PeakSelection { get; set; } = EmissionsPeakSelection.AcrossBand;

    /// <summary>Across the band: to be a candidate, a peak must be this far above the trace's own noise floor (its local 20th percentile), dB.</summary>
    public double PeakAboveNoiseDb { get; set; } = 6;

    /// <summary>Across the band: peaks that are not more than this number of dB from the limit (or above it) get the first places, nearest first (TDK's acceptance offset, 6 dB).</summary>
    public double NearLimitDb { get; set; } = 6;

    /// <summary>The receiver's RF input coupling for this band: AC (the default, the MXE's preset) or DC (below 10 MHz, where the specification does not apply to AC).</summary>
    public EmissionsInputCoupling InputCoupling { get; set; } = EmissionsInputCoupling.Ac;

    /// <summary>
    /// Before each final, the run finds the maximum of the emission in half a step on each side of the prescan point
    /// (the peak reading of the meters at quarter steps). If the run does not do this, it measures an emission between
    /// two steps off its centre, and the reading is low: up to approximately 1.5 dB with a step of half the RBW
    /// (CISPR 16-2-3 6.2.1: stay tuned on the emission; ANSI C63.4 H.4; TDK measures at its "Freq (Max)").
    /// </summary>
    public bool RecentreFinals { get; set; } = true;

    /// <summary>
    /// The finals of an analyzer band stay in the Spectrum Analyzer application, zoomed to each emission. This is TDK's
    /// current method on this receiver (its manual p.190; the lab, 2026-10-23). This is the span that the analyzer zooms
    /// to, Hz. 0 (the default) = two times the resolution bandwidth, TDK's zoom (400 Hz at 200 Hz, 18 kHz at 9 kHz,
    /// 240 kHz at 120 kHz, 2 MHz at 1 MHz). A stepped or swept band does not use it: its finals are the meters of the
    /// receiver.
    /// </summary>
    public double FinalSpanHz { get; set; }

    /// <summary>The span that the finals of an analyzer band zoom to: <see cref="FinalSpanHz"/>, or two times the RBW.</summary>
    public double EffectiveFinalSpanHz => FinalSpanHz > 0 ? FinalSpanHz : 2 * RbwHz;

    /// <summary>
    /// Above 3.6 GHz, the run does Presel Center on each final before it measures the final: one time per final, at the
    /// prescan frequency (the manual: "required prior to any measurement for best (and warranted) amplitude accuracy").
    /// Its tuning drifts with temperature and time, and a mistuned passband only attenuates: the reading is low, in the
    /// direction of a pass. Off: the run does not change the microwave preselector, and the record says so on each final.
    /// </summary>
    public bool CentrePreselector { get; set; } = true;

    /// <summary>
    /// The RF input of the receiver on which the run measures this band: 1 (the default) or 2. TDK runs the 30 MHz–1 GHz
    /// ranges of the 10 m chamber on the MXE's RF Input 2 (the heliax cable; 2026-10-24, decoded from its set-ups). It
    /// runs the 3 m chamber and all ranges above 1 GHz on Input 1. The run selects the input for the scan and the finals
    /// of the band and reads it back. At the end of the run, it sets the receiver's own input again.
    /// </summary>
    public int RfInput { get; set; } = 1;

    /// <summary>
    /// If the reading of a final is not more than this number of dB from its limit, the run measures the final again
    /// with <see cref="LongDwellS"/> (CISPR 16-2-3 8.5: monitor for a minimum of 15 s if the reading near the limit can
    /// fluctuate). 0 = never.
    /// </summary>
    public double LongDwellWithinDb { get; set; } = 3;
    public double LongDwellS { get; set; } = 15;

    /// <summary>
    /// The expanded measurement uncertainty of the lab (k = 2) for the measurement of this band, dB. The report gives it
    /// with the results, and the run never uses it to decide them (ANSI C63.4 10.2.8.2; CISPR 32 clause 11). Null: not
    /// stated.
    /// </summary>
    public double? UncertaintyDb { get; set; }

    public double EffectivePeakSpacingHz => PeakSpacingHz > 0 ? PeakSpacingHz : 10 * RbwHz;
    public int ScanPoints => (int)Math.Floor((StopHz - StartHz) / StepHz + 1e-9) + 1;
}

/// <summary>A radiated-emissions test: its bands, the measured polarisations, and its purpose.</summary>
public sealed class EmissionsTemplate
{
    public const int CurrentSchema = 1;
    public int Schema { get; set; } = CurrentSchema;
    public string Id { get; set; } = Guid.NewGuid().ToString("n");
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>The standard and class it measures to, for the record ("FCC Part 15 Class B, 3 m").</summary>
    public string Standard { get; set; } = "";
    public string MeasurementDistance { get; set; } = "";
    public List<string> Polarizations { get; set; } = new() { "H", "V" };
    public List<EmissionsBand> Bands { get; set; } = new();

    /// <summary>The report templates (Settings → Reports), by name, that the program writes adjacent to the record when a run of this template closes. Empty = only the record's own report.</summary>
    public List<string> ReportTemplates { get; set; } = new();

    /// <summary>Lets a band run with less than <see cref="EmissionsPlan.MinAttenuationDb"/> of input attenuation. The default is off: the receiver input is the item at risk.</summary>
    public bool AllowLowAttenuation { get; set; }

    /// <summary>
    /// Before each final the operator maximises the emission (turntable through 360°, mast 1–4 m, cables) while the
    /// meters of the receiver follow it live, and then confirms. CISPR 32 C.3.4 (normative) and ANSI C63.4 8.3.2.1 take
    /// the final result at the maximum. A single fixed position per polarisation is not a final measurement. The default
    /// is on.
    /// </summary>
    public bool MaximiseEachFinal { get; set; } = true;

    /// <summary>
    /// The run itself maximises each final, by TDK's method (its finals: "the EMI analyzer measures the signal and the
    /// controller obtains the corresponding turntable angle as the turntable moves continuously from the Start to Stop
    /// position … and stores the angle at which the signal is highest", and the same for the tower). The receiver stays
    /// live on the emission. The run sweeps the turntable through the turntable range of the template and stops it at
    /// its highest reading. Then it does the same with the mast through the mast range of the template, and then it
    /// measures the final there. If <see cref="MaximiseEachFinal"/> is also on, the prompt of the operator follows and
    /// starts from the automatic maximum. The mast of the station is necessary (and the turntable, for a turntable
    /// range). The run asks one time that the chamber is clear. The default is off.
    /// </summary>
    public bool AutoMaximiseFinals { get; set; }

    /// <summary>The positions to which the run is permitted to move the mast and the turntable. Absent: the 1–4 m of the mast, and no turntable movement at all.</summary>
    public EmissionsPositionerLimits? Positioner { get; set; }

    /// <summary>
    /// The mast that this test uses for its measurement, by the name that the station gives it ("3 m", "10 m"). Each PC
    /// maps the name to its own controller channel, thus one template is applicable to each station that has a mast of
    /// that name. Empty = the mast selected in the Positioner tab of the window.
    /// </summary>
    public string Mast { get; set; } = "";

    /// <summary>The turntable, by the station's name for it; empty = the turntable selected in the Positioner tab.</summary>
    public string Turntable { get; set; } = "";

    /// <summary>
    /// The mast heights (m) at which the run does the prescan when the run itself moves the positioner: each height at
    /// each angle of <see cref="PrescanAnglesDeg"/>. The maximum per frequency of all the positions is the scan. An
    /// operator who steps the mast manually keeps the same result. The heights are inside the mast range
    /// (<see cref="Positioner"/>, or else 1–4 m). Empty, and also no angles: the run moves nothing, and the operator sets
    /// the position at the prompt of each polarisation.
    /// </summary>
    public List<double> PrescanHeightsM { get; set; } = new();

    /// <summary>The turntable angles (°) of the prescan positions. If there is one angle or more, a turntable range in <see cref="Positioner"/> is necessary.</summary>
    public List<double> PrescanAnglesDeg { get; set; } = new();

    /// <summary>Stop and scan at each position (the default), or move through them continuously with the receiver in max hold.</summary>
    public EmissionsPrescanMotion PrescanMotion { get; set; } = EmissionsPrescanMotion.Positions;

    /// <summary>The run moves the mast and/or the turntable through the prescan positions itself.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool MovesPositioner => PrescanHeightsM.Count > 0 || PrescanAnglesDeg.Count > 0;

    /// <summary>The run moves the mast and/or turntable itself: a moving prescan, or finals maximised automatically.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool UsesPositioner => MovesPositioner || AutoMaximiseFinals;

    /// <summary>The range of the mast that an automatic maximisation sweeps: the range of the template, or else 1–4 m.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public (double LowM, double HighM) AutoMastRange => (Positioner?.MastMinM ?? EmissionsPositionerLimits.MastFloorM, Positioner?.MastMaxM ?? EmissionsPositionerLimits.MastCeilingM);

    /// <summary>The range of the turntable that an automatic maximisation sweeps: the range of the template; null if it has none (the run then does not move the turntable).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public (double FromDeg, double ToDeg)? AutoTurntableRange =>
        Positioner is { TurntableMinDeg: { } lo, TurntableMaxDeg: { } hi } && hi > lo ? (lo, hi) : null;

    /// <summary>The run moves continuously through the positions with the receiver in max hold.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool PrescanIsContinuous => MovesPositioner && PrescanMotion == EmissionsPrescanMotion.Continuous;

    /// <summary>"at mast 1, 2 m × turntable 0, 90°", or "continuously through mast 1, 4 m × turntable 0, 359°, the receiver in max hold".</summary>
    public string DescribePrescanMotion() => PrescanIsContinuous
        ? $"continuously through {DescribePrescanPositions()}, the receiver in max hold"
        : $"at {DescribePrescanPositions()}";

    /// <summary>Nominal rates for a time estimate: the mast 10 cm/s and the turntable 6°/s (the controller's fastest speed setting, as the twin runs).</summary>
    public const double NominalMastRateMPerS = 0.1, NominalTurntableRateDegPerS = 6;

    /// <summary>The approximate time of the movements of the prescan of one polarisation along the path of the positions, at the nominal rates. The speed settings of the template, if it has them, decrease the rates.</summary>
    public double EstimatedMotionS()
    {
        var path = PrescanPositions();
        var mastRate = NominalMastRateMPerS * EmissionsPositionerLimits.RateFactor(Positioner?.MastSpeed);
        var tableRate = NominalTurntableRateDegPerS * EmissionsPositionerLimits.RateFactor(Positioner?.TurntableSpeed);
        var s = 0.0;
        for (var i = 1; i < path.Count; i++)
        {
            if (path[i].HeightM is { } h && path[i - 1].HeightM is { } h0) s += Math.Abs(h - h0) / mastRate;
            if (path[i].AngleDeg is { } a && path[i - 1].AngleDeg is { } a0) s += Math.Abs(a - a0) / tableRate;
        }
        return s;
    }

    /// <summary>
    /// The prescan positions in the sequence in which the run does them: height by height, and the mast goes up one
    /// time. At each height the turntable goes through its angles: as listed at one height, in the opposite sequence at
    /// the next. The run sees each angle at each height. During a movement with the receiver in max hold, the turntable
    /// goes round at each height, as TDK's prescan does. (Before 2026-10-22 the path went up at the first angle, round at
    /// the top and down at the last. Thus a max-hold prescan saw the EUT turn at the top height only.) A height or angle
    /// is null if the template lists none of that axis.
    /// </summary>
    public IReadOnlyList<EmissionsPrescanPosition> PrescanPositions()
    {
        var heights = PrescanHeightsM.Distinct().OrderBy(h => h).ToList();
        var angles = PrescanAnglesDeg.Distinct().ToList();
        if (angles.Count == 0) return heights.Select(h => new EmissionsPrescanPosition(h, null)).ToList();
        if (heights.Count == 0) return angles.Select(a => new EmissionsPrescanPosition(null, a)).ToList();
        var list = new List<EmissionsPrescanPosition>();
        for (var i = 0; i < heights.Count; i++)
            foreach (var a in i % 2 == 0 ? angles : Enumerable.Reverse(angles))
                list.Add(new EmissionsPrescanPosition(heights[i], a));
        return list;
    }

    /// <summary>"mast 1, 2, 3 m × turntable 0, 90, 180°" — the positions as listed, for messages.</summary>
    public string DescribePrescanPositions()
    {
        static string List(IEnumerable<double> v) => string.Join(", ", v.Select(x => x.ToString("G4", CultureInfo.InvariantCulture)));
        var parts = new List<string>();
        if (PrescanHeightsM.Count > 0) parts.Add($"mast {List(PrescanHeightsM.Distinct().OrderBy(h => h))} m");
        if (PrescanAnglesDeg.Count > 0) parts.Add($"turntable {List(PrescanAnglesDeg.Distinct())}°");
        return string.Join(" × ", parts);
    }
}

/// <summary>One position at which the run does a moving prescan: the mast height (m) and the turntable angle (°). Each is null if the run does not move that axis.</summary>
public sealed record EmissionsPrescanPosition(double? HeightM, double? AngleDeg)
{
    /// <summary>"mast 2.00 m, turntable 90°" — the axes the run moves.</summary>
    public string Describe() => string.Join(", ", new[]
    {
        HeightM is { } h ? $"mast {h.ToString("F2", CultureInfo.InvariantCulture)} m" : null,
        AngleDeg is { } a ? $"turntable {a.ToString("0.#", CultureInfo.InvariantCulture)}°" : null
    }.OfType<string>());

    /// <summary>"2.00 m · 90°" — the same, short, for a chip or a table cell; "" if no axis is given.</summary>
    public string Short() => string.Join(" · ", new[]
    {
        HeightM is { } h ? $"{h.ToString("F2", CultureInfo.InvariantCulture)} m" : null,
        AngleDeg is { } a ? $"{a.ToString("0.#", CultureInfo.InvariantCulture)}°" : null
    }.OfType<string>());
}

/// <summary>
/// The travel of the mast of a station, from the equipment set-up (the Channels of the Positioner tab, kept on that
/// PC). This is the hard bound for each mast movement, inside the controller's own soft limits. The mast range of a
/// template can only make it narrower. Until a station says differently, the travel is <see cref="Default"/>: the 1–4 m
/// that the standards scan (the lab's masts travel to 5.6 m: 4 m was the test's, 2026-11-04).
/// </summary>
public sealed record MastTravel(double MinM, double MaxM)
{
    public static readonly MastTravel Default = new(EmissionsPositionerLimits.MastFloorM, EmissionsPositionerLimits.MastCeilingM);

    /// <summary>The maximum travel that the program accepts for a mast: the program refuses a typed 56 (cm, not m) and does not send it.</summary>
    public const double MostM = 20;

    /// <summary>What is incorrect in this travel; null if it can be used.</summary>
    public string? Problem() =>
        !double.IsFinite(MinM) || !double.IsFinite(MaxM) || MinM < 0 || !(MinM < MaxM) || MaxM > MostM
            ? $"mast travel {Text} must have its minimum at or above 0 m and below its maximum, and its maximum at or below {MostM:G3} m" : null;

    public bool Contains(double lowM, double highM) => lowM >= MinM - 1e-9 && highM <= MaxM + 1e-9;

    /// <summary>"1–5.6 m".</summary>
    public string Text => $"{MinM.ToString("G4", CultureInfo.InvariantCulture)}–{MaxM.ToString("G4", CultureInfo.InvariantCulture)} m";
}

/// <summary>
/// The range that a positioner movement is permitted to use, from the template. A turntable range comes only from
/// here. The range of the mast is the range that the test asks for (CISPR 16-2-3 / ANSI C63.4 scan 1–4 m, the default).
/// The <see cref="MastTravel"/> of the station bounds it. The program refuses a template that asks for more than the
/// travel of the mast, before anything moves.
/// </summary>
public sealed class EmissionsPositionerLimits
{
    /// <summary>The mast range that a template gets if it names none: the 1–4 m that the standards scan. It is not a bound: <see cref="MastTravel"/> is the bound.</summary>
    public const double MastFloorM = 1, MastCeilingM = 4;
    public double MastMinM { get; set; } = MastFloorM;
    public double MastMaxM { get; set; } = MastCeilingM;
    /// <summary>Turntable range, degrees. Both null (the default) = Caffeinated EMC does not move the turntable.</summary>
    public double? TurntableMinDeg { get; set; }
    public double? TurntableMaxDeg { get; set; }

    /// <summary>
    /// The speed setting of the controller for the movements of the mast in a run, 0 (slowest) to 3 (fastest; the
    /// SC110V's SP, set-up p.9). Null = the setting of the station on the Positioner tab, or else the controller as it
    /// is. The lab's list of 2026-10-23, item 14 ("template and positioner settings for moving speed of mast and TT").
    /// </summary>
    public int? MastSpeed { get; set; }

    /// <summary>The same for the turntable.</summary>
    public int? TurntableSpeed { get; set; }

    /// <summary>The slowest and fastest speed setting that the controller has.</summary>
    public const int SlowestSpeed = 0, FastestSpeed = 3;

    /// <summary>The fraction of the fastest rate that a speed setting gives, for time estimates. The rates of the twin step equally (2.5/5/7.5/10 cm/s), thus each step is a quarter. 1 if none is set.</summary>
    public static double RateFactor(int? speed) => speed is { } s ? (Math.Clamp(s, SlowestSpeed, FastestSpeed) + 1) / (double)(FastestSpeed + 1) : 1;

    /// <summary>What is incorrect in these limits, one sentence each; empty if they can be used.</summary>
    public IReadOnlyList<string> Problems()
    {
        var p = new List<string>();
        if (!double.IsFinite(MastMinM) || !double.IsFinite(MastMaxM) || MastMinM < 0 || !(MastMinM < MastMaxM) || MastMaxM > MastTravel.MostM)
            p.Add($"positioner: mast range {MastMinM:G4}–{MastMaxM:G4} m must have its minimum at or above 0 m and below its maximum, and its maximum at or below {MastTravel.MostM:G3} m (when the run starts, the station's mast travel sets the limit for it)");
        if (TurntableMinDeg.HasValue != TurntableMaxDeg.HasValue)
            p.Add("positioner: give both TurntableMinDeg and TurntableMaxDeg, or neither");
        else if (TurntableMinDeg is { } lo && TurntableMaxDeg is { } hi && (!(lo < hi) || lo < -360 || hi > 720))
            p.Add($"positioner: turntable range {lo:G6}–{hi:G6}° must have its minimum below its maximum, and the two values must be in the range −360…720°");
        foreach (var (axis, speed) in new[] { ("mast", MastSpeed), ("turntable", TurntableSpeed) })
            if (speed is { } s && (s < SlowestSpeed || s > FastestSpeed))
                p.Add($"positioner: {axis} speed {s} is not one of the controller's {SlowestSpeed}–{FastestSpeed}");
        return p;
    }
}

/// <summary>The factors and limit lines that one band and polarisation use, resolved by name, and the signal paths through which any of the factors came.</summary>
public sealed record EmissionsChain(EmissionsFactor? AntennaFactor, IReadOnlyList<EmissionsFactor> Factors, LimitLine? ScanLimit,
                                    IReadOnlyList<(EmissionsFinal Final, LimitLine Limit)> Finals, IReadOnlyList<EmissionsPathUse> Paths)
{
    public IEnumerable<EmissionsFactor> All => (AntennaFactor is null ? Enumerable.Empty<EmissionsFactor>() : new[] { AntennaFactor }).Concat(Factors);

    public double Corrected(double readingDbuv, double hz) => EmissionsLevel.Corrected(readingDbuv, hz, All);
}

/// <summary>
/// All the checks that the program does before it touches the receiver (invariant 4, emissions side): the names
/// resolve, each table covers its band, and the receiver and a standard can accept the scan. Problems refuse the run.
/// The program says and records the warnings.
/// </summary>
public sealed class EmissionsPlan
{
    /// <summary>The minimum input attenuation that a band is permitted to use if the template does not say so (it protects the first mixer of the receiver from a strong emission).</summary>
    public const double MinAttenuationDb = 10;
    /// <summary>
    /// The maximum number of points that a scan is permitted to have: the MXE's Frequency Scan holds 40,001 in a range,
    /// and in all ranges together (N6141-90001 p.460). With more points, the receiver sets the range to OFF by itself,
    /// with no error in its queue, and a scan then writes nothing. This occurred on the lab's MXE, 2026-10-21, with
    /// 1.8–8 GHz at a 60 kHz step (103,334 points).
    /// </summary>
    public const int MaxScanPoints = 40_001;

    public static readonly IReadOnlyList<double> CisprRbwsHz = new[] { 200.0, 9e3, 120e3, 1e6 };

    public List<string> Problems { get; } = new();
    public List<string> Warnings { get; } = new();
    public bool Ok => Problems.Count == 0;

    /// <param name="equipment">The equipment register, if the lab has one. A factor name can then be the name of a signal path, and the program checks its equipment and calibration for <paramref name="today"/>.</param>
    public static EmissionsPlan Check(EmissionsTemplate template, IReadOnlyDictionary<string, EmissionsFactor> factors, IReadOnlyDictionary<string, LimitLine> limits,
                                      EquipmentRegister? equipment = null, DateOnly? today = null) =>
        // the lines of the plan go into the record: they are the same on each PC, with any region settings of the caller (R-4)
        Invariant.Run(() => CheckCore(template, factors, limits, equipment, today));

    static EmissionsPlan CheckCore(EmissionsTemplate template, IReadOnlyDictionary<string, EmissionsFactor> factors, IReadOnlyDictionary<string, LimitLine> limits,
                                   EquipmentRegister? equipment, DateOnly? today)
    {
        var plan = new EmissionsPlan();
        var day = today ?? DateOnly.FromDateTime(DateTime.Today);
        if (equipment is not null)
            foreach (var problem in equipment.Problems(factors)) plan.Warnings.Add($"equipment register: {problem}");
        if (template.Bands.Count == 0) plan.Problems.Add("the template has no bands");
        if (template.Polarizations.Count == 0) plan.Problems.Add("the template measures no polarisation");
        // the run itself turns the antenna through the controller, which knows H and V only: a different name stops the
        // run at its first turn, after the full prescan
        if (template.UsesPositioner && template.Polarizations.FirstOrDefault(p => p.Trim().ToUpperInvariant() is not ("H" or "V")) is { } odd)
            plan.Problems.Add($"polarisation '{odd}': the run turns the antenna itself (mast and turntable control), and the controller knows H and V only");
        if (template.Positioner is { } positioner) plan.Problems.AddRange(positioner.Problems());
        PrescanPositionChecks(plan, template);
        foreach (var band in template.Bands)
        {
            var b = $"band '{band.Name}'";
            if (!(band.StartHz > 0) || !(band.StopHz > band.StartHz) || !double.IsFinite(band.StopHz))
            { plan.Problems.Add($"{b}: {Mhz(band.StartHz)}–{Mhz(band.StopHz)} MHz is not a frequency range"); continue; }
            if (!(band.StepHz > 0)) { plan.Problems.Add($"{b}: the step must be a positive frequency"); continue; }
            if (!(band.RbwHz > 0)) plan.Problems.Add($"{b}: the resolution bandwidth must be positive");
            // the dwell per step is for a stepped scan; the sweep of a swept or analyzer band sets its own dwell
            if (band.ScanType == EmissionsScanType.Stepped && (!(band.DwellS > 0) || band.DwellS > 100)) plan.Problems.Add($"{b}: a dwell of {band.DwellS} s per step is outside 0–100 s");
            if (band.ScanPoints > MaxScanPoints)
            {
                var leastStep = Math.Ceiling((band.StopHz - band.StartHz) / (MaxScanPoints - 1) / 1e3) * 1e3;
                plan.Problems.Add($"{b}: {band.ScanPoints:N0} scan points — the MXE's Frequency Scan holds a maximum of {MaxScanPoints:N0} in a range " +
                                  $"(the receiver sets the range to off automatically, and the scan writes nothing). Use a minimum step of {leastStep / 1e3:G6} kHz, or divide the band into smaller bands");
            }
            if (!(band.AttenuationDb >= 0) || band.AttenuationDb > 70) plan.Problems.Add($"{b}: attenuation {band.AttenuationDb} dB is outside the MXE's 0–70 dB");
            else if (band.AttenuationDb < MinAttenuationDb && !template.AllowLowAttenuation)
                plan.Problems.Add($"{b}: {band.AttenuationDb} dB of input attenuation is below {MinAttenuationDb} dB — a strong emission can cause damage to the receiver input. Increase the attenuation, or, if less attenuation is intentional, select 'Allow less than 10 dB of input attenuation' in the editor");
            if (band.RfInput is not (1 or 2)) plan.Problems.Add($"{b}: RF input {band.RfInput} — the MXE has RF Input 1 and RF Input 2");
            if (band.ReferenceLevelDbuv is { } rl && (!double.IsFinite(rl) || rl < -50 || rl > 200))
                plan.Problems.Add($"{b}: a reference level of {rl} dBµV is outside −50…200 dBµV (empty = 100 dBµV)");
            // the low-band preamp of the MXE stops at 3.6 GHz: above it such a band operates with no preamp at all, and its readings are low (item 4 of the lab's list, 2026-10-23)
            if (band.InternalPreamp && band.InternalPreampBand == EmissionsPreampBand.Low && band.StopHz > 3.6e9)
                plan.Warnings.Add($"{b}: the receiver's internal preamp is set to its low band, and that band stops at 3.6 GHz on the MXE — above 3.6 GHz the band operates without the preamp. Select the full band (the default)");
            if (!CisprRbwsHz.Any(r => Math.Abs(r - band.RbwHz) < 1e-6 * r))
                plan.Warnings.Add($"{b}: {band.RbwHz / 1e3:G6} kHz is not a CISPR 16-1-1 bandwidth (200 Hz, 9 kHz, 120 kHz, 1 MHz) — the receiver will select the nearest larger bandwidth, and the run refuses if the bandwidth is different");
            if (band.StepHz > band.RbwHz / 2)
                plan.Warnings.Add($"{b}: a {band.StepHz / 1e3:G6} kHz step is more than half the {band.RbwHz / 1e3:G6} kHz bandwidth — a narrowband emission can be between two steps, and then its reading is low");
            if (band.Finals.Count == 0) plan.Warnings.Add($"{b}: no final measurements — the run gives a peak prescan only");
            // the MXE's own rules (its EMI Receiver reference, Detector (Meter)); these rules also apply to the finals of an analyzer band
            var asked = band.Finals.Select(f => f.Detector).Distinct().ToList();
            if (asked.Count(EmissionsDetectors.IsEmi) > 2)
                plan.Problems.Add($"{b}: the MXE measures a maximum of two EMI detectors (quasi-peak, CISPR average, CISPR RMS) at the same time");
            if (asked.Contains(EmissionsDetector.Average) && asked.Any(EmissionsDetectors.IsEmi))
                plan.Problems.Add($"{b}: on the MXE the average detector and the EMI detectors (quasi-peak, CISPR average, CISPR RMS) are mutually exclusive — use only one of the two types in a band");
            if (asked.Contains(EmissionsDetector.Average) && asked.Contains(EmissionsDetector.Rms))
                plan.Problems.Add($"{b}: average and RMS are the same analyzer detector, with voltage averaging or power averaging — use only one of them in a band");
            if (asked.Count(d => d != EmissionsDetector.Peak) > 2)
                plan.Problems.Add($"{b}: the MXE has three meters: peak and two others — use a maximum of two detectors in addition to peak");
            if (band.ScanType != EmissionsScanType.Analyzer && (asked.Contains(EmissionsDetector.Rms) || band.ScanDetector == EmissionsDetector.Rms))
                plan.Problems.Add($"{b}: RMS (power averaging) is a detector of the analyzer — use it in an analyzer band only (the EMI receiver has CISPR RMS)");
            if (band.InputCoupling == EmissionsInputCoupling.Ac && band.StartHz < 10e6)
                plan.Warnings.Add($"{b}: AC coupled from {band.StartHz / 1e6:G4} MHz — the MXE's amplitude is specified only from 10 MHz up when AC coupled. DC coupling is specified down to 20 Hz");
            if (band.InputCoupling == EmissionsInputCoupling.Dc)
                plan.Warnings.Add($"{b}: DC coupled — the voltage at the receiver input must not be more than 200 mV DC (the MXE's limit). Nothing blocks a DC voltage on the antenna's cable");
            if (band.PeakSelection == EmissionsPeakSelection.AcrossBand && !(band.PeakAboveNoiseDb >= 0))
                plan.Problems.Add($"{b}: a peak's height above the noise floor must be 0 dB or more");
            // the other peak settings also take no sign: a negative setting suggests nothing, or everything, with no message
            if (!(band.PeakExcursionDb >= 0)) plan.Problems.Add($"{b}: the peak excursion must be 0 dB or more");
            if (!(band.NearLimitDb >= 0)) plan.Problems.Add($"{b}: 'near the limit' must be 0 dB or more");
            if (!double.IsFinite(band.PeakThresholdDb)) plan.Problems.Add($"{b}: the peak threshold is not a number");
            foreach (var f in band.Finals)
                if (!(f.DwellS >= 0.01) || f.DwellS > 100) plan.Problems.Add($"{b}: a final {EmissionsDetectors.Long(f.Detector)} dwell of {f.DwellS} s is outside 10 ms–100 s");
            // the long dwell (CISPR 16-2-3 8.5: 15 s or more for an emission near the limit that fluctuates)
            if (band.LongDwellWithinDb > 0)
            {
                if (!(band.LongDwellS > 0) || band.LongDwellS > 100) plan.Problems.Add($"{b}: a long dwell of {band.LongDwellS} s is outside 0–100 s (a 'within' value of 0 dB sets the long dwell to off)");
                else if (band.LongDwellS < 15) plan.Warnings.Add($"{b}: a long dwell of {band.LongDwellS:G3} s — CISPR 16-2-3 8.5 observes an emission with an unstable level near the limit for 15 s or more");
            }
            // the finals of an analyzer band zoom to this span: if it is narrower than the bandwidth, there is nothing to search in (0 = two times the bandwidth, TDK's zoom)
            if (band.ScanType == EmissionsScanType.Analyzer && (band.FinalSpanHz < 0 || (band.FinalSpanHz > 0 && band.FinalSpanHz < band.RbwHz)))
                plan.Problems.Add($"{b}: a final span of {band.FinalSpanHz / 1e3:G6} kHz is narrower than the {band.RbwHz / 1e3:G6} kHz bandwidth (empty = twice the bandwidth)");
            if (band.MaxPeaks < 1) plan.Problems.Add($"{b}: Max peaks must be 1 or more");
            else if (band.MaxPeaks > 200) plan.Problems.Add($"{b}: Max peaks of {band.MaxPeaks} — more than 200 finals in one band and polarisation make a run that continues for days, not a test");

            StandardsChecks(plan, template, band, b);
            if (template.AutoMaximiseFinals && band.Finals.Count == 0)
                plan.Warnings.Add($"{b}: the template maximises each final automatically, and this band has no finals — there is nothing to maximise");

            foreach (var pol in template.Polarizations)
            {
                var chain = Resolve(band, pol, factors, limits, plan.Problems, equipment);
                if (chain is null) continue;
                if (equipment is not null) EquipmentChecks(plan, b, band, chain, equipment, day);
                foreach (var t in chain.All) Covers(plan, b, $"factor '{t.Name}'", band, hz => t.DbAt(hz), t.Points.Select(p => p.FrequencyHz));
                if (chain.ScanLimit is { } sl) Covers(plan, b, $"limit '{sl.Name}'", band, hz => sl.DbAt(hz), sl.Points.Select(p => p.FrequencyHz));
                foreach (var (_, limit) in chain.Finals) Covers(plan, b, $"limit '{limit.Name}'", band, hz => limit.DbAt(hz), limit.Points.Select(p => p.FrequencyHz));
                if (chain.AntennaFactor is null)
                    plan.Warnings.Add($"{b} ({pol}): no antenna factor — the readings stay in dBµV at the receiver, not in dBµV/m");
                foreach (var t in chain.All) FactorSpacing(plan, b, band, t);
                if (chain.Factors.Any(f => f.Kind == EmissionsFactorKind.PreampGain))
                    plan.Warnings.Add($"{b}: a preamplifier is in the chain — you must show its overload margin before the test (ANSI C63.4 8.2.4; CISPR 16-2-3 7.3.6.2: " +
                                      "an attenuator of 6–10 dB before the preamplifier must change the reading by the same value, within 0.5 dB). Record that check with the run");
                foreach (var limit in new[] { chain.ScanLimit }.Concat(chain.Finals.Select(f => f.Limit)).OfType<LimitLine>().Distinct())
                    DistanceCheck(plan, template, b, limit);
            }
        }

        // the frequency range to investigate depends on the highest internal frequency of the EUT (FCC 15.33(b)(1);
        // CISPR 32 Table 1): a template that stops too low is sufficient only for a slow EUT
        var top = template.Bands.Where(x => x.StopHz > 0).Select(x => x.StopHz).DefaultIfEmpty(0).Max();
        if (top > 0 && top < 6e9)
        {
            var enoughUpTo = top >= 5e9 ? "1 GHz" : top >= 2e9 ? "500 MHz" : top >= 1e9 ? "108 MHz" : null;
            plan.Warnings.Add(enoughUpTo is null
                ? $"the template stops at {Mhz(top)} MHz: FCC 15.33(b)(1) and CISPR 32 Table 1 make it necessary to measure up to a minimum of 1 GHz for an EUT that has a limit there"
                : $"the template stops at {Mhz(top)} MHz: this is sufficient only when the EUT's highest internal frequency is a maximum of {enoughUpTo} " +
                  "(FCC 15.33(b)(1); CISPR 32 Table 1 — above that frequency the investigation continues to 2 GHz, 5 GHz or 6 GHz and higher). Make sure that this is correct for the EUT");
        }
        if (template.MeasurementDistance.Trim().Length == 0)
            plan.Warnings.Add("the template does not state its measurement distance: the record and the report must state it (ANSI C63.4 10.2.5; CISPR 32 clause 9)");
        // a mast that has the name of its distance ("3 m"), and a template that measures at a different distance: one of the two is incorrect
        else if (DistanceIn(template.Mast) is { } mastM && DistanceIn(template.MeasurementDistance) is { } atM && Math.Abs(mastM - atM) > 1e-6)
            plan.Warnings.Add($"the template measures at {atM:G3} m with the mast named '{template.Mast}' — check which mast this test is for");
        if (!template.MaximiseEachFinal && !template.AutoMaximiseFinals)
            plan.Warnings.Add(template.MovesPositioner
                ? "each final is not maximised (MaximiseEachFinal is off): the run measures it at the position of its prescan maximum, and the prescan's positions give only an approximate maximum — CISPR 32 C.3.4 and ANSI C63.4 8.3.2.1 take the final result at the emission's maximum over azimuth, height and polarisation"
                : "each final is not maximised (MaximiseEachFinal is off): CISPR 32 C.3.4 and ANSI C63.4 8.3.2.1 take the final result at the emission's maximum over azimuth, height and polarisation");
        // one message per thing, for any number of polarisations that repeat it
        var problems = plan.Problems.Distinct().ToList();
        plan.Problems.Clear(); plan.Problems.AddRange(problems);
        var warnings = plan.Warnings.Distinct().ToList();
        plan.Warnings.Clear(); plan.Warnings.AddRange(warnings);
        return plan;
    }

    /// <summary>
    /// The names in <paramref name="names"/> nearest <paramref name="name"/>, nearest first, a maximum of three. These are
    /// the names that share most of its words (a word of four letters or more, or a word with a digit in it, counts
    /// double; "and", "at", "with"… do not count at all), with fewer extra words first. This is for a table that a TDK
    /// set-up names after the file got a new name in the lab (the plan of 2026-10-27: 23 of the lab's 60 set-ups named a
    /// table that was present with a different prefix or suffix).
    /// </summary>
    public static IReadOnlyList<string> Nearest(string name, IEnumerable<string> names)
    {
        var key = Words(name);
        if (key.Count == 0) return Array.Empty<string>();
        var keyWeight = key.Sum(Weight);
        var scored = new List<(double Score, int Extra, string Name)>();
        foreach (var n in names.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var words = Words(n);
            var shared = key.Intersect(words).ToList();
            if (shared.Count == 0) continue;
            var score = (double)shared.Sum(Weight) / keyWeight;
            if (score < 0.6) continue;
            scored.Add((score, words.Count - shared.Count, n));
        }
        return scored.OrderByDescending(x => x.Score).ThenBy(x => x.Extra).ThenBy(x => x.Name.Length).Take(3).Select(x => x.Name).ToList();

        static int Weight(string w) => w.Length >= 4 || w.Any(char.IsDigit) ? 2 : 1;
        static HashSet<string> Words(string s)
        {
            var sb = new System.Text.StringBuilder(s.Length);
            foreach (var c in s.ToLowerInvariant()) sb.Append(char.IsLetterOrDigit(c) || c == '.' ? c : ' ');
            var stop = new[] { "and", "the", "with", "at", "in", "of", "a" };
            return sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !stop.Contains(w)).ToHashSet();
        }
    }

    /// <summary>
    /// The factors and limits of the band for one polarisation; null (with the reason in <paramref name="problems"/>) if a
    /// name does not resolve. With an <paramref name="equipment"/> register, the program first looks up a factor name as a
    /// signal path (it uses the table of the current calibration of the path, and keeps the use in the chain), then as a
    /// table.
    /// </summary>
    public static EmissionsChain? Resolve(EmissionsBand band, string polarization, IReadOnlyDictionary<string, EmissionsFactor> factors,
                                          IReadOnlyDictionary<string, LimitLine> limits, List<string>? problems = null, EquipmentRegister? equipment = null)
    {
        var ok = true;
        void Missing(string what) { ok = false; problems?.Add($"band '{band.Name}': {what}"); }
        var uses = new List<EmissionsPathUse>();
        // a name that TDK's set-up kept after the file got a new name ("… Limit at 10m" → "… Limit at 10m (2dB down) PEAK",
        // "FCC Part 15 …" → "FCC 15 …", "CISPR12 …" → "CISPR12_2007 …"): the program gives the nearest names in CaffeinatedData —
        // the template names one in the editor
        static string Like(string name, IEnumerable<string> names)
        {
            var near = Nearest(name, names);
            return near.Count == 0 ? "" : $" — in CaffeinatedData: {string.Join("; ", near.Select(n => $"'{n}'"))}";
        }

        // a path first: a template that names a path continues to work through each new sweep; then a table by name
        EmissionsFactor? Lookup(string name, out bool isPath)
        {
            isPath = false;
            if (equipment?.PathNamed(name) is { } path)
            {
                isPath = true;
                if (!path.Active) { Missing($"signal path '{path.Name}' is retired in the equipment register"); return null; }
                if (path.Current is not { } cal) { Missing($"signal path '{path.Name}' has no current calibration in the equipment register — record its sweep, or mark one calibration as current"); return null; }
                var table = EquipmentRegister.TableFor(factors, cal.Table, polarization);
                if (table is null) { Missing($"signal path '{path.Name}': its calibration {EquipmentRegister.Describe(cal)} names table '{cal.Table}', but that table is not in CaffeinatedData (import it with caffeinated-import --tdk)"); return null; }
                if (table.Kind != path.Kind) { Missing($"signal path '{path.Name}' is a {EmissionsFactorKinds.Describe(path.Kind)} but its calibration's table '{table.Name}' is a {EmissionsFactorKinds.Describe(table.Kind)}"); return null; }
                uses.Add(new EmissionsPathUse(path, cal, table));
                return table;
            }
            return EquipmentRegister.TableFor(factors, name, polarization);
        }

        EmissionsFactor? af = null;
        if (band.AntennaFactor.Trim().Length > 0)
        {
            af = Lookup(band.AntennaFactor, out var wasPath);
            if (af is null && !wasPath) Missing($"antenna factor '{band.AntennaFactor}' is not in CaffeinatedData{(equipment is null ? "" : ", and it is not a signal path in the equipment register")} (import it with caffeinated-import --tdk){Like(band.AntennaFactor, factors.Keys)}");
            if (af is not null && af.Kind != EmissionsFactorKind.AntennaFactor) Missing($"'{af.Name}' is a {af.Kind}, not an antenna factor");
        }
        var others = new List<EmissionsFactor>();
        foreach (var name in band.Factors)
        {
            var f = Lookup(name, out var wasPath);
            if (f is null) { if (!wasPath) Missing($"factor '{name}' is not in CaffeinatedData{(equipment is null ? "" : ", and it is not a signal path in the equipment register")}{Like(name, factors.Keys)}"); continue; }
            if (f.Kind == EmissionsFactorKind.AntennaFactor) Missing($"'{name}' is an antenna factor — give it as the band's AntennaFactor, not as one of its losses and gains");
            // if one table is there two times (named two times, or two paths calibrated by it), each reading gets it two times
            else if (others.Any(o => ReferenceEquals(o, f) || o.Name.Equals(f.Name, StringComparison.OrdinalIgnoreCase)))
            { Missing($"'{f.Name}' is among the band's losses and gains twice{(f.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ? "" : $" (through '{name}')")} — this adds it to each reading two times"); continue; }
            others.Add(f);
        }
        LimitLine? scanLimit = null;
        if (band.ScanLimitName.Trim().Length > 0 && !limits.TryGetValue(band.ScanLimitName, out scanLimit)) Missing($"limit line '{band.ScanLimitName}' is not in CaffeinatedData{Like(band.ScanLimitName, limits.Keys)}");
        var finals = new List<(EmissionsFinal, LimitLine)>();
        foreach (var f in band.Finals)
            if (limits.TryGetValue(f.LimitName, out var l)) finals.Add((f, l));
            // if the same missing line is named two times (scan limit and quasi-peak limit are often one file), the program says it one time
            else if (!f.LimitName.Equals(band.ScanLimitName, StringComparison.OrdinalIgnoreCase)) Missing($"limit line '{f.LimitName}' ({EmissionsDetectors.Long(f.Detector)}) is not in CaffeinatedData{Like(f.LimitName, limits.Keys)}");
            else ok = false;
        return ok ? new EmissionsChain(af, others, scanLimit, finals, uses) : null;
    }

    /// <summary>
    /// ISO/IEC 17025 6.4: the equipment through which a chain measures is in calibration and fit for use on the day. A
    /// calibration of a path that ran out, or an item that is out of calibration, retired or not operational, refuses
    /// the run. The correction is in the register, never a less strict check. The program says these conditions: due
    /// soon, no validity stated, an item calibrated again after the sweep of its path, and a table named directly
    /// (nothing to check).
    /// </summary>
    private static void EquipmentChecks(EmissionsPlan plan, string b, EmissionsBand band, EmissionsChain chain, EquipmentRegister register, DateOnly today)
    {
        var soon = today.AddDays(EquipmentRegister.DueSoonDays);
        foreach (var use in chain.Paths)
        {
            var p = $"{b}: signal path '{use.Path.Name}'";
            var cal = use.Calibration;
            if (cal.ValidUntil is { } until)
            {
                if (until < today) plan.Problems.Add($"{p}: its calibration of {cal.MeasuredOn:yyyy-MM-dd} ran out on {until:yyyy-MM-dd} — sweep the path again and record the new calibration (17025 6.4)");
                else if (until <= soon) plan.Warnings.Add($"{p}: its calibration of {cal.MeasuredOn:yyyy-MM-dd} is valid only until {until:yyyy-MM-dd}");
            }
            else plan.Warnings.Add($"{p}: its calibration of {cal.MeasuredOn:yyyy-MM-dd} states no validity (ValidUntil) — the lab's rule gives the time for which a sweep is valid");
            // the sweep describes the chain through which it was made: if a cable was replaced after that, a new sweep of the path is necessary
            if (cal.SweptThroughOther(use.Path))
                plan.Warnings.Add($"{p}: its current calibration ({cal.MeasuredOn:yyyy-MM-dd}) was swept through {string.Join(" + ", register.Describe(cal.Instruments))}, " +
                                  $"but the path now lists {string.Join(" + ", register.Describe(use.Path.Instruments))} — it is possible that the sweep does not describe the path in its present condition. Sweep the path again and record the new calibration");
            foreach (var serial in use.Path.Instruments)
            {
                var item = register.ItemBySerial(serial);
                if (item is null) { plan.Warnings.Add($"{p} names '{serial}', but that serial is not among the register's instruments"); continue; }
                var name = item.Describe();
                if (!item.Usable)
                    plan.Problems.Add($"{p}: {name} is {(item.Active ? item.Condition : "retired")} in the equipment register — do not use it (17025 6.4)");
                if (item.RequiresCalibration)
                {
                    if (item.CalibrationDue is not { } due) plan.Problems.Add($"{p}: {name} must have calibration, but its due date is not recorded in the register (17025 6.4.13)");
                    else if (due < today) plan.Problems.Add($"{p}: {name}: its calibration ran out on {due:yyyy-MM-dd} — do not use it until it is calibrated again (17025 6.4)");
                    else if (due <= soon) plan.Warnings.Add($"{p}: {name}: its calibration is due on {due:yyyy-MM-dd}");
                }
                if (item.LastCalibration is { } last && last > cal.MeasuredOn)
                    plan.Warnings.Add($"{p}: {name} was calibrated on {last:yyyy-MM-dd}, after the path was swept ({cal.MeasuredOn:yyyy-MM-dd}) — it is possible that the sweep does not describe it now");
            }
        }
        // a table named directly resolves as before, but nothing says what equipment it is or if that equipment is in calibration
        if (register.Paths.Count > 0)
            foreach (var name in new[] { band.AntennaFactor }.Concat(band.Factors).Where(n => n.Trim().Length > 0 && register.PathNamed(n) is null))
                plan.Warnings.Add($"{b}: '{name}' is a table named directly, not a signal path — the program does not examine its equipment and calibration. Give a signal path of the equipment register as an alternative");
    }

    /// <summary>
    /// The approximate time per point of a stepped scan in addition to its dwell: the lab's MXE took 96 s for 16,167
    /// points at 1 ms of dwell (2026-10-20). The program uses it only to say how long a scan, and a moving prescan, will
    /// take.
    /// </summary>
    public const double PointOverheadS = 0.005;

    /// <summary>The approximate time of a swept scan in addition to its sweep: the retrace and the fetch of the trace.</summary>
    public const double SweepOverheadS = 1;

    /// <summary>
    /// CISPR 16-2-3 Table 1: the minimum scan time with the peak detector, by CISPR band — 100 ms per kHz in band A
    /// (9–150 kHz: 14.1 s), 100 ms per MHz in band B (150 kHz–30 MHz: 2.985 s), 1 ms per MHz in bands C/D (30 MHz–1 GHz:
    /// 0.97 s). Table 1 stops at 1 GHz. Above 1 GHz the program uses the C/D rate, and the receiver's own calibrated time
    /// is the other minimum. For a band across more than one CISPR band, the result is the sum of the parts.
    /// </summary>
    public static double CisprMinimumScanTimeS(double startHz, double stopHz)
    {
        if (!(stopHz > startHz) || !(startHz > 0)) return 0;
        double Part(double lo, double hi, double secondsPerHz)
        {
            var from = Math.Max(startHz, lo);
            var to = Math.Min(stopHz, hi);
            return to > from ? (to - from) * secondsPerHz : 0;
        }
        return Part(0, 150e3, 0.1 / 1e3) + Part(150e3, 30e6, 0.1 / 1e6) + Part(30e6, double.PositiveInfinity, 0.001 / 1e6);
    }

    /// <summary>
    /// CISPR 16-2-3:2006 Table 4: the antenna heights recommended for a prescan to intercept the signal in the range
    /// 30 MHz to 1 000 MHz, by measurement distance (3 m or 10 m), polarisation and frequency range. The prescan
    /// at fixed heights (the standard's p.127: "the antenna height may be preset to fixed heights given in Table 4")
    /// should include these heights. Empty for a different distance, or for a range outside 30 MHz–1 GHz. A band across
    /// more than one range of the table takes each range that it touches.
    /// </summary>
    public static IReadOnlyList<double> Table4HeightsM(double distanceM, double startHz, double stopHz, string polarization)
    {
        var vertical = polarization.Trim().Equals("V", StringComparison.OrdinalIgnoreCase);
        (double LoMhz, double HiMhz, double[] HeightsM)[] rows = (Math.Abs(distanceM - 3) < 1e-6, Math.Abs(distanceM - 10) < 1e-6, vertical) switch
        {
            (true, _, false) => new[] { (30.0, 100.0, new[] { 2.5 }), (100.0, 250.0, new[] { 1.0, 2 }), (250.0, 1000.0, new[] { 1.0, 1.5 }) },
            (true, _, true) => new[] { (30.0, 100.0, new[] { 1.0 }), (100.0, 250.0, new[] { 1.0, 2 }), (250.0, 1000.0, new[] { 1.0, 1.5, 2 }) },
            (_, true, false) => new[] { (30.0, 100.0, new[] { 4.0 }), (100.0, 200.0, new[] { 2.5, 4 }), (200.0, 400.0, new[] { 1.5, 2.5, 4 }), (400.0, 1000.0, new[] { 1.0, 1.5, 2.5 }) },
            (_, true, true) => new[] { (30.0, 200.0, new[] { 1.0 }), (200.0, 300.0, new[] { 1.0, 3.5 }), (300.0, 600.0, new[] { 1.0, 2, 3.5 }), (600.0, 1000.0, new[] { 1.0, 1.5, 2, 3.5 }) },
            _ => Array.Empty<(double, double, double[])>()
        };
        return rows.Where(r => startHz < r.HiMhz * 1e6 && stopHz > r.LoMhz * 1e6).SelectMany(r => r.HeightsM).Distinct().OrderBy(h => h).ToList();
    }

    /// <summary>The heights of Table 4 for a full template: its distance, the part of each band in 30 MHz–1 GHz, each polarisation.</summary>
    public static IReadOnlyList<double> Table4HeightsM(EmissionsTemplate t)
    {
        if (DistanceIn(t.MeasurementDistance) is not { } d) return Array.Empty<double>();
        return t.Bands.SelectMany(b => t.Polarizations.SelectMany(p => Table4HeightsM(d, b.StartHz, b.StopHz, p))).Distinct().OrderBy(h => h).ToList();
    }

    /// <summary>
    /// The positions at which the run does a moving prescan: each height inside the mast range, each angle inside a
    /// turntable range that the template must then have, and no position two times. The program finds here a position
    /// that the controller will refuse, and not when the antenna is half-way up the mast. Then come the things that the
    /// measurement standards ask of the coverage of a prescan. (The program says them and never refuses them: the
    /// operator maximises the finals over the full range.) These are: the heights of CISPR 16-2-3 Table 4 at fixed
    /// positions; a full turn of the turntable and the full 1–4 m of the mast during a movement (ANSI C63.4 8.3.1.1
    /// cautions when either is not fully explored; 8.3.2.1 and CISPR 32 C.3.4 take the final over 360° and 1–4 m); and
    /// the time that a max hold monitors (CISPR 16-2-3 6.5.2; C63.4 4.2.3 d). The program says the scan time if it is
    /// long.
    /// </summary>
    private static void PrescanPositionChecks(EmissionsPlan plan, EmissionsTemplate t)
    {
        if (!t.MovesPositioner) return;
        static string List(IEnumerable<double> v) => string.Join(", ", v.Select(x => x.ToString("G4", CultureInfo.InvariantCulture)));
        var limits = t.Positioner ?? new EmissionsPositionerLimits();
        foreach (var h in t.PrescanHeightsM)
            if (!double.IsFinite(h) || h < limits.MastMinM || h > limits.MastMaxM)
                plan.Problems.Add($"prescan height {h:G4} m is outside the mast range {limits.MastMinM:G4}–{limits.MastMaxM:G4} m" +
                                  (t.Positioner is null ? " (1–4 m without positioner limits in the template)" : " (the template's mast limits)"));
        if (t.PrescanHeightsM.Count != t.PrescanHeightsM.Distinct().Count()) plan.Problems.Add("a prescan height is listed twice");
        if (t.PrescanAnglesDeg.Count > 0)
        {
            if (limits.TurntableMinDeg is not { } lo || limits.TurntableMaxDeg is not { } hi)
                plan.Problems.Add("the template lists prescan turntable angles but no turntable range (the editor's positioner limits: turntable from / to) — Caffeinated EMC does not turn the turntable without a range");
            else
                foreach (var a in t.PrescanAnglesDeg)
                    if (!double.IsFinite(a) || a < lo || a > hi) plan.Problems.Add($"prescan angle {a:G6}° is outside the turntable range {lo:G6}–{hi:G6}°");
            if (t.PrescanAnglesDeg.Count != t.PrescanAnglesDeg.Distinct().Count()) plan.Problems.Add("a prescan angle is listed twice");
        }
        // what the prescan explores: the heights of the standards at fixed positions, the full turn and the full mast during a movement
        var heights = t.PrescanHeightsM.Distinct().OrderBy(h => h).ToList();
        var angles = t.PrescanAnglesDeg.Distinct().OrderBy(a => a).ToList();
        if (!t.PrescanIsContinuous && heights.Count > 0)
        {
            var table4 = Table4HeightsM(t);
            var missing = table4.Where(h => !heights.Any(x => Math.Abs(x - h) <= 0.1)).ToList();
            if (missing.Count > 0)
                plan.Warnings.Add($"CISPR 16-2-3 Table 4 recommends prescan heights of {List(table4)} m at {DistanceIn(t.MeasurementDistance):G3} m to intercept the signal between 30 MHz and 1 GHz " +
                                  $"({string.Join(" and ", t.Polarizations)}). The template lists {List(heights)} m — not {List(missing)} m. The editor's Table 4 button adds them");
        }
        if (t.PrescanIsContinuous && heights.Count > 1 && (heights.Min() > 1 + 1e-9 || heights.Max() < 4 - 1e-9))
            plan.Warnings.Add($"during the continuous movement the mast travels {heights.Min():G4}–{heights.Max():G4} m, not the whole 1–4 m: ANSI C63.4 8.3.1.1 gives a caution when the heights are not fully explored " +
                              "(8.3.2.1 and CISPR 32 C.3.4 take the final over 1–4 m) — the operator maximises the finals over the full range");
        if (t.PrescanIsContinuous && angles.Count > 1 && angles.Max() - angles.Min() < 359 - 1e-9)
            plan.Warnings.Add($"during the continuous movement the turntable turns {angles.Min():G6}–{angles.Max():G6}°, not a full turn: ANSI C63.4 8.3.1.1 gives a caution when the azimuth is not fully explored " +
                              "(8.3.2.1 and CISPR 32 C.3.4 take the final through 360°) — the operator maximises the finals through the full turn");
        if (!t.PrescanIsContinuous && angles.Count > 0)
        {
            // the largest gap between the azimuths that the prescan sees, with the wrap-around included
            var gaps = angles.Count == 1 ? new[] { 360.0 } : angles.Zip(angles.Skip(1), (a, b) => b - a).Append(360 - (angles.Max() - angles.Min())).ToArray();
            if (gaps.Max() > 90 + 1e-9)
                plan.Warnings.Add($"the prescan sees the EUT at {angles.Count} azimuth(s) ({List(angles)}°), up to {gaps.Max():G4}° apart: ANSI C63.4 8.3.1.1 c) examines the azimuth every 22.5° or less when the search of the azimuth " +
                                  "is not continuous, and gives a caution when the azimuth is not fully explored — the operator maximises the finals through 360°");
        }

        // continuous motion: the receiver must sweep the band many times while the positioner moves
        if (t.PrescanIsContinuous)
        {
            foreach (var b in t.Bands.Where(b => !b.IsSweeping))
                plan.Problems.Add($"band '{b.Name}' is stepped: a prescan during continuous movement of the positioner must have a swept band (or an analyzer band), so that the receiver sweeps it many times in max hold — " +
                                  $"a stepped scan (about {b.EstimatedScanS:F0} s) sees each frequency one time, at one position. Set the band's scan to swept or analyzer, or set the motion to positions");
            if (t.PrescanPositions().Count < 2)
                plan.Problems.Add("a continuous prescan must have a minimum of two positions for the movement (two heights, or two angles)");
            var motion = t.EstimatedMotionS();
            foreach (var b in t.Bands.Where(b => b.IsSweeping && b.EffectiveSweepTimeS > 0))
            {
                var sweeps = motion / b.EffectiveSweepTimeS;
                if (sweeps < 5)
                    plan.Warnings.Add($"band '{b.Name}': only about {sweeps:F0} sweep(s) of {b.EffectiveSweepTimeS:G3} s fit the {motion:F0} s that the positioner moves — " +
                                      "the max hold sees few positions. Use more travel between the positions, or a shorter sweep");
            }
            // what a max hold during a movement can miss: an emission that occurs less frequently than the duration of the hold, or that is synchronous with the sweep
            if (motion > 0)
                plan.Warnings.Add($"the receiver holds the maximum for about {motion:F0} s of travel per polarisation: it is possible that the receiver does not see an emission that occurs less frequently than that, or that is synchronous with the period of the sweep " +
                                  "(CISPR 16-2-3 6.5.2, 6.5.4; ANSI C63.4 4.2.3 d) — at a final, monitor such an emission for a longer time if you are not sure about it, or change the sweep time");
        }
        // the time that the positions take: a scan of each band at each position (or the motion and a sweep), for each polarisation
        var positions = t.PrescanPositions().Count;
        var perPosition = t.Bands.Where(b => b.StepHz > 0 && b.StopHz > b.StartHz).Sum(b => b.EstimatedScanS);
        var total = EstimatedPrescan(t);
        if (total > TimeSpan.FromMinutes(30))
            plan.Warnings.Add(t.PrescanIsContinuous
                ? $"the prescan {t.DescribePrescanMotion()} takes about {total.TotalMinutes:F0} min of scan time in total ({Math.Max(t.Polarizations.Count, 1)} polarisation(s), " +
                  $"about {t.EstimatedMotionS():F0} s of travel for each) — less travel between the positions decreases the time"
                : $"the prescan at {positions} position(s) per polarisation ({t.DescribePrescanPositions()}) takes about {total.TotalMinutes:F0} min of scan time in total " +
                  $"({Math.Max(t.Polarizations.Count, 1)} polarisation(s), about {perPosition:F0} s per scan) — fewer positions, a larger step or a swept band decrease the time");
    }

    /// <summary>
    /// The approximate total time of the prescan: the scan of each band at each position (or the motion and a sweep) for
    /// each polarisation. The finals are not included: they depend on what the run finds and on the operator.
    /// </summary>
    public static TimeSpan EstimatedPrescan(EmissionsTemplate t)
    {
        var perPosition = t.Bands.Where(b => b.StepHz > 0 && b.StopHz > b.StartHz).Sum(b => b.EstimatedScanS);
        var perPolarisation = t.PrescanIsContinuous ? t.EstimatedMotionS() + perPosition : perPosition * Math.Max(t.PrescanPositions().Count, 1);
        return TimeSpan.FromSeconds(perPolarisation * Math.Max(t.Polarizations.Count, 1));
    }

    /// <summary>
    /// The CISPR 16-1-1 band of a frequency, with its reference (quasi-peak) bandwidth; null above 1 GHz (band E has
    /// no quasi-peak). A boundary frequency is in the band above it if it starts a range (<paramref name="asStart"/>)
    /// and in the band below it if it is the end of a range: 30 MHz–1 GHz is band C/D, 150 kHz–30 MHz is band B.
    /// </summary>
    public static (string Band, double QpRbwHz)? CisprBandAt(double hz, bool asStart = true)
    {
        bool Below(double edge) => asStart ? hz < edge * (1 - 1e-9) : hz <= edge * (1 + 1e-9);
        return hz < 9e3 * (1 - 1e-9) ? null : Below(150e3) ? ("A", 200) : Below(30e6) ? ("B", 9e3) : hz <= 1e9 * (1 + 1e-9) ? ("C/D", 120e3) : null;
    }

    /// <summary>
    /// The receiver settings that the measurement standards give for a band (CISPR 16-1-1, CISPR 16-2-3, FCC 15.35):
    /// problems where a result is not that of the standard, warnings where the lab must look.
    /// </summary>
    private static void StandardsChecks(EmissionsPlan plan, EmissionsTemplate template, EmissionsBand band, string b)
    {
        var qp = band.Finals.Any(f => f.Detector == EmissionsDetector.QuasiPeak);
        if (qp)
        {
            // quasi-peak is defined up to 1 GHz only, at the band's reference bandwidth (CISPR 16-1-1 Table 1)
            if (band.StopHz > 1e9 * (1 + 1e-9))
                plan.Problems.Add($"{b}: a quasi-peak final above 1 GHz — quasi-peak is defined only up to 1 GHz (CISPR 16-1-1). Above 1 GHz the limits are peak and average " +
                                  "(FCC 15.35(b), CISPR 32 Tables A.3/A.5). Stop the band at 1 GHz, or use peak and CISPR average finals");
            var bands = new[] { CisprBandAt(band.StartHz, asStart: true), CisprBandAt(Math.Min(band.StopHz, 1e9), asStart: false) }
                .Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToList();
            if (bands.Count > 1)
                plan.Problems.Add($"{b}: is in CISPR bands {string.Join(" and ", bands.Select(x => x.Band))}, and these bands measure quasi-peak with different bandwidths " +
                                  $"({string.Join(", ", bands.Select(x => $"{x.QpRbwHz / 1e3:G6} kHz"))}, CISPR 16-1-1 Table 1) — divide the band at the boundary");
            else if (bands.Count == 1 && Math.Abs(band.RbwHz - bands[0].QpRbwHz) > 1e-6 * bands[0].QpRbwHz)
                plan.Problems.Add($"{b}: quasi-peak in CISPR band {bands[0].Band} is measured with {bands[0].QpRbwHz / 1e3:G6} kHz (CISPR 16-1-1 Table 1); " +
                                  $"this band uses {band.RbwHz / 1e3:G6} kHz");
        }
        if (band.StartHz >= 1e9 && Math.Abs(band.RbwHz - 1e6) > 1)
            plan.Warnings.Add($"{b}: above 1 GHz the limits are for a 1 MHz bandwidth (FCC 15.35(b); CISPR 16-2-3 7.3.5); this band uses {band.RbwHz / 1e3:G6} kHz");
        // with any finals: a prescan below the limit is a substitute for the measurement only at the reference bandwidth
        // (ANSI C63.4 4.2.3, FCC 15.35(a), CISPR 16-1-1 Table 1) — a narrower bandwidth gives a low reading of a broadband
        // emission, and then the finals have nothing to catch
        if (!qp && band.StopHz <= 1e9 * (1 + 1e-9) && CisprBandAt(band.StartHz, asStart: true) is { } reference && band.RbwHz < reference.QpRbwHz * (1 - 1e-9))
            plan.Warnings.Add($"{b}: {band.RbwHz / 1e3:G6} kHz is narrower than the {reference.QpRbwHz / 1e3:G6} kHz reference bandwidth of CISPR band {reference.Band} " +
                              "(CISPR 16-1-1 Table 1): a reading below the limit at this bandwidth is not a substitute for the measurement (ANSI C63.4 4.2.3, FCC 15.35(a)) — " +
                              "the reading of a broadband emission is low here. Give the band a pass only from finals at the reference bandwidth, or scan the band at the reference bandwidth");

        // the meters' own time constants (100 ms above 30 MHz, 160 ms below) must settle in the dwell
        foreach (var f in band.Finals.Where(f => f.Detector != EmissionsDetector.Peak && f.DwellS < 1))
            plan.Warnings.Add($"{b}: a {f.Detector} final dwell of {f.DwellS:G3} s is too short for the settling time of the meter (time constants of 100–160 ms, CISPR 16-1-1 6.4.3 " +
                              "and Table 1) — use 1 s or more, and a time longer than the EUT's cycle (CISPR 32 C.2.3)");

        // the maximum speed that is permitted for a peak scan (CISPR 16-2-3 Table 1): 100 ms/kHz in band A, 100 ms/MHz in B, 1 ms/MHz in C/D
        if (band.StepHz > 0 && band.StopHz > band.StartHz && band.ScanType == EmissionsScanType.Stepped)
        {
            var need = new[] { CisprBandAt(band.StartHz, asStart: true), CisprBandAt(Math.Min(band.StopHz, 1e9), asStart: false) }.Select(x => x?.Band switch
            {
                "A" => band.StepHz / 1e3 * 0.1,
                "B" => band.StepHz / 1e6 * 0.1,
                "C/D" => band.StepHz / 1e6 * 0.001,
                _ => 0
            }).Max();
            if (band.DwellS < need * (1 - 1e-9))
                plan.Warnings.Add($"{b}: a dwell of {band.DwellS * 1e3:G4} ms per {band.StepHz / 1e3:G6} kHz step scans faster than CISPR 16-2-3 Table 1 allows for a peak scan " +
                                  $"here (a minimum of {need * 1e3:G3} ms per step). It is possible that the scan does not show intermittent emissions");
        }
        // the sweep of the analyzer: its video filter must not smooth what the resolution filter passes (the note of CISPR 32 C.2), and a hold of one sweep or more
        if (band.ScanType == EmissionsScanType.Analyzer)
        {
            if (band.VbwHz < 0 || !double.IsFinite(band.VbwHz)) plan.Problems.Add($"{b}: the video bandwidth must be 0 (the analyzer's own) or a number of Hz");
            else if (band.VbwHz > 0 && band.VbwHz < band.RbwHz * (1 - 1e-9))
                plan.Warnings.Add($"{b}: a video bandwidth of {band.VbwHz / 1e3:G4} kHz is narrower than the {band.RbwHz / 1e3:G4} kHz resolution bandwidth — CISPR 32 C.2 tells you to use a video bandwidth that is not narrower " +
                                  "than the resolution bandwidth in a prescan with a spectrum analyzer (a narrow video bandwidth averages the peak and makes it lower)");
            else if (band.VbwHz > 0 && band.VbwHz < 3 * band.RbwHz * (1 - 1e-9))
                plan.Warnings.Add($"{b}: a video bandwidth of {band.VbwHz / 1e3:G4} kHz is less than three times the {band.RbwHz / 1e3:G4} kHz resolution bandwidth — for a peak measurement with a " +
                                  "spectrum analyzer, ANSI C63.4 4.2.4.1 (and CISPR 25 4.4.1) give a minimum of 3 × RBW. The run always sets the finals in the analyzer to that value");
            if (band.SweepCount < 1) plan.Problems.Add($"{b}: an analyzer scan must have a minimum of one sweep");
            else if (band.SweepCount > 10000) plan.Problems.Add($"{b}: {band.SweepCount} sweeps is more than the maximum hold number of the analyzer (10,000)");
        }
        // a swept scan: the same table as a time for the full sweep (6.5.2), and what a sweep cannot see (6.5.4)
        if (band.IsSweeping && band.StopHz > band.StartHz)
        {
            // with Sweep Time Auto, the MXE sweeps an analyzer band in a few hundredths of a second: the plan says it here,
            // before the run, and not only in the log of the run (the engineer's day, 2026-10-27)
            if (band.ScanType == EmissionsScanType.Analyzer && band.SweepTimeS <= 0)
                plan.Warnings.Add($"{b}: the analyzer sets the sweep time (Sweep Time Auto) — on the MXE that is some hundredths of a second across the band, " +
                                  $"less than the {band.MinimumSweepTimeS:G3} s that CISPR 16-2-3 Table 1 gives for a peak scan. Thus it is possible that the receiver does not see an intermittent emission between sweeps. " +
                                  $"Set the band's sweep time ({band.MinimumSweepTimeS:G3} s or more) unless you want the receiver's own time");
            if (band.SweepTimeS > 0 && band.SweepTimeS < band.MinimumSweepTimeS * (1 - 1e-9))
                plan.Warnings.Add($"{b}: a sweep of {band.SweepTimeS:G4} s across the band is faster than CISPR 16-2-3 Table 1 allows for a peak scan " +
                                  $"(a minimum of {band.MinimumSweepTimeS:G4} s). The run tells the receiver to use {band.SweepTimeS:G4} s, as the template says");
            if (band.SweepTimeS < 0 || !double.IsFinite(band.SweepTimeS)) plan.Problems.Add($"{b}: the sweep time must be 0 (automatic) or a number of seconds");
            else if (band.SweepTimeS > 4000) plan.Problems.Add($"{b}: a sweep of {band.SweepTimeS:G4} s is longer than the MXE's 4000 s");
            // one sweep per position: the caveat; during a movement the sweeps repeat, and the plan gives the hold's own caveat as an alternative
            var caveat = "a swept prescan sees an emission only while the sweep passes its frequency (CISPR 16-2-3 6.5.4): it is possible that the prescan does not show an intermittent emission — " +
                         "a stepped scan dwells at each frequency, and a swept one can be repeated";
            // an analyzer that holds more than one sweep at a position is the other method of the standard (6.5.2: multiple sweeps with max hold), and gets no such caveat
            var single = band.ScanType == EmissionsScanType.Swept || band.SweepCount <= 1;
            if (!template.PrescanIsContinuous && single && !plan.Warnings.Contains(caveat)) plan.Warnings.Add(caveat);
        }
        if (band.UncertaintyDb is null)
            plan.Warnings.Add($"{b}: the lab's measurement uncertainty is not stated — the uncertainty goes into the report with the results, but the run never uses it to make a decision about them " +
                              "(ANSI C63.4 10.2.8.2; CISPR 32 clause 11; CISPR 16-4-2)");
    }

    /// <summary>
    /// ANSI C63.5 Table 2: the largest frequency step of a swept antenna calibration, set so that the interpolation between
    /// its points stays small. A table with larger steps than this is not incorrect, but the interpolation across its
    /// points must have its own term in the uncertainty budget (CISPR 16-4-2 Annex A "antenna factor frequency
    /// interpolation"; ANSI C63.23 5.4.3: the term increases with the interval and with the rate at which the factor
    /// changes). No standard gives a step for a cable or a preamplifier table. The antenna step is the only reference
    /// that there is, thus the program also compares those tables with it, and the warning says so.
    /// </summary>
    private static void FactorSpacing(EmissionsPlan plan, string b, EmissionsBand band, EmissionsFactor factor)
    {
        static double MaxStep(double hz) => hz < 200e6 ? 1e6 : hz < 1e9 ? 5e6 : hz < 10e9 ? 50e6 : hz < 18e9 ? 100e6 : 250e6;
        var pts = factor.Points.Select(p => p.FrequencyHz).Distinct().OrderBy(f => f).ToList();
        for (var i = 1; i < pts.Count; i++)
        {
            var (lo, hi) = (pts[i - 1], pts[i]);
            if (hi < band.StartHz || lo > band.StopHz) continue;
            if (hi - lo <= MaxStep(lo) * 1.001) continue;
            var apart = $"has points {Mhz(hi - lo)} MHz apart near {Mhz(lo)} MHz";
            var warning = factor.Kind == EmissionsFactorKind.AntennaFactor
                ? $"{b}: antenna factor '{factor.Name}' {apart}, a larger interval than the step of ANSI C63.5 Table 2 ({Mhz(MaxStep(lo))} MHz) — " +
                  "the interpolation between them must have its own term in the uncertainty budget (CISPR 16-4-2; ANSI C63.23 5.4.3)"
                : $"{b}: {KindName(factor.Kind)} '{factor.Name}' {apart}, a larger interval than the step that ANSI C63.5 Table 2 gives for an antenna calibration " +
                  $"({Mhz(MaxStep(lo))} MHz) — no standard gives a step for a {KindName(factor.Kind)} table, and the interpolation between " +
                  "its points must have its own term in the uncertainty budget (CISPR 16-4-2; ANSI C63.23 5.4.3)";
            if (!plan.Warnings.Contains(warning)) plan.Warnings.Add(warning);   // the two polarisations share a cable or preamp: say it one time
            return;
        }
    }

    /// <summary>What an automatic maximisation will sweep, for a warning and the record: "turntable 0–360°, then mast 1–4 m".</summary>
    public static string DescribeAutoMaximise(EmissionsTemplate t)
    {
        var (lo, hi) = t.AutoMastRange;
        var mast = $"mast {lo.ToString("0.##", CultureInfo.InvariantCulture)}–{hi.ToString("0.##", CultureInfo.InvariantCulture)} m";
        return t.AutoTurntableRange is { } tt
            ? $"turntable {tt.FromDeg.ToString("0.#", CultureInfo.InvariantCulture)}–{tt.ToDeg.ToString("0.#", CultureInfo.InvariantCulture)}°, then {mast}"
            : $"{mast} (the template has no turntable range: the turntable is left where the final starts)";
    }

    private static string KindName(EmissionsFactorKind kind) => kind switch
    {
        EmissionsFactorKind.AntennaFactor => "antenna factor",
        EmissionsFactorKind.CableLoss => "cable loss",
        EmissionsFactorKind.PreampGain => "preamplifier gain",
        EmissionsFactorKind.FilterLoss => "filter loss",
        _ => kind.ToString()
    };

    private static readonly System.Text.RegularExpressions.Regex DistanceInText = new(@"(?<![\d.])(\d+(?:\.\d+)?)\s*m(?![a-z])", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>The distance that a text names ("3 m", "10m", "FCC 15 … 3m (Class B)"), metres; null if it names none or more than one different distance.</summary>
    public static double? DistanceIn(string text)
    {
        var found = DistanceInText.Matches(text ?? "").Select(m => double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).Distinct().ToList();
        return found.Count == 1 ? found[0] : null;
    }

    /// <summary>
    /// A limit line written for one distance and compared with a measurement at a different distance passes or fails by
    /// the incorrect quantity (10 m against a 3 m line: 10.5 dB too lenient). Caffeinated EMC converts nothing (FCC 15.31(f)
    /// and CISPR 32 C.2.2.4 permit 20 dB/decade only when the report gives the derivation), thus the program refuses a
    /// mismatch.
    /// </summary>
    private static void DistanceCheck(EmissionsPlan plan, EmissionsTemplate template, string b, LimitLine limit)
    {
        var measured = DistanceIn(template.MeasurementDistance);
        var written = DistanceIn(limit.Name);
        if (measured is { } m && written is { } w && Math.Abs(m - w) > 1e-6)
            plan.Problems.Add($"{b}: limit '{limit.Name}' is for {w:G3} m but the template measures at {m:G3} m — " +
                              $"Caffeinated EMC does not convert this difference of {20 * Math.Log10(Math.Max(m, w) / Math.Min(m, w)):F1} dB (FCC 15.31(f), CISPR 32 C.2.2.4: only when the report gives the derivation). Use the {m:G3} m limit");
    }

    private static void Covers(EmissionsPlan plan, string band, string what, EmissionsBand b, Func<double, double> at, IEnumerable<double> pointsHz)
    {
        foreach (var hz in new[] { b.StartHz, b.StopHz })
        {
            try { at(hz); }
            catch (TableRangeException ex)
            {
                // the table's own span says it clearly; the exception repeats the name of the table, thus it is the fallback
                var span = pointsHz.ToList();
                plan.Problems.Add(span.Count > 0
                    ? $"{band}: {what} covers {Mhz(span.Min())}–{Mhz(span.Max())} MHz, not {Mhz(hz)} MHz (no extrapolation)"
                    : $"{band}: {what} does not cover {Mhz(hz)} MHz ({ex.Message})");
                return;
            }
        }
    }

    private static string Mhz(double hz) => (hz / 1e6).ToString("G9", CultureInfo.InvariantCulture);
}

/// <summary>One point of a corrected scan.</summary>
public sealed record EmissionsPoint(double Hz, double ReadingDbuv, double CorrectedDb, double? LimitDb)
{
    /// <summary>Limit minus level: positive = below the limit. Null without a limit.</summary>
    public double? MarginDb => LimitDb is { } l ? l - CorrectedDb : null;
}

/// <summary>The selection of the frequencies that a prescan sends to final measurement.</summary>
public static class EmissionsPeaks
{
    /// <summary>
    /// The trace's own noise floor at each point: the 20th percentile of the corrected level in a window of approximately
    /// 2.5 % of the trace on each side (a minimum of 20 points). Thus it follows the slope of the floor (an antenna factor
    /// that increases with frequency), and an emission, a few points wide, never lifts it.
    /// </summary>
    public static double[] NoiseFloor(IReadOnlyList<EmissionsPoint> trace)
    {
        var n = trace.Count;
        var floor = new double[n];
        if (n == 0) return floor;
        var half = Math.Max(20, n / 40);
        var stride = Math.Max(1, half / 4);
        var anchors = new List<(int I, double Db)>();
        for (var i = 0; ; i = Math.Min(n - 1, i + stride))
        {
            var lo = Math.Max(0, i - half);
            var hi = Math.Min(n - 1, i + half);
            var window = new List<double>(hi - lo + 1);
            for (var k = lo; k <= hi; k++) if (double.IsFinite(trace[k].CorrectedDb)) window.Add(trace[k].CorrectedDb);
            window.Sort();
            anchors.Add((i, window.Count > 0 ? window[(int)(0.2 * (window.Count - 1))] : double.NaN));
            if (i == n - 1) break;
        }
        for (var a = 0; a < anchors.Count; a++)
        {
            var (i0, d0) = anchors[a];
            var (i1, d1) = a + 1 < anchors.Count ? anchors[a + 1] : anchors[a];
            for (var i = i0; i <= i1 && i < n; i++) floor[i] = i1 == i0 ? d0 : d0 + (d1 - d0) * (i - i0) / (i1 - i0);
        }
        return floor;
    }

    /// <summary>
    /// The peaks across the band (the lab's practice, 2026-10-24). Each local maximum that is a minimum of
    /// <paramref name="aboveNoiseDb"/> above the trace's own noise floor (and <paramref name="excursionDb"/> above its
    /// valleys) is a candidate; a maximum above the limit is always a candidate. The candidates that are not more than
    /// <paramref name="nearLimitDb"/> from the limit (or above it) get the first places, nearest first. The other places
    /// are spread across the band. The program divides the band into as many segments as places (equal frequency ratios
    /// if it spans a decade or more). In each segment it takes the candidate nearest its limit (without a limit, the
    /// highest above the floor). Places that still remain go to the next nearest candidates. No two peaks are nearer than
    /// <paramref name="spacingHz"/>; a maximum of <paramref name="max"/>; in frequency sequence.
    /// </summary>
    public static IReadOnlyList<EmissionsPoint> FindAcrossBand(IReadOnlyList<EmissionsPoint> trace, int max, double spacingHz, double excursionDb,
                                                               double aboveNoiseDb, double nearLimitDb)
    {
        if (trace.Count == 0 || max < 1) return Array.Empty<EmissionsPoint>();
        var floor = NoiseFloor(trace);
        var candidates = new List<(EmissionsPoint P, double Above)>();
        for (var i = 0; i < trace.Count; i++)
        {
            var here = trace[i].CorrectedDb;
            if (i > 0 && trace[i - 1].CorrectedDb >= here) continue;
            if (i < trace.Count - 1 && trace[i + 1].CorrectedDb > here) continue;
            var overLimit = trace[i].MarginDb is < 0;
            var above = here - floor[i];
            if (!overLimit && !(above >= aboveNoiseDb)) continue; // NaN (no floor) is not a candidate
            if (!overLimit && excursionDb > 0 && Excursion(trace, i, spacingHz) < excursionDb) continue;
            candidates.Add((trace[i], above));
        }
        // nearest the limit first; without a limit, highest above the floor
        (bool, double) Rank((EmissionsPoint P, double Above) c) => (c.P.MarginDb is null, c.P.MarginDb ?? -c.Above);
        var chosen = new List<EmissionsPoint>();
        bool Free(EmissionsPoint p) => chosen.All(c => Math.Abs(c.Hz - p.Hz) >= spacingHz);
        foreach (var c in candidates.Where(c => c.P.MarginDb is { } m && m <= nearLimitDb).OrderBy(Rank))
        {
            if (chosen.Count >= max) break;
            if (Free(c.P)) chosen.Add(c.P);
        }
        var places = max - chosen.Count;
        if (places > 0)
        {
            double start = trace[0].Hz, stop = trace[^1].Hz;
            var logarithmic = start > 0 && stop / start >= 10;
            double Edge(int k) => logarithmic ? start * Math.Pow(stop / start, (double)k / places) : start + (stop - start) * k / places;
            for (var k = 0; k < places; k++)
            {
                double lo = Edge(k), hi = Edge(k + 1);
                var best = candidates.Where(c => c.P.Hz >= lo && (c.P.Hz < hi || k == places - 1) && Free(c.P)).OrderBy(Rank).FirstOrDefault();
                if (best.P is not null) chosen.Add(best.P);
            }
            foreach (var c in candidates.OrderBy(Rank))
            {
                if (chosen.Count >= max) break;
                if (Free(c.P)) chosen.Add(c.P);
            }
        }
        return chosen.OrderBy(p => p.Hz).ToList();
    }

    /// <summary>
    /// The local maxima of the corrected trace that are a minimum of <paramref name="excursionDb"/> above the lowest
    /// point on each side inside <paramref name="spacingHz"/> (a trace edge counts as a side that does not go up), and
    /// are not more than <paramref name="thresholdDb"/> from the limit. Nearest to the limit first (without a limit,
    /// highest level first), no two nearer than <paramref name="spacingHz"/> to each other, a maximum of
    /// <paramref name="max"/>. TDK's peak list and the receiver's own search use the same idea: the emissions with the
    /// smallest margin go to final measurement.
    /// </summary>
    public static IReadOnlyList<EmissionsPoint> Find(IReadOnlyList<EmissionsPoint> trace, int max, double spacingHz,
                                                     double excursionDb = 0, double thresholdDb = double.PositiveInfinity)
    {
        var maxima = new List<EmissionsPoint>();
        for (var i = 0; i < trace.Count; i++)
        {
            var here = trace[i].CorrectedDb;
            if (i > 0 && trace[i - 1].CorrectedDb > here) continue;
            if (i < trace.Count - 1 && trace[i + 1].CorrectedDb > here) continue;
            // a flat top counts one time: its first point
            if (i > 0 && trace[i - 1].CorrectedDb == here) continue;
            if (trace[i].MarginDb is { } m && m > thresholdDb) continue;
            // above the limit, an emission is a candidate, flat or not: a broadband hump or a plateau at the limit
            // must still get its final (CISPR 16-2-3 8.4 lets the user make the selection, but its decision trees pass
            // a frequency on the peak reading only when it is below the limit)
            var overLimit = trace[i].MarginDb is < 0;
            if (excursionDb > 0 && !overLimit && Excursion(trace, i, spacingHz) < excursionDb) continue;
            maxima.Add(trace[i]);
        }
        var ordered = maxima.OrderBy(p => p.MarginDb ?? -p.CorrectedDb).ThenBy(p => p.Hz);
        var chosen = new List<EmissionsPoint>();
        foreach (var p in ordered)
        {
            if (chosen.Count >= max) break;
            if (chosen.Any(c => Math.Abs(c.Hz - p.Hz) < spacingHz)) continue;
            chosen.Add(p);
        }
        return chosen.OrderBy(p => p.Hz).ToList();
    }

    /// <summary>The trace point nearest <paramref name="hz"/> (the trace is in frequency sequence: a binary search); null for an empty trace.</summary>
    public static EmissionsPoint? Nearest(IReadOnlyList<EmissionsPoint> trace, double hz)
    {
        if (trace.Count == 0) return null;
        int lo = 0, hi = trace.Count - 1;
        while (hi - lo > 1) { var mid = (lo + hi) / 2; if (trace[mid].Hz < hz) lo = mid; else hi = mid; }
        return Math.Abs(trace[lo].Hz - hz) <= Math.Abs(trace[hi].Hz - hz) ? trace[lo] : trace[hi];
    }

    /// <summary>How far point <paramref name="i"/> is above the higher of the two valleys adjacent to it (each valley is the lowest point in the window on that side).</summary>
    private static double Excursion(IReadOnlyList<EmissionsPoint> trace, int i, double windowHz)
    {
        var peak = trace[i].CorrectedDb;
        double? left = null, right = null;
        for (var j = i - 1; j >= 0 && trace[i].Hz - trace[j].Hz <= windowHz; j--) left = Math.Min(left ?? double.MaxValue, trace[j].CorrectedDb);
        for (var j = i + 1; j < trace.Count && trace[j].Hz - trace[i].Hz <= windowHz; j++) right = Math.Min(right ?? double.MaxValue, trace[j].CorrectedDb);
        // at the edge of the trace only one side is visible: that side decides
        var valley = (left, right) switch
        {
            ({ } l, { } r) => Math.Max(l, r),
            ({ } l, null) => l,
            (null, { } r) => r,
            _ => peak
        };
        return peak - valley;
    }
}
