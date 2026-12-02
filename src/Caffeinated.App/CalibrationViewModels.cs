using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.App;

/// <summary>One cell of the grid picker: a position, if it is calibrated, and if the operator says that the probe is there.</summary>
public sealed class GridCellViewModel
{
    public GridCellViewModel(int index, string label, string detail, bool isDone, bool isSelected, Action select)
    {
        Index = index; Label = label; Detail = detail; IsDone = isDone; IsSelected = isSelected;
        SelectCommand = new RelayCommand(select);
    }
    public int Index { get; }
    public string Label { get; }
    public string Detail { get; }
    public bool IsDone { get; }
    public bool IsSelected { get; }
    public string Mark => IsDone ? "✓" : "";
    public RelayCommand SelectCommand { get; }
}

public sealed record CalRow(string Mhz, string LevelDbm, string ForwardW, string ReflectedW, string SaturationDrop, string Iterations);

/// <summary>
/// Uniformity-calibration mode (P2): select a setup with a bound field probe and sweep the
/// range. Caffeinated EMC levels the field in a closed loop and records what was necessary for that.
/// The saved cal table is hash-bound to the setup, and templates can use it immediately.
/// </summary>
public sealed class CalibrateViewModel : ObservableObject
{
    private readonly MainViewModel _owner;
    private CancellationTokenSource? _cts;

    public ObservableCollection<HardwareSetup> Setups => _owner.Setups;
    public ObservableCollection<CalRow> Points { get; } = new();
    public ObservableCollection<string> Log { get; } = new();

    private HardwareSetup? _selectedSetup;
    public HardwareSetup? SelectedSetup
    {
        get => _selectedSetup;
        set
        {
            if (!Set(ref _selectedSetup, value)) return;
            // The range follows the band of the amplifier if the profile has one. Before, the tab
            // opened on the 1-3 GHz setup with an 80-230 MHz range, which the preflight now
            // refuses. It is better to start from numbers that can run.
            if (value is not null && SetupContext.AmplifierOf(value, _owner.ProfileLookup()) is { } amp &&
                amp.Limits.MinFrequencyHz is { } lo && amp.Limits.MaxFrequencyHz is { } hi && hi > lo)
            {
                StartMHz = (lo / 1e6).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                StopMHz = (hi / 1e6).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                Status = $"Range set to the band of amplifier '{amp.Name}' ({StartMHz}–{StopMHz} MHz). Set the target, then click Run Cal.";
            }
        }
    }

    private string _startMHz = "80", _stopMHz = "230", _stepPercent = "1", _stepMHz = "1", _spotList = "";
    public string StartMHz { get => _startMHz; set { Set(ref _startMHz, value); Raise(nameof(FrequenciesText)); } }
    public string StopMHz { get => _stopMHz; set { Set(ref _stopMHz, value); Raise(nameof(FrequenciesText)); } }
    public string StepPercent { get => _stepPercent; set { Set(ref _stepPercent, value); Raise(nameof(FrequenciesText)); } }
    public string StepMHz { get => _stepMHz; set { Set(ref _stepMHz, value); Raise(nameof(FrequenciesText)); } }
    /// <summary>Spot frequencies in MHz, as a template lists them: a spot-list band plays back a table that has a point at each frequency.</summary>
    public string SpotListText { get => _spotList; set { Set(ref _spotList, value); Raise(nameof(FrequenciesText)); } }

    // the same three ways in which a template band selects its frequencies
    public static IReadOnlyList<string> SteppingChoices => SegmentEditViewModel.SteppingChoices;
    private string _steppingChoice = SegmentEditViewModel.LogChoice;
    public string SteppingChoice
    {
        get => _steppingChoice;
        set
        {
            if (value is null || !Set(ref _steppingChoice, value)) return;
            Raise(nameof(IsLog)); Raise(nameof(IsLinear)); Raise(nameof(IsRange)); Raise(nameof(IsList)); Raise(nameof(FrequenciesText));
        }
    }
    public bool IsLog => _steppingChoice == SegmentEditViewModel.LogChoice;
    public bool IsLinear => _steppingChoice == SegmentEditViewModel.LinearChoice;
    public bool IsRange => !IsList;
    public bool IsList => _steppingChoice == SegmentEditViewModel.ListChoice;

    /// <summary>The typed frequencies as a band, or the reason why they cannot be a band.</summary>
    private BandSegment? FrequencyBand(out string error)
    {
        error = "";
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var band = new BandSegment { Name = "calibration" };
        if (IsList)
        {
            if (!FrequencyList.TryParseMhzList(SpotListText, out var hz, out error)) return null;
            band.Stepping = FrequencyStepping.List;
            band.SpotFrequenciesHz = hz;
        }
        else
        {
            if (!double.TryParse(StartMHz, System.Globalization.NumberStyles.Float, inv, out var a) ||
                !double.TryParse(StopMHz, System.Globalization.NumberStyles.Float, inv, out var b))
            { error = "start and stop must be numbers in MHz"; return null; }
            band.StartHz = a * 1e6; band.StopHz = b * 1e6;
            if (IsLinear)
            {
                if (!double.TryParse(StepMHz, System.Globalization.NumberStyles.Float, inv, out var s)) { error = "the step must be a number in MHz"; return null; }
                band.Stepping = FrequencyStepping.Linear; band.StepHz = s * 1e6;
            }
            else
            {
                if (!double.TryParse(StepPercent, System.Globalization.NumberStyles.Float, inv, out var p)) { error = "the step must be a number in %"; return null; }
                band.StepPercent = p;
            }
        }
        try { band.Frequencies(); }
        catch (ArgumentException ex) { error = ex.Message; return null; }
        // The step rule of the method (S-8): the program obeys the MaxStepPercent of a method file; it is not decoration.
        if (SelectedMethod is { } m && m.Id != PlainId && m.StepProblem(band) is { Length: > 0 } stepProblem)
        {
            error = stepProblem;
            return null;
        }
        return band;
    }

