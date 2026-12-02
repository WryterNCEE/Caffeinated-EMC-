using System.Globalization;
using System.Text;

namespace Caffeinated.Drivers.Virtual;

/// <summary>
/// One emission in the spectrum of the twin: its peak level at the receiver input, and how far below that level its
/// quasi-peak and CISPR average read (0 for a CW carrier; a broadband impulsive source reads several dB lower
/// in quasi-peak and much lower in average). It also has the antenna polarisation in which the antenna sees it
/// ("" = both), and the mast height and turntable angle at which it is strongest (null = the same everywhere).
/// Away from them it reads lower, by <see cref="VirtualMxe.HeightRollOffDbPerM"/> and
/// <see cref="VirtualMxe.AngleRollOffDbPerDeg"/>, at the position of the simulated positioner of the bench.
/// </summary>
public sealed record VirtualEmission(double Hz, double PeakDbuv, double QpBelowPeakDb = 0, double AvgBelowPeakDb = 0, string Polarization = "",
                                     double? BestHeightM = null, double? BestAngleDeg = null);

/// <summary>
/// The simulation twin of the lab's Keysight N9038A MXE EMI receiver (design-plan §1.5 sim-twin rule).
///
/// It parses SCPI headers as the receiver does: long or short forms, the optional [:SENSe] / [:RESolution] /
/// [:STATe] nodes, and a missing numeric suffix that means 1. It holds the state that the Frequency Scan measurement
/// and the meters use (Keysight N6141-90001): the application (SA | EMI), scan table range 1-10, the trace 1 detector,
/// a stepped single scan whose trace FETCh:FSCan2? returns as (Hz, level) pairs, the three meters, the error
/// queue (+0,"No error"), STATus:OPERation:CONDition, *OPC?. The spectrum is a noise floor plus
/// <see cref="Emissions"/>. The twin reads it through the resolution bandwidth with the detector in use.
///
/// Assumptions to confirm on the rack: the receiver rejects an EMI-mode (FSCan) header in SA mode with −113; with the
/// CISPR EMC standard the RBW snaps up to the nearest CISPR bandwidth (manual p.398 says "nearest, rounding up");
/// the scan trace has a ±0.5 dB repeatable ripple in the place of noise (markers and meters read the spectrum
/// exactly); the resolution filter is Gaussian in dB, −6 dB at ±RBW/2.
/// </summary>
public sealed class VirtualMxe
{
    // ---- state ----
    public string Mode { get; set; } = "EMI";
    public string Unit { get; set; } = "DBUV";
    public bool Continuous { get; set; } = true;
    public bool Aligning { get; set; }

    // ---- alignment (:CALibration; the lab's list of 2026-10-23, item 5) ----
    /// <summary>Auto Align with the names that the X-Series uses: ON (the default), PART, ALER or OFF.</summary>
    public string CalAuto { get; set; } = "ON";
    /// <summary>An alignment is overdue (:CALibration:EXPired? answers 1).</summary>
    public bool CalExpired { get; set; }
    /// <summary>The number of Align Now, All runs that the twin did.</summary>
    public int CalAlignments { get; private set; }
    /// <summary>A firmware that does not have :CALibration:EXPired? (a test): the query gives a -113 and no reply.</summary>
    public bool HasCalExpiredQuery { get; set; } = true;
    /// <summary>The alignment fails (:CALibration:ALL? answers 1).</summary>
    public bool CalFails { get; set; }

    // ---- the Spectrum Analyzer application's swept measurement (TDK's prescan: Mode Analyzer, sweeps in max hold) ----
    public double SaStartHz { get; set; } = 30e6;
    public double SaStopHz { get; set; } = 1e9;
    public double SaRbwHz { get; set; } = 3e6;
    public bool SaRbwAuto { get; set; } = true;
    public double SaVbwHz { get; set; } = 3e6;
    public bool SaVbwAuto { get; set; } = true;
    public int SaPoints { get; set; } = 1001;
    public bool SaSweepTimeAuto { get; set; } = true;
    public double SaSweepTimeS { get; set; }
    // ---- the swept SA's six traces: a detector, a type (WRIT | MAXH | MINH | AVER | BLAN), update and display each ----
    public string[] SaDetectors { get; } = { "NORM", "NORM", "NORM", "NORM", "NORM", "NORM" };
    public string[] SaTraceTypes { get; } = { "WRIT", "WRIT", "WRIT", "WRIT", "WRIT", "WRIT" };
    public bool[] SaTraceUpdate { get; } = { true, false, false, false, false, false };
    public bool[] SaTraceDisplay { get; } = { true, false, false, false, false, false };
    /// <summary>The data of the traces: each trace has one amplitude (dBµV) for each sweep point. A trace is empty until a sweep writes it.</summary>
    public List<double>[] SaTraces { get; } = Enumerable.Range(0, 6).Select(_ => new List<double>()).ToArray();
    /// <summary>The detector of trace 1 (the default of the analyzer is Normal).</summary>
    public string SaDetector { get => SaDetectors[0]; set => SaDetectors[0] = value; }
    // ---- marker 1 in the analyzer: on, the trace it reads (its frequency is MarkerHz, one marker across the applications) ----
    public bool SaMarkerOn { get; set; }
    public int SaMarkerTrace { get; set; } = 1;
    public double SaAttenuationDb { get; set; } = 10;
    public bool SaAttenuationAuto { get; set; } = true;
    public bool SaPreamp { get; set; }
    /// <summary>The meters of the EMI application: the preamp of the receiver itself on their input.</summary>
    public bool MeterPreamp { get; set; }
    /// <summary>The internal preamp that is in use (<c>POWer:GAIN:BAND</c>): "LOW" (to 3.6 GHz; the X-Series default) or "FULL". All the applications share this one setting.</summary>
    public string PreampBand { get; set; } = "LOW";
    /// <summary>A receiver that has the full-band preamp option. Without it (the receiver of a test), the receiver accepts FULL with no error and the band stays LOW. Only a read-back finds this.</summary>
    public bool HasFullBandPreamp { get; set; } = true;
    public double SaReferenceLevelDbuv { get; set; } = 107;
    /// <summary>The type of trace 1: "WRIT" clear-write, "MAXH" max hold (the selection of a hold clears the trace, as on the analyzer).</summary>
    public string SaTraceType { get => SaTraceTypes[0]; set => SaTraceTypes[0] = value; }
    /// <summary>The Average/Hold Number: the number of sweeps that a single measurement puts into a hold trace (the default of the analyzer is 100).</summary>
    public int SaHoldCount { get; set; } = 100;
    /// <summary>
    /// Avg Mode (<c>AVERage:TCONtrol</c>): "EXP" — a hold trace continues after it reaches the hold number; "REP" — the
    /// analyzer clears it after each hold number of sweeps and it starts again. A test puts the twin in REP, as it is
    /// possible that the last user of the receiver did. This shows that a moving prescan that does not set the mode
    /// loses its maximum.
    /// </summary>
    public string SaAverageMode { get; set; } = "EXP";
    /// <summary>The analyzer has the Avg Mode key. The lab's MXE does not have it (-113 to AVERage:TCONtrol, 2026-10-23): its hold continues, the same as "EXP" here.</summary>
    public bool HasAverageMode { get; set; } = true;
    /// <summary>The number of sweeps in the current hold since its last start or clear (the analyzer shows this as the hold count).</summary>
    public int SaHoldSweeps { get; private set; }
    /// <summary>The number of times that Avg Mode Repeat cleared a hold trace when the hold reached the hold number.</summary>
    public int SaHoldClears { get; private set; }
    /// <summary>Trace 1 of the analyzer: one amplitude (dBµV) for each sweep point; empty until a sweep writes it.</summary>
    public List<double> SaTrace => SaTraces[0];
    /// <summary>The number of sweeps that the analyzer ran (single measurements count every sweep of the hold).</summary>
    public int SaSweepsRun { get; private set; }
    /// <summary>The number of sweeps that went into the trace in continuous mode (one for each trace read: this is how the twin runs).</summary>
    public int SaSweepsHeld { get; private set; }
    /// <summary>The sweep time of the analyzer was set to less than its own calibrated sweep time: "Meas Uncal".</summary>
    public bool SaMeasUncal { get; private set; }

    /// <summary>
    /// The lab's MXE (2026-10-21) latched bit 12 (4096) of the Questionable Integrity register after every sweep in the
    /// Spectrum Analyzer application, and 12288 (bits 12, 13 Settings Alert) on the switch from EMI. Nothing was
    /// overloaded. The twin does the same. Thus a reading of the register in the analyzer is never accepted as an overload.
    /// </summary>
    public bool AnalyzerSetsBit12 { get; set; } = true;
    /// <summary>The calibrated sweep time of the analyzer for the span, bandwidth and points. The rule is the same as for the smooth scan of the EMI application.</summary>
    public double SaAutoSweepTimeS => Math.Max(2 * (SaStopHz - SaStartHz) / (SaRbwHz * SaRbwHz), SaPoints * 2e-6) * AutoScanTimeFactor;
    private double SaStepHz => SaPoints > 1 ? (SaStopHz - SaStartHz) / (SaPoints - 1) : 0;
    public string EmcStandard { get; set; } = "CISP";
    public string Sequence { get; set; } = "SCAN";
    /// <summary>The scan type of range 1 as the receiver keeps it: "SMO" (smooth), "DIS" (discrete) or "TDO" (time domain). Each range of the table has its own scan type (<see cref="Range.Type"/>).</summary>
    public string ScanType { get => Ranges[0].Type; set => Ranges[0].Type = value; }
    public string StepControl { get; set; } = "SDW";

    /// <summary>The receiver has the time domain scan option (TDS in *OPT?). The lab's first MXE has it. The lab's second MXE answers -241 to a time domain scan (2026-10-29).</summary>
    public bool HasTimeDomain { get; set; } = true;
    /// <summary>*OPT? as the lab's first MXE lists it (the suite's log of 2026-10-30). TDS is in the options if the twin has it.</summary>
    public string Options => "544,B24,B25,B85,CR3,DP2,EXM,LSN,NFE,P44,PFR,EDP,EMC,ESC" + (HasTimeDomain ? ",TDS" : "") + ",SSD,PC6,W10";
    /// <summary>
    /// The lab's MXE also sets bit 12 (4096) of the Questionable Integrity register after every EMI-application scan and
    /// every Measure at Marker, with nothing overloaded (the suite's logs of 2026-10-27 to 10-30,
    /// docs/conducted-emissions.md §3). The default here is off: the radiated driver still counts that bit as an overload
    /// in the EMI application (the finding of 2026-11-05, the owner's call), and its tests make their own overloads.
    /// The conducted tests set it to on to prove that the conducted driver records the bit and does not use it for a
    /// decision.
    /// </summary>
    public bool EmiSetsBit12 { get; set; }
    private bool _emiMeasured;
    /// <summary>The span of the scan itself in the EMI application (:SENSe:FREQuency:STARt/STOP). The suite's log sets it in addition to the ranges.</summary>
    public double EmiStartHz { get; set; } = 30e6;
    public double EmiStopHz { get; set; } = 1e9;
    private static string ScanTypeReply(string t) => t == "SMO" ? "SMO" : t == "TDO" ? "TDOM" : "DISC"; // p.481: the reply uses the short forms
    public bool ScanContinuous { get; set; } = true;

