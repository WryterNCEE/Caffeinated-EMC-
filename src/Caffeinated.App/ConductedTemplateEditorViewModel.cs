using System.Collections.ObjectModel;
using System.Globalization;
using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Engine;

namespace Caffeinated.App;

/// <summary>A conducted scan type as a picker shows it.</summary>
public sealed record ConductedScanTypeChoice(ConductedScanType Value, string Label);

/// <summary>
/// One range as the editor shows it: the numbers as typed, in the units that a person reads from a standard (MHz, kHz,
/// ms, dB). Thus a half-typed value is a message and not a lost keystroke; <see cref="ToRange"/> changes it back.
/// </summary>
public sealed class ConductedRangeEditor : ObservableObject
{
    private readonly Action _changed;
    private readonly ConductedRange _was;

    public ConductedRangeEditor(ConductedRange r, Action changed)
    {
        _was = r;
        _changed = () => { Raise(nameof(Title)); Raise(nameof(Subtitle)); changed(); };
        _name = r.Name;
        _enabled = r.Enabled;
        _startMhz = Num(r.StartHz / 1e6);
        _stopMhz = Num(r.StopHz / 1e6);
        _rbwKhz = Num(r.RbwHz / 1e3);
        _dwellMs = Num(r.DwellS * 1e3);
        _attenuationDb = Num(r.AttenuationDb);
        _internalPreamp = r.InternalPreamp;
        _rfInput = r.RfInput;
        _scanLimit = r.ScanLimitName;
        _averageLimit = r.AverageLimitName;
        _maxPeaks = r.MaxPeaks.ToString(CultureInfo.InvariantCulture);
        _excursionDb = Num(r.PeakExcursionDb);
        _thresholdDb = r.PeakThresholdDb is { } th ? Num(th) : "";
        _spacingKhz = r.PeakSpacingHz > 0 ? Num(r.PeakSpacingHz / 1e3) : "";
        _uncertaintyDb = r.UncertaintyDb is { } u ? Num(u) : "";
        foreach (var f in r.Finals) Finals.Add(new EmissionsFinalRow(f, _changed, RemoveFinal));
        AddFinalCommand = new RelayCommand(AddFinal);
    }

    private string _name;
    public string Name { get => _name; set { if (Set(ref _name, value)) _changed(); } }
    private bool _enabled;
    /// <summary>The run scans the range, or the range stays in the template and the run skips it (9–150 kHz under FCC 15.207).</summary>
    public bool Enabled { get => _enabled; set { if (Set(ref _enabled, value)) _changed(); } }
    private string _startMhz;
    public string StartMhz { get => _startMhz; set { if (Set(ref _startMhz, value)) _changed(); } }
    private string _stopMhz;
    public string StopMhz { get => _stopMhz; set { if (Set(ref _stopMhz, value)) _changed(); } }
    private string _rbwKhz;
    public string RbwKhz { get => _rbwKhz; set { if (Set(ref _rbwKhz, value)) _changed(); } }
    private string _dwellMs;
    public string DwellMs { get => _dwellMs; set { if (Set(ref _dwellMs, value)) _changed(); } }
    private string _attenuationDb;
    public string AttenuationDb { get => _attenuationDb; set { if (Set(ref _attenuationDb, value)) _changed(); } }
    private bool _internalPreamp;
    public bool InternalPreamp { get => _internalPreamp; set { if (Set(ref _internalPreamp, value)) _changed(); } }
    private int _rfInput;
    public int RfInput { get => _rfInput; set { if (Set(ref _rfInput, value)) _changed(); } }
    private string _scanLimit;
    public string ScanLimit { get => _scanLimit; set { if (Set(ref _scanLimit, value)) _changed(); } }
    private string _averageLimit;
    public string AverageLimit { get => _averageLimit; set { if (Set(ref _averageLimit, value)) _changed(); } }
    private string _maxPeaks;
    public string MaxPeaks { get => _maxPeaks; set { if (Set(ref _maxPeaks, value)) _changed(); } }
    private string _excursionDb;
    public string ExcursionDb { get => _excursionDb; set { if (Set(ref _excursionDb, value)) _changed(); } }
    private string _thresholdDb;
    /// <summary>Nearer to the limit than this many dB; empty = any peak, at any distance below the limit (as the suite of the lab does it).</summary>
    public string ThresholdDb { get => _thresholdDb; set { if (Set(ref _thresholdDb, value)) _changed(); } }
    private string _spacingKhz;
    /// <summary>Two peaks that are nearer to each other than this are one emission; empty = ten resolution bandwidths.</summary>
    public string SpacingKhz { get => _spacingKhz; set { if (Set(ref _spacingKhz, value)) _changed(); } }
    private string _uncertaintyDb;
    public string UncertaintyDb { get => _uncertaintyDb; set { if (Set(ref _uncertaintyDb, value)) _changed(); } }

