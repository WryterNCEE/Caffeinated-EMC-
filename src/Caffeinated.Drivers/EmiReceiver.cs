using Caffeinated.Core;

namespace Caffeinated.Drivers;

/// <summary>How one band is scanned, as it is told to the receiver.</summary>
/// <param name="ScanType">Stepped (a dwell at every point) or swept (one sweep across the band).</param>
/// <param name="SweepTimeS">
/// The sweep time of a swept or analyzer scan, s. With <paramref name="SweepTimeAuto"/> it is only a reference value (the
/// minimum of CISPR 16-2-3 Table 1 for the band: time estimates, timeouts). Without it, this is the time that is asked of
/// the receiver, and the receiver can make it longer (its own calibrated time). A stepped scan does not use it.
/// </param>
/// <param name="VbwHz">The video bandwidth of an analyzer scan, Hz; 0 = the analyzer's own coupling.</param>
/// <param name="SweepCount">An analyzer scan at a fixed position: the number of sweeps that go into the max hold.</param>
/// <param name="SweepTimeAuto">
/// The band lets the receiver set the sweep time (the SweepTimeS of the template is 0). Sweep Time Auto stays ON, as TDK's
/// states run the analyzer, and the time that the receiver selected is read back and recorded. The lab's list of 2026-10-23,
/// item 1: before this change, the program sent the auto and then wrote a manual time on top of it (2.6 s in place of the
/// analyzer's own 35 ms at 1–3.6 GHz on 2026-10-22). Thus "auto" never reached the analyzer.
/// </param>
/// <param name="PreampFullBand">With the internal preamp on: the full-band preamp of the receiver (the default; the lab's list of 2026-10-23, item 4). If not, its low-band preamp, which stops at 3.6 GHz on the MXE.</param>
/// <param name="ReferenceLevelDbuv">The reference level of an analyzer scan, dBµV (TDK's 100 by default): a display scale that the MXE clips to what its attenuation permits.</param>
/// <param name="FinalDetectors">The detectors that the finals of the band ask for (peak, quasi-peak, CISPR average). The finals of an analyzer band sweep one time for each detector on trace 1. The three meters of an EMI band read peak and two of them (quasi-peak and CISPR average if the finals ask for nothing else).</param>
/// <param name="FinalSpanHz">The finals of an analyzer band: the span to which the analyzer zooms around each emission (that of the band, or twice the RBW, which is TDK's zoom). 0 = twice the RBW.</param>
/// <param name="CentrePreselector">At more than 3.6 GHz: Presel Center one time for each final before it is measured (the default); off does not change the preselector.</param>
/// <param name="RecentreFinals">Each final is measured on the maximum of the emission near the prescan point (the meters at quarter steps; the peak search of the analyzer in the zoomed span); off measures the prescan point itself.</param>
/// <param name="RfInput">The RF input of the receiver on which the band is measured: 1 or 2.</param>
/// <param name="Coupling">The RF input coupling of the receiver for the band: AC or DC.</param>
public sealed record EmiScanSettings(double StartHz, double StopHz, double RbwHz, double StepHz, double DwellS, double AttenuationDb, EmissionsDetector Detector,
                                     EmissionsScanType ScanType = EmissionsScanType.Stepped, double SweepTimeS = 0, double VbwHz = 0, int SweepCount = 1,
                                     bool InternalPreamp = false, bool SweepTimeAuto = false, bool PreampFullBand = true,
                                     double ReferenceLevelDbuv = EmissionsBand.DefaultReferenceLevelDbuv,
                                     IReadOnlyList<EmissionsDetector>? FinalDetectors = null, double FinalSpanHz = 0, bool CentrePreselector = true, bool RecentreFinals = true,
                                     int RfInput = 1, EmissionsInputCoupling Coupling = EmissionsInputCoupling.Ac)
{
    public static EmiScanSettings Of(EmissionsBand band) =>
        new(band.StartHz, band.StopHz, band.RbwHz, band.StepHz, band.DwellS, band.AttenuationDb, band.ScanDetector, band.ScanType, band.EffectiveSweepTimeS,
            band.VbwHz, Math.Max(band.SweepCount, 1), band.InternalPreamp, SweepTimeAuto: band.ScanType != EmissionsScanType.Stepped && !(band.SweepTimeS > 0),
            PreampFullBand: band.InternalPreampBand == EmissionsPreampBand.Full,
            ReferenceLevelDbuv: band.ReferenceLevelDbuv ?? EmissionsBand.DefaultReferenceLevelDbuv,
            FinalDetectors: band.Finals.Select(f => f.Detector).Distinct().ToList(), FinalSpanHz: band.EffectiveFinalSpanHz,
            CentrePreselector: band.CentrePreselector, RecentreFinals: band.RecentreFinals, RfInput: band.RfInput, Coupling: band.InputCoupling);

    /// <summary>"AC" or "DC", as the MXE names the coupling.</summary>
    public string CouplingText => Coupling == EmissionsInputCoupling.Dc ? "DC" : "AC";

    /// <summary>The input as the MXE names it: "RFIN" (RF Input 1) or "RFIN2".</summary>
    public string PortText => RfInput == 2 ? "RFIN2" : "RFIN";

    /// <summary>"RF Input 1" or "RF Input 2", for messages.</summary>
    public string InputText => RfInput == 2 ? "RF Input 2" : "RF Input 1";

    /// <summary>The span to which the finals of an analyzer band zoom: that of the band, or twice the RBW (TDK's zoom).</summary>
    public double EffectiveFinalSpanHz => FinalSpanHz > 0 ? FinalSpanHz : 2 * RbwHz;

    /// <summary>"FULL" or "LOW": the preamp band as the receiver names it.</summary>
    public string PreampBandText => PreampFullBand ? "FULL" : "LOW";

    public int Points => (int)Math.Floor((StopHz - StartHz) / StepHz + 1e-9) + 1;

    /// <summary>The Smooth scan of the EMI application.</summary>
    public bool Swept => ScanType == EmissionsScanType.Swept;

    /// <summary>The sweep of the Spectrum Analyzer application.</summary>
    public bool Analyzer => ScanType == EmissionsScanType.Analyzer;

    /// <summary>Sweeps cover the band (swept or analyzer): the band can be held in max hold during movement.</summary>
    public bool Sweeping => Swept || Analyzer;

    /// <summary>One sweep across the band, s (0 for a stepped scan).</summary>
    public double SweepS => Sweeping ? SweepTimeS : 0;

    /// <summary>The time that the scan should take: the dwell of every step, the sweep, or the sweeps of the analyzer. The receiver adds settling (or its own calibrated sweep time) to that.</summary>
    public TimeSpan Expected => TimeSpan.FromSeconds(Analyzer ? SweepTimeS * SweepCount : Swept ? SweepTimeS : Points * DwellS);

    /// <summary>"about 16 s of dwell", "a sweep of about 0.97 s", "5 sweeps of about 0.97 s in max hold", or, when the receiver sets the time, "5 sweep(s) at the analyzer's own sweep time (auto) in max hold" — for a progress line.</summary>
    public string ExpectedText => Analyzer
        ? (SweepTimeAuto ? $"{SweepCount} sweep(s) at the analyzer's own sweep time (auto) in max hold"
                         : $"{SweepCount} sweep(s) of approximately {SweepTimeS.ToString("G3", System.Globalization.CultureInfo.InvariantCulture)} s in max hold")
        : Swept
        ? (SweepTimeAuto ? "a sweep at the receiver's own sweep time (auto)"
                         : $"a sweep of approximately {Expected.TotalSeconds.ToString("G3", System.Globalization.CultureInfo.InvariantCulture)} s")
        : $"approximately {Expected.TotalSeconds.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)} s of dwell";

    /// <summary>"stepped", "swept" or "analyzer".</summary>
    public string TypeText => Analyzer ? "analyzer" : Swept ? "swept" : "stepped";
}