    /// <summary>
    /// A scan sequence is running (the Start/Stop key shows Stop). After the measurement preset, one is running in
    /// continuous mode. INIT2:CONT OFF lets a running scan continue (it "will finish the current scan and stop"). If none
    /// is running and the sequence is Scan Only, INIT2:CONT OFF starts one (p.573). [:SENSe]:FSCan:SCAN:ABORt or :ABORt
    /// stops it (p.574-575). While it runs, the receiver refuses the scan-sequence settings with −221 (p.246, p.473,
    /// p.576 and the pages of the scan table). The lab's MXE refused the set-up of Caffeinated EMC in this way on
    /// 2026-10-20. The running scan of the twin never completes by itself: only Stop stops it.
    /// </summary>
    public bool ScanRunning { get; set; }

    /// <summary>The number of settings that the twin refused with −221 because a scan sequence was running.</summary>
    public int RefusedWhileRunning { get; private set; }

    public sealed class Range
    {
        public bool On;
        public double StartHz = 30e6, StopHz = 1e9, RbwHz = 120e3, StepHz = 40e3, DwellS = 0.001, AttenuationDb = 10;
        public bool Preamp;
        public string PreampBand = "LOW", Port = "RFIN";

        /// <summary>The scan type of the range: "SMO" (smooth), "DIS" (discrete) or "TDO" (time domain).</summary>
        public string Type = "SMO";
        /// <summary>The step of a discrete range: auto, by "% of RBW" (PRBW, equal spacing) or "Log % of Freq" (LPCT, geometric) — 2015 edition p.519, p.523.</summary>
        public bool StepAuto = true;
        public string Rules = "PRBW";

        /// <summary>
        /// The spacing of the points of the range: its step, or in a time domain scan the grid of the receiver itself.
        /// That grid is a quarter of the RBW or a little finer, with the span divided into whole steps (the lab's
        /// receiver, 2026-10-30: 13,268 points for 150 kHz–30 MHz at 9 kHz, 2249.8 Hz apart).
        /// </summary>
        public double GridStepHz => Type == "TDO" ? (Points > 1 ? (StopHz - StartHz) / (Points - 1) : 0) : StepHz;

        public int Points => !(StopHz > StartHz) ? 0
            : Type == "TDO" ? (RbwHz > 0 ? (int)Math.Ceiling((StopHz - StartHz) / (RbwHz / 4) - 1e-9) + 1 : 0)
            : StepHz > 0 ? (int)Math.Floor((StopHz - StartHz) / StepHz + 1e-9) + 1 : 0;

        /// <summary>
        /// p.460: the receiver sets a range that has more than 40,001 points to OFF. The lab's MXE did so with no error in
        /// its queue (2026-10-21), and the read-backs of start, stop and step still gave the values that were set.
        /// </summary>
        public void EnforcePointLimit() { if (On && Points > MaxRangePoints) On = false; }

        /// <summary>Scan Time Auto (p.461): the time of a smooth scan follows the sweep-time rules of the analyzer until a command sets a time.</summary>
        public bool ScanTimeAuto = true;

        /// <summary>Dwell Time Auto (p.457): the dwell for each point of a smooth scan follows its scan time. It has its own key, apart from Scan Time Auto.</summary>
        public bool DwellTimeAuto = true;
        public bool AttenuationAuto, PreampAuto;

        /// <summary>The scan time as set: the dwell multiplied by the number of steps (p.457: Scan Time = Dwell Time × (Scan Points − 1)).</summary>
        public double ScanTimeS => DwellS * Math.Max(Points - 1, 1);

        /// <summary>
        /// The calibrated sweep time of the receiver itself for the range, approximately: the k·span/RBW² of CISPR 16-2-3
        /// with k = 2, and not less than 2 µs for each point. A test scales it with <see cref="VirtualMxe.AutoScanTimeFactor"/>.
        /// </summary>
        public double AutoScanTimeS => Math.Max(2 * (StopHz - StartHz) / (RbwHz * RbwHz), Points * 2e-6);
    }

    /// <summary>Scales the calibrated sweep time of every range (a test makes the time of the receiver itself the longer one).</summary>
    public double AutoScanTimeFactor { get; set; } = 1;

    /// <summary>The time of a smooth scan was set to less than the calibrated time of the receiver: the receiver shows "Meas Uncal" (p.461). The receiver queues nothing.</summary>
    public bool MeasUncal { get; private set; }

    public const int MaxRangePoints = 40_001;

    /// <summary>The "no data" level of the receiver in dBµV (−1000 dBm): the value that a trace point holds until a scan writes it.</summary>
    public const double NoDataDbuv = -893.0103;

    public Range[] Ranges { get; } = Enumerable.Range(0, 10).Select(_ => new Range()).ToArray();

    // range 1, as the read-only tests and TDK's commands see it
    public double ScanStartHz { get => Ranges[0].StartHz; set => Ranges[0].StartHz = value; }
    public double ScanStopHz { get => Ranges[0].StopHz; set => Ranges[0].StopHz = value; }
    public double ScanRbwHz { get => Ranges[0].RbwHz; set => Ranges[0].RbwHz = value; }

    /// <summary>The detectors of the three scan traces (p.582): at preset, trace 1 is peak.</summary>
    public string[] TraceDetectors { get; } = { "POS", "POS", "POS" };
    /// <summary>The scan traces that a scan writes (p.581, TRACe:FSCan:UPDate): at preset, only trace 1.</summary>
    public bool[] TraceUpdate { get; } = { true, false, false };
    public string TraceDetector { get => TraceDetectors[0]; set => TraceDetectors[0] = value; }
    /// <summary>The mode of trace 1 (p.580): "WRIT" clear-write, "MAXH" max hold — at every point, each sweep keeps the higher of the old value and the new value.</summary>
    public string TraceMode { get; set; } = "WRIT";
    /// <summary>The number of sweeps that went into the trace during a continuous scan (one for each fetch: this is how the twin runs).</summary>
    public int SweepsHeld { get; private set; }
    /// <summary>The three final detectors and their dwells (FSCan:FINal:DETector{1:3}): quasi-peak, EMI average, EMI average at preset, 1 s each.</summary>
    public string[] FinalDetectors { get; } = { "QPE", "EAV", "EAV" };
    public double[] FinalDwells { get; } = { 1, 1, 1 };
    public string FinalDetector { get => FinalDetectors[0]; set => FinalDetectors[0] = value; }
    public double FinalDwellS { get => FinalDwells[0]; set => FinalDwells[0] = value; }
    public double MarkerHz { get; set; } = 100e6;
    /// <summary>Marker 1 of the scan: on, and the trace that it reads (CALCulate:FSCan:MARKer1:STATe, :TRACe).</summary>
    public bool ScanMarkerOn { get; set; }
    public int ScanMarkerTrace { get; set; } = 1;
    /// <summary>The number of Measure at Marker readings (CALCulate:FSCan:MARKer1:FUNCtion:MAMarker?).</summary>
    public int MarkerMeasurements { get; private set; }
    /// <summary>Trace 2 from the last scan: (Hz, dBµV), on the grid of trace 1; empty until a scan writes it while trace 2 updates.</summary>
    public List<(double Hz, double Dbuv)> Trace2 { get; } = new();

    public double MeterHz { get; set; } = 515e6;
    public double MeterRbwHz { get; set; } = 120e3;
    public double MeterAttenuationDb { get; set; } = 10;
    public double MeterDwellS { get; set; } = 0.01;
    public string[] MeterDetectors { get; } = { "POS", "QPE", "EAV" };
    public bool MetersContinuous { get; set; } = true;
    private double[] _meterValues = { -1000, -1000, -1000 };

    /// <summary>The trace that the last scan made: (Hz, dBµV).</summary>
    public List<(double Hz, double Dbuv)> Trace1 { get; } = new();
    public int ScansRun { get; private set; }
    public int MeterMeasurements { get; private set; }

    // ---- the receiver's own amplitude corrections (manual p.183-193) ----

    /// <summary>"Apply Corrections": when it is on, the receiver adds every set that is on to every reading. A measurement preset does not change it.</summary>
    public bool CorrectionsApplied { get; set; }

    /// <summary>The number of correction sets that this firmware has (8; older firmware had 4 and rejects the others).</summary>
    public int CorrectionSetCount { get; set; } = 8;

    /// <summary>The on/off state of each set and the flat dB that it adds (the sets of the twin are flat; those of the receiver are tables).</summary>
    public bool[] CorrectionSetOn { get; } = new bool[8];
    public double[] CorrectionSetDb { get; } = new double[8];

    /// <summary>The value that the receiver adds to a reading at this time: the sets that are on, while Apply Corrections is on, minus the External Gain (the manual: "subtracted from the amplitude readout").</summary>
    public double CorrectionDb => (CorrectionsApplied ? Enumerable.Range(0, CorrectionSetCount).Where(i => CorrectionSetOn[i]).Sum(i => CorrectionSetDb[i]) : 0) - ExternalGainDb;

    // ---- the input (Input/Output settings: no mode or measurement preset touches them) ----

    /// <summary>The RF input in use, "RFIN" or "RFIN2" (FEED:RF:PORT). The antenna is on <see cref="AntennaPort"/>: on the other input the twin reads only its noise.</summary>
    public string RfPort { get; set; } = "RFIN";
    /// <summary>The input that has the cable of the antenna ("RFIN" or "RFIN2"): on the other input the twin sees only its noise floor.</summary>
    public string AntennaPort { get; set; } = "RFIN";
    /// <summary>A model that has one coupling (the manual: some AC only, the 30 GHz and up DC only): it answers the query with that coupling and refuses the other (-224). Null: the model has the choice of the two.</summary>
    public string? FixedCoupling { get; set; }

    /// <summary>The Legacy trace switch of the SA (:CONTrol:COMPatible:TRACe): when it is on, a single max hold is one sweep for any hold number. It is off at power-on. No preset changes it.</summary>
    public bool CompatibleTrace { get; set; }

    /// <summary>Every "Detector n changed due to physical constraints" that the analyzer of the twin gave (a CISPR detector forces the other active traces).</summary>
    public List<string> DetectorsForced { get; } = new();

    /// <summary>The RF coupling ("AC", the preset, or "DC"; INPut:COUPling). With AC coupling, an emission at less than 10 MHz reads <see cref="AcLowFrequencyLossDb"/> low.</summary>
    public string Coupling { get; set; } = "AC";
    public double AcLowFrequencyLossDb { get; set; } = 3;
    /// <summary>The analyzer's Average Type ("LOG", "RMS", "SCAL"): AVERage:TYPE.</summary>
    public string SaAverageType { get; set; } = "LOG";
    /// <summary>The External Gain (CORRection:SA:RF:GAIN), dB, which the receiver subtracts from every reading. It is possible that TDK or the front panel leaves one set.</summary>
    public double ExternalGainDb { get; set; }
    /// <summary>The RF preselector below 3.6 GHz (POWer:RFPSelector).</summary>
    public bool RfPreselector { get; set; }
    /// <summary>The tuning error of the microwave preselector above 3.6 GHz, dB: a meter reading there is low by this value unless the preselector was centred (POWer:PCENter) at the frequency of the reading.</summary>
    public double PreselMistuneDb { get; set; }
    /// <summary>The frequency at which the preselector was last centred (the frequency of the marker at POW:PCEN), Hz; null = never.</summary>
    public double? PreselCentredHz { get; private set; }
    public int PreselCentres { get; private set; }
    /// <summary>The receiver refuses Presel Center (greyed out: the microwave preselector is off, or the model has none).</summary>
    public bool PreselRefuses { get; set; }

    /// <summary>How far below the noise of the peak detector the quasi-peak and the CISPR average detectors read the noise of the receiver, dB (the average of the real receiver reads Gaussian noise approximately 11 dB below its peak-hold); 0 = the same.</summary>
    public double NoiseQpBelowPeakDb { get; set; }
    public double NoiseAvgBelowPeakDb { get; set; }