    public string FrequenciesText
    {
        get
        {
            var band = FrequencyBand(out var error);
            if (band is null) return $"✕ {error}";
            var n = band.Frequencies().PointsHz.Count;
            return $"{n} frequenc{(n == 1 ? "y" : "ies")}" +
                   (band.Stepping == FrequencyStepping.List && SelectedMethod is { } m && m.Id != PlainId
                       ? " — a spot list: the step rule of the method is for sweeps. This table applies to these spots" : "");
        }
    }

    // ── a template's frequencies on this setup, so a spot-list band gets a point at every one of its frequencies ──
    public ObservableCollection<TestTemplate> Templates => _owner.Templates;
    private TestTemplate? _frequencyTemplate;
    public TestTemplate? FrequencyTemplate { get => _frequencyTemplate; set => Set(ref _frequencyTemplate, value); }
    public RelayCommand UseTemplateFrequenciesCommand { get; private set; } = null!;

    private void UseTemplateFrequencies()
    {
        var t = FrequencyTemplate;
        var setup = SelectedSetup;
        if (t is null || setup is null) { Status = "First select a hardware setup and a template."; return; }
        var bands = t.Segments.Where(s => s.HardwareSetupId == setup.Id || s.HardwareSetupId == setup.Name).ToList();
        if (bands.Count == 0)
        { Status = $"No band of '{t.Name}' is bound to setup '{setup.Name}'. First bind its bands in Test Templates, so that the correct frequencies go through the correct path."; return; }
        var hz = new List<double>();
        foreach (var b in bands)
        {
            try { hz.AddRange(b.Frequencies().PointsHz); }
            catch (ArgumentException ex) { Status = $"Band '{b.Name}': {ex.Message}"; return; }
        }
        var spots = FrequencyList.Spots("template", hz).PointsHz;
        SteppingChoice = SegmentEditViewModel.ListChoice;
        SpotListText = string.Join(", ", spots.Select(f => (f / 1e6).ToString("0.######", System.Globalization.CultureInfo.InvariantCulture)));
        Status = $"{spots.Count} frequencies from {bands.Count} band(s) of '{t.Name}' on '{setup.Name}'. Set the level, then click Run Cal.";
    }

    private string _targetVm = "10";
    public string TargetVm { get => _targetVm; set { Set(ref _targetVm, value); Raise(nameof(LevelHint)); } }

    /// <summary>What the level typed above means with the method: the test level that it represents.</summary>
    public string LevelHint
    {
        get
        {
            var m = SelectedMethod;
            if (m is null || m.Id == PlainId || !ParseLevel(TargetVm, out var level)) return "";
            return m.LevelFactor > 1
                ? $"{level:0.##} V/m here → tests up to {level / m.LevelFactor:0.##} V/m (factor {m.LevelFactor:0.##})."
                : "";
        }
    }

    private string _calName = $"CAL-{DateTime.Now:yyyyMMdd-HHmm}";
    public string CalName { get => _calName; set { Set(ref _calName, value); RaiseArea(); } }

    // ── the calibration method: one point, or several positions combined by a standard's rule ──
    public const string PlainId = "single-plain";
    public const string CustomGridId = "custom-grid";

    public ObservableCollection<CalibrationMethod> Methods { get; } = new();
    private readonly CalibrationMethod _plain = new()
    {
        Id = PlainId, Name = "Single point — one table, no method recorded", Standard = "",
        Description = "The program levels the probe to the target at one position and saves one table with the name above.",
        Positions = CalibrationLayouts.Single("wherever the probe is"), Uniformity = UniformityRule.None(CombineReference.SinglePoint),
        LevelFactor = 1.8
    };
    private readonly CalibrationMethod _customGrid = new()
    {
        Id = CustomGridId, Name = "Custom grid — rows × columns from File → Settings", Standard = "",
        Description = "Your own grid. A 0.5 m grid is recorded as an IEC 61000-4-3 area; any other spacing as a lab rule.",
        LevelFactor = 1.8
    };

    private CalibrationMethod? _selectedMethod;
    public CalibrationMethod? SelectedMethod
    {
        get => _selectedMethod;
        set
        {
            if (value is null || !Set(ref _selectedMethod, value)) return;
            Raise(nameof(IsCustomGrid)); Raise(nameof(MethodText)); Raise(nameof(MethodTip)); Raise(nameof(UniformField)); Raise(nameof(LevelHint)); Raise(nameof(Caption));
            Raise(nameof(FrequenciesText)); // the step rule of the method applies to the frequencies
            RaiseArea();
        }
    }

    /// <summary>An area: Run Cal calibrates the SELECTED position with the area name; Combine builds the table from all the positions.</summary>
    public bool UniformField => SelectedMethod?.IsArea == true;
    public bool IsCustomGrid => SelectedMethod?.Id == CustomGridId;
    public IReadOnlyList<CalPosition> Positions => (IReadOnlyList<CalPosition>?)SelectedMethod?.Positions ?? Array.Empty<CalPosition>();

    public string MethodText
    {
        get
        {
            var m = SelectedMethod;
            if (m is null) return "";
            if (m.Id == PlainId) return m.Description;
            return m.Standard.Length > 0 ? $"{m.Summary}\n{m.Standard}" : m.Summary;
        }
    }

    /// <summary>The placement notes and the description of the method, on hover: they are too much to keep on the page.</summary>
    public string MethodTip
    {
        get
        {
            var m = SelectedMethod;
            if (m is null) return "";
            var parts = new List<string>();
            if (m.Description.Length > 0) parts.Add(m.Description);
            if (m.ProbePlacement.Length > 0) parts.Add($"Probe: {m.ProbePlacement}");
            if (m.AntennaPlacement.Length > 0) parts.Add($"Antenna: {m.AntennaPlacement}");
            if (m.ValidityDays > 0) parts.Add($"A level setting stays valid for {m.ValidityDays} days if nothing changes.");
            parts.Add(m.BuiltIn ? "Shipped preset. Click Copy preset to CaffeinatedData to make a copy for the lab. Then edit that file." : m.Id == PlainId || m.Id == CustomGridId ? "" : "Your lab's own method (CaffeinatedData\\CalMethods).");
            return string.Join("\n\n", parts.Where(p => p.Length > 0));
        }
    }