/// <summary>What the receiver says it was set to, after the settings were written. The record keeps this, not what was asked.</summary>
/// <param name="Corrections">The receiver's own amplitude corrections: "off", or what was on before Caffeinated EMC set them to off for the scan.</param>
/// <param name="RangeOn">Scan range 1 reads back ON. The MXE sets a range to OFF by itself, without an error, if the range has more than 40,001 points (N6141-90001 p.460): a scan then writes nothing.</param>
/// <param name="ScanType">The scan type of the receiver as read back: "SMO" (smooth, swept) or "DISC" (discrete, stepped) in the EMI application, "SA" for the sweep of the Spectrum Analyzer application.</param>
/// <param name="ScanTimeS">The time of one scan of range 1 as the receiver has it: the sweep time of a swept or analyzer scan (read back), or the dwell multiplied by the number of steps of a stepped scan.</param>
/// <param name="AutoScanTimeS">A swept or analyzer scan: the receiver's own calibrated sweep time for the span, bandwidth and points. Caffeinated EMC never uses a time shorter than this. 0 for a stepped scan.</param>
/// <param name="VbwHz">The video bandwidth of the analyzer as read back; 0 in the EMI application.</param>
/// <param name="SweepCount">The hold number of the analyzer as read back: the sweeps that a scan at a fixed position holds.</param>
/// <param name="SweepTimeAuto">Sweep Time Auto (`SWEep:TIME:AUTO` of the analyzer, `STIMe:AUTO` of the smooth scan) reads back ON: the receiver selected <see cref="ScanTimeS"/> itself.</param>
/// <param name="DwellAuto">The Dwell Time Auto of a smooth scan (`SCAN1:TIME:AUTO`) reads back ON: the dwell for each point follows the scan time. False in the analyzer and in a stepped scan, which do not have this key.</param>
/// <param name="PreampBand">The band of the internal preamp as read back ("FULL" or "LOW"); "" if it was not read.</param>
/// <param name="InputPort">The RF input of the measurement as read back ("RFIN" or "RFIN2"), or "one input" if the receiver has no input choice; "" if it was not read.</param>
/// <param name="ExternalGainDb">The External Gain as read back (0 for a Caffeinated EMC run); NaN if it was not read.</param>
/// <param name="RfPreselector">The RF preselector (at less than 3.6 GHz) as read back for the meters: "on", "off", or why it could not be set.</param>
public sealed record EmiScanReadback(string Mode, double StartHz, double StopHz, double RbwHz, double StepHz, double DwellS,
                                     double AttenuationDb, bool InternalPreamp, string Detector, string Unit, string Corrections = "off", bool RangeOn = true,
                                     string ScanType = "DISC", double ScanTimeS = 0, double AutoScanTimeS = 0, double VbwHz = 0, int SweepCount = 1,
                                     double ReferenceLevelDbuv = double.NaN, bool SweepTimeAuto = false, bool DwellAuto = false, string PreampBand = "",
                                     string InputPort = "", double ExternalGainDb = double.NaN, string RfPreselector = "", string Coupling = "")
{
    /// <summary>"off", "on (full band)" or "on (low band, to 3.6 GHz)": the preamp for the record.</summary>
    public string PreampText => !InternalPreamp ? "off" : PreampBand.StartsWith("LOW", StringComparison.OrdinalIgnoreCase) ? "on (low band, to 3.6 GHz)" : "on (full band)";

    /// <summary>The receiver scans with a sweep (smooth), not with steps.</summary>
    public bool Swept => ScanType.StartsWith("SMO", StringComparison.OrdinalIgnoreCase);

    /// <summary>The Spectrum Analyzer application sweeps the band.</summary>
    public bool Analyzer => ScanType.Equals("SA", StringComparison.OrdinalIgnoreCase);

    /// <summary>"stepped", "swept" or "analyzer".</summary>
    public string TypeText => Analyzer ? "analyzer" : Swept ? "swept" : "stepped";

    /// <summary>True if the receiver applied corrections of its own and Caffeinated EMC set them to off for the scan.</summary>
    public bool CorrectionsWereOn => !Corrections.Equals("off", StringComparison.OrdinalIgnoreCase);
}

