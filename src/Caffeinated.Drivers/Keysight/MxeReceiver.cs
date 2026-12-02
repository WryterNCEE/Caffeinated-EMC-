using System.Globalization;
using Caffeinated.Core;

namespace Caffeinated.Drivers.Keysight;

/// <summary>A level as the receiver gave it, with the unit that the receiver reported (<c>:UNIT:POWER?</c>) — never an assumed unit.</summary>
public readonly record struct ReceiverLevel(double Value, string Unit)
{
    /// <summary>
    /// The level in dBµV, the unit of every emissions factor and limit. The conversion from dBm is across 50 Ω.
    /// The program refuses any other unit (dBµA, dBpW, V…) and does not guess.
    /// </summary>
    public double ToDbuv() => Unit.ToUpperInvariant() switch
    {
        "DBUV" => Value,
        "DBM" => Rf.DbmToDbuv(Value),
        var u => throw new ScpiException($"the receiver reads in '{u}'. Caffeinated EMC does not convert this unit to dBµV. Set the amplitude unit to dBµV or dBm")
    };

    public override string ToString() => $"{Value.ToString("F2", CultureInfo.InvariantCulture)} {Unit}";
}

/// <summary>Frequency-scan table 1 of the receiver, as the receiver reports its setup (EMI mode only).</summary>
public sealed record ScanSetup(double StartHz, double StopHz, double ResolutionBandwidthHz);

/// <summary>Where the receiver's marker is and what it reads there.</summary>
public sealed record MarkerReading(double FrequencyHz, ReceiverLevel Level);

