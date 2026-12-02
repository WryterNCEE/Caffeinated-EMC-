using Caffeinated.Engine;
using Caffeinated.Data;
using System.Collections.ObjectModel;
using System.Globalization;
using Caffeinated.Core;
using Caffeinated.Drivers;

namespace Caffeinated.App;

/// <summary>A detector as a picker shows it.</summary>
public sealed record DetectorChoice(EmissionsDetector Value, string Label);

/// <summary>A scan type as a picker shows it.</summary>
public sealed record ScanTypeChoice(EmissionsScanType Value, string Label);

/// <summary>How a moving prescan moves, as a picker shows it.</summary>
public sealed record MotionChoice(EmissionsPrescanMotion Value, string Label);

/// <summary>Which internal preamp, as a picker shows it.</summary>
public sealed record PreampBandChoice(EmissionsPreampBand Value, string Label);
public sealed record PeakSelectionChoice(EmissionsPeakSelection Value, string Label);
public sealed record CouplingChoice(EmissionsInputCoupling Value, string Label);

/// <summary>One height or angle at which a prescan can stop, as a chip: on if the template lists it. The editor always offers the usual values; a typed value stays while it is on.</summary>
public sealed class ValueChip : ObservableObject
{
    private readonly Action<ValueChip> _toggled;
    public ValueChip(double value, string label, bool isStandard, Action<ValueChip> toggled)
    {
        Value = value;
        Label = label;
        IsStandard = isStandard;
        _toggled = toggled;
    }
    public double Value { get; }
    public string Label { get; }
    public bool IsStandard { get; }
    private bool _isSelected;
    public bool IsSelected { get => _isSelected; set { if (Set(ref _isSelected, value)) _toggled(this); } }
    /// <summary>Set from the text, and does not tell the editor (the text is the thing that changed).</summary>
    public void Follow(bool on) { if (_isSelected != on) { _isSelected = on; Raise(nameof(IsSelected)); } }
}

/// <summary>One cable loss or preamp gain that a band applies, by name.</summary>
public sealed class EmissionsFactorRow : ObservableObject
{
    private readonly Action _changed;
    public EmissionsFactorRow(string name, Action changed, Action<EmissionsFactorRow> remove)
    {
        _name = name;
        _changed = changed;
        RemoveCommand = new RelayCommand(() => remove(this));
    }

    private string _name;
    public string Name { get => _name; set { if (Set(ref _name, value)) _changed(); } }
    public RelayCommand RemoveCommand { get; }
}

/// <summary>One final measurement of a band: detector, limit line, dwell.</summary>
public sealed class EmissionsFinalRow : ObservableObject
{
    private readonly Action _changed;
    public EmissionsFinalRow(EmissionsFinal f, Action changed, Action<EmissionsFinalRow> remove)
    {
        _detector = f.Detector;
        _limitName = f.LimitName;
        _dwell = Num(f.DwellS);
        _changed = changed;
        RemoveCommand = new RelayCommand(() => remove(this));
    }

    private EmissionsDetector _detector;
    public EmissionsDetector Detector { get => _detector; set { if (Set(ref _detector, value)) _changed(); } }
    private string _limitName;
    public string LimitName { get => _limitName; set { if (Set(ref _limitName, value)) _changed(); } }
    private string _dwell;
    /// <summary>Seconds (CISPR 16-2-3: at least 1 s for quasi-peak).</summary>
    public string Dwell { get => _dwell; set { if (Set(ref _dwell, value)) _changed(); } }
    public RelayCommand RemoveCommand { get; }

    internal static string Num(double v) => v.ToString("G10", CultureInfo.InvariantCulture);
}

/// <summary>
/// One band as the editor shows it: the numbers in the units that a person reads from a standard (MHz, kHz, ms, dB), as
/// typed. Thus a value that is not fully typed gives a message, and no keystroke is lost; <see cref="ToBand"/> changes it back.
/// </summary>
public sealed class EmissionsBandEditor : ObservableObject
{
    private readonly Action _changed;

    /// <summary>The band as it was loaded: a field that does not apply in the mode of the band keeps this value if its box holds no number.</summary>
    private readonly EmissionsBand _was;

    public EmissionsBandEditor(EmissionsBand b, Action changed)
    {
        _was = b;
        _changed = () => { Raise(nameof(Subtitle)); Raise(nameof(ScanSummary)); changed(); };
        TdkWayCommand = new RelayCommand(() => { ScanType = EmissionsScanType.Analyzer; Sweeps = "5"; VbwKhz = ""; SweepTimeS = ""; });
        SteppedCommand = new RelayCommand(() => { ScanType = EmissionsScanType.Stepped; if (!TryNum(DwellMs, out var d) || d <= 0) DwellMs = "1"; });
        SweptCommand = new RelayCommand(() => { ScanType = EmissionsScanType.Swept; SweepTimeS = ""; });
        _name = b.Name;
        _startMhz = Num(b.StartHz / 1e6);
        _stopMhz = Num(b.StopHz / 1e6);
        _rbwKhz = Num(b.RbwHz / 1e3);
        _stepKhz = Num(b.StepHz / 1e3);
        _dwellMs = Num(b.DwellS * 1e3);
        _attenuationDb = Num(b.AttenuationDb);
        _internalPreamp = b.InternalPreamp;
        _internalPreampBand = b.InternalPreampBand;
        _referenceLevelDbuv = b.ReferenceLevelDbuv is { } rl ? Num(rl) : "";
        _antennaFactor = b.AntennaFactor;
        _scanLimit = b.ScanLimitName;
        _maxPeaks = b.MaxPeaks.ToString(CultureInfo.InvariantCulture);
        _excursionDb = Num(b.PeakExcursionDb);
        _thresholdDb = Num(b.PeakThresholdDb);
        _spacingKhz = Num(b.PeakSpacingHz / 1e3);
        _peakSelection = b.PeakSelection;
        _aboveNoiseDb = Num(b.PeakAboveNoiseDb);
        _nearLimitDb = Num(b.NearLimitDb);
        _inputCoupling = b.InputCoupling;
        _scanDetector = b.ScanDetector;
        _scanType = b.ScanType;
        _sweepTimeS = b.SweepTimeS > 0 ? Num(b.SweepTimeS) : "";
        _vbwKhz = b.VbwHz > 0 ? Num(b.VbwHz / 1e3) : "";
        _sweeps = b.SweepCount.ToString(CultureInfo.InvariantCulture);
        _recentre = b.RecentreFinals;
        _finalSpanKhz = b.FinalSpanHz > 0 ? Num(b.FinalSpanHz / 1e3) : "";
        _centrePreselector = b.CentrePreselector;
        _rfInputTwo = b.RfInput == 2;
        _longWithinDb = Num(b.LongDwellWithinDb);
        _longDwellS = Num(b.LongDwellS);
        _uncertaintyDb = b.UncertaintyDb is { } u ? Num(u) : "";
        foreach (var f in b.Factors) Factors.Add(new EmissionsFactorRow(f, _changed, RemoveFactor));
        foreach (var f in b.Finals) Finals.Add(new EmissionsFinalRow(f, _changed, RemoveFinal));
        AddFactorCommand = new RelayCommand(AddFactor, () => FactorToAdd.Trim().Length > 0);
        AddFinalCommand = new RelayCommand(AddFinal);
    }