/// <summary>One final measurement at a frequency: the readings of the detectors in dBµV at the receiver input.</summary>
public sealed record EmiMeterReading(double Hz, double PeakDbuv, double QuasiPeakDbuv, double CisprAverageDbuv)
{
    /// <summary>
    /// At more than 3.6 GHz: how the microwave preselector was centred on the frequency before the reading ("preselector
    /// centred at 5000.000 MHz, adjust 0.1 MHz"), or why it could not be centred; "" at less than 3.6 GHz.
    /// </summary>
    public string Preselector { get; init; } = "";

    /// <summary>
    /// The final of an analyzer band: the sweep time from which the readings came, s. This is the dwell of the final, or the
    /// analyzer's own time if that is longer (an EMI detector takes the time that is necessary for it). NaN for the meters,
    /// which dwell as asked.
    /// </summary>
    public double SweepTimeS { get; init; } = double.NaN;

    /// <summary>The final of an analyzer band: the video bandwidth from which the readings came, Hz, read back (ANSI C63.4 10.2.4). NaN for the meters.</summary>
    public double VbwHz { get; init; } = double.NaN;

    /// <summary>The detector was measured (each band measures the detectors that its finals ask for; the others read NaN).</summary>
    public bool Has(EmissionsDetector d) => double.IsFinite(Of(d));