    /// <summary>Below the picture: the method in one line.</summary>
    public string Caption => SelectedMethod is null ? "" : $"{SelectedMethod.Positions.Count} positions · {SelectedMethod.Uniformity.Describe(SelectedMethod.Positions.Count)}";

    public void LoadMethods()
    {
        // The program never clears the list: a box bound to a collection that is reset loses its selection
        // and does not get it back (the box stayed blank after Help → Load the simulated bench).
        RefreshCustomGrid();
        if (!Methods.Contains(_plain)) Methods.Insert(0, _plain);
        if (!Methods.Contains(_customGrid)) Methods.Insert(1, _customGrid);
        var old = Methods.Where(m => !ReferenceEquals(m, _plain) && !ReferenceEquals(m, _customGrid)).ToList();
        var fresh = _owner.CalMethods;
        foreach (var m in fresh) Methods.Add(m);
        // After a reload the same method is a new object: keep the selection of the operator by id, and move the
        // selection to the new object before the old object goes out of the list.
        var keep = _selectedMethod is null || ReferenceEquals(_selectedMethod, _plain) || ReferenceEquals(_selectedMethod, _customGrid)
            ? _selectedMethod
            : fresh.FirstOrDefault(m => m.Id == _selectedMethod.Id);
        SelectedMethod = keep ?? _plain;
        foreach (var m in old) Methods.Remove(m);
        Raise(nameof(MethodFileProblems));
        Raise(nameof(HasMethodFileProblems));
    }

    // ── the methods are JSON files (A-7): their folder, a lab copy of a preset, a reload, and what is wrong ──

    public string MethodFileProblems => _owner.LibraryProblemsText(CalMethodLibrary.Pattern);
    public bool HasMethodFileProblems => MethodFileProblems.Length > 0;

    public RelayCommand OpenMethodsFolderCommand { get; private set; } = null!;
    public RelayCommand CopyMethodPresetCommand { get; private set; } = null!;
    public RelayCommand ReloadMethodsCommand { get; private set; } = null!;

    private void CopyMethodPreset()
    {
        if (SelectedMethod is not { BuiltIn: true } preset) return;
        try
        {
            var path = CalMethodLibrary.CopyPreset(_owner.Data, preset, _owner.Audit);
            _owner.ReloadLibraries();
            SelectedMethod = Methods.FirstOrDefault(m => m.Id == preset.Id) ?? SelectedMethod;
            Status = $"Copied to {path}. Edit that file, then click Reload. Records that use it identify it as the copy of the lab.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Status = $"Not copied: {ex.Message}";
        }
    }

    private void RefreshCustomGrid()
    {
        var rows = int.TryParse(GridRows, out var r) && r >= 1 ? r : 4;
        var cols = int.TryParse(GridColumns, out var c) && c >= 1 ? c : 4;
        var spacing = double.TryParse(GridSpacingCm, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var sp) && sp > 0
            ? sp : UniformFieldGeometry.IecGridSpacingCm;
        _customGrid.Positions = CalibrationLayouts.Grid(rows, cols, spacing, Numbering.Value);
        _customGrid.Uniformity = UniformityRule.Iec61000_4_3(_customGrid.Positions.Count);
        // The cal table records the name as its method, so the label goes with the table into each report.
        var iec = UniformFieldGeometry.IsIecArea(rows, cols, spacing);
        _customGrid.Name = $"Custom grid — {rows} × {cols} at {spacing:0.#} cm, " + (iec ? "IEC 61000-4-3 area" : "lab rule (not an IEC 61000-4-3 area)");
        _customGrid.Standard = iec
            ? "IEC 61000-4-3:2020 6.3.1 — a uniform field area on a 0.5 m grid"
            : UniformFieldGeometry.WhyNotIec(rows, cols, spacing);
    }

    /// <summary>The level AT which the program combines the table of the area; blank = the target of the positions themselves. The lab
    /// calibrates positions at 18 V/m and combines to 10, the same as for the March 2026 table.</summary>
    private string _combineLevel = "";
    public string CombineLevel { get => _combineLevel; set => Set(ref _combineLevel, value); }

    // the grid as the operator sees it from the front; the defaults come from File → Settings
    private string _gridRows = "4", _gridColumns = "4", _gridSpacingCm = "50";
    public string GridRows { get => _gridRows; set { Set(ref _gridRows, value); RefreshCustomGrid(); RaiseArea(); } }
    public string GridColumns { get => _gridColumns; set { Set(ref _gridColumns, value); RefreshCustomGrid(); RaiseArea(); } }
    public string GridSpacingCm { get => _gridSpacingCm; set { Set(ref _gridSpacingCm, value); RefreshCustomGrid(); RaiseArea(); } }

    public sealed record NumberingOption(GridNumbering Value, string Label);
    public IReadOnlyList<NumberingOption> NumberingOptions { get; } = new[]
    {
        new NumberingOption(GridNumbering.TopRight, "P01 top-right, then leftwards"),
        new NumberingOption(GridNumbering.TopLeft, "P01 top-left, then rightwards"),
        new NumberingOption(GridNumbering.BottomLeft, "P01 bottom-left, then rightwards"),
        new NumberingOption(GridNumbering.BottomRight, "P01 bottom-right, then leftwards"),
    };
    private NumberingOption? _numbering;
    public NumberingOption Numbering
    {
        get => _numbering ??= NumberingOptions[0];
        set { if (value is null) return; Set(ref _numbering, value); RefreshCustomGrid(); RaiseArea(); }
    }