    public ObservableCollection<EmissionsFinalRow> Finals { get; } = new();
    public RelayCommand AddFinalCommand { get; }
    public IReadOnlyList<int> RfInputs { get; } = new[] { 1, 2 };

    private void AddFinal()
    {
        // the usual pair: quasi-peak against the scan limit, then CISPR average against the average limit
        var detector = Finals.Any(f => f.Detector == EmissionsDetector.QuasiPeak) ? EmissionsDetector.CisprAverage : EmissionsDetector.QuasiPeak;
        var limit = detector == EmissionsDetector.QuasiPeak ? ScanLimit : AverageLimit.Length > 0 ? AverageLimit : ScanLimit;
        Finals.Add(new EmissionsFinalRow(new EmissionsFinal { Detector = detector, LimitName = limit, DwellS = 5 }, _changed, RemoveFinal));
        _changed();
    }

    private void RemoveFinal(EmissionsFinalRow row) { Finals.Remove(row); _changed(); }

    public string Title => (Name.Trim().Length > 0 ? Name.Trim() : "range") + (Enabled ? "" : " (off)");

    public string Subtitle
    {
        get
        {
            var scan = EmissionsBandEditor.TryNum(StartMhz, out var s) && EmissionsBandEditor.TryNum(StopMhz, out var p)
                ? $"{ConductedRange.FreqText(s * 1e6)}–{ConductedRange.FreqText(p * 1e6)}" : "range?";
            var rbw = EmissionsBandEditor.TryNum(RbwKhz, out var r) ? ConductedRange.FreqText(r * 1e3) : "RBW?";
            var finals = Finals.Count == 0 ? "no finals" : string.Join(" + ", Finals.Select(f => EmissionsDetectors.Short(f.Detector)));
            return $"{scan} · RBW {rbw} · {AttenuationDb} dB · RF Input {RfInput} · {finals}";
        }
    }