    /// <summary>The reading of the average detector, dBµV; NaN if it was not measured.</summary>
    public double AverageDbuv { get; init; } = double.NaN;
    /// <summary>The RMS (power-averaging) reading, dBµV; NaN if it was not measured.</summary>
    public double RmsDbuv { get; init; } = double.NaN;
    /// <summary>The CISPR RMS-average reading, dBµV; NaN if it was not measured.</summary>
    public double CisprRmsDbuv { get; init; } = double.NaN;

    public double Of(EmissionsDetector d) => d switch
    {
        EmissionsDetector.Peak => PeakDbuv,
        EmissionsDetector.QuasiPeak => QuasiPeakDbuv,
        EmissionsDetector.CisprAverage => CisprAverageDbuv,
        EmissionsDetector.Average => AverageDbuv,
        EmissionsDetector.Rms => RmsDbuv,
        EmissionsDetector.CisprRms => CisprRmsDbuv,
        _ => throw new ArgumentOutOfRangeException(nameof(d))
    };

    /// <summary>A reading from the detectors that were measured (the others are NaN).</summary>
    public static EmiMeterReading From(double hz, IReadOnlyDictionary<EmissionsDetector, double> values)
    {
        double V(EmissionsDetector d) => values.TryGetValue(d, out var v) ? v : double.NaN;
        return new EmiMeterReading(hz, V(EmissionsDetector.Peak), V(EmissionsDetector.QuasiPeak), V(EmissionsDetector.CisprAverage))
        {
            AverageDbuv = V(EmissionsDetector.Average), RmsDbuv = V(EmissionsDetector.Rms), CisprRmsDbuv = V(EmissionsDetector.CisprRms),
        };
    }
}

/// <summary>
/// What a receiver said about its own measurements: an input overload (the reading can be compressed, or can show
/// products that are not those of the EUT) or an uncalibrated measurement. <paramref name="Unreadable"/> is why the
/// status could not be read, or "" if it was read.
/// </summary>
/// <param name="Bits">The Questionable Integrity event register as read (decimal), with the Signal and Uncalibrated sub-registers if their summary bits were set. Thus a trace or record says exactly what the receiver latched.</param>
public sealed record EmiIntegrity(bool InputOverload, bool Uncalibrated, string Unreadable = "", string Bits = "")
{
    public static readonly EmiIntegrity Clean = new(false, false);

    /// <summary>The measurement that it covers is not a measurement on which to make a decision.</summary>
    public bool Questionable => InputOverload || Uncalibrated;