    /// <summary>
    /// The program keeps a table that failed its saturation check only with a reason given now. Who, when and why go
    /// into <see cref="CalTable.SaturationOverride"/>, and the plan quotes it in each run that uses the table.
    /// </summary>
    private bool AskSaturationOverride(CalTable table, IReadOnlyList<double> failedHz)
    {
        var list = string.Join(", ", failedHz.Take(6).Select(hz => $"{hz / 1e6:F3}")) + (failedHz.Count > 6 ? ", …" : "");
        var owner = Application.Current?.MainWindow;
        if (owner is null) return false;
        var reason = PromptWindow.Ask(owner, "Saturation check failed",
            $"'{table.Name}' failed the saturation check at {failedHz.Count} frequenc{(failedHz.Count == 1 ? "y" : "ies")} ({list} MHz). " +
            "To keep the table, give the reason:",
            "",
            "The program records the reason in the table with your name and the time. Each run that uses the table quotes the reason. If you click Cancel, the program keeps nothing.");
        if (string.IsNullOrWhiteSpace(reason)) return false;
        table.SaturationOverride = $"{reason.Trim()} — {Environment.UserName}, {DateTimeOffset.Now:yyyy-MM-dd HH:mm}";
        return true;
    }

    /// <summary>Applies the saved defaults of the operator (File → Settings) to a new area.</summary>
    public void ApplyDefaults(AppSettings s)
    {
        _gridRows = s.GridRows.ToString(); _gridColumns = s.GridColumns.ToString();
        _gridSpacingCm = s.GridSpacingCm.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        _numbering = NumberingOptions.FirstOrDefault(o => o.Value == s.GridNumbering) ?? NumberingOptions[0];
        Raise(nameof(GridRows)); Raise(nameof(GridColumns)); Raise(nameof(GridSpacingCm)); Raise(nameof(Numbering));
        RefreshCustomGrid();
        RaiseArea();
    }

    private int PositionCountValue => Positions.Count;
    private string Describe(int index) => index >= 1 && index <= Positions.Count ? Positions[index - 1].Describe() : $"P{index:00}";

    /// <summary>The position where the operator says that the probe is. Run Cal calibrates THIS position.</summary>
    private int _selectedPosition = 1;
    public int SelectedPosition
    {
        get => _selectedPosition;
        set { if (value < 1 || value > PositionCountValue) return; Set(ref _selectedPosition, value); RaiseArea(); }
    }

    public ObservableCollection<GridCellViewModel> Cells { get; } = new();

    private void RebuildCells()
    {
        var positions = Positions;
        var tables = PositionTables;
        if (_selectedPosition > positions.Count) _selectedPosition = 1;
        Cells.Clear();
        foreach (var pos in positions)
        {
            var i = pos.Index;
            tables.TryGetValue(i, out var table);
            var detail = pos.Describe() + (table is null ? " · not calibrated"
                : $" · {table.Points.Count} points at {table.CalLevel:0.##} V/m, {table.PerformedAt.LocalDateTime:yyyy-MM-dd HH:mm}");
            Cells.Add(new GridCellViewModel(i, pos.Label, detail, table is not null, i == _selectedPosition, () => SelectedPosition = i));
        }
    }

    /// <summary>The position tables of the area that are already in the store, by index.</summary>
    public IReadOnlyDictionary<int, CalTable> PositionTables => _owner.Cals
        .Select(c => (Index: UniformFieldNaming.PositionIndex(c.Name, CalName), Table: c))
        .Where(x => x.Index is not null)
        .GroupBy(x => x.Index!.Value)
        .ToDictionary(g => g.Key, g => g.First().Table);

    public int NextPosition => Enumerable.Range(1, PositionCountValue).FirstOrDefault(i => !PositionTables.ContainsKey(i), PositionCountValue + 1);
    public bool AllPositionsDone => NextPosition > PositionCountValue;
    public bool SelectedIsDone => PositionTables.ContainsKey(SelectedPosition);

    public string AreaText
    {
        get
        {
            if (!UniformField) return "";
            var doneCount = PositionTables.Keys.Count(i => i <= PositionCountValue);
            var selected = Describe(SelectedPosition);
            var state = SelectedIsDone ? "already calibrated — Run Cal REPLACES it after a confirmation" : "not calibrated — put the probe there, then click Run Cal";
            return $"{doneCount} of {PositionCountValue} positions done. Selected: {selected} · {state}." +
                   (AllPositionsDone ? " All positions exist: click Combine & save." : "");
        }
    }

    private void RaiseArea()
    {
        RebuildCells();
        Raise(nameof(Positions)); Raise(nameof(Caption));
        Raise(nameof(PositionTables)); Raise(nameof(NextPosition)); Raise(nameof(AllPositionsDone));
        Raise(nameof(SelectedIsDone)); Raise(nameof(AreaText));
    }

    public RelayCommand CombineCommand { get; }
    public RelayCommand DiscardLastPositionCommand { get; }

    /// <summary>The name that the table of the calibration in progress will have.</summary>
    private string TableNameForThisRun => UniformField ? UniformFieldNaming.PositionTableName(CalName, SelectedPosition) : CalName;

