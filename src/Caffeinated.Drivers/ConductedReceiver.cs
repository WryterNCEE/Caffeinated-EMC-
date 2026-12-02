using System.Globalization;
using Caffeinated.Core;

namespace Caffeinated.Drivers;

/// <summary>One range of a conducted prescan, as it is written to the scan table of the receiver.</summary>
public sealed record ConductedRangeSettings(string Name, double StartHz, double StopHz, double RbwHz, double DwellS, double AttenuationDb, bool InternalPreamp, int RfInput)
{
    public static ConductedRangeSettings Of(ConductedRange r) => new(r.Name, r.StartHz, r.StopHz, r.RbwHz, r.DwellS, r.AttenuationDb, r.InternalPreamp, r.RfInput);

    /// <summary>The input as the MXE names it: "RFIN" (RF Input 1) or "RFIN2".</summary>
    public string PortText => RfInput == 2 ? "RFIN2" : "RFIN";
    public string InputText => RfInput == 2 ? "RF Input 2" : "RF Input 1";

    /// <summary>The approximate number of points that the receiver writes for the range: its own grid is a quarter of the RBW or finer (the lab's receiver, 2026-10-30: 13,268 for 150 kHz–30 MHz at 9 kHz).</summary>
    public int EstimatedPoints => RbwHz > 0 && StopHz > StartHz ? (int)Math.Ceiling((StopHz - StartHz) / (RbwHz / 4) - 1e-9) + 1 : 0;
}

/// <summary>How a conducted prescan is scanned: every enabled range in one scan, the scan type, the coupling.</summary>
public sealed record ConductedScanSettings(IReadOnlyList<ConductedRangeSettings> Ranges, ConductedScanType ScanType, EmissionsInputCoupling Coupling)
{
    public static ConductedScanSettings Of(ConductedTemplate t) =>
        new(t.EnabledRanges.OrderBy(r => r.StartHz).Select(ConductedRangeSettings.Of).ToList(), t.ScanType, t.InputCoupling);

    public double StartHz => Ranges.Count == 0 ? 0 : Ranges.Min(r => r.StartHz);
    public double StopHz => Ranges.Count == 0 ? 0 : Ranges.Max(r => r.StopHz);
    public string CouplingText => Coupling == EmissionsInputCoupling.Dc ? "DC" : "AC";
    public bool TimeDomain => ScanType == ConductedScanType.TimeDomain;
    public int EstimatedPoints => Ranges.Sum(r => r.EstimatedPoints);

    /// <summary>
    /// The time that the scan should take. A stepped scan dwells at every point. A time domain scan takes the full range in
    /// FFT blocks: approximately a hundred points per dwell on the lab's receiver (13.7 s for 13,268 points at 100 ms,
    /// 2026-10-30: 13,268 × 0.1 / 100 ≈ 13 s). The receiver adds its own settling to that.
    /// </summary>
    public TimeSpan Expected => TimeSpan.FromSeconds(TimeDomain ? Ranges.Sum(r => r.EstimatedPoints * r.DwellS / 100) + 1 : Ranges.Sum(r => r.EstimatedPoints * (r.DwellS + EmissionsPlan.PointOverheadS)));

    public string ExpectedText => TimeDomain ? $"a time domain scan, approximately {Expected.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture)} s"
                                             : $"a stepped scan, approximately {Expected.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture)} s of dwell";
}

/// <summary>One scan-table range as the receiver reads it back after it was written.</summary>
public sealed record ConductedRangeReadback(string Name, bool On, double StartHz, double StopHz, double RbwHz, double DwellS, double AttenuationDb, bool InternalPreamp,
                                            string InputPort, string ScanType, int Points);

/// <summary>What the receiver says it was set to for a conducted prescan. The record keeps this, not what was asked.</summary>
/// <param name="ScanType">The scan type as read back for range 1: "TDOM" (time domain) or "DISC" (stepped).</param>
/// <param name="TimeDomain">The receiver has the time domain scan option (TDS in *OPT?) and the ranges read back TDOM.</param>
/// <param name="TimeDomainNote">Why the scan is not time domain although it was asked for ("" if it is, or if it was not asked for): the warning of the record.</param>
/// <param name="Corrections">The receiver's own amplitude corrections: "off", or what was on before the run set them to off for the scan.</param>
/// <param name="Detectors">The detectors on traces 1 and 2 as read back ("POS", "AVER").</param>
public sealed record ConductedReadback(string Mode, string ScanType, bool TimeDomain, string TimeDomainNote, string Options, string Coupling, string Unit, string Corrections,
                                       IReadOnlyList<string> Detectors, double ExternalGainDb, string Sequence, IReadOnlyList<ConductedRangeReadback> Ranges)
{
    public bool CorrectionsWereOn => !Corrections.Equals("off", StringComparison.OrdinalIgnoreCase);

    /// <summary>The settings as the record keeps them, one entry per fact.</summary>
    public Dictionary<string, string> Describe()
    {
        var ci = CultureInfo.InvariantCulture;
        var d = new Dictionary<string, string>
        {
            ["mode"] = Mode,
            ["scan_type"] = TimeDomain ? "time domain" : "stepped",
            ["scan_type_read"] = ScanType,
            ["receiver_options"] = Options,
            ["input_coupling"] = Coupling,
            ["unit"] = Unit,
            ["receiver_corrections"] = Corrections,
            ["external_gain_db"] = double.IsFinite(ExternalGainDb) ? ExternalGainDb.ToString("R", ci) : "",
            ["sequence"] = Sequence,
            ["trace_detectors"] = string.Join(", ", Detectors),
        };
        var n = 0;
        foreach (var r in Ranges)
        {
            n++;
            d[$"range{n}"] = $"{r.Name}: {r.StartHz.ToString("R", ci)}–{r.StopHz.ToString("R", ci)} Hz, RBW {r.RbwHz.ToString("R", ci)} Hz, dwell {r.DwellS.ToString("R", ci)} s, " +
                             $"att {r.AttenuationDb.ToString("R", ci)} dB, preamp {(r.InternalPreamp ? "on" : "off")}, {r.InputPort}, {r.ScanType}, {r.Points.ToString(ci)} points";
        }
        return d;
    }
}