    /// <summary>The range as typed; a value that is not a number is an error with the name of the range.</summary>
    public ConductedRange? ToRange(List<string> errors)
    {
        var r = new ConductedRange { Name = Name.Trim(), Enabled = Enabled, InternalPreamp = InternalPreamp, RfInput = RfInput, ScanLimitName = ScanLimit.Trim(), AverageLimitName = AverageLimit.Trim() };
        var b = $"range '{Name.Trim()}'";
        var ok = true;
        double v;
        if (EmissionsBandEditor.TryNum(StartMhz, out v)) r.StartHz = v * 1e6; else { errors.Add($"{b}: start '{StartMhz}' is not a number (MHz)"); ok = false; }
        if (EmissionsBandEditor.TryNum(StopMhz, out v)) r.StopHz = v * 1e6; else { errors.Add($"{b}: stop '{StopMhz}' is not a number (MHz)"); ok = false; }
        if (EmissionsBandEditor.TryNum(RbwKhz, out v)) r.RbwHz = v * 1e3; else { errors.Add($"{b}: RBW '{RbwKhz}' is not a number (kHz)"); ok = false; }
        if (EmissionsBandEditor.TryNum(DwellMs, out v)) r.DwellS = v / 1e3; else { errors.Add($"{b}: dwell '{DwellMs}' is not a number (ms)"); ok = false; }
        if (EmissionsBandEditor.TryNum(AttenuationDb, out v)) r.AttenuationDb = v; else { errors.Add($"{b}: attenuation '{AttenuationDb}' is not a number (dB)"); ok = false; }
        if (int.TryParse(MaxPeaks.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= 0) r.MaxPeaks = n; else { errors.Add($"{b}: max peaks '{MaxPeaks}' is not a whole number"); ok = false; }
        if (EmissionsBandEditor.TryNum(ExcursionDb, out v)) r.PeakExcursionDb = v; else { errors.Add($"{b}: peak excursion '{ExcursionDb}' is not a number (dB)"); ok = false; }
        if (ThresholdDb.Trim().Length == 0) r.PeakThresholdDb = null;
        else if (EmissionsBandEditor.TryNum(ThresholdDb, out v)) r.PeakThresholdDb = v; else { errors.Add($"{b}: threshold '{ThresholdDb}' is not a number (dB)"); ok = false; }
        if (SpacingKhz.Trim().Length == 0) r.PeakSpacingHz = 0;
        else if (EmissionsBandEditor.TryNum(SpacingKhz, out v)) r.PeakSpacingHz = v * 1e3; else { errors.Add($"{b}: peak spacing '{SpacingKhz}' is not a number (kHz)"); ok = false; }
        if (UncertaintyDb.Trim().Length == 0) r.UncertaintyDb = null;
        else if (EmissionsBandEditor.TryNum(UncertaintyDb, out v)) r.UncertaintyDb = v; else { errors.Add($"{b}: uncertainty '{UncertaintyDb}' is not a number (dB)"); ok = false; }
        foreach (var f in Finals)
        {
            if (!EmissionsBandEditor.TryNum(f.Dwell, out var dwell) || dwell <= 0) { errors.Add($"{b}: the {EmissionsDetectors.Long(f.Detector)} final's dwell '{f.Dwell}' is not a number of seconds more than 0"); ok = false; continue; }
            r.Finals.Add(new EmissionsFinal { Detector = f.Detector, LimitName = f.LimitName.Trim(), DwellS = dwell });
        }
        return ok ? r : null;
    }

    private static string Num(double v) => EmissionsFinalRow.Num(Math.Round(v, 9));
}

/// <summary>
/// The model of the conducted template editor: the fields of the template as text, the ranges, the factors, the limit
/// lines and the finals. The model checks them against the tables of CaffeinatedData while the operator types. Save
/// gives back a template; the window writes it through the audit log.
/// </summary>
public sealed class ConductedTemplateEditorViewModel : ObservableObject
{
    private readonly ConductedTemplate _original;
    private readonly IReadOnlyDictionary<string, EmissionsFactor> _factors;
    private readonly IReadOnlyDictionary<string, LimitLine> _limits;
    private readonly EquipmentRegister? _equipment;
    private readonly IReadOnlyCollection<string> _takenNames;
    private bool _loading = true;

    public ConductedTemplateEditorViewModel(ConductedTemplate template, IReadOnlyDictionary<string, EmissionsFactor> factors,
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
        _description = template.Description;
        _l1 = template.Lines.Contains("L1", StringComparer.OrdinalIgnoreCase);
        _l2 = template.Lines.Contains("L2", StringComparer.OrdinalIgnoreCase);
        _l3 = template.Lines.Contains("L3", StringComparer.OrdinalIgnoreCase);
        _neutral = template.Lines.Contains("N", StringComparer.OrdinalIgnoreCase);
        _scanType = template.ScanType;
        _coupling = template.InputCoupling;
        _allowLowAttenuation = template.AllowLowAttenuation;
        foreach (var f in template.Factors) Factors.Add(new EmissionsFactorRow(f, Changed, RemoveFactor));
        AddFactorCommand = new RelayCommand(AddFactor, () => FactorToAdd.Trim().Length > 0);

        // The signal paths of the equipment register first, then the tables. The losses only: the factor of a LISN, the loss of a limiter and the loss of a cable are all added to the reading.
        var paths = equipment?.Paths.Where(p => p.Active && p.Kind is EmissionsFactorKind.CableLoss or EmissionsFactorKind.FilterLoss).ToList() ?? new List<SignalPath>();
        FactorNames = paths.Select(p => p.Name).OrderBy(n => n, StringComparer.CurrentCulture)
            .Concat(factors.Values.Where(f => f.Kind is EmissionsFactorKind.CableLoss or EmissionsFactorKind.FilterLoss).Select(f => f.Name).OrderBy(n => n, StringComparer.CurrentCulture))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        LimitNames = limits.Keys.OrderBy(n => n, StringComparer.CurrentCulture).ToList();

        foreach (var r in template.Ranges) Ranges.Add(new ConductedRangeEditor(r, Changed));
        Selected = Ranges.FirstOrDefault(r => r.Enabled) ?? Ranges.FirstOrDefault(); // the first range that is scanned, not the 9–150 kHz range that stays off: the editor opens on its limits and finals
        AddRangeCommand = new RelayCommand(() => AddRange(RangePreset));
        DuplicateCommand = new RelayCommand(Duplicate, () => Selected is not null);
        RemoveCommand = new RelayCommand(Remove, () => Selected is not null);
        UpCommand = new RelayCommand(() => Move(-1), () => Selected is not null && Ranges.IndexOf(Selected) > 0);
        DownCommand = new RelayCommand(() => Move(1), () => Selected is not null && Ranges.IndexOf(Selected) < Ranges.Count - 1);
        _loading = false;
        Check();
    }