    private void Combine()
    {
        try
        {
            var count = PositionCountValue;
            var tables = PositionTables;
            var missing = Enumerable.Range(1, count).Where(i => !tables.ContainsKey(i)).ToList();
            if (missing.Count > 0) { Status = $"Not all positions are calibrated: missing {string.Join(" ", missing.Select(i => $"P{i:00}"))}."; return; }
            var levelText = string.IsNullOrWhiteSpace(CombineLevel) ? TargetVm : CombineLevel;
            // A decimal point only: a loose read of "10,0" gives 100 V/m, and the program would combine the table at that level.
            if (!ParseLevel(levelText, out var target)) { Status = "Correct the combine-at level: it must be a number more than zero, with a decimal point (10.5)."; return; }

            if (_owner.Cals.FirstOrDefault(c => c.Name.Equals(CalName, StringComparison.OrdinalIgnoreCase)) is { } existingTable &&
                !AskReplace(existingTable, "with this combination"))
            { Status = $"Not combined. The program kept '{CalName}'. To keep the two tables, give the area a different name."; return; }

            var positions = Enumerable.Range(1, count).Select(i => tables[i]).ToList();
            var method = SelectedMethod ?? _customGrid;
            // The program finds the positions by name only: tables calibrated with a different method (the bottom row
            // of a 16-point grid, read as a 5-point area) are not the positions of this method.
            // The check is by the id of the method, which a "lab copy" of a preset keeps; the program does not judge a table from before ids were kept.
            var foreign = positions.Where(p => p.MethodId.Length > 0 && !p.MethodId.Equals(method.Id, StringComparison.OrdinalIgnoreCase)).ToList();
            if (foreign.Count > 0)
            {
                Status = $"NOT COMBINED: {foreign.Count} position table(s) were calibrated with a different method ('{foreign[0].Method}', for example {foreign[0].Name}), " +
                         $"not '{method.Name}'. Select the method that made them, or calibrate the positions again.";
                return;
            }
            var result = UniformFieldCombiner.Combine(positions, target, CalName, method.Uniformity);
            result.Table.Method = method.Name;
            result.Table.MethodId = method.Id;
            result.Table.ValidityDays = method.ValidityDays;
            var failed = result.Table.SaturationFailures();
            if (failed.Count > 0 && result.Table.SaturationOverride.Length == 0 &&
                !AskSaturationOverride(result.Table, failed.Select(p => p.FrequencyHz).ToList()))
            {
                Status = $"NOT COMBINED: the saturation check failed at {failed.Count} frequenc{(failed.Count == 1 ? "y" : "ies")} of the selected positions and there is no recorded reason.";
                return;
            }

            var safe = MainViewModel.SafeFile(CalName);
            _owner.SaveCalTable(result.Table, safe, $"uniform field, {method.Name}: {result.Summary}");
            var (csv, json) = UniformFieldExport.Write(result, _owner.Data.Tables, safe, method);
            // The evidence adjacent to the table is also lab data: the program logs it with its hash (roadmap R-2).
            _owner.Audit.Record("uniformity-report.saved", result.Table.Name, csv, null, "per-frequency uniformity (CSV)");
            _owner.Audit.Record("uniformity-report.saved", result.Table.Name, json, null, "per-frequency uniformity (JSON)");
            // The program finds the table the same as the "already exists" question found it (and the same as the file system does): it ignores case.
            foreach (var existing in _owner.Cals.Where(c => c.Name.Equals(result.Table.Name, StringComparison.OrdinalIgnoreCase)).ToList())
                _owner.Cals.Remove(existing);
            _owner.Cals.Add(result.Table);
            _owner.BuildTree();
            AddLog("uniform.combined", result.Summary);
            AddLog("uniform.report", csv);
            var weakest = result.KeptCountByPosition.OrderBy(k => k.Value).FirstOrDefault();
            Status = $"Uniform field '{CalName}' saved: {result.Summary}. " +
                     (weakest.Key is not null ? $"Least often inside: {weakest.Key} ({weakest.Value} of {result.Rows.Count}). " : "") +
                     $"Report: {Path.GetFileName(csv)}. Bind '{CalName}' in a template segment.";
        }
        catch (ArgumentException ex) { Status = $"Cannot combine: {ex.Message}"; }
    }

