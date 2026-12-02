using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Keysight;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.App;

/// <summary>A conducted template that the window lists: a template of the lab itself (a file) or a shipped preset (an example, built at that moment).</summary>
public sealed record ConductedTemplateChoice(string Label, string Path, ConductedTemplate Template, bool IsExample, string PresetId = "")
{
    public string Name => Template.Name;
    public string Subtitle => (Template.Standard.Length > 0 ? Template.Standard + " · " : "") + $"lines {Template.LinesText} · {Template.EnabledRanges.Count()} range(s)";
    public override string ToString() => Label;
}

public sealed record ConductedRecordRow(string Name, string Verdict, string When, string Folder)
{
    public string ReportPath => SessionReport.LatestIn(Folder);
    public string Title { get; init; } = Name;
    public string Operator { get; init; } = "";
    public string Id => Name;
    public string Kind => "conducted";
    public string Glyph => RecordLook.Glyph(Kind);
    public string State => RecordLook.State(Verdict);
    public string Detail => $"{Name} · {Verdict}" + (Operator.Length > 0 ? $" · {Operator}" : "");
}

/// <summary>
/// The Conducted emissions window (the AC mains port through a LISN on the Keysight MXE, PRELIMINARY). Select a template,
/// see what is necessary for it and if CaffeinatedData has it, and do a read-only check of the receiver. Do a rehearsal on
/// the simulated receiver or run on the real receiver, and switch the LISN at each prompt. See the scan and the finals of
/// each line arrive, and open the record.
/// The test itself is the ConductedRunner of Caffeinated.Engine, so the window adds nothing to what is measured.
/// </summary>
public sealed class ConductedViewModel : ObservableObject
{
    public const string SourceSimulated = "Simulated MXE";
    public const string SourceNetwork = "MXE (VISA address)";

    private readonly CaffeinatedDataLayout _data;
    private readonly AppSettings _settings;
    private readonly AuditLog _audit;
    private readonly MainViewModel? _main;
    private Dictionary<string, EmissionsFactor> _factors = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, LimitLine> _limits = new(StringComparer.OrdinalIgnoreCase);
    private EquipmentRegister? _equipment;
    private CancellationTokenSource? _cancel;

    public IReadOnlyDictionary<string, EmissionsFactor> Factors => _factors;
    public IReadOnlyDictionary<string, LimitLine> Limits => _limits;
    public EquipmentRegister? Equipment => _equipment;

    public ConductedViewModel(CaffeinatedDataLayout data, AppSettings settings, AuditLog audit, MainViewModel? main = null)
    {
        _data = data;
        _settings = settings;
        _audit = audit;
        _main = main;
        _address = settings.ConductedReceiverAddress;
        _source = settings.ConductedReceiverSource == SourceNetwork ? SourceNetwork : SourceSimulated;

        RunCommand = new RelayCommand(async () => await RunAsync(), () => IsIdle && Plan is { Ok: true } && CanReachReceiver);
        StopCommand = new RelayCommand(Stop, () => IsRunning && !_stopping);
        CheckCommand = new RelayCommand(async () => await CheckReceiverAsync(), () => IsIdle && CanReachReceiver);
        ImportCommand = new RelayCommand(Import, () => IsIdle);
        ReloadCommand = new RelayCommand(Reload, () => IsIdle);
        NewTemplateCommand = new ParamCommand(p => EditTemplate(blank: true, presetId: p as string ?? ""));
        EditTemplateCommand = new RelayCommand(() => EditTemplate(blank: false), () => IsIdle && SelectedTemplate is not null);
        DuplicateTemplateCommand = new RelayCommand(() => EditTemplate(blank: false, copy: true), () => IsIdle && SelectedTemplate is not null);
        OpenReportCommand = new ParamCommand(p => { if (p is ConductedRecordRow r) Shell.Open(r.ReportPath, "the report"); });
        OpenFolderCommand = new ParamCommand(p => { if (p is ConductedRecordRow r) Shell.Open(r.Folder, "the record folder"); });
        AddNoteCommand = new ParamCommand(p => { if (p is ConductedRecordRow r) AddNote(r); });
        ReportRecordCommand = new ParamCommand(p => { if (p is ConductedRecordRow r) WriteReport(r.Folder); });
        OpenTemplatesFolderCommand = new RelayCommand(() => Shell.Open(_data.Templates, "the templates folder"));
        OpenLastReportCommand = new RelayCommand(() => Shell.Open(SessionReport.LatestIn(LastRecord), "the report"), () => LastRecord.Length > 0);
        OpenLastFolderCommand = new RelayCommand(() => Shell.Open(LastRecord, "the record folder"), () => LastRecord.Length > 0);
        ReportCommand = new RelayCommand(() => WriteReport(LastRecord), () => LastRecord.Length > 0 && IsIdle);
        PauseContinueCommand = new RelayCommand(() => EndPause(true), () => IsPaused);
        Reload();
    }

    // ---- what the window asks of the person (set by the window; the tests answer them) ----

    public Func<string, string, bool> Confirm { get; set; } = (_, _) => false;
    public Func<string, string, IReadOnlyList<string>, string?> Choose { get; set; } = (_, _, _) => null;
    public Action<string, string> Tell { get; set; } = (_, _) => { };
    public Func<string?> PickFolder { get; set; } = () => null;
    public Action? AskTestDetails { get; set; }
    public Func<ConductedTemplateEditorViewModel, ConductedTemplate?> AskEditTemplate { get; set; } = _ => null;
    public Func<string?> AskNote { get; set; } = () => null;
    /// <summary>A substitute for the line prompts of the run, which answers immediately: true continues, false stops. Null (the window): the pause bar shows the question and waits.</summary>
    public Func<string, bool>? PromptLine { get; set; }
    public Func<string, string, ReportSettings, ReportPreviewer, ReportChoice<ConductedReportOptions>?> AskReportOptions { get; set; } = (_, _, _, _) => null;
    public Action<ConductedRun, string, string> RenderChartPng { get; set; } = (run, line, path) => ConductedChartExport.Png(run, line, path);
    public bool OpenReports { get; set; } = true;
    public string LastWrittenReport { get; private set; } = "";