    public string Context { get; init; } = "";
    public ReportPicksViewModel ReportPicks { get; }
    public IReadOnlyList<string> FactorNames { get; }
    public IReadOnlyList<string> LimitNames { get; }
    public IReadOnlyList<DetectorChoice> Detectors { get; } =
        new[] { EmissionsDetector.QuasiPeak, EmissionsDetector.CisprAverage, EmissionsDetector.Peak, EmissionsDetector.Average, EmissionsDetector.CisprRms }
            .Select(d => new DetectorChoice(d, EmissionsDetectors.Long(d))).ToList();
    public IReadOnlyList<CouplingChoice> Couplings { get; } = new[] { new CouplingChoice(EmissionsInputCoupling.Dc, "DC (the lab's suite; specified to 20 Hz)"), new CouplingChoice(EmissionsInputCoupling.Ac, "AC (a DC block; specified from 10 MHz)") };
    public IReadOnlyList<ConductedScanTypeChoice> ScanTypes { get; } = new[]
    {
        new ConductedScanTypeChoice(ConductedScanType.TimeDomain, "Time domain (TDS; seconds — stepped on a receiver without it)"),
        new ConductedScanTypeChoice(ConductedScanType.Stepped, "Stepped (a dwell at every point; minutes)"),
    };
    /// <summary>The bandwidths of CISPR 16-1-1 for bands A and B, kHz.</summary>
    public IReadOnlyList<string> RbwChoices { get; } = new[] { "0.2", "9" };
    public IReadOnlyList<string> RangePresets { get; } = new[] { "150 kHz–30 MHz (band B, 9 kHz)", "9–150 kHz (band A, 200 Hz)" };
    private string _rangePreset = "150 kHz–30 MHz (band B, 9 kHz)";
    public string RangePreset { get => _rangePreset; set => Set(ref _rangePreset, value); }

    private string _name;
    public string Name { get => _name; set { if (Set(ref _name, value)) { Raise(nameof(NameTaken)); Changed(); } } }
    private string _standard;
    public string Standard { get => _standard; set { if (Set(ref _standard, value)) Changed(); } }
    private string _description;
    public string Description { get => _description; set { if (Set(ref _description, value)) Changed(); } }
    private bool _l1, _l2, _l3, _neutral;
    public bool LineL1 { get => _l1; set { if (Set(ref _l1, value)) Changed(); } }
    public bool LineL2 { get => _l2; set { if (Set(ref _l2, value)) Changed(); } }
    public bool LineL3 { get => _l3; set { if (Set(ref _l3, value)) Changed(); } }
    public bool LineN { get => _neutral; set { if (Set(ref _neutral, value)) Changed(); } }
    private ConductedScanType _scanType;
    public ConductedScanType ScanType { get => _scanType; set { if (Set(ref _scanType, value)) Changed(); } }
    private EmissionsInputCoupling _coupling;
    public EmissionsInputCoupling Coupling { get => _coupling; set { if (Set(ref _coupling, value)) Changed(); } }
    private bool _allowLowAttenuation;
    public bool AllowLowAttenuation { get => _allowLowAttenuation; set { if (Set(ref _allowLowAttenuation, value)) Changed(); } }

    public ObservableCollection<EmissionsFactorRow> Factors { get; } = new();
    private string _factorToAdd = "";
    public string FactorToAdd { get => _factorToAdd; set { if (Set(ref _factorToAdd, value)) UiThread.Post(System.Windows.Input.CommandManager.InvalidateRequerySuggested); } }
    public RelayCommand AddFactorCommand { get; }
    private void AddFactor()
    {
        var name = FactorToAdd.Trim();
        if (name.Length == 0) return;
        Factors.Add(new EmissionsFactorRow(name, Changed, RemoveFactor));
        FactorToAdd = "";
        Changed();
    }
    private void RemoveFactor(EmissionsFactorRow row) { Factors.Remove(row); Changed(); }