/// <summary>The two traces of one conducted prescan, (Hz, dBµV at the receiver input): that of the peak detector and that of the average detector, on the same grid.</summary>
public sealed record ConductedTraces(IReadOnlyList<(double Hz, double Dbuv)> Peak, IReadOnlyList<(double Hz, double Dbuv)> Average);

/// <summary>One final at a marker: the readings of the receiver for each detector (dBµV at the receiver input) at <paramref name="Hz"/>, the frequency that was asked. <paramref name="AnsweredHz"/> is the frequency in the answer of the receiver (its reply rounds to five figures).</summary>
public sealed record ConductedMarkerReading(double Hz, double AnsweredHz, IReadOnlyDictionary<EmissionsDetector, double> Readings)
{
    public double Of(EmissionsDetector d) => Readings.TryGetValue(d, out var v) ? v : double.NaN;
}

/// <summary>An EMI receiver with which Caffeinated EMC can take a conducted (LISN) prescan and its finals. The readings are dBµV at the receiver input.</summary>
public interface IConductedReceiver
{
    string Identify();

    /// <summary>Refuses (throws) if the receiver is busy: an alignment is running.</summary>
    void EnsureIdle();

    /// <summary>The token that every wait on the receiver watches: when it is cancelled, the receiver is told to stop and the wait throws.</summary>
    CancellationToken Cancellation { get => default; set { } }

    /// <summary>The alignment state of the receiver; null for a receiver that keeps no alignment state.</summary>
    EmiAlignment? Alignment() => null;

    /// <summary>Runs the full alignment of the receiver now and waits for it. Returns "" if it passed. If not, returns the reason that the receiver gives.</summary>
    string Align() => throw new NotSupportedException("this receiver has no alignment to run");

    /// <summary>Sets the auto alignment of the receiver to off (or to on again) for the run. <see cref="Release"/> restores what the run changed.</summary>
    void SetAutoAlign(bool on) => throw new NotSupportedException("this receiver has no auto alignment");

    /// <summary>The options of the receiver as it lists them (*OPT?), or "" if it has none to list.</summary>
    string Options() => "";

    /// <summary>Sets up the receiver for the prescan: every range, the scan type, the two traces, the coupling, and its own corrections set to off. Returns what the receiver reads back. Throws if the receiver refuses a setting or if a read-back is different.</summary>
    ConductedReadback PrepareScan(ConductedScanSettings settings);

    /// <summary>Runs one single scan of the prepared ranges and returns both traces.</summary>
    ConductedTraces RunScan(ConductedScanSettings settings);

    /// <summary>
    /// One final at <paramref name="hz"/>: the Measure at Marker of the receiver on the prescan. The receiver measures each
    /// detector there for its dwell, all together, and does not scan again. The Hz of the reading is the frequency at
    /// which the receiver measured.
    /// </summary>
    ConductedMarkerReading MeasureAtMarker(double hz, IReadOnlyList<(EmissionsDetector Detector, double DwellS)> detectors);

    /// <summary>What the receiver latched about its measurements after the last time this was asked (a call clears it).</summary>
    EmiIntegrity Integrity() => EmiIntegrity.Clean;

    /// <summary>The receiver's own advisories after the last time this was asked (an alignment that is due). They are warnings on the record, and the readings stay valid.</summary>
    IReadOnlyList<string> TakeAdvisories() => Array.Empty<string>();

    /// <summary>How this receiver takes the finals, for the record.</summary>
    string DescribeFinals() => "the receiver's Measure at Marker on the prescan";

    /// <summary>Puts the receiver in the condition that an operator expects, and restores everything that the run changed for its own purposes. Never throws. Returns a sentence for the record if something was changed or could not be restored, and "" if not.</summary>
    string Release();
}