    private bool _promptInRehearsal;
    /// <summary>A rehearsal asks for the LISN line at each prompt, the same as a real run; if this is off, the simulation continues by itself.</summary>
    public bool PromptInRehearsal { get => _promptInRehearsal; set => Set(ref _promptInRehearsal, value); }

    // ---- the receiver ----

    public IReadOnlyList<string> Sources { get; } = new[] { SourceSimulated, SourceNetwork };
    private string _source;
    public string Source
    {
        get => _source;
        set
        {
            if (!Set(ref _source, value)) return;
            Raise(nameof(IsSimulated)); Raise(nameof(CanReachReceiver));
            if (_settings.ConductedReceiverSource != value) { _settings.ConductedReceiverSource = value; _settings.TrySave(_data); }
            ReceiverFacts.Clear();
            ReceiverSummary = IsSimulated ? "Simulated receiver: the program does not connect to real equipment." : "Not read yet.";
            RefreshSummary();
            Requery();
        }
    }
    public bool IsSimulated => Source == SourceSimulated;
    private string _address;
    public string Address { get => _address; set { if (Set(ref _address, value)) { Raise(nameof(ReceiverUri)); Raise(nameof(CanReachReceiver)); RefreshSummary(); Requery(); } } }
    /// <summary>The address as a VISA resource: an IP alone becomes the LAN VISA address, the same as the Emissions window accepts it.</summary>
    public string ReceiverUri => Address.Contains("://", StringComparison.Ordinal) ? Address : $"visa://TCPIP0::{Address}::inst0::INSTR";
    public bool CanReachReceiver => IsSimulated || Address.Trim().Length > 0;

    private string _receiverSummary = "Simulated receiver: the program does not connect to real equipment.";
    public string ReceiverSummary { get => _receiverSummary; private set => Set(ref _receiverSummary, value); }
    public ObservableCollection<KeyValuePair<string, string>> ReceiverFacts { get; } = new();

    public async Task CheckReceiverAsync()
    {
        if (!IsIdle) return;
        _busy = true;
        Raise(nameof(IsIdle));
        ReceiverFacts.Clear();
        ReceiverSummary = "Reading…";
        try
        {
            var uri = IsSimulated ? "virtual://mxe" : ReceiverUri;
            var bench = IsSimulated ? new VirtualBench() : null;
            var profile = new DeviceProfile { Name = "MXE", Class = DeviceClass.EmiReceiver, TransportUri = uri, Quirks = { ["settleMs"] = "0", ["timeoutMs"] = "5000" } };
            var (snapshot, options) = await Task.Run(() =>
            {
                using var rx = new MxeReceiver(profile, TransportFactory.Create(uri, bench));
                rx.Connect();
                var s = rx.ReadSnapshot();
                using var cx = new MxeConducted(profile, TransportFactory.Create(uri, bench));
                cx.Connect();
                return (s, cx.Options());
            });
            void Fact(string k, string v) => ReceiverFacts.Add(new(k, v));
            Fact("Receiver", snapshot.Idn);
            Fact("Mode", snapshot.Mode);
            Fact("Time domain scan", options.Split(',').Any(o => o.Trim().Equals("TDS", StringComparison.OrdinalIgnoreCase)) ? "yes (TDS)" : "no — a time domain template does a stepped scan instead");
            Fact("Amplitude unit", snapshot.AmplitudeUnit);
            Fact("Sweep", snapshot.ContinuousSweep is { } c ? (c ? "continuous" : "single") : "?");
            if (snapshot.AutoAlign.Length > 0) Fact("Auto align", snapshot.AutoAlign);
            if (snapshot.Scan is { } s) Fact("Scan table 1", $"{Mhz(s.StartHz)}–{Mhz(s.StopHz)} MHz, RBW {s.ResolutionBandwidthHz / 1e3:G6} kHz");
            if (snapshot.FinalDetector.Length > 0) Fact("Final detector 1", $"{snapshot.FinalDetector}, dwell {snapshot.FinalDwellS:G4} s");
            if (options.Length > 0) Fact("Options", options);
            ReceiverSummary = $"Read at {DateTime.Now:HH:mm:ss}{(IsSimulated ? " (simulated)" : "")}. The program changed nothing on the receiver.";
            RefreshSummary();
            if (!IsSimulated && _settings.ConductedReceiverAddress != Address) { _settings.ConductedReceiverAddress = Address; _settings.TrySave(_data); }
        }
        catch (Exception ex)
        {
            ReceiverSummary = $"The program could not read the receiver: {ex.Message}";
            (Summary, Severity) = ($"Check receiver: {ex.Message}", "crit");
        }
        finally
        {
            _busy = false;
            Raise(nameof(IsIdle));
            Requery();
        }
    }

    // ---- templates and the plan ----

    public ObservableCollection<ConductedTemplateChoice> Templates { get; } = new();
    private ConductedTemplateChoice? _selectedTemplate;
    public ConductedTemplateChoice? SelectedTemplate
    {
        get => _selectedTemplate;
        set
        {
            if (!Set(ref _selectedTemplate, value)) return;
            if (value is { IsExample: false } && _settings.LastConductedTemplate != Path.GetFileName(value.Path)) { _settings.LastConductedTemplate = Path.GetFileName(value.Path); _settings.TrySave(_data); }
            CheckPlan();
            Requery();
        }
    }
    public IReadOnlyList<ConductedPresets.Preset> Presets => ConductedPresets.All;