    // ---- how the scan behaves in time ----

    /// <summary>
    /// 0 (the default): INIT2:IMM completes the scan immediately, so that the trace is written when *OPC? after it
    /// answers. N &gt; 0: *OPC? answers immediately, but the twin writes the trace only after N more FETCh:FSCan2?
    /// queries. This is the receiver whose *OPC? does not wait for the scan sequence. The trace mark of Caffeinated EMC
    /// is there for this case.
    /// </summary>
    public int ScanLagFetches { get; set; }

    /// <summary>
    /// The time that a scan, an analyzer sweep (the sweeps of the hold together) or a meter measurement takes on the twin;
    /// zero (the default) completes it immediately. While one runs, STAT:OPER:COND? reports Measuring (bit 4, p.116 of
    /// the 2015 edition) and *OPC? holds the bus until it is complete (p.150). *OPC arms bit 0 of the standard event
    /// status register for the moment when it is complete, and *ESR? reads and clears that bit (p.149-150). Thus a test
    /// can prove here the wait of the scanner, which a cancel can stop.
    /// </summary>
    public TimeSpan ScanTakes { get; set; }

    /// <summary>The number of scans, sweeps or measurements that a command stopped on the twin while they still ran (p.645: the Stop key, :ABORt).</summary>
    public int Aborts { get; private set; }

    private DateTime _busyUntil = DateTime.MinValue;
    private Action? _deferred;
    private bool _opcArmed;
    private bool Busy => _deferred is not null && DateTime.UtcNow < _busyUntil;

    /// <summary>Runs <paramref name="work"/> immediately, or after <see cref="ScanTakes"/> (when a command next looks for the completion).</summary>
    private void StartBusy(Action work)
    {
        if (ScanTakes <= TimeSpan.Zero) { work(); return; }
        _busyUntil = DateTime.UtcNow + ScanTakes;
        _deferred = work;
    }

    /// <summary>Completes the deferred work when its time is complete. Or, if <paramref name="wait"/> is set, it holds until then (the real *OPC?).</summary>
    private void Finish(bool wait)
    {
        if (_deferred is null) return;
        if (Busy)
        {
            if (!wait) return;
            Thread.Sleep(_busyUntil - DateTime.UtcNow);
        }
        var work = _deferred;
        _deferred = null;
        work();
    }

    /// <summary>The Stop key: the twin discards the work that ran and never writes its trace or reading.</summary>
    private void Abort()
    {
        if (_deferred is not null) Aborts++;
        _deferred = null;
        _busyUntil = DateTime.MinValue;
    }

    /// <summary>A receiver that accepts no trace data at all (it refuses TRACe:FSCan:DATA).</summary>
    public bool RefusesTraceWrite { get; set; }

    /// <summary>The receiver accepts INIT2:IMM and never writes anything to the trace (a scan that did not run).</summary>
    public bool ScanNeverWritesTrace { get; set; }

    private int _pendingScan = -1;

    // ---- measurement integrity ----

    /// <summary>
    /// The Questionable Integrity event register (p.128): it latches, and a read clears it. Bit 12 (4096) is Input
    /// Overload (p.275), bit 3 (8) is the Uncalibrated summary. A test can set it. A scan or a meter reading sets bit 12
    /// itself when an emission gets to the mixer at more than <see cref="OverloadAtMixerDbuv"/>.
    /// </summary>
    public int IntegrityEvent { get; set; }

    /// <summary>The level at the first mixer (input minus attenuation, dBµV) above which the twin overloads; the default is +10 dBm.</summary>
    public double OverloadAtMixerDbuv { get; set; } = 117;

    private void Overload(double attenuationDb, IEnumerable<double> frequencies, double rbwHz)
    {
        if (frequencies.Any(f => LevelDbuvAt(f, rbwHz) - attenuationDb > OverloadAtMixerDbuv)) IntegrityEvent |= 16; // bit 4: Input Overload (N9020-90095)
    }

    /// <summary>The frequencies of the ranges of the scan table that are on, in sequence: the points of the trace.</summary>
    private List<double> Grid() => Ranges.Where(r => r.On && r.Points > 0)
        .SelectMany(r => Enumerable.Range(0, r.Points).Select(i => r.StartHz + i * r.GridStepHz))
        .ToList();

    // ---- the spectrum ----
    public double NoiseFloorDbuv { get; set; } = 10;
    public List<VirtualEmission> Emissions { get; } = new();

    /// <summary>The polarisation of the receive antenna at this time ("H" | "V"): the antenna sees an emission that has a polarisation only in that polarisation.</summary>
    private string _antennaPolarization = "H";
    /// <summary>
    /// The polarisation of the simulated antenna. On the bench it is that of the mast twin: when the run turns the
    /// antenna (PV/PH) and when a stand-in for the operator sets it here, the two change the same antenna.
    /// </summary>
    public string AntennaPolarization
    {
        get => AntennaSource?.Invoke() ?? _antennaPolarization;
        set { _antennaPolarization = value; AntennaSet?.Invoke(value); }
    }
    /// <summary>The source of the polarisation of the antenna (the bench: the mast twin), and the destination of a set.</summary>
    public Func<string>? AntennaSource { get; set; }
    public Action<string>? AntennaSet { get; set; }

    /// <summary>
    /// The positions of the simulated mast (m) and turntable (°) (the bench connects its SC99V twin here): an emission
    /// that has a best height or angle reads lower away from it. Null: every emission reads the same everywhere.
    /// </summary>
    public Func<(double HeightM, double AngleDeg)>? Positioner { get; set; }

    /// <summary>How much weaker an emission reads for each metre of mast away from its best height, and for each degree of turntable away from its best angle.</summary>
    public const double HeightRollOffDbPerM = 6, AngleRollOffDbPerDeg = 0.1;

    public double LevelDbuvAt(double hz, double rbwHz, string detector = "POS")
    {
        var level = NoiseFloorDbuv - (detector switch { "QPE" => NoiseQpBelowPeakDb, "EAV" or "AVER" or "AVE" or "RAV" => NoiseAvgBelowPeakDb, _ => 0 });
        if (AntennaPort != "ANY" && !RfPort.Equals(AntennaPort, StringComparison.OrdinalIgnoreCase)) return level; // the cable of the antenna is on AntennaPort ("ANY": a cable on each input, as in the rehearsal)
        var at = Positioner?.Invoke();
        foreach (var e in Emissions)
        {
            // the resolution filter, Gaussian in dB: −6 dB at ±RBW/2 (CISPR gives its bandwidths at −6 dB), −24 dB at ±RBW
            var offset = Math.Abs(e.Hz - hz);
            if (offset > rbwHz) continue;
            if (e.Polarization.Length > 0 && !e.Polarization.Equals(AntennaPolarization, StringComparison.OrdinalIgnoreCase)) continue;
            var v = detector switch { "QPE" => e.PeakDbuv - e.QpBelowPeakDb, "EAV" or "AVER" or "AVE" or "RAV" => e.PeakDbuv - e.AvgBelowPeakDb, _ => e.PeakDbuv };
            if (Coupling == "AC" && e.Hz < 10e6) v -= AcLowFrequencyLossDb; // the corner of the DC block
            if (at is { } here)
            {
                if (e.BestHeightM is { } bestHeight) v -= HeightRollOffDbPerM * Math.Abs(here.HeightM - bestHeight);
                if (e.BestAngleDeg is { } bestAngle) v -= AngleRollOffDbPerDeg * AngleBetween(here.AngleDeg, bestAngle);
            }
            level = Math.Max(level, v - 6 * Math.Pow(2 * offset / rbwHz, 2));
        }
        return level;
    }

    /// <summary>The smaller angle between two azimuths, 0–180°.</summary>
    public static double AngleBetween(double a, double b)
    {
        var d = Math.Abs((a - b) % 360);
        return Math.Min(d, 360 - d);
    }

    /// <summary>A repeatable ±0.5 dB ripple, so that a trace is not too flat to believe (and tests stay deterministic).</summary>
    private static double Ripple(double hz) => 0.5 * Math.Sin(hz / 1.37e5) * Math.Cos(hz / 3.1e6);

    private string InUnit(double dbuv) => E3(Unit == "DBM" ? dbuv - (90.0 + 10.0 * Math.Log10(50.0)) : dbuv);

    public static readonly IReadOnlyList<double> CisprRbws = new[] { 200.0, 9e3, 120e3, 1e6 };
    private double SnapRbw(double hz) => EmcStandard == "CISP" ? CisprRbws.FirstOrDefault(r => r >= hz * (1 - 1e-9), CisprRbws[^1]) : hz;

    // ---- SCPI ----
    /// <summary>A setting for tests: the twin queues this error-queue entry (an advisory such as +1066 "Align … required") one time, on the next trace read.</summary>
    public string? AdvisoryOnNextTrace { get; set; }