    public string Describe() => string.Join("; ", new[]
    {
        InputOverload ? "the receiver reported an input overload (add attenuation and measure again)" : "",
        Uncalibrated ? "the receiver reported the measurement uncalibrated" : "",
    }.Where(s => s.Length > 0)) + (Questionable && Bits.Length > 0 ? $" [{Bits}]" : "");
}

/// <summary>
/// The alignment state of the receiver at the start of a run (the lab's list of 2026-10-23, item 5: "check for analyzer
/// alignments at start and then offer the option to align then turn off auto alignment").
/// </summary>
/// <param name="AutoAlign">The auto-align setting as the receiver names it: ON, PART (partial), ALER (alert only) or OFF.</param>
/// <param name="Expired">The receiver says that an alignment is overdue (its "Align Now required"); null if it cannot say.</param>
public sealed record EmiAlignment(string AutoAlign, bool? Expired)
{
    /// <summary>The receiver can start an alignment by itself, in the middle of a scan: ON or PARTial. ALERt only shows a message, OFF never aligns.</summary>
    public bool AutoAlignOn => AutoAlign.StartsWith("ON", StringComparison.OrdinalIgnoreCase) || AutoAlign.StartsWith("PART", StringComparison.OrdinalIgnoreCase);

    /// <summary>"auto align ON, an alignment is overdue" — for the log and a question.</summary>
    public string Describe() => $"auto align {AutoAlign}" + (Expired == true ? ", an alignment is overdue (Align Now required)" : Expired == false ? ", alignments current" : "");

    /// <summary>
    /// What a run does about it before it starts (the lab, 2026-10-23: "check if the analyzer needs alignment before
    /// offering to align; otherwise just disable auto align when scanning"). If the receiver says that an alignment is
    /// due, the operator is asked (align first, or not). If it does not say so, but aligns itself (auto align ON or
    /// PARTial), auto align is set to off for the run without a question, and restored at the end of the run. If
    /// neither applies, there is nothing to do.
    /// </summary>
    public AlignmentPlan Plan => Expired == true ? AlignmentPlan.Ask : AutoAlignOn ? AlignmentPlan.SwitchAutoAlignOff : AlignmentPlan.Nothing;
}

/// <summary>What a run does about the receiver's alignment before it starts (<see cref="EmiAlignment.Plan"/>).</summary>
public enum AlignmentPlan { Nothing, SwitchAutoAlignOff, Ask }

/// <summary>An EMI receiver with which Caffeinated EMC can scan. The readings are always dBµV at the receiver input.</summary>
public interface IEmiReceiver
{
    string Identify();

    /// <summary>Refuses (throws) if the receiver is busy with a scan or measurement that a different source started (TDK, the front panel).</summary>
    void EnsureIdle();

    /// <summary>
    /// The token that every wait on the receiver watches: a scan, the sweeps of a hold, the dwell of a final. When it is
    /// cancelled, the receiver is told to stop its operation and the wait throws <see cref="OperationCanceledException"/>.
    /// Thus a stop reaches the instrument in one poll, not after the scan. The runner sets it for the run; a receiver that
    /// never waits ignores it.
    /// </summary>
    CancellationToken Cancellation { get => default; set { } }

    /// <summary>The alignment state of the receiver: if it aligns itself and if an alignment is overdue. Null for a receiver that keeps no alignment state.</summary>
    EmiAlignment? Alignment() => null;

    /// <summary>Runs the full alignment of the receiver now and waits for it (the MXE: a minute or two). Returns "" if it passed. If not, returns the reason that the receiver gives.</summary>
    string Align() => throw new NotSupportedException("this receiver has no alignment to run");

    /// <summary>Sets the auto alignment of the receiver to off (or to on again) for the run. <see cref="Release"/> restores what the run changed.</summary>
    void SetAutoAlign(bool on) => throw new NotSupportedException("this receiver has no auto alignment");

    /// <summary>Sets up the receiver for one band and returns what it reads back. Throws if the receiver refuses any setting or if a read-back is different.</summary>
    EmiScanReadback PrepareScan(EmiScanSettings settings);