    private ConductedPlan? _plan;
    public ConductedPlan? Plan { get => _plan; private set => Set(ref _plan, value); }
    public ObservableCollection<string> PlanProblems { get; } = new();
    public ObservableCollection<string> PlanWarnings { get; } = new();
    public ObservableCollection<ReadinessItem> PlanProblemLines { get; } = new();
    public ObservableCollection<ReadinessItem> PlanWarningLines { get; } = new();
    public ObservableCollection<string> PlanRanges { get; } = new();
    public ObservableCollection<CorrectionChain> Chains { get; } = new();
    public ObservableCollection<EmissionsTableRow> Tables { get; } = new();
    public ObservableCollection<TemplateChip> TemplateChips { get; } = new();
    private string _storeSummary = "";
    public string StoreSummary { get => _storeSummary; private set => Set(ref _storeSummary, value); }

    private ReadinessItem PlanLine(IssueSeverity severity, string message) =>
        message.StartsWith("range '", StringComparison.Ordinal) || message.StartsWith("no ", StringComparison.Ordinal) || message.Contains("template", StringComparison.Ordinal)
            ? ReadinessItem.Of(severity, message, "Edit…", () => { if (EditTemplateCommand.CanExecute(null)) EditTemplate(blank: false); })
            : ReadinessItem.Of(severity, message);

    public void Reload()
    {
        var store = LabStore.Load(_data);
        _factors = store.EmissionsFactors.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);
        _limits = store.LimitLines.ToDictionary(l => l.Name, StringComparer.OrdinalIgnoreCase);
        _equipment = store.Equipment;
        StoreSummary = _factors.Count + _limits.Count == 0
            ? "CaffeinatedData has no emissions tables: use Import TDK… first. Import the .clf files (LISN, limiter and cable) and the 15.207 .lim files."
            : $"CaffeinatedData: {_factors.Count} emissions factor(s), {_limits.Count} limit line(s)" +
              (_equipment is { } e ? $", equipment register: {e.Paths.Count} signal path(s), {e.Instruments.Count} instrument(s)." : "; no equipment register.");