/// <summary>Everything that a read-only look at the receiver gives, in one record.</summary>
public sealed record ReceiverSnapshot(
    string Idn,
    string Mode,
    string AmplitudeUnit,
    bool? ContinuousSweep,
    ScanSetup? Scan,
    string FinalDetector,
    double? FinalDwellS,
    MarkerReading? Marker,
    string AutoAlign = "")
{
    public bool InEmiMode => Mode.Equals("EMI", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Keysight N9038A MXE EMI receiver (X-Series), READ-ONLY.
///
/// Everything that this class can send is in <see cref="Queries"/>. It has no setter, never starts or aborts a
/// sweep, and never sends *RST or *CLS. Its <see cref="Connect"/> refuses a profile that has init commands. The
/// front panel and TDK Emissions Lab continue to control the receiver; Caffeinated EMC only looks.
///
/// The source of each query (docs/emissions-tdk-import.md): TDK Emissions Lab 11.x sent most of them to the MXE
/// of this lab, and the MXE answered (NI I/O Trace, 2020, [share]\TDK Software\Error Report).
/// The others are the query forms of setters that TDK sent there, or the standard X-Series :UNIT:POWER?. Those
/// have the mark "query form", and one look at them on the rack is necessary. Every query goes through the guard
/// layer: a reply counts only if SYST:ERR? stays clean after it.
/// </summary>
public sealed class MxeReceiver : ScpiInstrument
{
    /// <summary>The "Align … required" messages of the MXE do not make a read-only look invalid, the same as in the scanner (<see cref="MxeScanner.IsAlignmentMessage"/>).</summary>
    protected override bool IsAdvisory(string entry) => MxeScanner.IsAlignmentMessage(entry);

    // TDK's trace shows these queries with a reply
    public const string ModeQuery = ":INSTRUMENT:SELECT?";
    public const string ContinuousQuery = ":INITIATE:CONTINUOUS?";
    public const string ScanRbwQuery = ":SENSE:FSCAN:SCAN1:BANDWIDTH:RESOLUTION?";
    public const string SaMarkerXQuery = ":CALC:MARKER:X?";
    public const string SaMarkerYQuery = ":CALC:MARKER:Y?";
    public const string MeterAtMarkerQuery = ":CALC:FSCAN:MARKER:FUNC:MAM?";

    // query forms of setters that TDK sent to this receiver
    public const string ScanStartQuery = ":SENSE:FSCAN:SCAN1:START?";
    public const string ScanStopQuery = ":SENSE:FSCAN:SCAN1:STOP?";
    public const string FinalDetectorQuery = ":SENSE:FSCAN:FINAL:DETECTOR1?";
    public const string FinalDwellQuery = ":SENSE:FSCAN:FINAL:DETECTOR1:DWELL?";
    public const string ScanMarkerXQuery = ":CALC:FSCAN:MARKER:X?";

    // X-Series amplitude unit (DBM | DBUV | …)
    public const string UnitQuery = ":UNIT:POWER?";

    // X-Series Auto Align (ON | PART | ALER | OFF): if the receiver aligns itself during a scan (the lab's list of 2026-10-23, item 5)
    public const string AutoAlignQuery = ":CALIBRATION:AUTO?";

    /// <summary>Everything that this read-only driver is permitted to send. A test makes sure that it sends exactly these.</summary>
    public static readonly IReadOnlyList<string> Queries = new[]
    {
        "*IDN?", "SYST:ERR?", ModeQuery, ContinuousQuery, UnitQuery, AutoAlignQuery,
        ScanStartQuery, ScanStopQuery, ScanRbwQuery, FinalDetectorQuery, FinalDwellQuery,
        SaMarkerXQuery, SaMarkerYQuery, ScanMarkerXQuery, MeterAtMarkerQuery
    };

    /// <summary>"ON", "PART", "ALER" or "OFF": if the receiver aligns itself when it drifts.</summary>
    public string ReadAutoAlign() => Text(AutoAlignQuery);

    public MxeReceiver(DeviceProfile profile, ITransport transport) : base(profile, transport) { }

    /// <summary>
    /// Opens the connection and does nothing else. The base class would drain the error queue and send the
    /// init commands of the profile. A read-only driver does neither. It refuses a profile that asks for
    /// init commands, because such a profile would ask this driver to change the settings of the receiver.
    /// </summary>
    public override void Connect()
    {
        if (Profile.InitCommands().Count > 0)
            throw new SafetyException($"{Profile.Name}: the receiver driver is read-only and sends no init commands. Remove the init quirks from the profile ({string.Join(", ", Profile.InitCommands())})");
        if (Profile.DrainErrorQueueOnConnect)
            throw new SafetyException($"{Profile.Name}: the receiver driver is read-only. Remove the drainErrorQueueOnConnect quirk");
        Transport.Open();
    }

    /// <summary>"EMI" (the EMI receiver application) or "SA" (spectrum analyzer), as the receiver says.</summary>
    public string ReadMode() => Text(ModeQuery);

    public string ReadAmplitudeUnit() => Text(UnitQuery);

    /// <summary>True if the receiver sweeps continuously (in the current mode); null if the reply is not 0 or 1.</summary>
    public bool? ReadContinuous() => Text(ContinuousQuery) switch { "1" or "ON" => true, "0" or "OFF" => false, _ => null };

    /// <summary>Scan table 1. EMI mode only: in SA mode the receiver would reject the header of the query (and the message of the driver would be less clear).</summary>
    public ScanSetup ReadScan()
    {
        RequireEmiMode("the scan table");
        var start = Number(ScanStartQuery);
        var stop = Number(ScanStopQuery);
        var rbw = Number(ScanRbwQuery);
        // TDK left this receiver one time with a stop below its start (its final scan, 2020): the driver reports this and does not correct it
        if (!(stop > start))
            throw new ScpiException($"{Profile.Name}: scan table 1 goes from {Mhz(start)} to {Mhz(stop)} MHz. Its stop is not above its start. You cannot use the scan table in this condition");
        return new ScanSetup(start, stop, rbw);
    }

    /// <summary>The final-measurement detector 1 ("QPE", "POS", "EAV"…, as the receiver abbreviates it) and its dwell in seconds. EMI mode only.</summary>
    public (string Detector, double DwellS) ReadFinalDetector()
    {
        RequireEmiMode("the final detector");
        return (Text(FinalDetectorQuery), Number(FinalDwellQuery));
    }

    /// <summary>The marker where it is now: in EMI mode the scan marker and its meter reading, in SA mode the analyzer marker.</summary>
    public MarkerReading ReadMarker()
    {
        var unit = ReadAmplitudeUnit();
        return ReadMode().Equals("EMI", StringComparison.OrdinalIgnoreCase)
            ? new MarkerReading(Number(ScanMarkerXQuery), new ReceiverLevel(Number(MeterAtMarkerQuery), unit))
            : new MarkerReading(Number(SaMarkerXQuery), new ReceiverLevel(Number(SaMarkerYQuery), unit));
    }

    /// <summary>One read-only look at everything above.</summary>
    public ReceiverSnapshot ReadSnapshot()
    {
        var idn = Identify();
        var mode = ReadMode();
        var unit = ReadAmplitudeUnit();
        var continuous = ReadContinuous();
        ScanSetup? scan = null;
        var detector = "";
        double? dwell = null;
        if (mode.Equals("EMI", StringComparison.OrdinalIgnoreCase))
        {
            scan = ReadScan();
            (detector, var d) = ReadFinalDetector();
            dwell = d;
        }
        return new ReceiverSnapshot(idn, mode, unit, continuous, scan, detector, dwell, ReadMarker(), ReadAutoAlign());
    }

    private void RequireEmiMode(string what)
    {
        var mode = ReadMode();
        if (!mode.Equals("EMI", StringComparison.OrdinalIgnoreCase))
            throw new ScpiException($"{Profile.Name} is in {mode} mode: {what} is available only in the EMI receiver mode. Caffeinated EMC does not change the mode (read-only)");
    }

    private string Text(string query) => GuardedQuery(query).Trim().Trim('"').ToUpperInvariant();

    private double Number(string query)
    {
        var value = ParseNumber(GuardedQuery(query), $"{Profile.Name} {query}");
        if (!double.IsFinite(value)) throw new ScpiException($"{Profile.Name}: {query} answered {value}, not a reading");
        return value;
    }

    private static string Mhz(double hz) => (hz / 1e6).ToString("G9", CultureInfo.InvariantCulture);
}