    private string _name;
    public string Name { get => _name; set { if (Set(ref _name, value)) { Raise(nameof(Title)); _changed(); } } }
    private string _startMhz;
    public string StartMhz { get => _startMhz; set { if (Set(ref _startMhz, value)) { Raise(nameof(Title)); _changed(); } } }
    private string _stopMhz;
    public string StopMhz { get => _stopMhz; set { if (Set(ref _stopMhz, value)) { Raise(nameof(Title)); Raise(nameof(ReachesPreselector)); _changed(); } } }
    /// <summary>The band goes above 3.6 GHz, where the microwave preselector of the MXE is (Presel Center applies).</summary>
    public bool ReachesPreselector => double.TryParse(StopMhz, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && s > 3600;
    private string _rbwKhz;
    public string RbwKhz { get => _rbwKhz; set { if (Set(ref _rbwKhz, value)) _changed(); } }
    private string _stepKhz;
    public string StepKhz { get => _stepKhz; set { if (Set(ref _stepKhz, value)) _changed(); } }
    private string _dwellMs;
    public string DwellMs { get => _dwellMs; set { if (Set(ref _dwellMs, value)) _changed(); } }
    private string _attenuationDb;
    public string AttenuationDb { get => _attenuationDb; set { if (Set(ref _attenuationDb, value)) _changed(); } }
    private EmissionsDetector _scanDetector;
    public EmissionsDetector ScanDetector { get => _scanDetector; set { if (Set(ref _scanDetector, value)) _changed(); } }
    private EmissionsScanType _scanType;
    /// <summary>Stepped (a dwell at every step) or swept (one sweep across the band).</summary>
    public EmissionsScanType ScanType { get => _scanType; set { if (Set(ref _scanType, value)) { Raise(nameof(IsSwept)); Raise(nameof(IsAnalyzer)); _changed(); } } }
    /// <summary>Sweeps cover the band (swept or analyzer): the sweep time applies.</summary>
    public bool IsSwept => ScanType != EmissionsScanType.Stepped;
    /// <summary>The sweep of the Spectrum Analyzer application: the video bandwidth and the sweep count apply.</summary>
    public bool IsAnalyzer => ScanType == EmissionsScanType.Analyzer;
    private string _sweepTimeS;
    /// <summary>The sweep time of a swept or analyzer scan, s; empty = the receiver sets it (Sweep Time Auto stays on, TDK's way), and the run records the time that the receiver chose.</summary>
    public string SweepTimeS { get => _sweepTimeS; set { if (Set(ref _sweepTimeS, value ?? "")) { Raise(nameof(SweepTimeAuto)); _changed(); } } }
    /// <summary>The receiver sets the sweep time (an empty box): its own calibrated time, Sweep Time Auto on. The run says when that time is less than the minimum of CISPR 16-2-3 Table 1.</summary>
    public bool SweepTimeAuto
    {
        get => SweepTimeS.Trim().Length == 0;
        set
        {
            if (value) { SweepTimeS = ""; return; }
            if (SweepTimeS.Trim().Length > 0) return;
            // auto off: the minimum of CISPR 16-2-3 Table 1 for the band as typed, so that the box starts at a time that the plan accepts (1 s was less than the minimum below 30 MHz)
            var min = TryNum(StartMhz, out var a) && TryNum(StopMhz, out var o) && o > a ? EmissionsPlan.CisprMinimumScanTimeS(a * 1e6, o * 1e6) : 1;
            SweepTimeS = Num(Math.Max(Math.Ceiling(min * 10) / 10, 0.1));
        }
    }

    private bool _internalPreamp;
    /// <summary>The own preamp of the receiver is on for this band (the receiver corrects its gain internally).</summary>
    public bool InternalPreamp { get => _internalPreamp; set { if (Set(ref _internalPreamp, value)) _changed(); } }
    private EmissionsPreampBand _internalPreampBand;
    /// <summary>Which internal preamp: the full-band preamp (the default) or the low-band preamp, which stops at 3.6 GHz.</summary>
    public EmissionsPreampBand InternalPreampBand { get => _internalPreampBand; set { if (Set(ref _internalPreampBand, value)) _changed(); } }
    private string _referenceLevelDbuv;
    /// <summary>The reference level of an analyzer scan, dBµV; empty = TDK's 100 dBµV.</summary>
    public string ReferenceLevelDbuv { get => _referenceLevelDbuv; set { if (Set(ref _referenceLevelDbuv, value ?? "")) _changed(); } }
    private string _vbwKhz;
    /// <summary>The video bandwidth of an analyzer scan, kHz; empty = the analyzer's own coupling.</summary>
    public string VbwKhz { get => _vbwKhz; set { if (Set(ref _vbwKhz, value ?? "")) _changed(); } }
    private string _sweeps;
    /// <summary>An analyzer scan at a fixed position: the sweeps held (TDK's states: 5).</summary>
    public string Sweeps { get => _sweeps; set { if (Set(ref _sweeps, value ?? "")) _changed(); } }
    private string _finalSpanKhz;
    /// <summary>The finals of an analyzer band: the span to which the analyzer zooms around each emission, kHz; empty = twice the RBW (TDK's zoom).</summary>
    public string FinalSpanKhz { get => _finalSpanKhz; set { if (Set(ref _finalSpanKhz, value ?? "")) _changed(); } }
    private bool _rfInputTwo;
    /// <summary>The run measures the band on RF Input 2 of the receiver (TDK's 10 m chamber 30 MHz–1 GHz); off = RF Input 1.</summary>
    public bool RfInputTwo { get => _rfInputTwo; set { if (Set(ref _rfInputTwo, value)) _changed(); } }
    private bool _centrePreselector;
    /// <summary>Above 3.6 GHz: Presel Center one time per final before its measurement.</summary>
    public bool CentrePreselector { get => _centrePreselector; set { if (Set(ref _centrePreselector, value)) _changed(); } }
    private string _antennaFactor;
    public string AntennaFactor { get => _antennaFactor; set { if (Set(ref _antennaFactor, value)) _changed(); } }
    private string _scanLimit;
    public string ScanLimit { get => _scanLimit; set { if (Set(ref _scanLimit, value)) _changed(); } }
    private string _maxPeaks;
    public string MaxPeaks { get => _maxPeaks; set { if (Set(ref _maxPeaks, value)) _changed(); } }
    private string _excursionDb;
    public string ExcursionDb { get => _excursionDb; set { if (Set(ref _excursionDb, value)) _changed(); } }
    private string _thresholdDb;
    public string ThresholdDb { get => _thresholdDb; set { if (Set(ref _thresholdDb, value)) _changed(); } }
    private string _spacingKhz;
    /// <summary>0 = ten resolution bandwidths.</summary>
    public string SpacingKhz { get => _spacingKhz; set { if (Set(ref _spacingKhz, value)) _changed(); } }
    private EmissionsPeakSelection _peakSelection;
    /// <summary>Across the band off the noise floor (the default), or nearest the limit only.</summary>
    public EmissionsPeakSelection PeakSelection { get => _peakSelection; set { if (Set(ref _peakSelection, value)) { Raise(nameof(IsAcrossBand)); _changed(); } } }
    public bool IsAcrossBand => PeakSelection == EmissionsPeakSelection.AcrossBand;
    private string _aboveNoiseDb;
    /// <summary>Across the band: the minimum height of a peak above the noise floor of the trace, dB.</summary>
    public string AboveNoiseDb { get => _aboveNoiseDb; set { if (Set(ref _aboveNoiseDb, value ?? "")) _changed(); } }
    private string _nearLimitDb;
    /// <summary>Across the band: peaks that are this near to the limit get the first places, dB.</summary>
    public string NearLimitDb { get => _nearLimitDb; set { if (Set(ref _nearLimitDb, value ?? "")) _changed(); } }
    private EmissionsInputCoupling _inputCoupling;
    /// <summary>The RF coupling of the receiver for the band.</summary>
    public EmissionsInputCoupling InputCoupling { get => _inputCoupling; set { if (Set(ref _inputCoupling, value)) _changed(); } }
    private bool _recentre;
    /// <summary>The run tunes each final to the maximum of the emission, at not more than half a step from the prescan point.</summary>
    public bool RecentreFinals { get => _recentre; set { if (Set(ref _recentre, value)) _changed(); } }
    private string _longWithinDb;
    /// <summary>The run measures a final that is this near to its limit again for <see cref="LongDwellS"/>; 0 = never.</summary>
    public string LongDwellWithinDb { get => _longWithinDb; set { if (Set(ref _longWithinDb, value)) _changed(); } }
    private string _longDwellS;
    public string LongDwellS { get => _longDwellS; set { if (Set(ref _longDwellS, value)) _changed(); } }
    private string _uncertaintyDb;
    /// <summary>The lab's expanded uncertainty (k = 2), dB; empty = not stated.</summary>
    public string UncertaintyDb { get => _uncertaintyDb; set { if (Set(ref _uncertaintyDb, value)) _changed(); } }

    public ObservableCollection<EmissionsFactorRow> Factors { get; } = new();
    public ObservableCollection<EmissionsFinalRow> Finals { get; } = new();

    private string _factorToAdd = "";
    public string FactorToAdd { get => _factorToAdd; set => Set(ref _factorToAdd, value ?? ""); }
    public RelayCommand AddFactorCommand { get; }
    public RelayCommand AddFinalCommand { get; }

    private void AddFactor()
    {
        var name = FactorToAdd.Trim();
        if (name.Length == 0 || Factors.Any(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) return;
        Factors.Add(new EmissionsFactorRow(name, _changed, RemoveFactor));
        FactorToAdd = "";
        _changed();
    }

    private void RemoveFactor(EmissionsFactorRow row) { Factors.Remove(row); _changed(); }

    private void AddFinal()
    {
        // the usual next final: quasi-peak first, then CISPR average, compared with the scan limit
        var detector = Finals.Any(f => f.Detector == EmissionsDetector.QuasiPeak) ? EmissionsDetector.CisprAverage : EmissionsDetector.QuasiPeak;
        Finals.Add(new EmissionsFinalRow(new EmissionsFinal { Detector = detector, LimitName = ScanLimit, DwellS = 1 }, _changed, RemoveFinal));
        _changed();
    }

    private void RemoveFinal(EmissionsFinalRow row) { Finals.Remove(row); _changed(); }

    /// <summary>"30 MHz - 1 GHz · 30–1000 MHz": the line of the list for this band.</summary>
    public string Title => $"{(Name.Trim().Length > 0 ? Name.Trim() : AutoName ?? "(unnamed band)")} · {StartMhz}–{StopMhz} MHz";

    /// <summary>The name that a band gets from its range if none is typed: "30 MHz - 1 GHz"; null while the program cannot read the range.</summary>
    private string? AutoName =>
        TryNum(StartMhz, out var a) && TryNum(StopMhz, out var b) && b > a && a > 0 ? $"{EmissionsViewModel.FreqText(a * 1e6)} - {EmissionsViewModel.FreqText(b * 1e6)}" : null;

    /// <summary>The second line of the list card: RBW, step, points, how it scans, the finals. It comes from the values as typed; "…" while one value is not a number.</summary>
    public string Subtitle
    {
        get
        {
            var band = ToBand(new List<string>());
            if (band is null) return "a value is not a number: see the problems below";
            var s = EmiScanSettings.Of(band);
            var finals = band.Finals.Count == 0 ? "no finals" : string.Join(" + ", band.Finals.Select(f => EmissionsViewModel.Detector(f.Detector)).Distinct());
            return $"{band.RbwHz / 1e3:G6} kHz RBW · {band.StepHz / 1e3:G6} kHz step · {s.Points:N0} pts · {s.TypeText} · {finals}";
        }
    }

    /// <summary>What the scan of this band does, in one sentence, from the values as typed.</summary>
    public string ScanSummary
    {
        get
        {
            var band = ToBand(new List<string>());
            if (band is null) return "";
            var s = EmiScanSettings.Of(band);
            if (!(band.StopHz > band.StartHz) || !(band.StepHz > 0)) return "The stop must be above the start, and the step must be above zero.";
            var points = $"{s.Points:N0} points every {band.StepHz / 1e3:G6} kHz with a {band.RbwHz / 1e3:G6} kHz bandwidth";
            var minimum = band.MinimumSweepTimeS.ToString("G3", CultureInfo.InvariantCulture);
            // if the receiver sets the time, it is the own time of the receiver (auto, as TDK's states run it), and the run reads it back; if a time is given, the run asks for that time
            var sweep = s.SweepTimeAuto ? $"at the sweep time of the {(s.Analyzer ? "analyzer" : "receiver")} (auto; the run tells you if that time is below the {minimum} s of Table 1)"
                                        : $"in a minimum of {band.SweepTimeS.ToString("G3", CultureInfo.InvariantCulture)} s";
            return s.Analyzer
                ? $"The MXE's spectrum analyzer sweeps {points}. At a position, it does {s.SweepCount} sweep(s) {sweep} into max hold. " +
                  "On the move, it continues to sweep in max hold until the mast and turntable complete their travel. The finals of the band stay in the analyzer, and the analyzer zooms to each emission."
                : s.Swept
                ? $"The EMI receiver sweeps {points} one time, {sweep}. The receiver sees an emission only while the sweep passes it. On the move, it sweeps again and again in max hold."
                : $"The EMI receiver steps through {points}, with a dwell of {band.DwellS * 1e3:G4} ms at each point. This takes approximately {band.EstimatedScanS:F0} s for each polarisation at a position. This scan type is not for a prescan on the move.";
        }
    }

    /// <summary>Analyzer, 5 sweeps, the analyzer's own video bandwidth and sweep time (Sweep Time Auto): TDK's prescan on this receiver.</summary>
    public RelayCommand TdkWayCommand { get; }
    /// <summary>Stepped with a dwell at every step (the Discrete scan of the EMI receiver).</summary>
    public RelayCommand SteppedCommand { get; }
    /// <summary>The one sweep of the EMI receiver across the band (its Smooth scan).</summary>
    public RelayCommand SweptCommand { get; }

    /// <summary>The band, or null. If null, <paramref name="errors"/> contains every value that the program cannot read as a number.</summary>
    public EmissionsBand? ToBand(List<string> errors)
    {
        var b = $"band '{(Name.Trim().Length > 0 ? Name.Trim() : "(unnamed)")}'";
        var before = errors.Count;
        double Read(string text, string what, double scale)
        {
            if (TryNum(text, out var v)) return v * scale;
            errors.Add($"{b}: {what} '{text}' is not a number");
            return double.NaN;
        }
        // a box that does not apply in the mode of the band (disabled or hidden) never blocks Save: if there is no number there, the band keeps the loaded value
        double ReadIf(bool applies, string text, string what, double scale, double was) =>
            applies || TryNum(text, out _) ? Read(text, what, scale) : was;
        var band = new EmissionsBand
        {
            Name = Name.Trim(),
            StartHz = Read(StartMhz, "start (MHz)", 1e6),
            StopHz = Read(StopMhz, "stop (MHz)", 1e6),
            RbwHz = Read(RbwKhz, "RBW (kHz)", 1e3),
            StepHz = Read(StepKhz, "step (kHz)", 1e3),
            DwellS = ReadIf(ScanType == EmissionsScanType.Stepped, DwellMs, "dwell (ms)", 1e-3, _was.DwellS),
            AttenuationDb = Read(AttenuationDb, "attenuation (dB)", 1),
            InternalPreamp = InternalPreamp,
            InternalPreampBand = InternalPreampBand,
            ReferenceLevelDbuv = ReferenceLevelDbuv.Trim().Length == 0 ? null : ReadIf(IsAnalyzer, ReferenceLevelDbuv, "reference level (dBµV)", 1, _was.ReferenceLevelDbuv ?? EmissionsBand.DefaultReferenceLevelDbuv),
            ScanDetector = ScanDetector,
            ScanType = ScanType,
            SweepTimeS = SweepTimeS.Trim().Length == 0 ? 0 : ReadIf(IsSwept, SweepTimeS, "sweep time (s)", 1, _was.SweepTimeS),
            VbwHz = VbwKhz.Trim().Length == 0 ? 0 : ReadIf(IsAnalyzer, VbwKhz, "video bandwidth (kHz)", 1e3, _was.VbwHz),
            AntennaFactor = AntennaFactor.Trim(),
            Factors = Factors.Select(f => f.Name.Trim()).Where(n => n.Length > 0).ToList(),
            ScanLimitName = ScanLimit.Trim(),
            PeakExcursionDb = Read(ExcursionDb, "peak excursion (dB)", 1),
            PeakThresholdDb = ReadIf(!IsAcrossBand, ThresholdDb, "peak threshold (dB)", 1, _was.PeakThresholdDb),
            PeakSpacingHz = Read(SpacingKhz.Trim().Length == 0 ? "0" : SpacingKhz, "peak spacing (kHz)", 1e3),
            PeakSelection = PeakSelection,
            PeakAboveNoiseDb = ReadIf(IsAcrossBand, AboveNoiseDb, "peak height above the noise floor (dB)", 1, _was.PeakAboveNoiseDb),
            NearLimitDb = ReadIf(IsAcrossBand, NearLimitDb, "near the limit (dB)", 1, _was.NearLimitDb),
            InputCoupling = InputCoupling,
            RecentreFinals = RecentreFinals,
            FinalSpanHz = FinalSpanKhz.Trim().Length == 0 ? 0 : ReadIf(IsAnalyzer, FinalSpanKhz, "final span (kHz)", 1e3, _was.FinalSpanHz),
            CentrePreselector = CentrePreselector,
            RfInput = RfInputTwo ? 2 : 1,
            LongDwellWithinDb = Read(LongDwellWithinDb.Trim().Length == 0 ? "0" : LongDwellWithinDb, "long dwell within (dB)", 1),
            LongDwellS = Read(LongDwellS, "long dwell (s)", 1),
            UncertaintyDb = UncertaintyDb.Trim().Length == 0 ? null : Read(UncertaintyDb, "uncertainty (dB)", 1),
        };
        if (band.Name.Length == 0 && AutoName is { } auto) band.Name = auto; // no name: the band gets its name from its range
        if (int.TryParse(MaxPeaks.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var max)) band.MaxPeaks = max;
        else errors.Add($"{b}: max peaks '{MaxPeaks}' is not a whole number");
        if (int.TryParse(Sweeps.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var sweeps)) band.SweepCount = sweeps;
        else if (!IsAnalyzer) band.SweepCount = _was.SweepCount;
        else errors.Add($"{b}: sweeps '{Sweeps}' is not a whole number");
        if (band.VbwHz < 0) errors.Add($"{b}: the video bandwidth cannot be negative (empty = the analyzer's own)");
        if (band.FinalSpanHz < 0) errors.Add($"{b}: the final span cannot be negative (empty = twice the bandwidth)");
        if (band.LongDwellWithinDb < 0) errors.Add($"{b}: the long-dwell margin cannot be negative (0 = never measure again)");
        if (band.SweepTimeS < 0) errors.Add($"{b}: the sweep time cannot be negative (empty = the receiver's own, Sweep Time Auto)");
        if (band.UncertaintyDb is <= 0) errors.Add($"{b}: the uncertainty must be more than 0 dB, or empty when not stated");
        foreach (var f in Finals)
        {
            var dwell = Read(f.Dwell, $"final {EmissionsViewModel.Detector(f.Detector)} dwell (s)", 1);
            band.Finals.Add(new EmissionsFinal { Detector = f.Detector, LimitName = f.LimitName.Trim(), DwellS = dwell });
        }
        if (band.PeakSpacingHz < 0) errors.Add($"{b}: the peak spacing cannot be negative (0 = ten resolution bandwidths)");
        return errors.Count == before ? band : null;
    }

    /// <summary>A number as a person types it: "120", "0.5", "1e3", and also "0,5" where the comma is the decimal mark.</summary>
    public static bool TryNum(string text, out double value)
    {
        var t = (text ?? "").Trim();
        // one comma and no point is a decimal comma for every language of this PC (there are no thousands separators here)
        if (t.Count(c => c == ',') == 1 && !t.Contains('.')) t = t.Replace(',', '.');
        return (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
                double.TryParse(t, NumberStyles.Float, CultureInfo.CurrentCulture, out value)) && double.IsFinite(value);
    }

    private static string Num(double v) => EmissionsFinalRow.Num(Math.Round(v, 9));
}

/// <summary>
/// The emissions template editor: the identity of the template, its polarisations, and each band (range, receiver
/// settings, the antenna factor and the losses and gains that correct the reading, the limits and the finals).
/// While the operator types, it does the same plan check that the window and caffeinated-emissions do, with the
/// tables that CaffeinatedData holds.
/// </summary>
public sealed class EmissionsTemplateEditorViewModel : ObservableObject
{
    private readonly EmissionsTemplate _original;
    private readonly IReadOnlyDictionary<string, EmissionsFactor> _factors;
    private readonly IReadOnlyDictionary<string, LimitLine> _limits;
    private readonly EquipmentRegister? _equipment;
    private readonly IReadOnlyCollection<string> _takenNames;
    private bool _loading = true;

    public EmissionsTemplateEditorViewModel(EmissionsTemplate template, IReadOnlyDictionary<string, EmissionsFactor> factors,
                                            IReadOnlyDictionary<string, LimitLine> limits, IReadOnlyCollection<string>? takenNames = null,
                                            EquipmentRegister? equipment = null, IEnumerable<(string Name, string Description)>? reportTemplates = null)
    {
        _original = template;
        ReportPicks = new ReportPicksViewModel(template.ReportTemplates.ToList(), reportTemplates ?? Array.Empty<(string, string)>(), () => { if (!_loading) Changed(); });
        _factors = factors;
        _limits = limits;
        _equipment = equipment;
        _takenNames = takenNames ?? Array.Empty<string>();
        _name = template.Name;
        _standard = template.Standard;
        _distance = template.MeasurementDistance;
        _description = template.Description;
        _horizontal = template.Polarizations.Contains("H", StringComparer.OrdinalIgnoreCase);
        _vertical = template.Polarizations.Contains("V", StringComparer.OrdinalIgnoreCase);
        _allowLowAttenuation = template.AllowLowAttenuation;
        _maximise = template.MaximiseEachFinal;
        _autoMaximise = template.AutoMaximiseFinals;
        _mast = template.Mast;
        _turntable = template.Turntable;
        _limitPositioner = template.Positioner is not null;
        var p = template.Positioner ?? new EmissionsPositionerLimits();
        _mastMin = EmissionsFinalRow.Num(p.MastMinM);
        _mastMax = EmissionsFinalRow.Num(p.MastMaxM);
        _turnMin = p.TurntableMinDeg is { } lo ? EmissionsFinalRow.Num(lo) : "";
        _turnMax = p.TurntableMaxDeg is { } hi ? EmissionsFinalRow.Num(hi) : "";
        _mastSpeed = p.MastSpeed is { } ms ? ms.ToString(CultureInfo.InvariantCulture) : "";
        _turntableSpeed = p.TurntableSpeed is { } ts ? ts.ToString(CultureInfo.InvariantCulture) : "";
        _prescanHeights = string.Join(", ", template.PrescanHeightsM.Select(EmissionsFinalRow.Num));
        _prescanAngles = string.Join(", ", template.PrescanAnglesDeg.Select(EmissionsFinalRow.Num));
        _prescanMotion = template.PrescanMotion;
        AddHeightCommand = new RelayCommand(() => AddValue(true));
        AddAngleCommand = new RelayCommand(() => AddValue(false));
        SyncChips();

        // the signal paths of the equipment register first (a template should name these: a re-sweep never changes
        // them), then the tables; per-polarisation antenna factors ("<name> (H)", "<name> (V)") by the name that the template uses
        var paths = equipment?.Paths.Where(p => p.Active).ToList() ?? new List<SignalPath>();
        AntennaFactorNames = paths.Where(p => p.Kind == EmissionsFactorKind.AntennaFactor).Select(p => p.Name).OrderBy(n => n, StringComparer.CurrentCulture)
            .Concat(factors.Values.Where(f => f.Kind == EmissionsFactorKind.AntennaFactor)
                .Select(f => StripPolarization(f.Name)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.CurrentCulture))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        OtherFactorNames = paths.Where(p => p.Kind != EmissionsFactorKind.AntennaFactor).Select(p => p.Name).OrderBy(n => n, StringComparer.CurrentCulture)
            .Concat(factors.Values.Where(f => f.Kind != EmissionsFactorKind.AntennaFactor).Select(f => f.Name).OrderBy(n => n, StringComparer.CurrentCulture))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        LimitNames = limits.Keys.OrderBy(n => n, StringComparer.CurrentCulture).ToList();

        foreach (var b in template.Bands) Bands.Add(new EmissionsBandEditor(b, Changed));
        Selected = Bands.FirstOrDefault();

        Table4HeightsCommand = new RelayCommand(UseTable4Heights);
        TdkMotionCommand = new RelayCommand(() =>
        {
            // the prescan on the move through 1–4 m and a full turn, every band in the analyzer: this is what the lab's TDK programs do
            _loading = true;
            PrescanHeights = "1, 2, 3, 4";
            PrescanAngles = "0, 359";
            PrescanMotion = EmissionsPrescanMotion.Continuous;
            if (!LimitPositioner || TurntableMin.Trim().Length == 0 || TurntableMax.Trim().Length == 0)
            {
                LimitPositioner = true;
                if (!EmissionsBandEditor.TryNum(MastMin, out _)) MastMin = "1";
                if (!EmissionsBandEditor.TryNum(MastMax, out _)) MastMax = "4";
                if (TurntableMin.Trim().Length == 0) TurntableMin = "0";
                if (TurntableMax.Trim().Length == 0) TurntableMax = "359";
            }
            foreach (var b in Bands.Where(b => b.ScanType == EmissionsScanType.Stepped)) b.TdkWayCommand.Execute(null);
            _loading = false;
            Changed();
        });
        StandStillCommand = new RelayCommand(() => { _loading = true; PrescanHeights = ""; PrescanAngles = ""; _loading = false; Changed(); });
        AddBandCommand = new RelayCommand(() => AddBand(BandPreset));
        DuplicateCommand = new RelayCommand(Duplicate, () => Selected is not null);
        RemoveCommand = new RelayCommand(Remove, () => Selected is not null);
        UpCommand = new RelayCommand(() => Move(-1), () => Selected is not null && Bands.IndexOf(Selected) > 0);
        DownCommand = new RelayCommand(() => Move(1), () => Selected is not null && Bands.IndexOf(Selected) < Bands.Count - 1);
        _loading = false;
        Check();
    }

    /// <summary>The object that the operator edits, when it is not clearly the template itself ("a copy of the example; saved as the lab's own").</summary>
    public string Context { get; init; } = "";

    /// <summary>The lab's emissions report templates (Settings → Reports). The program writes the ticked templates adjacent to the record at close.</summary>
    public ReportPicksViewModel ReportPicks { get; }

    public IReadOnlyList<string> AntennaFactorNames { get; }
    public IReadOnlyList<string> OtherFactorNames { get; }
    public IReadOnlyList<string> LimitNames { get; }
    /// <summary>The detectors by their CISPR names, for the pickers.</summary>
    public IReadOnlyList<DetectorChoice> Detectors { get; } =
        EmissionsDetectors.All.Select(d => new DetectorChoice(d, EmissionsViewModel.Detector(d))).ToList();

    /// <summary>How the program suggests peaks, for the picker.</summary>
    public IReadOnlyList<PeakSelectionChoice> PeakSelections { get; } = new[]
    {
        new PeakSelectionChoice(EmissionsPeakSelection.AcrossBand, "Across the band"),
        new PeakSelectionChoice(EmissionsPeakSelection.NearLimit, "Nearest the limit only"),
    };

    /// <summary>AC or DC coupling, for the picker.</summary>
    public IReadOnlyList<CouplingChoice> Couplings { get; } = new[]
    {
        new CouplingChoice(EmissionsInputCoupling.Ac, "AC"),
        new CouplingChoice(EmissionsInputCoupling.Dc, "DC"),
    };
    /// <summary>Stepped or swept, for the picker.</summary>
    public IReadOnlyList<ScanTypeChoice> ScanTypes { get; } = new[]
    {
        new ScanTypeChoice(EmissionsScanType.Stepped, "Stepped (a dwell at every step)"),
        new ScanTypeChoice(EmissionsScanType.Swept, "Swept (the EMI receiver's one sweep)"),
        new ScanTypeChoice(EmissionsScanType.Analyzer, "Analyzer (sweeps into max hold)"),
    };
    /// <summary>The bandwidths of CISPR 16-1-1, kHz.</summary>
    public IReadOnlyList<string> RbwChoices { get; } = new[] { "0.2", "9", "120", "1000" };

    /// <summary>The two internal preamps of the MXE, for the picker: full band first, which is the default.</summary>
    public IReadOnlyList<PreampBandChoice> PreampBands { get; } = new[]
    {
        new PreampBandChoice(EmissionsPreampBand.Full, "full band (the default)"),
        new PreampBandChoice(EmissionsPreampBand.Low, "low band (to 3.6 GHz)"),
    };

    /// <summary>The bands from which a new band can start: the CISPR bands and their usual receiver settings.</summary>
    public IReadOnlyList<string> BandPresets { get; } = new[] { "30 MHz – 1 GHz", "1 – 6 GHz", "6 – 18 GHz", "150 kHz – 30 MHz", "9 – 150 kHz" };

    private string _bandPreset = "30 MHz – 1 GHz";
    /// <summary>The range and receiver settings from which Add band starts.</summary>
    public string BandPreset { get => _bandPreset; set => Set(ref _bandPreset, value ?? ""); }

    private string _name;
    public string Name { get => _name; set { if (Set(ref _name, value)) Changed(); } }
    private string _standard;
    public string Standard { get => _standard; set { if (Set(ref _standard, value)) Changed(); } }
    private string _distance;
    public string MeasurementDistance { get => _distance; set { if (Set(ref _distance, value)) Changed(); } }
    private string _description;
    public string Description { get => _description; set { if (Set(ref _description, value)) Changed(); } }
    private bool _horizontal;
    public bool Horizontal { get => _horizontal; set { if (Set(ref _horizontal, value)) Changed(); } }
    private bool _vertical;
    public bool Vertical { get => _vertical; set { if (Set(ref _vertical, value)) Changed(); } }
    private bool _allowLowAttenuation;
    public bool AllowLowAttenuation { get => _allowLowAttenuation; set { if (Set(ref _allowLowAttenuation, value)) Changed(); } }
    private bool _maximise;
    /// <summary>The operator maximises each final at a prompt, while the meters of the receiver are live (CISPR 32 C.3.4, ANSI C63.4 8.3.2.1).</summary>
    public bool MaximiseEachFinal { get => _maximise; set { if (Set(ref _maximise, value)) Changed(); } }
    private bool _autoMaximise;
    /// <summary>The run itself maximises each final (turntable, then mast, swept through the ranges of the template), TDK's way.</summary>
    public bool AutoMaximiseFinals { get => _autoMaximise; set { if (Set(ref _autoMaximise, value)) { Raise(nameof(PositionerSummary)); Changed(); } } }

    private IReadOnlyList<string> _mastNames = Array.Empty<string>(), _turntableNames = Array.Empty<string>();
    /// <summary>The masts and turntables of this station by name (the channels of the Positioner tab), for the pickers.</summary>
    public IReadOnlyList<string> MastNames { get => _mastNames; init { _mastNames = value; Check(); } }
    public IReadOnlyList<string> TurntableNames { get => _turntableNames; init { _turntableNames = value; Check(); } }

    private string _mast;
    /// <summary>The mast with which this test is measured, by the name that the station has for it ("3 m"); empty = the mast chosen in the Positioner tab.</summary>
    public string Mast { get => _mast; set { if (Set(ref _mast, value ?? "")) Changed(); } }
    private string _turntable;
    public string Turntable { get => _turntable; set { if (Set(ref _turntable, value ?? "")) Changed(); } }

    private bool _limitPositioner;
    /// <summary>The template has positioner limits (no run moves the mast or turntable yet; the mover reads them).</summary>
    public bool LimitPositioner { get => _limitPositioner; set { if (Set(ref _limitPositioner, value)) Changed(); } }
    private string _mastMin, _mastMax, _turnMin, _turnMax;
    public string MastMin { get => _mastMin; set { if (Set(ref _mastMin, value)) Changed(); } }
    public string MastMax { get => _mastMax; set { if (Set(ref _mastMax, value)) Changed(); } }
    public string TurntableMin { get => _turnMin; set { if (Set(ref _turnMin, value)) Changed(); } }
    public string TurntableMax { get => _turnMax; set { if (Set(ref _turnMax, value)) Changed(); } }

    private string _mastSpeed, _turntableSpeed;
    /// <summary>The speed setting of the controller for the mast in a run, 0–3 as typed; empty = the setting of the Positioner tab for the station (the lab's list of 2026-10-23, item 14).</summary>
    public string MastSpeed { get => _mastSpeed; set { if (Set(ref _mastSpeed, value ?? "")) Changed(); } }
    /// <summary>The same for the turntable.</summary>
    public string TurntableSpeed { get => _turntableSpeed; set { if (Set(ref _turntableSpeed, value ?? "")) Changed(); } }

    private string _prescanHeights, _prescanAngles;
    /// <summary>The mast heights (m) at which the run does a moving prescan, as typed: "1, 2, 3, 4". Empty with no angles = the run moves nothing.</summary>
    public string PrescanHeights { get => _prescanHeights; set { if (Set(ref _prescanHeights, value ?? "")) { SyncChips(); Changed(); } } }
    /// <summary>The turntable angles (°) of the prescan positions, as typed: "0, 90, 180, 270". If there is an angle, the turntable range is necessary.</summary>
    public string PrescanAngles { get => _prescanAngles; set { if (Set(ref _prescanAngles, value ?? "")) { SyncChips(); Changed(); } } }

    // ---- the heights and angles as chips: click to list a value, click again to drop it; the text behind them is what is saved ----

    /// <summary>The mast heights at which a prescan usually stops: every half metre of the 1–4 m that the standards explore.</summary>
    public static readonly double[] UsualHeightsM = { 1, 1.5, 2, 2.5, 3, 3.5, 4 };
    /// <summary>The turntable angles at which a prescan usually stops: every 45°, and 359 for a full turn on the move.</summary>
    public static readonly double[] UsualAnglesDeg = { 0, 45, 90, 135, 180, 225, 270, 315, 359 };

    public ObservableCollection<ValueChip> HeightChips { get; } = new();
    public ObservableCollection<ValueChip> AngleChips { get; } = new();
    private bool _syncingChips;

    private string _newHeight = "", _newAngle = "";
    /// <summary>A height that is not among the chips: the operator types it, then + (or Enter).</summary>
    public string NewHeight { get => _newHeight; set => Set(ref _newHeight, value ?? ""); }
    public string NewAngle { get => _newAngle; set => Set(ref _newAngle, value ?? ""); }
    public RelayCommand AddHeightCommand { get; }
    public RelayCommand AddAngleCommand { get; }

    /// <summary>The chips follow the text: the usual values are always offered, each other listed value is added as its own chip, and each chip is on if listed.</summary>
    private void SyncChips()
    {
        if (_syncingChips) return;
        _syncingChips = true;
        try
        {
            Sync(HeightChips, UsualHeightsM, PrescanHeights, " m", c => ChipToggled(HeightChips, heights: true));
            Sync(AngleChips, UsualAnglesDeg, PrescanAngles, "°", c => ChipToggled(AngleChips, heights: false));
        }
        finally { _syncingChips = false; }
    }

    private static void Sync(ObservableCollection<ValueChip> chips, double[] usual, string text, string unit, Action<ValueChip> toggled)
    {
        var listed = ParseList(text, "", new List<string>());
        var wanted = usual.Concat(listed).Distinct().OrderBy(v => v).ToList();
        // the collection is built again only if its values change; if not, each chip only follows
        if (!chips.Select(c => c.Value).SequenceEqual(wanted))
        {
            chips.Clear();
            foreach (var v in wanted) chips.Add(new ValueChip(v, EmissionsFinalRow.Num(v) + unit, usual.Contains(v), toggled));
        }
        foreach (var c in chips) c.Follow(listed.Any(v => Math.Abs(v - c.Value) < 1e-9));
    }

    /// <summary>A click on a chip: the text becomes the chips that are on; a typed value that is set to off is removed.</summary>
    private void ChipToggled(ObservableCollection<ValueChip> chips, bool heights)
    {
        if (_syncingChips) return;
        _syncingChips = true;
        try
        {
            var text = string.Join(", ", chips.Where(c => c.IsSelected).Select(c => c.Value).OrderBy(v => v).Select(EmissionsFinalRow.Num));
            if (heights) PrescanHeights = text; else PrescanAngles = text;
            foreach (var c in chips.Where(c => !c.IsStandard && !c.IsSelected).ToList()) chips.Remove(c);
        }
        finally { _syncingChips = false; }
    }

    private void AddValue(bool heights)
    {
        var typed = heights ? NewHeight : NewAngle;
        if (!EmissionsBandEditor.TryNum(typed, out var v)) return;
        var text = heights ? PrescanHeights : PrescanAngles;
        var listed = ParseList(text, "", new List<string>());
        if (!listed.Any(x => Math.Abs(x - v) < 1e-9)) listed.Add(v);
        var joined = string.Join(", ", listed.OrderBy(x => x).Select(EmissionsFinalRow.Num));
        if (heights) { PrescanHeights = joined; NewHeight = ""; } else { PrescanAngles = joined; NewAngle = ""; }
    }

    private EmissionsPrescanMotion _prescanMotion;
    /// <summary>Stop and scan at each position, or move through them continuously with the receiver in max hold.</summary>
    public EmissionsPrescanMotion PrescanMotion { get => _prescanMotion; set { if (Set(ref _prescanMotion, value)) Changed(); } }

    public RelayCommand Table4HeightsCommand { get; }
    /// <summary>The prescan TDK's way: on the move through mast 1, 2, 3, 4 m × turntable 0, 359°, with the receiver in max hold, and every stepped band changed to an analyzer band.</summary>
    public RelayCommand TdkMotionCommand { get; }
    /// <summary>No prescan positions: the operator sets the antenna by hand at each prompt.</summary>
    public RelayCommand StandStillCommand { get; }

    /// <summary>What the run will do with the mast and turntable, from the positions and motion as typed.</summary>
    public string PositionerSummary
    {
        get
        {
            var errors = new List<string>();
            var heights = ParseList(PrescanHeights, "heights", errors);
            var angles = ParseList(PrescanAngles, "angles", errors);
            if (errors.Count > 0) return "A height or an angle is not a number: see the problems below.";
            var finals = AutoMaximiseFinals ? " Then the run maximises each final: it sweeps the turntable and the mast (Maximise automatically)." : "";
            if (heights.Count == 0 && angles.Count == 0)
                return AutoMaximiseFinals
                    ? "The prescan moves nothing: before each scan it asks you to set the antenna, mast and turntable." + finals
                    : "The run moves nothing: before each scan it asks you to set the antenna, mast and turntable (use the Positioner tab to move them).";
            var t = new EmissionsTemplate { PrescanHeightsM = heights, PrescanAnglesDeg = angles, PrescanMotion = PrescanMotion };
            var where = t.DescribePrescanPositions();
            return PrescanMotion == EmissionsPrescanMotion.Continuous
                ? $"The run moves the mast and turntable continuously through {where}, with the receiver in max hold during all of the movement. Each final starts at the position where the run saw its emission highest."
                : $"The run moves the mast and turntable and scans at each of {t.PrescanPositions().Count} positions ({where}). It keeps the highest level. Each final starts at the position where the run found its emission highest.{finals}";
        }
    }

    private string _table4Note = "";
    /// <summary>What the Table 4 button did, or why it could not ("" = nothing yet).</summary>
    public string Table4Note { get => _table4Note; private set => Set(ref _table4Note, value); }

    /// <summary>
    /// Puts the recommended prescan heights of CISPR 16-2-3 Table 4 into the heights box: for the distance of the template
    /// (3 m or 10 m), the part of every band in 30 MHz–1 GHz, and every ticked polarisation. Says so if none applies.
    /// </summary>
    private void UseTable4Heights()
    {
        var errors = new List<string>();
        var t = Build(errors);
        var heights = t is null ? Array.Empty<double>() : EmissionsPlan.Table4HeightsM(t);
        if (heights.Count == 0)
        {
            Table4Note = EmissionsPlan.DistanceIn(MeasurementDistance) is not 3 and not 10
                ? "Table 4 gives prescan heights for 3 m and 10 m: the distance above is neither."
                : "Table 4 covers 30 MHz to 1 GHz: no band here is in that range (above 1 GHz, the antenna points at the source, CISPR 16-2-3 7.3.6.1).";
            return;
        }
        PrescanHeights = string.Join(", ", heights.Select(EmissionsFinalRow.Num));
        Table4Note = $"CISPR 16-2-3 Table 4 for {EmissionsPlan.DistanceIn(MeasurementDistance):G3} m, {string.Join(" and ", new[] { Horizontal ? "H" : null, Vertical ? "V" : null }.OfType<string>())}: {PrescanHeights} m.";
    }

    /// <summary>The two ways in which a moving prescan moves, for the picker.</summary>
    public IReadOnlyList<MotionChoice> MotionChoices { get; } = new[]
    {
        new MotionChoice(EmissionsPrescanMotion.Positions, "Stop at each position — one scan each, the maximum kept"),
        new MotionChoice(EmissionsPrescanMotion.Continuous, "Move through them continuously — the receiver in max hold (swept or analyzer bands)"),
    };

    /// <summary>A list of numbers as typed ("1, 2, 3", "0 90 180"); text that the program cannot read as a number goes to <paramref name="errors"/>.</summary>
    public static List<double> ParseList(string text, string what, List<string> errors)
    {
        var values = new List<double>();
        foreach (var part in (text ?? "").Split(new[] { ',', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (EmissionsBandEditor.TryNum(part, out var v)) values.Add(v);
            else errors.Add($"{what}: '{part}' is not a number");
        }
        return values;
    }

    public ObservableCollection<EmissionsBandEditor> Bands { get; } = new();
    private EmissionsBandEditor? _selected;
    public EmissionsBandEditor? Selected { get => _selected; set { if (Set(ref _selected, value)) { Raise(nameof(SelectedChain)); UiThread.Post(System.Windows.Input.CommandManager.InvalidateRequerySuggested); } } }

    public RelayCommand AddBandCommand { get; }
    public RelayCommand DuplicateCommand { get; }
    public RelayCommand RemoveCommand { get; }
    public RelayCommand UpCommand { get; }
    public RelayCommand DownCommand { get; }

    public ObservableCollection<string> Problems { get; } = new();
    public ObservableCollection<string> Warnings { get; } = new();
    /// <summary>The problems, then the warnings, one line each (the list of the footer).</summary>
    public ObservableCollection<ReadinessItem> Issues { get; } = new();
    public int ProblemCount => Problems.Count;
    public int WarningCount => Warnings.Count;
    public bool HasIssues => Issues.Count > 0;

    private PositionerFacts _positionerPicture = PositionerFacts.Default;
    /// <summary>The mast and turntable as the template moves them: the prescan heights and angles, the permitted ranges.</summary>
    public PositionerFacts PositionerPicture { get => _positionerPicture; private set => Set(ref _positionerPicture, value); }

    /// <summary>The corrections of the chosen band as a chain of boxes: antenna factor, each table, the receiver.</summary>
    public CorrectionChain? SelectedChain => Selected is { } b ? ChainOf(b) : null;

    private CorrectionChain ChainOf(EmissionsBandEditor b)
    {
        CorrectionNode Node(string role, string name)
        {
            name = name.Trim();
            if (name.Length == 0) return new CorrectionNode(role, "—", "none named", false, $"{role}: no table named");
            if (_equipment?.PathNamed(name) is { } path)
            {
                var cal = path.Current;
                var found = cal is not null && _factors.ContainsKey(cal.Table);
                return new CorrectionNode(role, name, cal is null ? "no current calibration" : found ? $"cal {cal.MeasuredOn:yyyy-MM-dd}" : "table missing", found,
                    $"{name}\nsignal path of the equipment register{(cal is null ? ", no current calibration" : $", calibration of {cal.MeasuredOn:yyyy-MM-dd} in table '{cal.Table}'")}");
            }
            var known = _factors.ContainsKey(name) || _factors.ContainsKey($"{name} (H)") || _factors.ContainsKey($"{name} (V)");
            return new CorrectionNode(role, name, known ? "in CaffeinatedData" : "missing from CaffeinatedData", known, $"{name}\n{(known ? "a table in CaffeinatedData" : "not in CaffeinatedData: use Import TDK… to import it")}");
        }
        var nodes = new List<CorrectionNode> { Node("ANTENNA", b.AntennaFactor) };
        foreach (var f in b.Factors)
        {
            var name = f.Name.Trim();
            var kind = _equipment?.PathNamed(name)?.Kind ?? (_factors.TryGetValue(name, out var ff) ? ff.Kind : (EmissionsFactorKind?)null);
            var role = kind switch
            {
                EmissionsFactorKind.PreampGain => "PREAMP −",
                EmissionsFactorKind.CableLoss => "CABLE +",
                EmissionsFactorKind.AntennaFactor => "ANTENNA",
                null => "TABLE",
                _ => EmissionsFactorKinds.Describe(kind.Value).ToUpperInvariant() + " +",
            };
            nodes.Add(Node(role, name));
        }
        nodes.Add(new CorrectionNode("RECEIVER", "MXE", "as set on the Analyzer tab", true, "The receiver: its settings for this band are on the Analyzer tab"));
        return new CorrectionChain("", nodes);
    }

    private void UpdatePictures()
    {
        var none = new List<string>();
        var heights = ParseList(PrescanHeights, "", none);
        var angles = ParseList(PrescanAngles, "", none);
        var lo = EmissionsBandEditor.TryNum(MastMin, out var mn) ? mn : EmissionsPositionerLimits.MastFloorM;
        var hi = EmissionsBandEditor.TryNum(MastMax, out var mx) ? mx : EmissionsPositionerLimits.MastCeilingM;
        double? tlo = EmissionsBandEditor.TryNum(TurntableMin, out var a) ? a : null;
        double? thi = EmissionsBandEditor.TryNum(TurntableMax, out var z) ? z : null;
        PositionerPicture = new PositionerFacts(heights, angles, Math.Min(lo, hi), Math.Max(lo, hi), tlo, thi);
        Raise(nameof(SelectedChain));
    }

    private bool _hasInputErrors;
    private bool _isDirty;
    public bool IsDirty { get => _isDirty; private set => Set(ref _isDirty, value); }

    private string _verdict = "";
    /// <summary>A few words about the plan: ready, or what the lines below prevent (the counters say how many).</summary>
    public string Verdict { get => _verdict; private set => Set(ref _verdict, value); }

    private string _verdictDetail = "";
    /// <summary>The tooltip of the verdict: the basis of the verdict.</summary>
    public string VerdictDetail { get => _verdictDetail; private set => Set(ref _verdictDetail, value); }

    /// <summary>A name, no value that is not a number, a minimum of one band and one polarisation. Plan problems (a table not imported yet) do not block a save: the run refuses them.</summary>
    public bool CanSave => !_hasInputErrors && Name.Trim().Length > 0 && !NameTaken && Bands.Count > 0 && (Horizontal || Vertical);

    /// <summary>Another template has this name, or a name that saves to the same file ("A/B" and "A_B"): the editor finds this here, before it closes with the edits.</summary>
    public bool NameTaken => _takenNames.Any(t => string.Equals(CaffeinatedDataLayout.SafeFile(t.Trim()), CaffeinatedDataLayout.SafeFile(Name.Trim()), StringComparison.OrdinalIgnoreCase));

    /// <summary>The problems a run would refuse (the plan's), after a save the window confirms.</summary>
    public IReadOnlyList<string> PlanProblems { get; private set; } = Array.Empty<string>();

    private void Changed()
    {
        if (_loading) return;
        IsDirty = true;
        Raise(nameof(PositionerSummary));
        Raise(nameof(IsMoving));
        Check();
    }

    /// <summary>The template lists prescan positions: the run will move the mast and turntable.</summary>
    public bool IsMoving => PrescanHeights.Trim().Length > 0 || PrescanAngles.Trim().Length > 0;

    private void Check()
    {
        Problems.Clear();
        Warnings.Clear();
        var errors = new List<string>();
        var t = Build(errors);
        _hasInputErrors = errors.Count > 0;
        foreach (var e in errors) Problems.Add(e);
        if (Name.Trim().Length == 0) Problems.Add("the template must have a name");
        else if (NameTaken) Problems.Add($"another template is already called '{Name.Trim()}', or saves to the same file name");
        if (!Horizontal && !Vertical) Problems.Add("measure a minimum of one polarisation");
        if (Bands.Count == 0) Problems.Add("add a minimum of one band");

        PlanProblems = Array.Empty<string>();
        if (t is not null)
        {
            var plan = EmissionsPlan.Check(t, _factors, _limits, _equipment);
            PlanProblems = plan.Problems.ToList();
            foreach (var p in plan.Problems) if (!Problems.Contains(p)) Problems.Add(p);
            foreach (var w in plan.Warnings) Warnings.Add(w);
            // a name that this station does not have is not an error (the template can be for a different station), but the editor says it
            if (t.Mast.Length > 0 && MastNames.Count > 0 && !MastNames.Contains(t.Mast, StringComparer.OrdinalIgnoreCase))
                Warnings.Add($"this station has no mast named '{t.Mast}' (it has {string.Join(", ", MastNames.Select(n => $"'{n}'"))})");
            if (t.Turntable.Length > 0 && TurntableNames.Count > 0 && !TurntableNames.Contains(t.Turntable, StringComparer.OrdinalIgnoreCase))
                Warnings.Add($"this station has no turntable named '{t.Turntable}' (it has {string.Join(", ", TurntableNames.Select(n => $"'{n}'"))})");
        }
        Issues.Clear();
        foreach (var p in Problems) Issues.Add(ReadinessItem.Of(IssueSeverity.Error, p));
        foreach (var w in Warnings) Issues.Add(ReadinessItem.Of(IssueSeverity.Warning, w));
        (Verdict, VerdictDetail) = !CanSave ? ("Not ready to save", "The lines below prevent a save: correct them first.")
            : PlanProblems.Count > 0 ? ("Saves, but a run would refuse it", "You can save the template and complete it later (for example, when a table is not imported). Run refuses the template until you correct the problems below.")
            : Warnings.Count > 0 ? ("Ready to run", "Read the warnings below before you start a run: they go on the record.")
            : ("Ready to run", "Every table is in CaffeinatedData and covers its band.");
        Raise(nameof(CanSave)); Raise(nameof(ProblemCount)); Raise(nameof(WarningCount)); Raise(nameof(HasIssues));
        UpdatePictures();
        UiThread.Post(System.Windows.Input.CommandManager.InvalidateRequerySuggested);
    }

    /// <summary>The template as edited (the same Id: a save replaces the template from which it came).</summary>
    public EmissionsTemplate? Build(List<string> errors)
    {
        var t = new EmissionsTemplate
        {
            Schema = EmissionsTemplate.CurrentSchema,
            Id = _original.Id,
            Name = Name.Trim(),
            Standard = Standard.Trim(),
            MeasurementDistance = MeasurementDistance.Trim(),
            Description = Description.Trim(),
            Polarizations = new[] { Horizontal ? "H" : null, Vertical ? "V" : null }.OfType<string>().ToList(),
            AllowLowAttenuation = AllowLowAttenuation,
            MaximiseEachFinal = MaximiseEachFinal,
            AutoMaximiseFinals = AutoMaximiseFinals,
            Mast = Mast.Trim(),
            Turntable = Turntable.Trim(),
            PrescanHeightsM = ParseList(PrescanHeights, "prescan mast heights (m)", errors),
            PrescanAnglesDeg = ParseList(PrescanAngles, "prescan turntable angles (°)", errors),
            PrescanMotion = PrescanMotion,
            ReportTemplates = ReportPicks.Selected.ToList(),
        };
        foreach (var b in Bands)
            if (b.ToBand(errors) is { } band) t.Bands.Add(band);
        // the positioner block exists if the template limits the moves, or names a speed (with only a speed, the block keeps the 1–4 m of the mast and no turntable range)
        if (LimitPositioner || MastSpeed.Trim().Length > 0 || TurntableSpeed.Trim().Length > 0)
        {
            var p = new EmissionsPositionerLimits();
            if (LimitPositioner)
            {
                if (EmissionsBandEditor.TryNum(MastMin, out var lo)) p.MastMinM = lo; else errors.Add($"positioner: mast minimum '{MastMin}' is not a number");
                if (EmissionsBandEditor.TryNum(MastMax, out var hi)) p.MastMaxM = hi; else errors.Add($"positioner: mast maximum '{MastMax}' is not a number");
                if (TurntableMin.Trim().Length > 0)
                {
                    if (EmissionsBandEditor.TryNum(TurntableMin, out var tlo)) p.TurntableMinDeg = tlo; else errors.Add($"positioner: turntable minimum '{TurntableMin}' is not a number");
                }
                if (TurntableMax.Trim().Length > 0)
                {
                    if (EmissionsBandEditor.TryNum(TurntableMax, out var thi)) p.TurntableMaxDeg = thi; else errors.Add($"positioner: turntable maximum '{TurntableMax}' is not a number");
                }
            }
            // the speeds: a whole number 0–3 (the plan says when it is out of this range), empty = the setting of the station
            foreach (var (axis, text, set) in new (string, string, Action<int>)[] { ("mast", MastSpeed, v => p.MastSpeed = v), ("turntable", TurntableSpeed, v => p.TurntableSpeed = v) })
            {
                if (text.Trim().Length == 0) continue;
                if (int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var speed)) set(speed);
                else errors.Add($"positioner: {axis} speed '{text}' is not a whole number (0 slowest … 3 fastest)");
            }
            t.Positioner = p;
        }
        return errors.Count == 0 ? t : null;
    }

    /// <summary>The edited template; call only when <see cref="CanSave"/>.</summary>
    public EmissionsTemplate Edited() => Build(new List<string>()) ?? throw new InvalidOperationException("the template has values that are not numbers");

    // ---- the band list ----

    private void AddBand(string preset)
    {
        // a new band keeps the chain that the last band used (the same antenna and cables are the usual case), and gets the
        // receiver settings of a preset: CISPR 16-1-1 bandwidths, a step of half the bandwidth, 10 dB of attenuation
        var from = Selected ?? Bands.LastOrDefault();
        // the names of the chain come directly from the row: a number typed incorrectly in a different box of that band does not lose them now
        var band = new EmissionsBand
        {
            AntennaFactor = from?.AntennaFactor.Trim() ?? "",
            Factors = from?.Factors.Select(f => f.Name.Trim()).Where(n => n.Length > 0).ToList() ?? new List<string>(),
            ScanLimitName = from?.ScanLimit.Trim() ?? "",
        };
        (band.Name, band.StartHz, band.StopHz, band.RbwHz, band.StepHz) = preset switch
        {
            "1 – 6 GHz" => ("1 - 6 GHz", 1e9, 6e9, 1e6, 500e3),
            "6 – 18 GHz" => ("6 - 18 GHz", 6e9, 18e9, 1e6, 500e3),
            "150 kHz – 30 MHz" => ("150 kHz - 30 MHz", 150e3, 30e6, 9e3, 4.5e3),
            "9 – 150 kHz" => ("9 - 150 kHz", 9e3, 150e3, 200, 100),
            _ => ("30 MHz - 1 GHz", 30e6, 1e9, 120e3, 60e3),
        };
        // above 1 GHz the standards judge peak and average (CISPR 32, FCC 15.35(b)); below it, quasi-peak
        if (band.StartHz >= 1e9)
        {
            band.Finals.Add(new EmissionsFinal { Detector = EmissionsDetector.Peak, LimitName = band.ScanLimitName, DwellS = 1 });
            band.Finals.Add(new EmissionsFinal { Detector = EmissionsDetector.CisprAverage, LimitName = band.ScanLimitName, DwellS = 1 });
        }
        else band.Finals.Add(new EmissionsFinal { Detector = EmissionsDetector.QuasiPeak, LimitName = band.ScanLimitName, DwellS = 1 });
        var editor = new EmissionsBandEditor(band, Changed);
        Bands.Insert(from is null ? Bands.Count : Bands.IndexOf(from) + 1, editor);
        Selected = editor;
        Changed();
    }

    private void Duplicate()
    {
        if (Selected is not { } s) return;
        var errors = new List<string>();
        var band = s.ToBand(errors);
        if (band is null) return; // a band with a value that is not a number: correct it first, the message says which value
        band.Name += " (copy)";
        var editor = new EmissionsBandEditor(band, Changed);
        Bands.Insert(Bands.IndexOf(s) + 1, editor);
        Selected = editor;
        Changed();
    }

    private void Remove()
    {
        if (Selected is not { } s) return;
        var i = Bands.IndexOf(s);
        Bands.Remove(s);
        Selected = Bands.Count == 0 ? null : Bands[Math.Min(i, Bands.Count - 1)];
        Changed();
    }

    private void Move(int by)
    {
        if (Selected is not { } s) return;
        var i = Bands.IndexOf(s);
        var j = i + by;
        if (j < 0 || j >= Bands.Count) return;
        Bands.Move(i, j);
        Changed();
    }

    public static string StripPolarization(string name)
    {
        foreach (var suffix in new[] { " (H)", " (V)" })
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return name[..^suffix.Length];
        return name;
    }
}