    public ObservableCollection<ConductedRangeEditor> Ranges { get; } = new();
    private ConductedRangeEditor? _selected;
    public ConductedRangeEditor? Selected { get => _selected; set { if (Set(ref _selected, value)) UiThread.Post(System.Windows.Input.CommandManager.InvalidateRequerySuggested); } }
    public RelayCommand AddRangeCommand { get; }
    public RelayCommand DuplicateCommand { get; }
    public RelayCommand RemoveCommand { get; }
    public RelayCommand UpCommand { get; }
    public RelayCommand DownCommand { get; }

    private void AddRange(string preset)
    {
        var from = Selected ?? Ranges.LastOrDefault();
        var r = preset.StartsWith("9–150", StringComparison.Ordinal)
            ? new ConductedRange { Name = "9–150 kHz", StartHz = 9e3, StopHz = 150e3, RbwHz = 200, DwellS = 0.1 }
            : new ConductedRange { Name = "150 kHz–30 MHz", StartHz = 150e3, StopHz = 30e6, RbwHz = 9e3, DwellS = 0.1 };
        // The new range keeps the limits, the input and the attenuation of the selected range: the usual case is the same bench.
        if (from is not null)
        {
            r.ScanLimitName = from.ScanLimit.Trim();
            r.AverageLimitName = from.AverageLimit.Trim();
            r.RfInput = from.RfInput;
            if (EmissionsBandEditor.TryNum(from.AttenuationDb, out var a)) r.AttenuationDb = a;
            foreach (var f in from.Finals) if (EmissionsBandEditor.TryNum(f.Dwell, out var d)) r.Finals.Add(new EmissionsFinal { Detector = f.Detector, LimitName = f.LimitName, DwellS = d });
        }
        if (r.Finals.Count == 0)
        {
            r.Finals.Add(new EmissionsFinal { Detector = EmissionsDetector.QuasiPeak, LimitName = r.ScanLimitName, DwellS = 5 });
            r.Finals.Add(new EmissionsFinal { Detector = EmissionsDetector.CisprAverage, LimitName = r.AverageLimitName, DwellS = 5 });
        }
        var editor = new ConductedRangeEditor(r, Changed);
        var at = Selected is null ? Ranges.Count : Ranges.IndexOf(Selected) + 1;
        Ranges.Insert(at, editor);
        Selected = editor;
        Changed();
    }

    private void Duplicate()
    {
        if (Selected is null) return;
        var errors = new List<string>();
        var copy = Selected.ToRange(errors);
        if (copy is null) return;
        copy.Name = LabStore.UniqueName(copy.Name, Ranges.Select(r => r.Name.Trim()));
        var editor = new ConductedRangeEditor(copy, Changed);
        Ranges.Insert(Ranges.IndexOf(Selected) + 1, editor);
        Selected = editor;
        Changed();
    }

    private void Remove()
    {
        if (Selected is null) return;
        var i = Ranges.IndexOf(Selected);
        Ranges.Remove(Selected);
        Selected = Ranges.Count == 0 ? null : Ranges[Math.Min(i, Ranges.Count - 1)];
        Changed();
    }

    private void Move(int by)
    {
        if (Selected is null) return;
        var i = Ranges.IndexOf(Selected);
        var j = i + by;
        if (j < 0 || j >= Ranges.Count) return;
        Ranges.Move(i, j);
        Changed();
        UiThread.Post(System.Windows.Input.CommandManager.InvalidateRequerySuggested);
    }

    // ---- what is wrong ----