        var keep = SelectedTemplate?.Path ?? "";
        var keepPreset = SelectedTemplate?.PresetId ?? "";
        Templates.Clear();
        if (Directory.Exists(_data.Templates))
            foreach (var file in Directory.EnumerateFiles(_data.Templates, "*.conducted.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var t = JsonStore.Load<ConductedTemplate>(file);
                    Templates.Add(new ConductedTemplateChoice(t.Name, file, t, false));
                }
                catch (Exception ex) { Log($"the program cannot read the template {Path.GetFileName(file)}: {ex.Message}"); }
            }
        // The shipped presets as examples: Edit on a preset saves a copy as a template of the lab itself.
        foreach (var p in ConductedPresets.All)
        {
            var t = p.Build();
            Templates.Add(new ConductedTemplateChoice($"{t.Name}  (example)", "", t, true, p.Id));
        }
        SelectedTemplate = Templates.FirstOrDefault(t => keep.Length > 0 && t.Path == keep)
                           ?? Templates.FirstOrDefault(t => keepPreset.Length > 0 && t.PresetId == keepPreset)
                           ?? Templates.FirstOrDefault(t => !t.IsExample && Path.GetFileName(t.Path) == _settings.LastConductedTemplate)
                           ?? Templates.FirstOrDefault();
        CheckPlan();
        RefreshRecords();
    }

    public void CheckPlan()
    {
        PlanProblems.Clear(); PlanWarnings.Clear(); PlanProblemLines.Clear(); PlanWarningLines.Clear(); PlanRanges.Clear(); Chains.Clear(); Tables.Clear(); TemplateChips.Clear();
        if (SelectedTemplate?.Template is not { } t) { Plan = null; RefreshSummary(); return; }
        Plan = ConductedPlan.Check(t, _factors, _limits, _equipment);
        foreach (var p in Plan.Problems) { PlanProblems.Add(p); PlanProblemLines.Add(PlanLine(IssueSeverity.Error, p)); }
        foreach (var w in Plan.Warnings) { PlanWarnings.Add(w); PlanWarningLines.Add(PlanLine(IssueSeverity.Warning, w)); }
        foreach (var r in t.Ranges)
            PlanRanges.Add($"{r.Name}: {r.SpanText}, RBW {ConductedRange.FreqText(r.RbwHz)}, {(r.DwellS * 1e3).ToString("G4", CultureInfo.InvariantCulture)} ms dwell, {r.AttenuationDb.ToString("G4", CultureInfo.InvariantCulture)} dB, RF Input {r.RfInput}" +
                           (r.Enabled ? $" — about {r.EstimatedPoints:N0} points" : " — not scanned"));
        Chains.Add(ChainOf(t, _factors, _equipment));
        foreach (var name in t.Factors)
        {
            var f = _equipment?.PathNamed(name)?.Current is { } cal ? EquipmentRegister.TableFor(_factors, cal.Table, "") : EquipmentRegister.TableFor(_factors, name, "");
            Tables.Add(new EmissionsTableRow("factor", name, f is null ? "not in CaffeinatedData" : $"{EmissionsFactorKinds.Describe(f.Kind)}, {f.Points.Count} points", f?.Source?.File ?? "", f is not null));
        }
        foreach (var name in t.Ranges.SelectMany(r => new[] { r.ScanLimitName, r.AverageLimitName }.Concat(r.Finals.Select(f => f.LimitName))).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var found = _limits.TryGetValue(name, out var l);
            Tables.Add(new EmissionsTableRow("limit line", name, found ? $"{l!.Points.Count} points" : "not in CaffeinatedData", l?.Source?.File ?? "", found));
        }
        foreach (var chip in ChipsOf(t, Plan)) TemplateChips.Add(chip);
        RefreshSummary();
    }

    /// <summary>The drawing of what corrects the reading: LISN → limiter → cable → receiver. Each box shows its table, with a ✓ if CaffeinatedData has it.</summary>
    public static CorrectionChain ChainOf(ConductedTemplate t, IReadOnlyDictionary<string, EmissionsFactor> factors, EquipmentRegister? equipment)
    {
        var nodes = new List<CorrectionNode>();
        foreach (var name in t.Factors)
        {
            var path = equipment?.PathNamed(name);
            var table = path?.Current is { } cal ? EquipmentRegister.TableFor(factors, cal.Table, "") : EquipmentRegister.TableFor(factors, name, "");
            var role = name.Contains("LISN", StringComparison.OrdinalIgnoreCase) || name.Contains("AMN", StringComparison.OrdinalIgnoreCase) ? "LISN +"
                     : name.Contains("limit", StringComparison.OrdinalIgnoreCase) || name.Contains("Begrenzer", StringComparison.OrdinalIgnoreCase) ? "LIMITER +"
                     : "CABLE +";
            var detail = table is null ? "not in CaffeinatedData" : path is not null ? $"path · {EquipmentRegister.Describe(path.Current!)}" : $"{table.Points.Count} points";
            nodes.Add(new CorrectionNode(role, name, detail, table is not null, table is null ? $"{name}: not in CaffeinatedData. Import it with Import TDK…, or give the name of a signal path." : $"{name}: {EmissionsFactorKinds.Describe(table.Kind)}. The program adds it to the reading."));
        }
        nodes.Add(new CorrectionNode("RECEIVER", "MXE", $"RF Input {t.EnabledRanges.FirstOrDefault()?.RfInput ?? 2}, {(t.InputCoupling == EmissionsInputCoupling.Dc ? "DC" : "AC")}", true, "The receiver reads dBµV at its input. During the scan, the receiver's own corrections are off."));
        return new CorrectionChain("level at the LISN = reading + LISN + limiter + cable", nodes);
    }

    public static List<TemplateChip> ChipsOf(ConductedTemplate t, ConductedPlan plan)
    {
        var chips = new List<TemplateChip>();
        var problems = plan.Problems.Count;
        var warnings = plan.Warnings.Count;
        chips.Add(problems > 0 ? new TemplateChip($"✖ {problems} problem{(problems == 1 ? "" : "s")} — a run would refuse", "crit", "The Plan pane lists them")
                : warnings > 0 ? new TemplateChip($"✔ ready · {warnings} warning{(warnings == 1 ? "" : "s")}", "warn", "The Plan pane lists them")
                : new TemplateChip("✔ ready", "good", "Every table is in CaffeinatedData and covers its range"));
        if (t.Standard.Length > 0) chips.Add(new TemplateChip(t.Standard));
        chips.Add(new TemplateChip($"lines {t.LinesText}", t.Lines.Count == 0 ? "crit" : "", "Each line has its own scan. Before each scan, the run tells you to switch the LISN."));
        foreach (var r in t.EnabledRanges)
            chips.Add(new TemplateChip($"{r.SpanText} · RBW {ConductedRange.FreqText(r.RbwHz)} · {r.AttenuationDb:G4} dB", "accent",
                $"{r.Name}: {(t.ScanType == ConductedScanType.TimeDomain ? "time domain" : "stepped")}, {(r.DwellS * 1e3):G4} ms dwell, about {r.EstimatedPoints:N0} points, RF Input {r.RfInput}"));
        var detectors = t.EnabledRanges.SelectMany(r => r.Finals.Select(f => f.Detector)).Distinct().Select(EmissionsDetectors.Long).ToList();
        chips.Add(new TemplateChip(detectors.Count == 0 ? "no finals (prescan only)" : $"finals: {string.Join(" + ", detectors)} at a marker", detectors.Count == 0 ? "warn" : ""));
        chips.Add(new TemplateChip($"{(t.InputCoupling == EmissionsInputCoupling.Dc ? "DC" : "AC")} coupled", ""));
        var perLine = ConductedPlan.EstimatePerLine(t);
        chips.Add(new TemplateChip($"≈ {(perLine.TotalMinutes >= 1 ? $"{Math.Ceiling(perLine.TotalMinutes):F0} min" : $"{perLine.TotalSeconds:F0} s")} per line", "",
            "The approximate time for one line: the scan, then the finals (the lab's receiver: 14 s for the mains range, 6 s for each final)"));
        return chips;
    }

    // ---- the run ----

    private bool _isRunning;
    public bool IsRunning
    {
        get => _isRunning;
        private set { if (Set(ref _isRunning, value)) { Raise(nameof(IsIdle)); RefreshSummary(); Requery(); } }
    }
    private bool _busy, _stopping;
    public bool IsIdle => !IsRunning && !_busy;
    private static void Requery() => UiThread.Post(System.Windows.Input.CommandManager.InvalidateRequerySuggested);

    public RelayCommand RunCommand { get; }
    public RelayCommand StopCommand { get; }
    public RelayCommand CheckCommand { get; }
    public RelayCommand ImportCommand { get; }
    public RelayCommand ReloadCommand { get; }
    public ParamCommand NewTemplateCommand { get; }
    public RelayCommand EditTemplateCommand { get; }
    public RelayCommand DuplicateTemplateCommand { get; }
    public RelayCommand OpenTemplatesFolderCommand { get; }
    public ParamCommand OpenReportCommand { get; }
    public ParamCommand OpenFolderCommand { get; }
    public ParamCommand AddNoteCommand { get; }
    public ParamCommand ReportRecordCommand { get; }
    public RelayCommand OpenLastReportCommand { get; }
    public RelayCommand OpenLastFolderCommand { get; }
    public RelayCommand ReportCommand { get; }
    public RelayCommand PauseContinueCommand { get; }

    public ObservableCollection<ConductedLineResult> Lines { get; } = new();
    public ObservableCollection<ConductedFinalResult> Finals { get; } = new();
    public ObservableCollection<string> LogLines { get; } = new();

    private ConductedLineResult? _selectedLine;
    /// <summary>The line that the chart shows: the line that the run scans now, or the selected line.</summary>
    public ConductedLineResult? SelectedLine { get => _selectedLine; set { if (Set(ref _selectedLine, value)) Raise(nameof(ChartFinals)); } }
    /// <summary>The finals of the shown line, as a new list so that the chart draws again when a final arrives.</summary>
    public IReadOnlyList<ConductedFinalResult> ChartFinals => SelectedLine is { } l ? Finals.Where(f => f.Line == l.Line).ToList() : Array.Empty<ConductedFinalResult>();

    private string _summary = "";
    public string Summary { get => _summary; private set => Set(ref _summary, value); }
    private string _severity = "idle";
    public string Severity { get => _severity; private set => Set(ref _severity, value); }
    private string _runText = "";
    public string RunText { get => _runText; private set => Set(ref _runText, value); }
    private double _runFraction;
    public double RunFraction { get => _runFraction; private set => Set(ref _runFraction, value); }
    private ConductedRun? _lastRun;
    public ConductedRun? LastRun { get => _lastRun; private set => Set(ref _lastRun, value); }
    private string _lastRecord = "";
    public string LastRecord { get => _lastRecord; private set => Set(ref _lastRecord, value); }

    // the pause bar: switch the LISN to the next line
    private bool _isPaused;
    public bool IsPaused { get => _isPaused; private set { if (Set(ref _isPaused, value)) Requery(); } }
    private string _pauseTitle = "";
    public string PauseTitle { get => _pauseTitle; private set => Set(ref _pauseTitle, value); }
    private string _pauseText = "";
    public string PauseText { get => _pauseText; private set => Set(ref _pauseText, value); }
    private TaskCompletionSource<bool>? _pause;

    private void BeginPause(string title, string text)
    {
        (PauseTitle, PauseText) = (title, text);
        IsPaused = true;
    }

    private void EndPause(bool ok)
    {
        if (!IsPaused) return;
        IsPaused = false;
        _pause?.TrySetResult(ok);
    }

    private void RefreshSummary()
    {
        if (IsRunning) return;
        if (LastRun is { } r && r.Template.Id == SelectedTemplate?.Template.Id)
        {
            (Summary, Severity) = (VerdictLine(r), r.Verdict switch { "PASS" => "good", "FAIL" => "crit", "PRESCAN ONLY" or "INCOMPLETE" => "warn", _ => "crit" });
            return;
        }
        if (SelectedTemplate is null) { (Summary, Severity) = ("There is no conducted template. Use New… to make one from a preset.", "warn"); return; }
        if (_factors.Count + _limits.Count == 0) { (Summary, Severity) = ("CaffeinatedData has no emissions tables: use Import TDK… first.", "warn"); return; }
        if (Plan is { Ok: false } p) { (Summary, Severity) = ($"The run cannot start: this template has {p.Problems.Count} problem(s). Refer to Plan.", "crit"); return; }
        (Summary, Severity) = IsSimulated
            ? ("Ready to rehearse on the simulated receiver.", "idle")
            : Address.Length == 0
                ? ("Type the receiver's address (its IP, or a VISA address). Then click Check receiver. Check receiver only reads the receiver.", "warn")
                : ($"Ready to run on {ReceiverUri}.", "idle");
    }

    private static string VerdictLine(ConductedRun r)
    {
        var over = r.Finals.Where(f => !f.Pass && f.Integrity.Length == 0).OrderBy(f => f.MarginDb).FirstOrDefault();
        var least = r.Finals.Where(f => f.Limited && f.Integrity.Length == 0).OrderBy(f => f.MarginDb).FirstOrDefault();
        var uncovered = r.Lines.SelectMany(l => l.Uncovered.Select(p => (l.Line, p))).ToList();
        var overloaded = r.Lines.Count(l => l.Integrity.Length > 0) + r.Finals.Where(f => f.Integrity.Length > 0).DistinctBy(f => (f.Line, f.Hz)).Count();
        var rehearsal = r.Simulated ? " (rehearsal)" : "";
        return r.Verdict switch
        {
            "PASS" when least is null => $"PASS{rehearsal} — {r.LineVerdicts}. No final is over a limit.",
            "PASS" => $"PASS{rehearsal} — {r.Finals.Count} final measurement(s), least margin {least.MarginDb:F1} dB at {least.Hz / 1e6:F3} MHz on {least.Line} ({least.DetectorName})",
            "INCOMPLETE" when overloaded > 0 => $"INCOMPLETE{rehearsal} — the receiver reported an overload in {overloaded} measurement(s). The program cannot use those measurements for the verdict. Add attenuation and do the run again." +
                                                (uncovered.Count > 0 ? $" Also, {uncovered.Count} prescan stretch(es) over the limit have no final." : ""),
            "INCOMPLETE" when r.FinalsNotMeasured.Count > 0 => $"INCOMPLETE{rehearsal} — the run could not measure {r.FinalsNotMeasured.Count} selected final(s) (for example {r.FinalsNotMeasured[0]}).",
            "INCOMPLETE" when uncovered.Count == 0 => $"INCOMPLETE{rehearsal} — the run cannot give a verdict. Refer to the warnings.",
            "INCOMPLETE" => $"INCOMPLETE{rehearsal} — {uncovered.Count} stretch(es) of the prescan over the limit have no final (for example {uncovered[0].p.Hz / 1e6:F3} MHz on {uncovered[0].Line}). All the measured finals pass. Increase the range's Max peaks and do the run again.",
            "FAIL" => $"FAIL{rehearsal} — {r.Finals.Count(f => !f.Pass && f.Integrity.Length == 0)} final measurement(s) over the limit. The worst margin is {over!.MarginDb:F1} dB at {over.Hz / 1e6:F3} MHz on {over.Line} ({over.DetectorName})",
            _ => $"{r.Verdict}{rehearsal} — {r.OutcomeDetail}",
        };
    }

    public async Task RunAsync()
    {
        if (!IsIdle || SelectedTemplate?.Template is not { } template || Plan is not { Ok: true }) return;
        var simulated = IsSimulated;
        var uri = simulated ? "virtual://mxe" : ReceiverUri;
        if (!simulated)
        {
            var noEutNamed = _main is { } m && !m.Run.Details.HasEut;
            if (noEutNamed) { AskTestDetails?.Invoke(); noEutNamed = !_main!.Run.Details.HasEut; }
            var tdk = TdkProcesses();
            var message = $"Run '{template.Name}' on {uri}?\n\nThe run CHANGES the receiver's settings: its scan table, detectors, coupling and input. During the run, the receiver's own corrections are off. After the run, the program sets them to their initial condition. " +
                          $"Before the scan of each line ({template.LinesText}), the run tells you to switch the LISN to that line." +
                          (tdk.Count > 0 ? $"\n\nTDK Emissions Lab is running ({string.Join(", ", tdk)}). Close it first, or continue only if it is idle." : "") +
                          (noEutNamed ? "\n\n⚠ There is no EUT name (Test details…). The record will not name an EUT." : "");
            if (!Confirm(message, "Caffeinated EMC — Start a conducted emissions run")) return;
            if (_settings.ConductedReceiverAddress != Address) { _settings.ConductedReceiverAddress = Address; _settings.TrySave(_data); }
        }

        Lines.Clear(); Finals.Clear(); LogLines.Clear();
        SelectedLine = null;
        LastRun = null; LastRecord = "";
        _cancel = new CancellationTokenSource();
        _stopping = false;
        IsRunning = true;
        RunFraction = 0;
        RunText = "Connecting…";
        Summary = simulated ? $"Rehearsal of '{template.Name}' in progress on the simulated receiver…" : $"Run of '{template.Name}' in progress on {uri}…";
        Severity = "warn";

        var details = _main?.Run.Details;
        var run = new ConductedRun
        {
            ReceiverUri = uri, Simulated = simulated,
            Eut = details is { HasEut: true } ? details.Eut + (details.JobReference.Length > 0 ? $" · {details.JobReference}" : "") : (simulated ? "simulated EUT" : ""),
            Operator = _main?.Run.OperatorName ?? Environment.UserName,
            WindowsAccount = $"{Environment.UserName}@{Environment.MachineName}",
            AmbientTempC = _main?.Run.AmbientTempC.Trim() ?? "",
            HumidityPct = _main?.Run.HumidityPct.Trim() ?? "",
            Station = _settings.StationId,
            Details = details is { HasEut: true } ? details.Copy() : null,
        };
        VirtualBench? bench = simulated ? new VirtualBench() : null;
        MxeConducted receiver;
        try
        {
            var profile = new DeviceProfile
            {
                Name = "MXE", Class = DeviceClass.EmiReceiver, Model = "Keysight N9038A MXE", TransportUri = uri,
                Mode = simulated ? DeviceMode.Virtual : DeviceMode.Physical, Quirks = { ["settleMs"] = "0", ["timeoutMs"] = "10000" }
            };
            if (simulated)
            {
                ConductedRehearsal.Stage(bench!.Mxe, template, _factors, _limits);
                bench.Mxe.EmiSetsBit12 = true; // the receiver of the lab does this: bit 12 after every EMI scan, with nothing overloaded
                receiver = new MxeConducted(profile, TransportFactory.Create(uri, bench));
            }
            else receiver = await Task.Run(() => new MxeConducted(profile, TransportFactory.Create(uri)));
            await Task.Run(receiver.Connect);
        }
        catch (Exception ex)
        {
            Log($"the run did not start: {ex.Message}");
            _cancel.Dispose(); _cancel = null;
            IsRunning = false;
            var why = simulated ? $"The rehearsal could not start: {ex.Message}" : $"The program cannot connect to the receiver at {uri}: {ex.Message}";
            (Summary, Severity, RunText) = (why, "crit", "");
            Tell(why + (simulated ? "" : "\n\nMake sure that the address is correct (NI MAX, or the MXE's System > I/O Config). Make sure that the receiver is on and that VISA is installed."), "Caffeinated EMC — Conducted emissions");
            return;
        }

        var token = _cancel.Token;
        _running = run;
        var op = new WindowOperator(this, simulated && !PromptInRehearsal, template.Lines.Count, token);
        var runner = new ConductedRunner(_factors, _limits, _equipment);
        try { using (receiver) run = await Task.Run(() => runner.Run(template, receiver, op, run, token)); }
        catch (Exception ex)
        {
            // The runner records every failure in the run. A failure that is not in the run (the resolve of the plan, the operator link) is still a record, not a window that cannot continue.
            run.Outcome = run.Outcome.Length > 0 ? run.Outcome : "error";
            run.OutcomeDetail = run.OutcomeDetail.Length > 0 ? run.OutcomeDetail : ex.Message;
            run.EndedAt ??= DateTimeOffset.Now;
            Log($"the run stopped because of an error outside the runner: {ex.Message}");
        }
        finally { IsPaused = false; _running = null; }
        _cancel.Dispose(); _cancel = null;
        LastRun = run;
        try
        {
            var dir = ConductedRecords.Save(_data, run, _audit, _main?.Records.AnchorFolder ?? "");
            ConductedJournal.Remove(ConductedRecords.Root(_data), run); // the record is written and logged: the journal is not necessary now
            LastRecord = dir;
            Log($"record: {dir}");
            ReportGeneration.AtClose(_data, dir, template.ReportTemplates, _settings.Reports, Log, renderConducted: RenderChartPng);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"THE PROGRAM COULD NOT WRITE THE RECORD: {ex.Message}");
            Tell($"The run ended ({run.Verdict}), but the program could not write its record to {ConductedRecords.Root(_data)}:\n\n{ex.Message}", "Caffeinated EMC — Conducted emissions record");
        }
        IsRunning = false;
        if (run.Outcome == "complete") RunFraction = 1;
        RunText = $"{run.Outcome}: {run.OutcomeDetail}";
        RefreshSummary();
        RefreshRecords();
    }

    public const string AlignThenRun = "Align now, then run with auto align off";
    public const string RunWithAutoAlignOff = "Run with auto align off, no alignment now";

    /// <summary>The run in progress. The program writes it to the journal after each line and each final (<see cref="ConductedJournal"/>), so that a crash loses nothing that was measured.</summary>
    private ConductedRun? _running;
    private bool _journalFailed;

    /// <summary>Called on the thread of the run itself (the operator callbacks), so the method writes the run as it is, with nothing half-changed.</summary>
    private void Journal()
    {
        if (_running is not { } run || _journalFailed) return;
        try { ConductedJournal.Write(ConductedRecords.Root(_data), run); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _journalFailed = true;
            UiThread.Post(() => Log($"the program could not write the run's journal ({ex.Message}). A crash before the end of the run will cause the loss of the measured data"));
        }
    }

    private void Stop()
    {
        if (!IsRunning) return;
        _stopping = true;
        Requery();
        _cancel?.Cancel();
        EndPause(false);
        Log("stop request: the program tells the receiver to stop (it aborts a scan in progress), and the run stops. The program keeps the record");
        RunText = "Stop in progress — the program tells the receiver to stop…";
    }

    public async Task StopAndWaitAsync()
    {
        Stop();
        while (IsRunning) await Task.Delay(100);
    }

    /// <summary>The link of the runner to the window: the LISN prompt on the pause bar, and all other things posted when they occur.</summary>
    private sealed class WindowOperator(ConductedViewModel vm, bool automatic, int totalLines, CancellationToken cancel) : IConductedOperator
    {
        private int _lines, _finals;

        public bool ConfirmLine(string line, int index, int count)
        {
            vm.Journal();
            UiThread.Post(() => vm.RunText = $"{line}: {(automatic ? "scan in progress (simulated LISN)" : "the run waits for the LISN")}");
            if (automatic) return true;
            var title = $"Switch the LISN to {ConductedLines.Describe(line)}. Then click Scan.";
            var text = $"Line {index + 1} of {count}. Make sure that the EUT operates. Make sure that the LISN is switched to {line} and that its measuring port is connected to the receiver's input. The Stop button stops the run. The program keeps the record.";
            if (vm.PromptLine is { } f)
            {
                var msg = $"[{title}] {text}";
                var dispatcher = System.Windows.Application.Current?.Dispatcher;
                return dispatcher is null || dispatcher.CheckAccess() ? f(msg) : dispatcher.Invoke(() => f(msg));
            }
            if (cancel.IsCancellationRequested) return false;
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            vm._pause = tcs;
            using var stop = cancel.Register(() => tcs.TrySetResult(false));
            UiThread.Post(() => vm.BeginPause(title, text));
            var answer = tcs.Task.GetAwaiter().GetResult();
            vm._pause = null;
            if (answer) UiThread.Post(() => vm.RunText = $"{line}: scan in progress");
            return answer;
        }

        public void Progress(string message) => UiThread.Post(() => vm.Log(message));

        public void LineScanned(ConductedLineResult line)
        {
            vm.Journal();
            UiThread.Post(() =>
            {
            var i = vm.Lines.ToList().FindIndex(l => l.Line == line.Line);
            if (i < 0) vm.Lines.Add(line); else vm.Lines[i] = line;
            vm.SelectedLine = line;
            _lines++;
            vm.RunFraction = Math.Min(1, (double)_lines / Math.Max(1, totalLines));
            vm.RunText = $"{line.Line}: {line.Peaks.Count} peak(s) to measure";
            });
        }

        public void FinalDone(ConductedFinalResult final)
        {
            vm.Journal();
            UiThread.Post(() =>
            {
                vm.Finals.Add(final);
                _finals++;
                vm.Raise(nameof(ChartFinals));
            });
        }

        public bool? AlignFirst(EmiAlignment alignment)
        {
            var text = $"The MXE shows that an alignment is overdue (auto align {alignment.AutoAlign}). Auto align is off during the run. After the run, the program sets auto align to its initial condition.\n\n" +
                       $"Yes — {AlignThenRun} (one or two minutes).\nNo — {RunWithAutoAlignOff}: the receiver measures in its present condition, without an alignment.\nCancel — do not start the run.";
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            string? Ask() => vm.Choose("Caffeinated EMC — The receiver's alignment", text, new[] { AlignThenRun, RunWithAutoAlignOff });
            var choice = dispatcher is null || dispatcher.CheckAccess() ? Ask() : dispatcher.Invoke(Ask);
            return choice is null ? null : choice == AlignThenRun;
        }
    }

    private void Log(string line) => LogLines.Add($"{DateTime.Now:HH:mm:ss}  {line}");

    // ---- reports ----

    public void WriteReport(string recordDir)
    {
        if (recordDir.Length == 0 || !ConductedRecords.IsRecord(recordDir)) { Tell($"This folder is not a conducted emissions record: {recordDir}", "Caffeinated EMC — Report"); return; }
        var settings = _settings.Reports;
        using var previewer = new ReportPreviewer(_data, settings, ReportKind.Conducted, recordDir, renderConducted: RenderChartPng);
        if (AskReportOptions(Path.GetFileName(recordDir), ConductedReportWriter.DefaultFolder(_data, recordDir), settings, previewer) is not { } choice) return;
        if (choice.SaveToTemplate)
        {
            var i = settings.Conducted.FindIndex(t => t.Name.Equals(choice.Template.Name, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) settings.Conducted[i] = choice.Template.Copy(); else settings.Conducted.Add(choice.Template.Copy());
            _settings.TrySave(_data);
        }
        try
        {
            var written = ReportGeneration.Conducted(_data, recordDir, choice.Template, settings.Header, choice.PngsOnly, RenderChartPng);
            LastWrittenReport = written;
            Log($"the program wrote the report '{choice.Template.Name}': {written}");
            if (OpenReports) Shell.Open(written, "the report");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            Tell($"The program could not write the report:\n\n{ex.Message}", "Caffeinated EMC — Report");
        }
    }

    // ---- templates ----

    public void EditTemplate(bool blank, bool copy = false, string presetId = "")
    {
        if (!IsIdle) return;
        var labNames = Templates.Where(t => !t.IsExample).Select(t => t.Template.Name).ToList();
        ConductedTemplate start;
        string? oldPath = null;
        string detail;
        if (blank)
        {
            var preset = ConductedPresets.All.FirstOrDefault(p => p.Id == presetId) ?? ConductedPresets.All[0];
            start = preset.Build();
            start.Id = Guid.NewGuid().ToString("n");
            start.Name = LabStore.UniqueName(start.Name, labNames);
            detail = $"made in the template editor from the preset '{preset.Title}'";
        }
        else if (SelectedTemplate is not { } choice) return;
        else if (copy || choice.IsExample)
        {
            start = choice.IsExample ? ConductedPresets.All.First(p => p.Id == choice.PresetId).Build() : LoadOr(choice.Path);
            if (start.Name.Length == 0) return;
            start.Id = Guid.NewGuid().ToString("n");
            start.Name = LabStore.UniqueName(choice.IsExample ? start.Name : start.Name + " (copy)", labNames);
            detail = choice.IsExample ? $"copied from the example '{choice.Name}'" : $"copied from {Path.GetFileName(choice.Path)}";
        }
        else
        {
            start = LoadOr(choice.Path);
            if (start.Name.Length == 0) return;
            oldPath = choice.Path;
            detail = "edited in the template editor";
        }
        var taken = Templates.Where(t => !t.IsExample && t.Path != oldPath).Select(t => t.Template.Name).ToList();
        var context = copy ? "a copy, saved as the lab's own" : blank ? "new" : SelectedTemplate is { IsExample: true } ? "a copy of the example, saved as the lab's own" : "";
        var editor = new ConductedTemplateEditorViewModel(start, _factors, _limits, taken, _equipment, _settings.Reports.Conducted.Select(r => (r.Name, r.Description))) { Context = context };
        if (AskEditTemplate(editor) is not { } edited) return;

        var path = Path.Combine(_data.Templates, CaffeinatedDataLayout.SafeFile(edited.Name) + ".conducted.json");
        var renamed = oldPath is not null && !string.Equals(Path.GetFullPath(oldPath), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);
        if ((oldPath is null || renamed) && File.Exists(path))
        {
            Tell($"{path} already exists (the name of a different template gives the same file name). Use a different name.", "Caffeinated EMC — Conducted emissions template");
            return;
        }
        try
        {
            Directory.CreateDirectory(_data.Templates);
            _audit.Write(path, "conducted-template", edited.Name, () => JsonStore.Save(path, edited), detail);
            if (renamed) _audit.Delete(oldPath!, "conducted-template", edited.Name, $"renamed to {Path.GetFileName(path)}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Tell($"The program could not save the template to {path}:\n\n{ex.Message}", "Caffeinated EMC — Conducted emissions template");
            return;
        }
        Reload();
        SelectedTemplate = Templates.FirstOrDefault(t => t.Path == path);
        Log($"template saved: {path}");
    }

    private ConductedTemplate LoadOr(string path)
    {
        try { return JsonStore.Load<ConductedTemplate>(path); }
        catch (Exception ex) { Tell($"The program cannot read {path}: {ex.Message}", "Caffeinated EMC — Conducted emissions template"); return new ConductedTemplate(); }
    }

    private void Import()
    {
        var folder = PickFolder();
        if (folder is null) return;
        var result = Caffeinated.Data.TdkImport.TdkImporter.ImportFolder(folder);
        var log = result.SaveTo(_data, _audit);
        Reload();
        Tell($"The program read {result.Factors.Count} factor(s) and {result.Limits.Count} limit line(s): {result.Written} written, {result.Kept} already in CaffeinatedData (kept), {result.Refused} refused." +
             (result.Refused > 0 ? $"\n\nThe import log gives the reason for each refused file:\n{log}" : $"\n\nThe import log: {log}"),
             "Caffeinated EMC — Import TDK");
    }

    // ---- records ----

    public ObservableCollection<ConductedRecordRow> Records { get; } = new();

    public void AddNote(ConductedRecordRow row)
    {
        if (!IsIdle) return;
        var text = AskNote();
        if (string.IsNullOrWhiteSpace(text)) return;
        try
        {
            SessionAmendments.AddNote(row.Folder, _main?.Run.OperatorName ?? Environment.UserName, text, _audit, _main?.Records.AnchorFolder ?? "");
            Log($"the program added the note to {row.Name}. The amended report is {Path.GetFileName(row.ReportPath)}");
        }
        catch (Exception ex)
        {
            Tell($"The program could not add the note to {row.Name}:\n\n{ex.Message}", "Caffeinated EMC — Add a note");
        }
    }

    public void RefreshRecords()
    {
        Records.Clear();
        var root = ConductedRecords.Root(_data);
        if (!Directory.Exists(root)) return;
        foreach (var dir in new DirectoryInfo(root).GetDirectories().OrderByDescending(d => d.Name).Take(200))
        {
            string verdict, title = dir.Name, who = "";
            var when = dir.CreationTime;
            try
            {
                var run = JsonStore.Load<ConductedRun>(Path.Combine(dir.FullName, ConductedRecords.RunFileName));
                verdict = run.Verdict;
                title = run.Template.Name + (run.Simulated ? " · rehearsal" : "");
                who = run.Operator;
                when = run.StartedAt.LocalDateTime;
            }
            catch { verdict = "?"; }
            Records.Add(new ConductedRecordRow(dir.Name, verdict, when.ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture), dir.FullName) { Title = title, Operator = who });
        }
    }

    private static List<string> TdkProcesses()
    {
        static string Safe(Func<string> f) { try { return f() ?? ""; } catch { return ""; } }
        return Process.GetProcesses()
            .Where(p => Safe(() => p.ProcessName).Contains("TDK", StringComparison.OrdinalIgnoreCase) || Safe(() => p.MainWindowTitle).Contains("TDK Emissions", StringComparison.OrdinalIgnoreCase))
            .Select(p => Safe(() => p.ProcessName)).Distinct().ToList();
    }

    private static string Mhz(double hz) => (hz / 1e6).ToString("G9", CultureInfo.InvariantCulture);
}