    /// <summary>Runs one single scan of the prepared band and returns the trace (Hz, dBµV).</summary>
    IReadOnlyList<(double Hz, double Dbuv)> RunScan(EmiScanSettings settings);

    /// <summary>
    /// Starts continuous sweeps of the prepared band, one after the other, with its trace in max hold: the prescan while
    /// the positioner moves. The trace then holds the highest level seen at each frequency. A receiver that cannot do
    /// this refuses.
    /// </summary>
    void StartMaxHold(EmiScanSettings settings) => throw new NotSupportedException("this receiver has no max-hold scan");

    /// <summary>The max-hold trace as it is while the scan continues (without the points that were not swept yet): for a live chart, and to find where an emission was first seen.</summary>
    IReadOnlyList<(double Hz, double Dbuv)> PeekTrace(EmiScanSettings settings) => throw new NotSupportedException("this receiver has no max-hold scan");

    /// <summary>Makes one more sweep, then stops the scan and returns the max-hold trace, checked as the trace of a scan is.</summary>
    IReadOnlyList<(double Hz, double Dbuv)> StopMaxHold(EmiScanSettings settings) => throw new NotSupportedException("this receiver has no max-hold scan");

    /// <summary>How the max hold that was taken last was held, for the record ("the hold ran through the whole travel, never cleared …"); "" if there is nothing to say.</summary>
    string DescribeMaxHold() => "";

    /// <summary>
    /// One final at <paramref name="hz"/> for <paramref name="dwellS"/>. An EMI band tunes the meters of the receiver there
    /// (peak and the detectors of the finals, three meters). An analyzer band stays in the analyzer, zoomed to the emission,
    /// and measures the detectors that the finals of the band ask for in one sweep of at least the dwell (the others read
    /// NaN). The Hz of the reading is where it was taken: the maximum of the emission near <paramref name="hz"/> if the
    /// band re-centres its finals.
    /// </summary>
    EmiMeterReading Measure(double hz, EmiScanSettings band, double dwellS);

    /// <summary>How this receiver takes the finals of a band, for the record ("the receiver's meters …", "in the analyzer (TDK's way): span …").</summary>
    string DescribeFinals(EmiScanSettings band) => "the receiver's meters, tuned to each emission for the final's dwell";

    /// <summary>
    /// Keeps the receiver live on <paramref name="hz"/>: the meters of an EMI band tuned there and continuous, or the sweep
    /// of an analyzer band zoomed to it and continuous. Thus the receiver's own display follows the emission while the
    /// operator maximises it (turntable, mast, polarisation, cables). Nothing is recorded from it. A receiver that cannot
    /// do this does nothing.
    /// </summary>
    void ShowLive(double hz) { }

    /// <summary>
    /// The level as it reads at this moment, while the receiver runs after <see cref="ShowLive"/> (the meters, or the
    /// maximum of the zoomed sweep). It is for a live readout while the operator maximises. Nothing is started or stopped.
    /// Null if nothing is running that can be read.
    /// </summary>
    EmiMeterReading? PeekMeters(double hz) => null;

    /// <summary>
    /// What the receiver latched about its measurements after the last time this was asked. A call clears it, so a run
    /// asks one time before a measurement and one time after. A receiver that does not keep this status reports nothing.
    /// </summary>
    EmiIntegrity Integrity() => EmiIntegrity.Clean;

    /// <summary>
    /// The receiver's own advisories after the last time this was asked. These are positive error-queue codes (the MXE:
    /// an alignment that is due), which are not errors: a run records them as warnings and the readings stay valid. A
    /// receiver that has none reports nothing.
    /// </summary>
    IReadOnlyList<string> TakeAdvisories() => Array.Empty<string>();

    /// <summary>
    /// Puts the receiver in the condition that an operator expects (the meters run, and everything that the run set to
    /// off for its own purposes, that is, the amplitude corrections of the receiver, is restored). Never throws. Returns
    /// a sentence for the record if it changed something or could not restore something, and "" if not.
    /// </summary>
    string Release();
}