    public string? Handle(VirtualInstrument self, string cmd)
    {
        if (AdvisoryOnNextTrace is { } advisory && System.Text.RegularExpressions.Regex.IsMatch(cmd, @"TRAC(E)?:DATA\?", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) { self.Errors.Enqueue(advisory); AdvisoryOnNextTrace = null; }
        string? last = null;
        // two or more commands on one line, as TDK sends them (";" separates them, ":" starts again at the root)
        foreach (var part in cmd.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var reply = HandleOne(self, part);
            if (reply is not null) last = reply;
        }
        return last;
    }

    private string? HandleOne(VirtualInstrument self, string cmd)
    {
        var (header, arg) = Normalize(cmd);
        void Reject(int code, string text) => self.Errors.Enqueue($"{code},\"{text};{cmd}\"");

        switch (header)
        {
            case "*IDN?": return "Keysight Technologies,N9038A,MY00000000,A.26.10";
            case "*OPC?": Finish(wait: true); return "1"; // p.150: it waits until the overlapped commands are complete
            case "*OPC": _opcArmed = true; return null;    // p.150: bit 0 of the standard event status register when they are complete
            case "*ESR?":                                   // p.149: queries and clears the register
                if (_opcArmed && !Busy) { Finish(wait: false); _opcArmed = false; return "1"; }
                return "0";
            case "*CLS": self.Errors.Clear(); _opcArmed = false; return null;
            case "*OPT?": return $"\"{Options}\""; // p.151: the list in quotes, as the lab's MXE answered it (the suite's log, 2026-10-30)
            // the condition registers (p.128): on the lab's receiver the integrity CONDITION shows that bit 12 stays set after an EMI measurement; the power register shows nothing
            case "STAT:QUES:INT:COND?": return (EmiSetsBit12 && _emiMeasured ? 4096 : 0).ToString(CultureInfo.InvariantCulture);
            case "STAT:QUES:POW:COND?": return "0";
            case "SYST:ERR?": return self.Errors.Count > 0 ? self.Errors.Dequeue() : "+0,\"No error\"";
            case "STAT:OPER:COND?": return ((Aligning ? 1 : 0) | (Continuous || ScanRunning ? 8 : 0) | (ScanRunning || Busy ? 16 : 0)).ToString(CultureInfo.InvariantCulture);
            // p.128: the event register latches until a read, and the read clears it
            case "STAT:QUES:INT?" or "STAT:QUES:INT:EVEN?":
                var latched = IntegrityEvent;
                IntegrityEvent = 0;
                return latched.ToString(CultureInfo.InvariantCulture);
            case "STAT:QUES:INT:SIGN:EVEN?" or "STAT:QUES:INT:SIGN?": return "0";
            case "STAT:QUES:INT:UNC:EVEN?" or "STAT:QUES:INT:UNC?": return (MeasUncal || SaMeasUncal) ? "1" : "0"; // bit 0: Meas Uncal
            case "INST:SEL?": return Mode;
            case "INST:SEL":
                if (arg.ToUpperInvariant() is "SA" or "EMI")
                {
                    if (arg.ToUpperInvariant() == "SA" && Mode == "EMI" && AnalyzerSetsBit12) IntegrityEvent |= 12288; // the lab's MXE does this on the switch
                    Mode = arg.ToUpperInvariant();
                }
                else Reject(-224, "Illegal parameter value");
                return null;
            case "UNIT:POW?": return Unit;
            case "UNIT:POW":
                if (arg.ToUpperInvariant() is "DBUV" or "DBM") Unit = arg.ToUpperInvariant(); else Reject(-224, "Illegal parameter value");
                return null;
            case "FORM:DATA" or "FORM" or "FORM:TRAC:DATA" or "FORM:TRAC":
                if (!arg.StartsWith("ASC", StringComparison.OrdinalIgnoreCase)) Reject(-224, "Illegal parameter value (the twin speaks ASCII only)");
                return null;
            case "INIT:CONT?": return (Mode == "EMI" ? MetersContinuous : Continuous) ? "1" : "0";
            case "INIT:CONT" when Mode == "SA": Continuous = Bool(arg); return null; // the sweep of the analyzer itself
            case "CALC:MARK:X?" when Mode == "EMI": return E9(MarkerHz);
            case "CALC:MARK:Y?" when Mode == "EMI": return InUnit(LevelDbuvAt(MarkerHz, ScanRbwHz) + CorrectionDb);
            // the Input/Output corrections are the same in every mode (p.184); it is not necessary to include [:STATe]
            case "CORR:CSET:ALL:STAT?" or "CORR:CSET:ALL?": return CorrectionsApplied ? "1" : "0";
            case "CORR:CSET:ALL:STAT" or "CORR:CSET:ALL": CorrectionsApplied = Bool(arg); return null;
            // the alignment is that of the instrument, the same in every application
            case "CAL:AUTO":
                var calAuto = Upper4(arg);
                if (calAuto is "ON" or "OFF" or "PART" or "ALER") CalAuto = calAuto; else Reject(-224, "Illegal parameter value");
                return null;
            case "CAL:AUTO?": return CalAuto;
            // the "Execute Expired Alignments" of the manual: it RUNS the alignments that are due and answers if they passed
            case "CAL:EXP?":
                CalAlignments++;
                if (!CalFails) CalExpired = false;
                return CalFails ? "1" : "0";
            // this shows if an alignment is due, read-only: bit 14 Align Now, All required (N6141 p.141)
            case "STAT:QUES:CAL:COND?":
                if (!HasCalExpiredQuery) { Reject(-113, "Undefined header"); return null; }
                return (CalExpired ? 1 << 14 : 0).ToString(CultureInfo.InvariantCulture);
            case "CAL:ALL?" or "CAL?": CalAlignments++; if (!CalFails) CalExpired = false; return CalFails ? "1" : "0";
            case "CAL:ALL" or "CAL": CalAlignments++; if (!CalFails) CalExpired = false; return null;
            // the band of the internal preamp (Full or Low) is one setting that all the applications share
            case "POW:GAIN:BAND":
                var preampBand = Upper4(arg);
                if (preampBand is "FULL" or "LOW") { if (preampBand == "LOW" || HasFullBandPreamp) PreampBand = preampBand; }
                else Reject(-224, "Illegal parameter value");
                return null;
            case "POW:GAIN:BAND?": return PreampBand;
            // the input: Input/Output settings, the same in every application
            case "FEED:PORT":
                var port = arg.Trim().ToUpperInvariant();
                if (port is "RFIN" or "RFIN2") RfPort = port; else Reject(-221, "Settings conflict;option not installed");
                return null;
            case "FEED:PORT?": return RfPort;
            case "INP:COUP":
                var coup = arg.Trim().ToUpperInvariant();
                if (coup is "AC" or "DC" && (FixedCoupling is null || coup == FixedCoupling)) Coupling = coup; else Reject(-224, "Illegal parameter value");
                return null;
            case "INP:COUP?": return Coupling;
            case "CORR:SA:GAIN":
                var extGain = Seconds(arg);
                if (double.IsFinite(extGain) && Math.Abs(extGain) <= 120) ExternalGainDb = extGain; else Reject(-222, "Data out of range");
                return null;
            case "CORR:SA:GAIN?": return E3(ExternalGainDb);
            case "POW:RFPS" or "POW:RFPS:STAT": RfPreselector = Bool(arg); return null;
            case "POW:RFPS?" or "POW:RFPS:STAT?": return RfPreselector ? "1" : "0";
        }
        for (var n = 1; n <= 8; n++)
        {
            var key = n == 1 ? "CORR:CSET" : $"CORR:CSET{n}";
            if (header is not { } h || !(h == key + ":STAT?" || h == key + "?" || h == key + ":STAT" || h == key)) continue;
            if (n > CorrectionSetCount) { Reject(-114, "Header suffix out of range"); return null; }
            if (h.EndsWith('?')) return CorrectionSetOn[n - 1] ? "1" : "0";
            CorrectionSetOn[n - 1] = Bool(arg);
            if (CorrectionSetOn[n - 1]) CorrectionsApplied = true; // p.184: a set that is set to on also sets Apply Corrections to on
            return null;
        }

        // the Spectrum Analyzer application has its own measurement; all that follows below is for the EMI receiver application
        if (Mode == "SA") return HandleAnalyzer(header, arg, Reject);
        if (Mode != "EMI") { Reject(-113, "Undefined header"); return null; }

        // a scan sequence is running: its settings are greyed out, and the SCPI equivalent is a −221 (the words are those of the lab's MXE)
        if (ScanRunning && BlockedWhileScanning(header))
        {
            RefusedWhileRunning++;
            Reject(-221, "Settings conflict; Function not available while measurement is running");
            return null;
        }

        switch (header)
        {
            case "CONF:FSC": Preset(); return null;
            case "CONF:FSC:NDEF": return null; // this selects the measurement without its preset: nothing changes (the suite's log)
            case "CONF?": return "FSC";
            // the span of the scan itself in the EMI application (the suite's log sets it in addition to the ranges)
            case "FREQ:STAR": if (Hz(arg) is { } es) EmiStartHz = es; else Reject(-224, "Illegal parameter value"); return null;
            case "FREQ:STAR?": return E9(EmiStartHz);
            case "FREQ:STOP": if (Hz(arg) is { } ep) EmiStopHz = ep; else Reject(-224, "Illegal parameter value"); return null;
            case "FREQ:STOP?": return E9(EmiStopHz);
            case "EMC:STAN": EmcStandard = Upper4(arg); return null;
            case "EMC:STAN?": return EmcStandard;
            case "INIT2:CONT":
                var single = !Bool(arg);
                // p.573: if no scan is running and the sequence is Scan Only, a change of continuous/single STARTS a scan.
                // If one is running, single lets it complete (the scan of the twin never completes, until Stop)
                if (!ScanRunning && Sequence == "SCAN" && ScanContinuous != !single) ScanRunning = true;
                ScanContinuous = !single;
                return null;
            case "INIT2:CONT?": return ScanContinuous ? "1" : "0";
            case "FSC:SCAN:ABOR" or "ABOR": ScanRunning = false; Abort(); return null; // p.574-575: the Stop key (p.645 of the 2015 edition)
            case "FSC:SEQ": Sequence = Upper4(arg); return null;
            case "FSC:SEQ?": return Sequence;
            // p.481: Smooth | Discrete, and Time Domain if the option is installed. A receiver that does not have it answers -241
            // "Hardware missing;Option not installed" (the lab's second MXE, 2026-10-29). Range 1 is here; ranges 2-10 are below
            case "FSC:SCAN:TYPE":
            {
                var type = Upper4(arg);
                if (type.StartsWith("TDO", StringComparison.Ordinal)) { if (!HasTimeDomain) { Reject(-241, "Hardware missing;Option not installed"); return null; } ScanType = "TDO"; }
                else ScanType = type.Length >= 3 ? type[..3] : type;
                return null;
            }
            case "FSC:SCAN:TYPE?": return ScanTypeReply(ScanType);
            case "FSC:SCAN:CONT": StepControl = Upper4(arg)[..3]; return null;
            case "FSC:SCAN:CONT?": return StepControl == "STP" ? "STP" : "SDW";
            case "FSC:SWE:COUN": return null;
            case "FSC:DET:TRAC": TraceDetectors[0] = Detector(arg); return null;
            case "FSC:DET:TRAC?": return TraceDetectors[0];
            case "FSC:DET:TRAC2": TraceDetectors[1] = Detector(arg); return null;
            case "FSC:DET:TRAC2?": return TraceDetectors[1];
            case "FSC:DET:TRAC3": TraceDetectors[2] = Detector(arg); return null;
            case "FSC:DET:TRAC3?": return TraceDetectors[2];
            case "TRAC:FSC:UPD": TraceUpdate[0] = Bool(arg); return null;
            case "TRAC2:FSC:UPD": TraceUpdate[1] = Bool(arg); return null;
            case "TRAC3:FSC:UPD": TraceUpdate[2] = Bool(arg); return null;
            case "TRAC:FSC:UPD?": return TraceUpdate[0] ? "1" : "0";
            case "TRAC2:FSC:UPD?": return TraceUpdate[1] ? "1" : "0";
            case "TRAC3:FSC:UPD?": return TraceUpdate[2] ? "1" : "0";
            case "TRAC:FSC:DISP" or "TRAC2:FSC:DISP" or "TRAC3:FSC:DISP":
                return null;
            case "DISP:TRAC:MODE": TraceMode = Upper4(arg); return null; // p.580: WRITe | MAXHold | MINHold | AVERage | BLANk
            case "DISP:TRAC:MODE?": return TraceMode;
            // the three final detectors and their dwells (FSCan:FINal:DETector{1:3}; the suite's log also sends :FINal:DETector<n>:DWELl without FSCan)
            case "FSC:FIN:DET" or "FIN:DET": FinalDetectors[0] = Detector(arg); return null;
            case "FSC:FIN:DET?" or "FIN:DET?": return FinalDetectors[0];
            case "FSC:FIN:DET2" or "FIN:DET2": FinalDetectors[1] = Detector(arg); return null;
            case "FSC:FIN:DET2?" or "FIN:DET2?": return FinalDetectors[1];
            case "FSC:FIN:DET3" or "FIN:DET3": FinalDetectors[2] = Detector(arg); return null;
            case "FSC:FIN:DET3?" or "FIN:DET3?": return FinalDetectors[2];
            case "FSC:FIN:DET:DWEL" or "FIN:DET:DWEL": FinalDwells[0] = Seconds(arg); return null;
            case "FSC:FIN:DET:DWEL?" or "FIN:DET:DWEL?": return E9(FinalDwells[0]);
            case "FSC:FIN:DET2:DWEL" or "FIN:DET2:DWEL": FinalDwells[1] = Seconds(arg); return null;
            case "FSC:FIN:DET2:DWEL?" or "FIN:DET2:DWEL?": return E9(FinalDwells[1]);
            case "FSC:FIN:DET3:DWEL" or "FIN:DET3:DWEL": FinalDwells[2] = Seconds(arg); return null;
            case "FSC:FIN:DET3:DWEL?" or "FIN:DET3:DWEL?": return E9(FinalDwells[2]);
            case "CALC:FSC:MARK:X": if (Hz(arg) is { } x) MarkerHz = x; else Reject(-224, "Illegal parameter value"); return null;
            case "CALC:FSC:MARK:X?": return E9(MarkerHz);
            case "CALC:FSC:MARK:STAT": ScanMarkerOn = Bool(arg); return null;
            case "CALC:FSC:MARK:STAT?": return ScanMarkerOn ? "1" : "0";
            case "CALC:FSC:MARK:TRAC":
                if (int.TryParse(arg.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var smt) && smt is >= 1 and <= 3) ScanMarkerTrace = smt; else Reject(-222, "Data out of range");
                return null;
            case "CALC:FSC:MARK:TRAC?": return ScanMarkerTrace.ToString(CultureInfo.InvariantCulture);
            // Measure at Marker: the three final detectors measure at the marker for their dwells, together. The reply is their
            // readings, then the frequency of the measurement — "5.3300E+01,4.5700E+01,4.5700E+01,2.3550E+05" on the lab's receiver (2026-10-30)
            case "CALC:FSC:MARK:FUNC:MAM?":
            {
                var at = Ranges.FirstOrDefault(r => r.On && MarkerHz >= r.StartHz && MarkerHz <= r.StopHz) ?? Ranges[0];
                var mistune = MarkerHz > 3.6e9 && !(PreselCentredHz is { } pc && Math.Abs(pc - MarkerHz) <= 1e6) ? PreselMistuneDb : 0;
                var readings = FinalDetectors.Select(d => d == "OFF" ? double.NaN : LevelDbuvAt(MarkerHz, at.RbwHz, d) + CorrectionDb - mistune).ToList();
                Overload(at.AttenuationDb, new[] { MarkerHz }, at.RbwHz);
                _emiMeasured = true;
                if (EmiSetsBit12) IntegrityEvent |= 4096;
                MarkerMeasurements++;
                // a detector that is off: -999.0 dBm "for backwards compatibility" (2015 edition p.463), for any unit
                return string.Join(",", readings.Select(r => double.IsNaN(r) ? "-9.9900E+02" : Mam(Unit == "DBM" ? r - (90.0 + 10.0 * Math.Log10(50.0)) : r)).Append(Mam(MarkerHz)));
            }
            case "CALC:FSC:MAM:PCEN": return null;
            case "CALC:FSC:MARK:MODE": return null;
            // the amplitudes of a scan trace (TRACe<n>:DATA? TRACE<n>, as the suite's log reads them; TRACe:FSCan:DATA? below is the same for trace 1)
            case "TRAC:DATA?" or "TRAC?":
            {
                Finish(wait: false);
                var which = arg.Trim().ToUpperInvariant();
                if (which == "TRACE1") return Trace1.Count == 0 ? string.Join(",", Enumerable.Repeat(InUnit(NoDataDbuv), Grid().Count)) : string.Join(",", Trace1.Select(t => InUnit(t.Dbuv)));
                if (which == "TRACE2") return Trace2.Count == 0 ? string.Join(",", Enumerable.Repeat(InUnit(NoDataDbuv), Math.Max(Trace1.Count, Grid().Count))) : string.Join(",", Trace2.Select(t => InUnit(t.Dbuv)));
                if (which == "TRACE3") return string.Join(",", Enumerable.Repeat(InUnit(NoDataDbuv), Math.Max(Trace1.Count, Grid().Count)));
                Reject(-224, "Illegal parameter value");
                return null;
            }
            // :INITiate:FSCan starts one scan sequence (the suite's log; the receiver's list: :INITiate{1:2}:FSCan)
            case "INIT:FSC":
                if (ScanNeverWritesTrace) return null;
                StartBusy(() => Scan(self));
                return null;
            // Presel Center: at the frequency of the selected marker; it does nothing below 3.6 GHz (the manual: an advisory, no action)
            case "POW:PCEN":
                if (PreselRefuses) { Reject(-221, "Settings conflict;Presel Center not available"); return null; }
                if (MarkerHz > 3.6e9) { PreselCentredHz = MarkerHz; PreselCentres++; }
                return null;
            case "POW:PADJ?": return E9(PreselCentredHz is null ? 0 : 0.1e6);

            // p.587: this writes the trace point by point. The list must be as long as the trace is NOW. A trace keeps the
            // length of the scan that last wrote it until a different scan runs: the lab's MXE refused a list that had the
            // length of the next scan with exactly this error (2026-10-20). An empty trace takes one value for each point
            // of the scan table.
            case "TRAC:FSC:DATA" or "TRAC:FSC":
            {
                var parts = arg.Split(',', StringSplitOptions.TrimEntries);
                if (parts.Length < 2 || !parts[0].Equals("TRACE1", StringComparison.OrdinalIgnoreCase)) { Reject(-224, "Illegal parameter value"); return null; }
                if (RefusesTraceWrite) { Reject(-221, "Settings conflict"); return null; }
                var values = new List<double>();
                foreach (var p in parts.Skip(1))
                {
                    if (!double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) { Reject(-121, "Invalid character in number"); return null; }
                    values.Add(v);
                }
                var frequencies = Trace1.Count > 0 ? Trace1.Select(t => t.Hz).ToList() : Grid();
                if (values.Count != frequencies.Count) { self.Errors.Enqueue("-222,\"Data out of range;Invalid list data\""); return null; }
                Trace1.Clear();
                for (var i = 0; i < frequencies.Count; i++) Trace1.Add((frequencies[i], values[i]));
                return null;
            }
            // p.587: the query lists the amplitudes of the trace, in the Y axis unit
            case "TRAC:FSC:DATA?" or "TRAC:FSC?":
                if (!arg.Trim().Equals("TRACE1", StringComparison.OrdinalIgnoreCase)) { Reject(-224, "Illegal parameter value"); return null; }
                return string.Join(",", Trace1.Select(t => InUnit(t.Dbuv)));

            case "INIT2:IMM" or "INIT2:REST":
                if (ScanNeverWritesTrace) return null;
                if (ScanLagFetches > 0) { _pendingScan = ScanLagFetches; return null; }
                StartBusy(() => Scan(self));
                return null;
            case "FETC:FSC2?":
                Finish(wait: false);
                // a continuous scan continues to sweep: the twin does one sweep for each fetch, at the present positions of the
                // simulated mast and turntable. In max hold the trace keeps the higher value at each point
                if (ScanRunning && ScanContinuous && !ScanNeverWritesTrace) { Scan(self, maxHold: TraceMode.StartsWith("MAXH", StringComparison.Ordinal)); SweepsHeld++; }
                if (_pendingScan > 0 && --_pendingScan == 0) { _pendingScan = -1; Scan(self); }
                if (Trace1.Count == 0) { Reject(-230, "Data corrupt or stale"); return null; }
                var sb = new StringBuilder();
                foreach (var (f, y) in Trace1) sb.Append(sb.Length == 0 ? "" : ",").Append(E9(f)).Append(',').Append(InUnit(y));
                return sb.ToString();

            // meters
            case "FREQ:CENT": if (Hz(arg) is { } c) MeterHz = c; else Reject(-224, "Illegal parameter value"); return null;
            case "FREQ:CENT?": return E9(MeterHz);
            case "BAND": if (Hz(arg) is { } b) MeterRbwHz = SnapRbw(b); else Reject(-224, "Illegal parameter value"); return null;
            case "BAND?": return E9(MeterRbwHz);
            case "POW:ATT":
                if (double.TryParse(arg, NumberStyles.Float, CultureInfo.InvariantCulture, out var ma) && ma is >= 0 and <= 70) MeterAttenuationDb = ma;
                else Reject(-222, "Data out of range");
                return null;
            case "POW:GAIN:STAT" or "POW:GAIN": MeterPreamp = Bool(arg); return null;   // the input of the meters: the preamp of the receiver itself (manual p.5864)
            case "POW:GAIN:STAT?" or "POW:GAIN?": return MeterPreamp ? "1" : "0";
            case "MET:ATT:AUTO" or "MET:GAIN:AUTO": return null;
            case "MET:DET:DWEL": MeterDwellS = Seconds(arg); return null;
            case "INIT:CONT": MetersContinuous = Bool(arg); return null;
            case "INIT:IMM" or "INIT:REST": StartBusy(MeasureMeters); return null;
            case "CALC:MET:POW?":
                Finish(wait: false);
                if (MetersContinuous) MeasureMeters(); // the meters are running: the level as it is now
                return string.Join(",", _meterValues.Select(InUnit));
        }
        for (var m = 1; m <= 3; m++)
        {
            var key = m == 1 ? "MET" : $"MET{m}";
            if (header == $"{key}:DET")
            {
                // the rules of the MXE: a maximum of two EMI detectors (QPE, EAV, RAV), and average never with them. The MXE refuses a selection against the rules with -221
                var want = Detector(arg);
                var others = MeterDetectors.Where((_, k) => k != m - 1).ToList();
                static bool Emi(string d) => d is "QPE" or "EAV" or "RAV";
                if ((Emi(want) && (others.Count(Emi) >= 2 || others.Contains("AVE"))) || (want == "AVE" && others.Any(Emi)))
                {
                    Reject(-221, "Settings conflict;detector not available with the other meters' detectors");
                    return null;
                }
                MeterDetectors[m - 1] = want;
                return null;
            }
            if (header == $"{key}:DET?") return MeterDetectors[m - 1];
        }

        // the scan table, ranges 1-10
        for (var r = 1; r <= 10; r++)
        {
            var key = r == 1 ? "FSC:SCAN" : $"FSC:SCAN{r}";
            if (!header.StartsWith(key + ":", StringComparison.Ordinal)) continue;
            var range = Ranges[r - 1];
            var rest = header[(key.Length + 1)..];
            switch (rest)
            {
                case "STAT": range.On = Bool(arg); range.EnforcePointLimit(); return null;
                case "STAT?": return range.On ? "1" : "0";
                case "STAR": if (Hz(arg) is { } s) range.StartHz = s; else Reject(-224, "Illegal parameter value"); range.EnforcePointLimit(); return null;
                case "STAR?": return E9(range.StartHz);
                case "STOP": if (Hz(arg) is { } p) range.StopHz = p; else Reject(-224, "Illegal parameter value"); range.EnforcePointLimit(); return null;
                case "STOP?": return E9(range.StopHz);
                case "BAND": if (Hz(arg) is { } w) range.RbwHz = SnapRbw(w); else Reject(-224, "Illegal parameter value"); return null;
                case "BAND?": return E9(range.RbwHz);
                // p.451: with the Scan Time & Points step control the step and dwell keys are greyed out (and the reverse is
                // also true), and their commands give a -221
                case "STEP":
                    if (StepControl == "STP") { Reject(-221, "Settings conflict; Function not available with Scan Time & Points"); return null; }
                    if (Hz(arg) is { } st && st > 0)
                    {
                        // p.459: in a smooth scan a step snaps to a whole number of sweep points, and the receiver reports this with a -221
                        if (ScanType == "SMO" && range.StopHz > range.StartHz)
                        {
                            var intervals = Math.Max(1, Math.Round((range.StopHz - range.StartHz) / st));
                            var snapped = (range.StopHz - range.StartHz) / intervals;
                            if (Math.Abs(snapped - st) > 1e-6 * st) Reject(-221, "Settings conflict");
                            range.StepHz = snapped;
                        }
                        else range.StepHz = st;
                    }
                    else Reject(-224, "Illegal parameter value");
                    range.EnforcePointLimit();
                    return null;
                case "STEP?": return E9(range.StepHz);
                case "STEP:AUTO": range.StepAuto = Bool(arg); return null;
                case "STEP:AUTO?": return range.StepAuto ? "1" : "0";
                case "RUL": { var rule = Upper4(arg); if (rule is "PRBW" or "LPCT") range.Rules = rule; else Reject(-224, "Illegal parameter value"); return null; }
                case "RUL?": return range.Rules;
                case "POIN":
                    if (StepControl != "STP") { Reject(-221, "Settings conflict; Function not available with Step Size & Dwell Time"); return null; }
                    if (int.TryParse(arg.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var points) && points >= 2 && range.StopHz > range.StartHz)
                    {
                        range.StepHz = (range.StopHz - range.StartHz) / (points - 1); // p.462: the step and the points are coupled
                        range.EnforcePointLimit();
                    }
                    else Reject(-222, "Data out of range");
                    return null;
                case "POIN?": return range.Points.ToString(CultureInfo.InvariantCulture);
                case "TIME":
                    if (StepControl == "STP") { Reject(-221, "Settings conflict; Function not available with Scan Time & Points"); return null; }
                    var t = Seconds(arg);
                    if (t is > 0 and <= 100) range.DwellS = t; else Reject(-222, "Data out of range");
                    return null;
                // p.457: with Dwell Time Auto the dwell for each point of a smooth scan follows its scan time (scan time / (points − 1))
                case "TIME?":
                    return E9(ScanType == "SMO" && range.DwellTimeAuto && range.Points > 1
                        ? (range.ScanTimeAuto ? range.AutoScanTimeS * AutoScanTimeFactor : range.ScanTimeS) / (range.Points - 1)
                        : range.DwellS);
                case "TIME:AUTO": // p.457: only a smooth scan has an auto dwell time — and a time domain scan accepted it on the lab's receiver (the suite's log, 2026-10-30); the lab's second MXE accepted OFF on a discrete range (2026-10-29)
                    if (range.Type == "DIS" && Bool(arg)) { Reject(-221, "Settings conflict; no Auto dwell time in a Discrete scan"); return null; }
                    range.DwellTimeAuto = range.ScanTimeAuto = Bool(arg); // p.458, p.461: "always coupled"
                    return null;
                case "TIME:AUTO?": return range.DwellTimeAuto ? "1" : "0";
                case "STIM":
                    if (StepControl != "STP") { Reject(-221, "Settings conflict; Function not available with Step Size & Dwell Time"); return null; }
                    var scanTime = Seconds(arg);
                    if (scanTime > 0 && scanTime <= (ScanType == "SMO" ? 4000 : 4e6) && range.Points > 1)
                    {
                        range.DwellS = scanTime / (range.Points - 1); // p.461: dwell time = scan time / (scan points − 1)
                        range.ScanTimeAuto = range.DwellTimeAuto = false; // p.461: always coupled
                        if (ScanType == "SMO" && scanTime < range.AutoScanTimeS * AutoScanTimeFactor * (1 - 1e-9)) MeasUncal = true;
                    }
                    else Reject(-222, "Data out of range");
                    return null;
                case "STIM?": return E9(ScanType == "SMO" && range.ScanTimeAuto ? range.AutoScanTimeS * AutoScanTimeFactor : range.ScanTimeS);
                case "STIM:AUTO": // p.461: only a smooth scan has an auto scan time
                    if (ScanType != "SMO") { Reject(-221, "Settings conflict; no Auto scan time in a Discrete scan"); return null; }
                    range.ScanTimeAuto = range.DwellTimeAuto = Bool(arg); // p.461: always coupled
                    return null;
                case "STIM:AUTO?": return range.ScanTimeAuto ? "1" : "0";
                case "INP:ATT":
                    if (double.TryParse(arg, NumberStyles.Float, CultureInfo.InvariantCulture, out var a) && a is >= 0 and <= 70) range.AttenuationDb = a;
                    else Reject(-222, "Data out of range");
                    return null;
                case "INP:ATT?": return E9(range.AttenuationDb);
                // p.467: the Autorange of the range (the receiver increases the attenuation and the preamp on an overload); OFF at preset
                case "INP:ATT:AUTO": range.AttenuationAuto = Bool(arg); return null;
                case "INP:ATT:AUTO?": return range.AttenuationAuto ? "1" : "0";
                case "POW:GAIN:AUTO": range.PreampAuto = Bool(arg); return null;
                case "POW:GAIN:AUTO?": return range.PreampAuto ? "1" : "0";
                case "POW:GAIN": range.Preamp = Bool(arg); return null;
                case "POW:GAIN?": return range.Preamp ? "1" : "0";
                // the preamp band of the range itself (FSCan:SCAN:POWer:GAIN:BAND in the manual; LOW at preset)
                case "POW:GAIN:BAND":
                    var rangeBand = Upper4(arg);
                    if (rangeBand is "FULL" or "LOW") { if (rangeBand == "LOW" || HasFullBandPreamp) range.PreampBand = rangeBand; }
                    else Reject(-224, "Illegal parameter value");
                    return null;
                case "POW:GAIN:BAND?": return range.PreampBand;
                case "FEED:PORT":
                    var rangePort = arg.Trim().ToUpperInvariant();
                    if (rangePort is "RFIN" or "RFIN2") range.Port = rangePort; else Reject(-221, "Settings conflict;option not installed");
                    return null;
                case "FEED:PORT?": return range.Port;
                // the scan type of each of ranges 2-10 (that of range 1 is FSC:SCAN:TYPE above)
                case "TYPE":
                {
                    var type = Upper4(arg);
                    if (type.StartsWith("TDO", StringComparison.Ordinal)) { if (!HasTimeDomain) { Reject(-241, "Hardware missing;Option not installed"); return null; } range.Type = "TDO"; }
                    else range.Type = type.Length >= 3 ? type[..3] : type;
                    return null;
                }
                case "TYPE?": return ScanTypeReply(range.Type);
            }
        }

        Reject(-113, "Undefined header");
        return null;
    }

    /// <summary>CONFigure:FSCan — the measurement preset: five ranges on, peak on trace 1, a smooth scan, continuous and running.</summary>
    private void Preset()
    {
        for (var i = 0; i < Ranges.Length; i++) Ranges[i] = new Range { On = i < 5 };
        TraceDetector = "POS";
        ScanType = "SMO";
        StepControl = "SDW";
        Sequence = "SCAN";
        ScanContinuous = true; // p.573: Preset ON
        ScanRunning = true;
        // the scan that the preset starts writes its trace: the trace has the length of the preset, not that of the next scan (the noise floor is used as its data)
        Trace1.Clear();
        foreach (var f in Grid()) Trace1.Add((f, NoiseFloorDbuv));
    }

    /// <summary>
    /// The settings that the manual shows as greyed out while a scan sequence runs (p.246 EMC standard, p.473 sequence,
    /// the scan type, control and sweep count, p.576 the single/continuous of the meters, and the settings of the scan
    /// table while two or more ranges run — the preset runs five). The twin always answers queries.
    /// </summary>
    private static bool BlockedWhileScanning(string header) =>
        !header.EndsWith('?') &&
        (header is "EMC:STAN" or "FSC:SEQ" or "FSC:SCAN:TYPE" or "FSC:SCAN:CONT" or "FSC:SWE:COUN" or "INIT:CONT" ||
         System.Text.RegularExpressions.Regex.IsMatch(header, @"^FSC:SCAN\d*:(STAT|STAR|STOP|BAND|STEP|TIME|TIME:AUTO|POIN|STIM|STIM:AUTO|INP:ATT|POW:GAIN|POW:GAIN:BAND|FEED:PORT|TYPE)$"));

    /// <summary>
    /// One scan of every range that is on: one reading for each step, with the detector of trace 1. In max hold (the trace
    /// is already on this grid) each point keeps the higher of the value that it held and the value that this sweep read.
    /// </summary>
    private void Scan(VirtualInstrument self, bool maxHold = false)
    {
        var on = Ranges.Where(r => r.On).ToList();
        // no range is on (the receiver set the only one to off): the lab's MXE ran for 96 s and queued no error. The
        // trace kept its previous frequencies, with every point at "no data" (2026-10-21)
        if (on.Count == 0)
        {
            for (var i = 0; i < Trace1.Count; i++) Trace1[i] = (Trace1[i].Hz, NoDataDbuv);
            ScansRun++;
            return;
        }
        var sweep = new List<(double Hz, double Dbuv)>();
        var sweep2 = new List<(double Hz, double Dbuv)>();
        foreach (var r in on)
        {
            if (!(r.StopHz > r.StartHz)) { self.Errors.Enqueue("-221,\"Settings conflict;stop frequency below start\""); return; }
            var n = r.Points;
            for (var i = 0; i < n; i++)
            {
                var f = r.StartHz + i * r.GridStepHz;
                sweep.Add((f, LevelDbuvAt(f, r.RbwHz, TraceDetectors[0]) + Ripple(f) + CorrectionDb));
                // trace 2 with its own detector on the same grid (a conducted prescan: peak on 1, average on 2)
                if (TraceUpdate[1]) sweep2.Add((f, LevelDbuvAt(f, r.RbwHz, TraceDetectors[1]) + Ripple(f) + CorrectionDb));
            }
            Overload(r.AttenuationDb, Emissions.Select(e => e.Hz).Where(f => f >= r.StartHz && f <= r.StopHz), r.RbwHz);
        }
        var sameGrid = maxHold && Trace1.Count == sweep.Count && Trace1.Zip(sweep).All(p => Math.Abs(p.First.Hz - p.Second.Hz) < 1);
        if (sameGrid)
            for (var i = 0; i < sweep.Count; i++) Trace1[i] = (sweep[i].Hz, Math.Max(Trace1[i].Dbuv, sweep[i].Dbuv));
        else
        {
            Trace1.Clear();
            Trace1.AddRange(sweep);
        }
        Trace2.Clear();
        Trace2.AddRange(sweep2);
        _emiMeasured = true;
        if (EmiSetsBit12) IntegrityEvent |= 4096; // the lab's receiver, after every EMI scan (the suite's logs)
        ScansRun++;
    }

    // ---- the Spectrum Analyzer application ----

    /// <summary>
    /// The swept SA measurement as Caffeinated EMC controls it (the commands of the X-Series Spectrum Analyzer mode):
    /// start/stop, the resolution and video bandwidths and their auto coupling, sweep points and time, the trace detector,
    /// attenuation, the preamp, the reference level, the trace types, the hold number, single/continuous, the read and
    /// the write of the trace. A sweep reads the spectrum through the RBW at every point. A hold keeps the higher value.
    /// A single measurement with a hold trace runs the hold number of sweeps. Continuous mode sweeps one time for each
    /// trace read (this is how the twin runs).
    /// </summary>
    private string? HandleAnalyzer(string header, string arg, Action<int, string> reject)
    {
        // a detector, a type, update and display for each trace: DETector:TRACe[1]|2|…|6, TRACe[1]|2|…|6:TYPE | UPDate | DISPlay (a missing suffix is 1)
        var tm = System.Text.RegularExpressions.Regex.Match(header, "^(DET:TRAC|TRAC)([2-6]?)(:TYPE|:UPD|:DISP)?([?]?)$");
        if (tm.Success && !(tm.Groups[1].Value == "TRAC" && tm.Groups[3].Value.Length == 0))
        {
            var n = tm.Groups[2].Value.Length == 0 ? 0 : tm.Groups[2].Value[0] - '1';
            var what = tm.Groups[1].Value == "DET:TRAC" ? "DET" : tm.Groups[3].Value;
            var q = tm.Groups[4].Value.Length > 0;
            switch (what)
            {
                case "DET":
                    if (q) return SaDetectors[n];
                    var det = Detector(arg);
                    SaDetectors[n] = det;
                    // the SA manual (Trace/Detector): with a CISPR detector (QPD, EAV, RAV) the analyzer has only that one detector.
                    // Every other active trace changes to it, "Detector <X> changed due to physical constraints". A CISPR detector
                    // that is already on an active trace also changes to the new detector
                    static bool Cispr(string d) => d is "QPE" or "EAV" or "RAV";
                    var forced = Enumerable.Range(0, SaDetectors.Length).Where(k => k != n && SaTraceUpdate[k] && SaDetectors[k] != det && (Cispr(det) || Cispr(SaDetectors[k]))).ToList();
                    foreach (var k in forced) SaDetectors[k] = det;
                    if (forced.Count > 0) DetectorsForced.Add($"Detector {string.Join(",", forced.Select(k => k + 1))} changed due to physical constraints");
                    return null;
                case ":TYPE":
                    if (q) return SaTraceTypes[n];
                    var type = Upper4(arg);
                    if (type is not ("WRIT" or "MAXH" or "MINH" or "AVER" or "BLAN")) { reject(-224, "Illegal parameter value"); return null; }
                    if (type != SaTraceTypes[n] && type != "WRIT") { SaTraces[n].Clear(); if (n == 0) SaHoldSweeps = 0; } // a hold starts again from empty
                    SaTraceTypes[n] = type;
                    return null;
                case ":UPD": if (q) return SaTraceUpdate[n] ? "1" : "0"; SaTraceUpdate[n] = Bool(arg); return null;
                case ":DISP": if (q) return SaTraceDisplay[n] ? "1" : "0"; SaTraceDisplay[n] = Bool(arg); return null;
            }
        }
        switch (header)
        {
            // SA manual p.393: Legacy (compatible) trace behaviour — a "single" Max Hold is one sweep and ignores the hold number; Mode Preset does not change it
            case "CONT:COMP:TRAC": CompatibleTrace = Bool(arg); return null;
            case "CONT:COMP:TRAC?": return CompatibleTrace ? "1" : "0";
            case "CONF:SAN":
                for (var ti = 0; ti < 6; ti++) { SaTraceTypes[ti] = "WRIT"; SaTraceUpdate[ti] = ti == 0; SaTraceDisplay[ti] = ti == 0; SaTraces[ti].Clear(); }
                SaHoldCount = 100; Continuous = true; SaMarkerOn = false; return null;
            case "CONF?": return "SAN";
            case "EMC:STAN": EmcStandard = Upper4(arg); return null;
            case "EMC:STAN?": return EmcStandard;
            case "FREQ:STAR": if (Hz(arg) is { } st) SaStartHz = st; else reject(-224, "Illegal parameter value"); return null;
            case "FREQ:STAR?": return E9(SaStartHz);
            case "FREQ:STOP": if (Hz(arg) is { } sp) SaStopHz = sp; else reject(-224, "Illegal parameter value"); return null;
            case "FREQ:STOP?": return E9(SaStopHz);
            // centre and span move start and stop together (a span of 0 is zero span)
            case "FREQ:CENT":
                if (Hz(arg) is { } ce) { var half = (SaStopHz - SaStartHz) / 2; SaStartHz = ce - half; SaStopHz = ce + half; } else reject(-224, "Illegal parameter value");
                return null;
            case "FREQ:CENT?": return E9((SaStartHz + SaStopHz) / 2);
            case "FREQ:SPAN":
                if (Hz(arg) is { } sw && sw >= 0) { var mid = (SaStartHz + SaStopHz) / 2; SaStartHz = mid - sw / 2; SaStopHz = mid + sw / 2; } else reject(-224, "Illegal parameter value");
                return null;
            case "FREQ:SPAN?": return E9(SaStopHz - SaStartHz);
            case "BAND": if (Hz(arg) is { } b) { SaRbwHz = SnapRbw(b); SaRbwAuto = false; } else reject(-224, "Illegal parameter value"); return null;
            case "BAND?": return E9(SaRbwHz);
            case "BAND:AUTO": SaRbwAuto = Bool(arg); return null;
            case "BAND:AUTO?": return SaRbwAuto ? "1" : "0";
            case "BAND:VID": if (Hz(arg) is { } vb) { SaVbwHz = vb; SaVbwAuto = false; } else reject(-224, "Illegal parameter value"); return null;
            case "BAND:VID?": return E9(SaVbwAuto ? SaRbwHz : SaVbwHz);
            case "BAND:VID:AUTO": SaVbwAuto = Bool(arg); return null;
            case "BAND:VID:AUTO?": return SaVbwAuto ? "1" : "0";
            case "SWE:POIN":
                if (int.TryParse(arg.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= MaxRangePoints) SaPoints = n;
                else reject(-222, "Data out of range");
                return null;
            case "SWE:POIN?": return SaPoints.ToString(CultureInfo.InvariantCulture);
            case "SWE:TIME":
                var t = Seconds(arg);
                if (!double.IsFinite(t) || t <= 0 || t > 4000) { reject(-222, "Data out of range"); return null; }
                SaSweepTimeS = t; SaSweepTimeAuto = false;
                SaMeasUncal = t < SaAutoSweepTimeS * (1 - 1e-9);
                return null;
            case "SWE:TIME?": return E9(SaSweepTimeAuto ? SaAutoSweepTimeS : SaSweepTimeS);
            case "SWE:TIME:AUTO": SaSweepTimeAuto = Bool(arg); if (SaSweepTimeAuto) SaMeasUncal = false; return null;
            case "SWE:TIME:AUTO?": return SaSweepTimeAuto ? "1" : "0";
            case "POW:ATT": var att = Seconds(arg); if (double.IsFinite(att) && att is >= 0 and <= 70) { SaAttenuationDb = att; SaAttenuationAuto = false; } else reject(-222, "Data out of range"); return null;
            case "POW:ATT?": return E9(SaAttenuationDb);
            case "POW:ATT:AUTO": SaAttenuationAuto = Bool(arg); return null;
            case "POW:GAIN:STAT" or "POW:GAIN": SaPreamp = Bool(arg); return null;
            case "POW:GAIN:STAT?" or "POW:GAIN?": return SaPreamp ? "1" : "0";
            case "DISP:TRAC:Y:SCAL:RLEV":
                // the lab's MXE (2026-10-22): it refused 100 dBµV at 0 dB of attenuation (-222, clipped to -20 dBm) and accepted it at 10 dB
                var rl = Seconds(arg);
                var rlMax = 87 + 2 * SaAttenuationDb;
                if (!double.IsFinite(rl)) reject(-224, "Illegal parameter value");
                else if (rl > rlMax) { SaReferenceLevelDbuv = rlMax; reject(-222, $"Data out of range;The value {(rl - 107).ToString("F2", CultureInfo.InvariantCulture)} was clipped to the maximum value of {(rlMax - 107).ToString("F0", CultureInfo.InvariantCulture)}."); }
                else SaReferenceLevelDbuv = rl; return null;
            case "DISP:TRAC:Y:SCAL:RLEV?": return E3(SaReferenceLevelDbuv);
            case "AVER:COUN":
                if (int.TryParse(arg.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var c) && c is >= 1 and <= 10000) SaHoldCount = c;
                else reject(-222, "Data out of range");
                return null;
            case "AVER:COUN?": return SaHoldCount.ToString(CultureInfo.InvariantCulture);
            case "AVER:TYPE":
                var avgType = Upper4(arg);
                if (avgType is "LOG" or "RMS" or "SCAL") SaAverageType = avgType; else reject(-224, "Illegal parameter value");
                return null;
            case "AVER:TYPE?": return SaAverageType;
            case "AVER:TYPE:AUTO": if (Bool(arg)) SaAverageType = "LOG"; return null;
            case "AVER:TCON" when !HasAverageMode:
            case "AVER:TCON?" when !HasAverageMode:
                reject(-113, "Undefined header"); // the lab's MXE (2026-10-23): the Swept SA has no Avg Mode key
                return null;
            case "AVER:TCON":
                var tcon = Upper4(arg);
                if (tcon.StartsWith("EXP", StringComparison.Ordinal) || tcon.StartsWith("REP", StringComparison.Ordinal)) SaAverageMode = tcon[..3];
                else reject(-224, "Illegal parameter value");
                return null;
            case "AVER:TCON?": return SaAverageMode;
            case "INIT:IMM" or "INIT:REST":
                // single: a hold trace runs the hold number of sweeps and stops; clear-write sweeps one time
                var sweeps = SaTraceTypes.Where((_, k) => SaTraceUpdate[k]).Any(x => x is "MAXH" or "MINH" or "AVER") ? SaHoldCount : 1;
                StartBusy(() => { for (var i = 0; i < sweeps; i++) SaSweep(); });
                return null;
            case "ABOR": Abort(); return null;
            case "TRAC:DATA" or "TRAC":
            {
                var parts = arg.Split(',', StringSplitOptions.TrimEntries);
                if (parts.Length < 2 || TraceNumber(parts[0]) is not { } wn) { reject(-224, "Illegal parameter value"); return null; }
                var values = new List<double>();
                foreach (var p in parts.Skip(1))
                {
                    if (!double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) { reject(-121, "Invalid character in number"); return null; }
                    values.Add(v);
                }
                if (values.Count != SaPoints) { reject(-222, "Data out of range;Invalid list data"); return null; }
                SaTraces[wn].Clear();
                SaTraces[wn].AddRange(values);
                return null;
            }
            case "TRAC:DATA?" or "TRAC?":
            {
                Finish(wait: false);
                if (TraceNumber(arg.Trim()) is not { } rn) { reject(-224, "Illegal parameter value"); return null; }
                // continuous: the analyzer continues to sweep — one sweep for each read, at the present position of the simulated positioner
                if (Continuous) { SaSweep(); SaSweepsHeld++; }
                var tr = SaTraces[rn];
                if (tr.Count == 0) return string.Join(",", Enumerable.Repeat(InUnit(NoDataDbuv), SaPoints));
                return string.Join(",", tr.Select(InUnit));
            }
            // marker 1: on (any mode except off), at a frequency, on a trace, its peak search and its reading
            case "CALC:MARK:MODE": SaMarkerOn = Upper4(arg) is not "OFF"; return null;
            case "CALC:MARK:MODE?": return SaMarkerOn ? "POS" : "OFF";
            case "CALC:MARK:TRAC":
                if (int.TryParse(arg.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var mt) && mt is >= 1 and <= 6) SaMarkerTrace = mt; else reject(-222, "Data out of range");
                return null;
            case "CALC:MARK:TRAC?": return SaMarkerTrace.ToString(CultureInfo.InvariantCulture);
            case "CALC:MARK:X":
                if (Hz(arg) is { } mx) { MarkerHz = Math.Clamp(mx, Math.Min(SaStartHz, SaStopHz), Math.Max(SaStartHz, SaStopHz)); SaMarkerOn = true; } else reject(-224, "Illegal parameter value");
                return null;
            case "CALC:MARK:X?": return E9(MarkerHz);
            case "CALC:MARK:Y?":
            {
                // the trace of the marker if a sweep wrote it; the spectrum at the marker before a sweep wrote it (the analyzer sweeps by itself)
                var tr = SaTraces[SaMarkerTrace - 1];
                if (tr.Count == 0) return InUnit(LevelDbuvAt(MarkerHz, SaRbwHz) + CorrectionDb);
                var i = Math.Clamp((int)Math.Round((MarkerHz - SaStartHz) / Math.Max(SaStepHz, 1e-9)), 0, tr.Count - 1);
                return InUnit(tr[i]);
            }
            case "CALC:MARK:MAX":
            {
                var tr = SaTraces[SaMarkerTrace - 1];
                if (tr.Count > 0) { MarkerHz = SaStartHz + PeakOf(tr) * SaStepHz; SaMarkerOn = true; }
                return null;
            }
            // Presel Center at the marker if it is on; if not, at the peak of trace 1 (the manual: a peak search first); it does nothing below 3.6 GHz
            case "POW:PCEN":
            {
                if (PreselRefuses) { reject(-221, "Settings conflict;Presel Center not available"); return null; }
                var at = SaMarkerOn ? MarkerHz : SaTraces[0].Count > 0 ? SaStartHz + PeakOf(SaTraces[0]) * SaStepHz : (SaStartHz + SaStopHz) / 2;
                if (at > 3.6e9) { PreselCentredHz = at; PreselCentres++; }
                return null;
            }
            case "POW:PADJ?": return E9(PreselCentredHz is null ? 0 : 0.1e6);
            default:
                reject(-113, "Undefined header");
                return null;
        }
    }

    /// <summary>"TRACE1" … "TRACE6" → 0 … 5; null for anything else.</summary>
    private static int? TraceNumber(string name)
    {
        var s = name.Trim().ToUpperInvariant();
        return s.Length == 6 && s.StartsWith("TRACE", StringComparison.Ordinal) && s[5] is >= '1' and <= '6' ? s[5] - '1' : null;
    }

    /// <summary>The point of the highest level of a trace.</summary>
    private static int PeakOf(List<double> trace)
    {
        var i = 0;
        for (var k = 1; k < trace.Count; k++) if (trace[k] > trace[i]) i = k;
        return i;
    }

    /// <summary>
    /// One sweep of the analyzer: the spectrum through the RBW at every point, kept in max hold if the trace type is max hold.
    /// In Avg Mode Repeat, the sweep first clears a hold that is at the hold number, and the hold starts again. This is the
    /// subject of the lab's list of 2026-10-23, item 3: the mode in which the receiver was left decides if a hold during
    /// a move is kept.
    /// </summary>
    private void SaSweep()
    {
        // in Avg Mode Repeat the analyzer clears the hold of trace 1 after each hold number of sweeps (the key, if the receiver has it)
        var holding = SaTraceTypes[0] == "MAXH" && SaTraceUpdate[0];
        if (holding && SaAverageMode == "REP" && SaHoldSweeps >= SaHoldCount) { SaTraces[0].Clear(); SaHoldSweeps = 0; SaHoldClears++; }
        if (holding) SaHoldSweeps++;
        // the analyzer sweeps every trace that updates with the detector of that trace: clear-write replaces the trace, a max hold keeps the higher value
        for (var t = 0; t < 6; t++)
        {
            if (!SaTraceUpdate[t] || SaTraceTypes[t] == "BLAN") continue;
            var detector = SaDetectors[t] is "NORM" or "SAMP" or "NEG" ? "POS" : SaDetectors[t];
            var trace = SaTraces[t];
            var hold = SaTraceTypes[t] == "MAXH" && trace.Count == SaPoints;
            var sweep = new List<double>(SaPoints);
            for (var i = 0; i < SaPoints; i++)
            {
                var f = SaStartHz + i * SaStepHz;
                // above 3.6 GHz the microwave preselector reads low unless it is centred near the point (as the meters do)
                var mistune = f > 3.6e9 && !(PreselCentredHz is { } c && Math.Abs(c - f) <= 1e6) ? PreselMistuneDb : 0;
                sweep.Add(LevelDbuvAt(f, SaRbwHz, detector) + Ripple(f) + CorrectionDb - mistune);
            }
            if (hold) for (var i = 0; i < SaPoints; i++) trace[i] = Math.Max(trace[i], sweep[i]);
            else { trace.Clear(); trace.AddRange(sweep); }
        }
        Overload(SaAttenuationDb, Emissions.Select(e => e.Hz).Where(f => f >= SaStartHz && f <= SaStopHz), SaRbwHz);
        if (AnalyzerSetsBit12) IntegrityEvent |= 4096;
        SaSweepsRun++;
    }

    private void MeasureMeters()
    {
        // above 3.6 GHz the microwave preselector reads low unless it is centred at this frequency (not more than a megahertz away)
        var mistune = MeterHz > 3.6e9 && !(PreselCentredHz is { } c && Math.Abs(c - MeterHz) <= 1e6) ? PreselMistuneDb : 0;
        _meterValues = MeterDetectors.Select(d => LevelDbuvAt(MeterHz, MeterRbwHz, d) + CorrectionDb - mistune).ToArray();
        Overload(MeterAttenuationDb, new[] { MeterHz }, MeterRbwHz);
        MeterMeasurements++;
    }

    // ---- header normalisation ----

    private static readonly Dictionary<string, string> Short = new(StringComparer.OrdinalIgnoreCase)
    {
        ["INSTRUMENT"] = "INST", ["SELECT"] = "SEL", ["FSCAN"] = "FSC", ["START"] = "STAR", ["BANDWIDTH"] = "BAND", ["BWIDTH"] = "BAND",
        ["INPUT"] = "INP", ["ATTENUATION"] = "ATT", ["POWER"] = "POW", ["DETECTOR"] = "DET", ["TRACE"] = "TRAC", ["FINAL"] = "FIN",
        ["DWELL"] = "DWEL", ["CALCULATE"] = "CALC", ["MARKER"] = "MARK", ["FUNCTION"] = "FUNC", ["MAMARKER"] = "MAM",
        ["INITIATE"] = "INIT", ["CONTINUOUS"] = "CONT", ["CONTROL"] = "CONT", ["COMPATIBLE"] = "COMP", ["IMMEDIATE"] = "IMM", ["RESTART"] = "REST",
        ["FORMAT"] = "FORM", ["CONFIGURE"] = "CONF", ["STANDARD"] = "STAN", ["SEQUENCE"] = "SEQ", ["SWEEP"] = "SWE",
        ["COUNT"] = "COUN", ["ABORT"] = "ABOR", ["UPDATE"] = "UPD", ["RULES"] = "RUL", ["DISPLAY"] = "DISP", ["METER"] = "MET", ["CENTER"] = "CENT", ["FETCH"] = "FETC",
        ["STATUS"] = "STAT", ["OPERATION"] = "OPER", ["CONDITION"] = "COND", ["SYSTEM"] = "SYST", ["ERROR"] = "ERR",
        ["FREQUENCY"] = "FREQ", ["STATE"] = "STAT", ["PCENTER"] = "PCEN", ["AUTO"] = "AUTO", ["CORRECTION"] = "CORR",
        ["QUESTIONABLE"] = "QUES", ["INTEGRITY"] = "INT", ["EVENT"] = "EVEN", ["POINTS"] = "POIN", ["STIME"] = "STIM",
        ["SANALYZER"] = "SAN", ["VIDEO"] = "VID", ["AVERAGE"] = "AVER", ["TCONTROL"] = "TCON", ["RLEVEL"] = "RLEV", ["SCALE"] = "SCAL",
        ["SIGNAL"] = "SIGN", ["UNCALIBRATED"] = "UNC", ["CALIBRATION"] = "CAL", ["EXPIRED"] = "EXP",
        ["RFPSELECTOR"] = "RFPS", ["PADJUST"] = "PADJ", ["MAXIMUM"] = "MAX", ["COUPLING"] = "COUP", ["NDEFAULT"] = "NDEF",
    };

    /// <summary>The nodes in brackets in the syntax of the manual, which a command is permitted to leave out ([:SENSe], [:RESolution], [:RF], [:WINDow], [:CURRent]).</summary>
    private static readonly HashSet<string> Optional = new(StringComparer.Ordinal) { "SENS", "RES", "RF", "WIND", "CURR" };

    /// <summary>":SENSe:FSCan:SCAN1:BANDwidth:RESolution 120 kHz" → ("FSC:SCAN:BAND", "120 kHz").</summary>
    public static (string Header, string Arg) Normalize(string command)
    {
        var c = command.Trim();
        var space = c.IndexOf(' ');
        var head = space < 0 ? c : c[..space];
        var arg = space < 0 ? "" : c[(space + 1)..].Trim();
        if (head.StartsWith('*')) return (head.ToUpperInvariant(), arg);
        var query = head.EndsWith('?');
        var nodes = head.TrimStart(':').TrimEnd('?').Split(':', StringSplitOptions.RemoveEmptyEntries)
                        .Select(NormalizeNode).Where(n => !Optional.Contains(n));
        return (string.Join(":", nodes) + (query ? "?" : ""), arg);
    }

    private static string NormalizeNode(string node)
    {
        var n = node.ToUpperInvariant();
        var digits = n.Length;
        while (digits > 0 && char.IsDigit(n[digits - 1])) digits--;
        var word = n[..digits];
        var suffix = n[digits..];
        word = Short.TryGetValue(word, out var s) ? s : word;
        if (word is "SENSE") word = "SENS";
        if (word is "RESOLUTION") word = "RES";
        if (word is "WINDOW") word = "WIND";
        if (word is "CURRENT") word = "CURR";
        if (suffix == "1") suffix = ""; // a missing suffix is 1
        return word + suffix;
    }

    // ---- arguments and replies ----

    private static bool Bool(string arg) => arg.Trim().ToUpperInvariant() is "1" or "ON";

    private static string Upper4(string arg) { var a = arg.Trim().ToUpperInvariant(); return a.Length > 4 ? a[..4] : a; }

    /// <summary>The receiver keeps the abbreviation: POSITIVE → POS, QPEAK → QPE, EAVERAGE → EAV.</summary>
    private static string Detector(string arg) { var a = arg.Trim().ToUpperInvariant(); return a.Length > 3 ? a[..3] : a; }

    private static double Seconds(string arg)
    {
        var parts = arg.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return double.NaN;
        var text = parts[0];
        var unit = parts.Length > 1 ? parts[1].ToUpperInvariant() : "";
        foreach (var u in new[] { "MS", "US", "S" })
            if (unit.Length == 0 && text.EndsWith(u, StringComparison.OrdinalIgnoreCase)) { unit = u; text = text[..^u.Length]; break; }
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return double.NaN;
        return unit switch { "MS" => v / 1e3, "US" => v / 1e6, _ => v };
    }

    /// <summary>"7320.162 MHZ", "7319162000 HZ", "30000000", "120kHz": the frequency in Hz; null if it is not a frequency.</summary>
    public static double? Hz(string arg)
    {
        var a = arg.Trim().ToUpperInvariant().Replace(" ", "");
        var scale = 1.0;
        foreach (var (u, f) in new[] { ("GHZ", 1e9), ("MHZ", 1e6), ("KHZ", 1e3), ("HZ", 1.0) })
            if (a.EndsWith(u, StringComparison.Ordinal)) { scale = f; a = a[..^u.Length]; break; }
        return double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v * scale : null;
    }

    // the X-Series reply style: always signed, fixed significant digits
    private static string E9(double v) => (v >= 0 ? "+" : "") + v.ToString("0.000000000E+00", CultureInfo.InvariantCulture);
    /// <summary>The reply style of Measure at Marker: five figures, unsigned ("5.3300E+01", the lab's receiver).</summary>
    private static string Mam(double v) => v.ToString("0.0000E+00", CultureInfo.InvariantCulture);
    private static string E3(double v) => (v >= 0 ? "+" : "") + v.ToString("0.000E+00", CultureInfo.InvariantCulture);
}