    public ObservableCollection<string> Problems { get; } = new();
    public ObservableCollection<string> Warnings { get; } = new();
    public ObservableCollection<ReadinessItem> Issues { get; } = new();
    public IReadOnlyList<string> PlanProblems { get; private set; } = Array.Empty<string>();
    public int ProblemCount => Problems.Count;
    public int WarningCount => Warnings.Count;
    public bool HasIssues => Problems.Count + Warnings.Count > 0;
    private bool _hasInputErrors;
    private string _verdict = "";
    public string Verdict { get => _verdict; private set => Set(ref _verdict, value); }
    private string _verdictDetail = "";
    public string VerdictDetail { get => _verdictDetail; private set => Set(ref _verdictDetail, value); }
    public bool CanSave => !_hasInputErrors && Name.Trim().Length > 0 && !NameTaken && Ranges.Count > 0 && (LineL1 || LineL2 || LineL3 || LineN);
    public bool NameTaken => _takenNames.Any(t => string.Equals(CaffeinatedDataLayout.SafeFile(t.Trim()), CaffeinatedDataLayout.SafeFile(Name.Trim()), StringComparison.OrdinalIgnoreCase));
    private bool _isDirty;
    public bool IsDirty { get => _isDirty; private set => Set(ref _isDirty, value); }

    /// <summary>The drawing of what corrects the reading: LISN → limiter → cable → receiver, each with a ✓ if CaffeinatedData has it.</summary>
    private CorrectionChain? _chain;
    public CorrectionChain? Chain { get => _chain; private set => Set(ref _chain, value); }

    private void Changed()
    {
        if (_loading) return;
        IsDirty = true;
        Check();
    }

    private void Check()
    {
        Problems.Clear();
        Warnings.Clear();
        var errors = new List<string>();
        var t = Build(errors);
        _hasInputErrors = errors.Count > 0;
        foreach (var e in errors) Problems.Add(e);
        if (Name.Trim().Length == 0) Problems.Add("the template must have a name");
        else if (NameTaken) Problems.Add($"a different template already has the name '{Name.Trim()}', or uses the same file name");
        if (!(LineL1 || LineL2 || LineL3 || LineN)) Problems.Add("select one line or more to measure (L1, L2, L3 or N)");
        if (Ranges.Count == 0) Problems.Add("add one range or more");
        PlanProblems = Array.Empty<string>();
        if (t is not null)
        {
            var plan = ConductedPlan.Check(t, _factors, _limits, _equipment);
            PlanProblems = plan.Problems.ToList();
            foreach (var p in plan.Problems) if (!Problems.Contains(p)) Problems.Add(p);
            foreach (var w in plan.Warnings) Warnings.Add(w);
            Chain = ConductedViewModel.ChainOf(t, _factors, _equipment);
        }
        Issues.Clear();
        foreach (var p in Problems) Issues.Add(ReadinessItem.Of(IssueSeverity.Error, p));
        foreach (var w in Warnings) Issues.Add(ReadinessItem.Of(IssueSeverity.Warning, w));
        (Verdict, VerdictDetail) = !CanSave ? ("Not ready to save", "The problems below prevent a save. Correct them first.")
            : PlanProblems.Count > 0 ? ("Saves, but a run would refuse it", "You can save the template and complete it later (for example, when a table is not imported). Run refuses the template until you correct the problems below.")
            : Warnings.Count > 0 ? ("Ready to run", "Read the warnings below before you start a run. The run writes them in the record.")
            : ("Ready to run", "Every table is in CaffeinatedData and covers its range.");
        Raise(nameof(CanSave)); Raise(nameof(ProblemCount)); Raise(nameof(WarningCount)); Raise(nameof(HasIssues));
        UiThread.Post(System.Windows.Input.CommandManager.InvalidateRequerySuggested);
    }

    /// <summary>The template as edited (the same Id: a save replaces the template from which it came).</summary>
    public ConductedTemplate? Build(List<string> errors)
    {
        var t = new ConductedTemplate
        {
            Schema = ConductedTemplate.CurrentSchema,
            Id = _original.Id,
            Name = Name.Trim(),
            Standard = Standard.Trim(),
            Description = Description.Trim(),
            Lines = new[] { LineL1 ? "L1" : null, LineL2 ? "L2" : null, LineL3 ? "L3" : null, LineN ? "N" : null }.OfType<string>().ToList(),
            Factors = Factors.Select(f => f.Name.Trim()).Where(n => n.Length > 0).ToList(),
            ScanType = ScanType,
            InputCoupling = Coupling,
            AllowLowAttenuation = AllowLowAttenuation,
            ReportTemplates = ReportPicks.Selected.ToList(),
        };
        foreach (var r in Ranges)
            if (r.ToRange(errors) is { } range) t.Ranges.Add(range);
        return errors.Count == 0 ? t : null;
    }

    public ConductedTemplate Edited() => Build(new List<string>()) ?? throw new InvalidOperationException("the template has values that are not numbers");
}