    /// <summary>
    /// Before a calibration or a combination overwrites a table that has the same name (A-4): the operator
    /// confirms it. Records made with the old table keep their own copy; the audit log keeps its hash.
    /// </summary>
    private static bool AskReplace(CalTable existing, string when) => Dialogs.Show(
            $"A calibration table with the name '{existing.Name}' already exists: {existing.Points.Count} points, " +
            $"{existing.TargetDescription}, calibrated {existing.PerformedAt.LocalDateTime:yyyy-MM-dd}" +
            (existing.Method.Length > 0 ? $" ({existing.Method})" : "") + ".\n\n" +
            $"Replace it {when}? Records that used it keep their own copy, and the audit log keeps its hash.",
            "Caffeinated EMC — Replace calibration table", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
        == MessageBoxResult.Yes;

    private void DiscardSelectedPosition()
    {
        if (!PositionTables.TryGetValue(SelectedPosition, out var table)) return;
        if (Dialogs.Show($"Discard position P{SelectedPosition:00} ('{table.Name}', {table.Points.Count} points) so that you can calibrate it again?" + Dialogs.More +
                         "Its file moves to CaffeinatedData\\Tables\\Deleted: the program keeps each measurement and does not destroy it.",
                "Caffeinated EMC — Discard position", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        foreach (var file in TableFiles.Named(_owner.Data.Tables, "*.cal.json", table.Name))
            TableFiles.MoveToDeleted(_owner.Data, file, "cal-table", table.Name, _owner.Audit, $"position P{SelectedPosition:00} discarded");
        _owner.Cals.Remove(table);
        _owner.BuildTree();
        RaiseArea();
        Status = $"Position P{SelectedPosition:00} discarded. {AreaText}";
    }

    /// <summary>After the program saves a position, move the selection to the next position that is not done (in the sequence of the numbering).</summary>
    private void AdvanceSelection()
    {
        var next = Enumerable.Range(SelectedPosition + 1, Math.Max(0, PositionCountValue - SelectedPosition))
            .Concat(Enumerable.Range(1, SelectedPosition - 1))
            .FirstOrDefault(i => !PositionTables.ContainsKey(i), 0);
        if (next > 0) SelectedPosition = next;
    }

    private bool _isRunning;
    public bool IsRunning
    {
        get => _isRunning;
        // The buttons follow immediately: WPF asks the commands again only on input, and a calibration stops without input.
        private set { if (Set(ref _isRunning, value)) System.Windows.Input.CommandManager.InvalidateRequerySuggested(); }
    }

    /// <summary>A level typed in a box: a number more than zero, decimal point only, for all region settings of this PC.</summary>
    private static bool ParseLevel(string? text, out double level) =>
        double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out level) &&
        level > 0 && double.IsFinite(level);

    /// <summary>The engine logged that it could not confirm RF OFF at the end of this calibration (set on the run thread).</summary>
    private volatile bool _rfStateUnknown;

    /// <summary>The code went into the runner: from that time, it is possible that the runner keyed the generator.</summary>
    private volatile bool _keyed;

    /// <summary>What the program is permitted to say about RF when a calibration stops: only what the engine read back.</summary>
    private string RfAtExit => _rfStateUnknown
        ? "RF OFF COULD NOT BE CONFIRMED — switch RF off at the generator's front panel (or put the amplifier in standby) before you go near the setup."
        : _keyed ? "RF is off."
        : "The calibration stopped before it keyed RF.";

    private void WarnIfRfUnknown()
    {
        if (!_rfStateUnknown) return;
        Dialogs.Show("⚠ RF OFF COULD NOT BE CONFIRMED.\n\nSwitch RF off at the generator front panel (or put the amplifier in standby) " +
                     "before you go near the test setup.", "Caffeinated EMC — RF state unknown", MessageBoxButton.OK, MessageBoxImage.Stop);
    }

    /// <summary>The generator that a calibration owns at this time: RF KILL gets to it before the loop does.</summary>
    public IGenerator? LiveGenerator { get; private set; }

    private string _status = "A setup with a bound field probe is necessary. Then click Run Cal.";
    public string Status { get => _status; set => Set(ref _status, value); }

    private string _progressText = "";
    public string ProgressText { get => _progressText; private set => Set(ref _progressText, value); }

    public RelayCommand RunCalCommand { get; }
    public RelayCommand StopCommand { get; }

    public CalibrateViewModel(MainViewModel owner)
    {
        _owner = owner;
        SelectedSetup = owner.Setups.FirstOrDefault(s => s.FieldProbeProfileId is not null) ?? owner.Setups.FirstOrDefault();
        // one bus owner (§8.2): no calibration while a playback run holds the instruments
        RunCalCommand = new RelayCommand(async () => await RunAsync(),
            () => !IsRunning && !_owner.Run.IsRunning && SelectedSetup is not null);
        StopCommand = new RelayCommand(() => _cts?.Cancel(), () => IsRunning);
        CombineCommand = new RelayCommand(Combine, () => !IsRunning && UniformField && AllPositionsDone);
        DiscardLastPositionCommand = new RelayCommand(DiscardSelectedPosition, () => !IsRunning && UniformField && SelectedIsDone);
        UseTemplateFrequenciesCommand = new RelayCommand(UseTemplateFrequencies, () => !IsRunning && FrequencyTemplate is not null && SelectedSetup is not null);
        OpenMethodsFolderCommand = new RelayCommand(() => _owner.OpenLibraryFolder(CalMethodLibrary.UserDirectory(_owner.Data), "the lab's calibration methods folder"));
        CopyMethodPresetCommand = new RelayCommand(CopyMethodPreset, () => !IsRunning && SelectedMethod is { BuiltIn: true });
        ReloadMethodsCommand = new RelayCommand(() => _owner.ReloadLibraries(), () => !IsRunning);
        LoadMethods();
        ApplyDefaults(owner.Settings);
    }

    private void AddLog(string type, string detail)
    {
        Log.Insert(0, $"{DateTime.Now:HH:mm:ss}  {type,-18} {detail}");
        Caffeinated.Drivers.TransportTrace.Current?.Mark(type, detail);
    }

    private async Task RunAsync()
    {
        if (SelectedSetup is null) return;
        _rfStateUnknown = false; // the flag belongs to this calibration: nothing comes from the last calibration
        _keyed = false;
        // The calibration makes its own copies now (MainViewModel.Frozen). A Save in Hardware Setups or
        // in the Device List while the calibration is running changes the next calibration. It does not
        // change the meter channels and the drive ceiling of this calibration. And the table that the
        // calibration saves is bound to the setup on which it was made.
        var setup = ModelCopy.Clone(SelectedSetup);

        // ── preflight: everything must resolve before RF is even considered ──
        var profiles = MainViewModel.Frozen(_owner.ProfileLookup());
        if (!profiles.TryGetValue(setup.GeneratorProfileId, out var genP) ||
            !profiles.TryGetValue(setup.PowerMeterProfileId, out var meterP))
        { Status = "The setup is not fully bound. First correct it in Hardware Setups."; return; }

        if (setup.FieldProbeProfileId is null ||
            !profiles.TryGetValue(setup.FieldProbeProfileId, out var probeP))
        { Status = "No field probe is bound to this setup (Hardware Setups)."; return; }

        if (genP.Limits.MaxDriveDbm is not { } maxDrive)
        { Status = $"Generator '{genP.Name}' has no MaxDriveDbm ceiling. Calibration keys RF and refuses to run without a ceiling (Device List tab)."; return; }

        var freqBand = FrequencyBand(out var freqError);
        if (freqBand is null) { Status = $"Frequencies: {freqError}."; return; }

        // The program does not calibrate with a method from a file that does not obey the rules (A-7): the program tells what to correct.
        if (SelectedMethod is { } chosen && chosen.Id != PlainId && chosen.Id != CustomGridId && chosen.Problems() is { Count: > 0 } wrong)
        { Status = $"REFUSED: you cannot use the method '{chosen.Name}' until you correct its file: {string.Join(" ", wrong)}"; return; }
        if (!double.TryParse(TargetVm, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var target) || !(target > 0))
        { Status = "Correct the target level: it must be a number more than zero."; return; }

        // The range must be in the band of the amplifier (and of the generator) in this path. This is
        // the same refusal that the sweep plan makes, because calibration increases power by itself.
        var bandProblems = SetupContext.BandProblems(setup, profiles, freqBand.LowestHz, freqBand.HighestHz);
        if (bandProblems.Count > 0)
        { Status = "REFUSED: " + string.Join("; ", bandProblems); return; }

        // §8.2 lockout, the same as for runs and scans: never share a live bus with EMC32
        if ((genP.TouchesHardware || meterP.TouchesHardware || probeP.TouchesHardware)
            && System.Diagnostics.Process.GetProcessesByName("EMC32").Length > 0)
        { Status = "REFUSED: EMC32 is running (design-plan §8.2). Close it, then calibrate."; return; }

        IsRunning = true;
        Points.Clear();
        Log.Clear();
        Status = "Calibration in progress…";
        _cts = new CancellationTokenSource();

        try
        {
            var bench = _owner.Bench;
            using var gen = new ScpiGenerator(genP, TransportFactory.Create(genP.TransportUri, bench));
            using var meter = new ScpiPowerMeter(meterP, TransportFactory.Create(meterP.TransportUri, bench));
            using var probe = new ScpiFieldProbe(probeP, TransportFactory.Create(probeP.TransportUri, bench));
            // The program calibrates a routed setup through its route: the runner refuses to key RF into a
            // path that nobody set (without this, every routed setup failed before its first point).
            using var switchUnit = setup.IsRouted && setup.SwitchUnitProfileId is { } swId && profiles.TryGetValue(swId, out var swP)
                ? new RegisterSwitchUnit(swP, TransportFactory.Create(swP.TransportUri, bench))
                : null;
            LiveGenerator = gen;
            App.EmergencyRfOff = gen.EmergencyRfOff;

            var tableName = TableNameForThisRun;
            if (UniformField)
            {
                if (SelectedIsDone && Dialogs.Show(
                        $"Position P{SelectedPosition:00} is already calibrated ('{tableName}'). Calibrate it again and replace it?",
                        "Caffeinated EMC — Replace position", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                { Status = "Not run. Select a different position on the grid."; return; }
                AddLog("uniform.position", $"calibrating {Describe(SelectedPosition)} as '{tableName}'");
            }
            else if (_owner.Cals.FirstOrDefault(c => c.Name.Equals(tableName, StringComparison.OrdinalIgnoreCase)) is { } existingTable &&
                     !AskReplace(existingTable, "when this calibration finishes"))
            { Status = $"Not run. The program kept '{tableName}'. To keep the two tables, give this calibration a different name."; return; }
            // Before RF, the operator confirms on the picture that the probe is where the operator says. An incorrect
            // position causes the loss of a calibration (and of a run made from it), so this is the one question that
            // the program asks with a drawing.
            var where = UniformField ? Describe(SelectedPosition) : "the calibration point";
            if (!ProbePromptWindow.Ask(App.Radiated, this,
                    UniformField ? $"Probe at {where}" : "Probe at the calibration point",
                    $"Setup '{setup.Name}' · {freqBand.LowestHz / 1e6:0.###}–{freqBand.HighestHz / 1e6:0.###} MHz · level {target:0.##} V/m · table '{tableName}'.\n\n" +
                    (UniformField ? $"The marker with the ring is {where}. Put the probe there. Point the probe at the antenna as the lab's procedure specifies." :
                                    "One point, one table: put the probe at the position that the lab's procedure gives for this setup.")))
            { Status = "Not run. You did not confirm the probe position."; return; }
            var freqs = freqBand.Frequencies();
            var eventProgress = new Progress<(string Type, string Detail)>(e => AddLog(e.Type, e.Detail));
            // Corrections + the limits of the amplifier in THIS path. (The watchdog guards every leveling
            // step: in calibration the software increases power on its own judgement.)
            SetupContext context;
            try { context = SetupContext.Resolve(setup, profiles, _owner.CorrectionLookup()); }
            catch (InvalidOperationException ex) { Status = ex.Message; return; } // finally disposes _cts
            AddLog("cal.limits", context.Describe());
            _rfStateUnknown = false; // set on the run thread, read after the run completes
            var method = SelectedMethod ?? _plain;
            // Constant-power level setting (IEC 61000-4-3 6.3.3, S-13): the program levels the first position
            // calibrated in the area to the target. Every other position gets that forward power, and the program
            // measures its field. Each completed position has the same power, so the earliest position is the reference.
            IReadOnlyDictionary<double, double>? constantPower = null;
            var constantPowerRef = "";
            if (method.LevelSetting == LevelSettingMethod.ConstantPower && UniformField &&
                PositionTables.Where(kv => kv.Key != SelectedPosition).OrderBy(kv => kv.Value.PerformedAt).Select(kv => kv.Value).FirstOrDefault() is { } reference)
            {
                constantPower = reference.Points.GroupBy(p => p.FrequencyHz).ToDictionary(g => g.Key, g => g.First().ForwardPowerW);
                constantPowerRef = reference.Name;
                var missing = freqs.PointsHz.Count(hz => !constantPower.Keys.Any(f => Math.Abs(f - hz) <= 0.5));
                if (missing > 0)
                {
                    Status = $"Constant power: '{reference.Name}' has no point at {missing} of these {freqs.PointsHz.Count} frequencies. " +
                             "Use the frequency list of the first position (Frequencies: use the frequencies of a template, or the spot list of the first position).";
                    return;
                }
                AddLog("cal.constant-power", $"{Describe(SelectedPosition)} gets the forward power of '{reference.Name}' at each frequency; its field is measured");
            }
            else if (method.LevelSetting == LevelSettingMethod.ConstantPower && UniformField)
                AddLog("cal.constant-power", $"{Describe(SelectedPosition)} is the first position: levelled to the target — the other positions take its forward power");
            var runner = new CalibrationRunner(gen, meter, probe, setup, maxDrive, new CalibrationOptions
            {
                ConstantForwardPowerW = constantPower,
                ConstantPowerReference = constantPowerRef,
                // the saturation check of the method itself (IEC 61000-4-3 6.3.2 step 5): the step down, and the window
                SwitchUnit = switchUnit,
                // The correction tables and switch paths by CONTENT: the next plan finds a table that was imported again, or a path that was edited, with the same name.
                Dependencies = CalDependencies.Of(setup, _owner.CorrectionLookup(), profiles),
                SaturationCheck = method.Linearity.Enabled ? method.Linearity.Clone() : null,
                Progress = new Progress<CalPointProgress>(p =>
                {
                    ProgressText = $"{p.Index} / {p.Total}";
                    Points.Add(new CalRow(
                        (p.FrequencyHz / 1e6).ToString("F3"),
                        p.Leveling.FinalLevelDbm.ToString("F2"),
                        p.ForwardW.ToString("F1"),
                        p.ReflectedW is { } rw ? rw.ToString("F2") : "—",
                        p.SaturationDropDb is { } drop ? $"{drop:F2}{(p.SaturationOk ? "" : "  ✕ FAIL")}" : "—",
                        p.Leveling.Iterations.ToString()));
                }),
                EventSink = (t, d) =>
                {
                    if (t == RfSafety.StateUnknownEvent) _rfStateUnknown = true;
                    ((IProgress<(string, string)>)eventProgress).Report((t, d));
                }
            }, context.Corrections, context.NewWatchdog());

            var token = _cts.Token;
            CalibrationResult result;
            try
            {
                _keyed = true;
                result = await Task.Run(() => runner.RunAsync(freqs, target, tableName, probeP.SerialNumber, token), token);
            }
            catch (Exception ex) when (ex is BusFaultException or TransportException)
            {
                // An interrupted calibration is not a calibration: the program saves nothing, so a
                // half-table can never replace a good table that has the same name.
                Status = $"ABORTED — bus fault. The program saved nothing. {ex.Message}";
                Dialogs.Show(
                    $"A bus fault stopped the calibration. The program saved nothing.\n\n{ex.Message}\n\n" +
                    (_rfStateUnknown
                        ? "⚠ RF OFF COULD NOT BE CONFIRMED. Switch RF off at the generator front panel (or put the " +
                          "amplifier in standby) before you go near the test setup."
                        : "RF OFF was sent and acknowledged."),
                    "Caffeinated EMC — Bus fault", MessageBoxButton.OK,
                    _rfStateUnknown ? MessageBoxImage.Stop : MessageBoxImage.Warning);
                return;
            }

            if (result.Table.Points.Count == 0)
            {
                Status = $"Calibration FAILED — the calibration has no points.{result.Issues.FirstOrDefault()} {RfAtExit}";
                WarnIfRfUnknown();
                return;
            }

            if (method.Id != PlainId) { result.Table.Method = method.Name; result.Table.MethodId = method.Id; }
            result.Table.ValidityDays = method.ValidityDays;
            // IEC 61000-4-3 6.3.2 step 5: where the saturation check failed, the system is not suitable for
            // tests. The program keeps the table only with a reason that a person gives now. The program records
            // the reason in the table and in every report.
            if (result.SaturationFailures.Count > 0 && !AskSaturationOverride(result.Table, result.SaturationFailures))
            {
                Status = $"NOT SAVED: the saturation check failed at {result.SaturationFailures.Count} frequenc{(result.SaturationFailures.Count == 1 ? "y" : "ies")} " +
                         $"(first {result.SaturationFailures[0] / 1e6:F3} MHz) and there is no recorded reason. Refer to the log. Calibrate at a lower level or with a different amplifier.";
                return;
            }
            // A halted or incomplete calibration never replaces a table that is there: the question was
            // "replace it when this calibration finishes", and the calibration did not finish. The program keeps
            // its points with a name that tells what they are, and the table that has that name does not change.
            var kept = "";
            if ((result.Halted || !result.Complete) &&
                _owner.Cals.Any(c => c.Name.Equals(tableName, StringComparison.OrdinalIgnoreCase)))
            {
                kept = tableName;
                tableName = $"{tableName} (incomplete {DateTime.Now:yyyy-MM-dd HHmm})";
                result.Table.Name = tableName;
            }
            _owner.SaveCalTable(result.Table, MainViewModel.SafeFile(tableName),
                $"{result.Table.Points.Count} points at {result.Table.TargetDescription}, probe {result.Table.ProbeSerial}" +
                (result.Complete ? "" : ", INCOMPLETE") + (result.Halted ? ", HALTED" : ""));
            foreach (var existing in _owner.Cals.Where(c => c.Name.Equals(result.Table.Name, StringComparison.OrdinalIgnoreCase)).ToList())
                _owner.Cals.Remove(existing);
            _owner.Cals.Add(result.Table);
            _owner.BuildTree();
            RaiseArea();
            if (UniformField && result.Complete && !result.Halted) AdvanceSelection();
            var keptNote = kept.Length > 0 ? $" '{kept}' is unchanged." : "";

            Status = result.Halted
                ? $"HALTED BY THE WATCHDOG at {result.HaltReason}. {RfAtExit} The program saved the {result.Table.Points.Count} point(s) " +
                  $"from before the trip as '{tableName}'. Find the cause before you calibrate again.{keptNote}"
                : !result.Complete
                ? $"Saved '{tableName}' with {result.Table.Points.Count} points, but {result.Issues.Count} point(s) FAILED (refer to the log). " +
                  $"Examine the table before you use it.{keptNote}"
                : UniformField
                ? $"Position saved as '{tableName}' ({result.Table.Points.Count} points). {AreaText}"
                : $"Calibration complete: the program saved {result.Table.Points.Count} points as '{tableName}'. Bind the table in a template segment, then run.";
            WarnIfRfUnknown();
        }
        catch (OperationCanceledException)
        {
            // The program says only what the engine read back: a generator that does not answer now is not "off".
            Status = $"Calibration cancelled — {RfAtExit}";
            WarnIfRfUnknown();
        }
        catch (Exception ex)
        {
            Status = $"Calibration error: {ex.Message} {RfAtExit}";
            WarnIfRfUnknown();
        }
        finally
        {
            IsRunning = false;
            _cts?.Dispose();
            _cts = null;
            LiveGenerator = null;
            App.EmergencyRfOff = null;
        }
    }
}
