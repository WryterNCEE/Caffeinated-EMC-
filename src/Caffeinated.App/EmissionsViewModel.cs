using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Data.TdkImport;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Keysight;
using Caffeinated.Drivers.Sunol;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.App;

/// <summary>A template that the window offers: a template of the lab (CaffeinatedData\Templates) or a supplied example.</summary>
public sealed record EmissionsTemplateChoice(string Label, string Path, EmissionsTemplate Template, bool IsExample)
{
    public override string ToString() => Label;

    /// <summary>The name of the template, without the "(example)" that the label contains.</summary>
    public string Name => Template.Name;

    /// <summary>"example" for a supplied example, "lab" for a template of the lab: the badge adjacent to the name.</summary>
    public string Kind => IsExample ? "example" : "lab";

    /// <summary>One line below the name: standard, distance, the span of the bands and how the run does the prescan.</summary>
    public string Subtitle
    {
        get
        {
            var t = Template;
            var parts = new List<string>();
            if (t.Standard.Length > 0) parts.Add(t.Standard);
            if (t.MeasurementDistance.Length > 0 && !t.Standard.EndsWith(t.MeasurementDistance, StringComparison.OrdinalIgnoreCase)) parts.Add(t.MeasurementDistance);
            var bands = t.Bands.Where(b => b.StopHz > b.StartHz).ToList();
            if (bands.Count > 0)
                parts.Add($"{bands.Count} band{(bands.Count == 1 ? "" : "s")}, {EmissionsViewModel.FreqText(bands.Min(b => b.StartHz))}–{EmissionsViewModel.FreqText(bands.Max(b => b.StopHz))}");
            parts.Add(t.PrescanIsContinuous ? "prescan with continuous movement, max hold" : t.MovesPositioner ? $"prescan at {t.PrescanPositions().Count} positions" : "antenna set manually");
            return string.Join(" · ", parts);
        }
    }
}

/// <summary>One fact about the selected template, shown as a chip. Tone is "" (plain), "accent", "good", "warn" or "crit".</summary>
public sealed record TemplateChip(string Text, string Tone = "", string Tip = "");

/// <summary>One table that the selected template names, and if CaffeinatedData has it.</summary>
public sealed record EmissionsTableRow(string Use, string Name, string Status, string Source, bool Found);

/// <summary>One positioner channel of the station as the Positioner tab edits it: its name, mast or turntable, address.</summary>
public sealed class PositionerChannelRow : ObservableObject
{
    public const string KindMast = "Mast", KindTurntable = "Turntable";
    private readonly Action _changed;

    public PositionerChannelRow(EmiPositionerChannel c, Action changed, Action<PositionerChannelRow> remove)
    {
        _name = c.Name;
        _isTurntable = c.IsTurntable;
        _address = c.Address;
        _travelMin = c.TravelMinM is { } lo ? EmissionsFinalRow.Num(lo) : "";
        _travelMax = c.TravelMaxM is { } hi ? EmissionsFinalRow.Num(hi) : "";
        _changed = changed;
        RemoveCommand = new RelayCommand(() => remove(this));
    }

    private string _travelMin, _travelMax;
    /// <summary>The travel of the mast, m, as typed: empty = 1–4 m (the travel that a station has until it gives a different travel).</summary>
    public string TravelMin { get => _travelMin; set { if (Set(ref _travelMin, (value ?? "").Trim())) { Raise(nameof(TravelText)); _changed(); } } }
    public string TravelMax { get => _travelMax; set { if (Set(ref _travelMax, (value ?? "").Trim())) { Raise(nameof(TravelText)); _changed(); } } }

    /// <summary>
    /// The travel of the mast, as the limit of the code that moves it: the typed pair, or if there is none, the default
    /// 1–4 m. A pair that is not a travel (one box empty, minimum not less than maximum, more than 20 m) also gives the
    /// default, and <see cref="TravelProblem"/> says so.
    /// </summary>
    public MastTravel Travel =>
        TravelMin.Length == 0 && TravelMax.Length == 0 ? MastTravel.Default
        : EmissionsBandEditor.TryNum(TravelMin, out var lo) && EmissionsBandEditor.TryNum(TravelMax, out var hi) && new MastTravel(lo, hi).Problem() is null ? new MastTravel(lo, hi)
        : MastTravel.Default;

    /// <summary>What is incorrect in the typed travel. "" if it is a travel, or empty (the default).</summary>
    public string TravelProblem =>
        TravelMin.Length == 0 && TravelMax.Length == 0 ? ""
        : !EmissionsBandEditor.TryNum(TravelMin, out var lo) || !EmissionsBandEditor.TryNum(TravelMax, out var hi) ? $"mast '{Name}': type both numbers of the travel, m (1 and 5.6), or keep both boxes empty for 1–4 m"
        : new MastTravel(lo, hi).Problem() is { } p ? $"mast '{Name}': {p}" : "";

    /// <summary>"travel 1–5.6 m", or "travel 1–4 m (not set)".</summary>
    public string TravelText => TravelProblem.Length > 0 ? "not a travel: 1–4 m used" : TravelMin.Length == 0 && TravelMax.Length == 0 ? "1–4 m until set" : $"travel {Travel.Text}";

    private string _name;
    /// <summary>The name that the lab uses for it ("3 m", "10 m"): a template selects it by this name.</summary>
    public string Name { get => _name; set { if (Set(ref _name, (value ?? "").Trim())) _changed(); } }

    private bool _isTurntable;
    public bool IsTurntable { get => _isTurntable; set { if (Set(ref _isTurntable, value)) { Raise(nameof(Kind)); _changed(); } } }

    /// <summary>"Mast" or "Turntable", for the selection list.</summary>
    public string Kind { get => IsTurntable ? KindTurntable : KindMast; set => IsTurntable = value == KindTurntable; }

    private string _address;
    /// <summary>visa://GPIB0::22::INSTR, or only the GPIB number.</summary>
    public string Address { get => _address; set { if (Set(ref _address, (value ?? "").Trim())) _changed(); } }

    public Sc99vAxis Axis => IsTurntable ? Sc99vAxis.Turntable : Sc99vAxis.Tower;
    public RelayCommand RemoveCommand { get; }

    public EmiPositionerChannel ToSetting()
    {
        var s = new EmiPositionerChannel { Name = Name, IsTurntable = IsTurntable, Address = Address };
        // the program keeps the travel as typed if it is a travel. It does not save a pair that is not a travel (during that time the boxes say so)
        if (!IsTurntable && TravelProblem.Length == 0 && (TravelMin.Length > 0 || TravelMax.Length > 0)) (s.TravelMinM, s.TravelMaxM) = (Travel.MinM, Travel.MaxM);
        return s;
    }
    public override string ToString() => Name;
}

/// <summary>One candidate final point while the operator selects: a trace point, ticked or not ticked, and its source.</summary>
public sealed class PeakChoiceRow : ObservableObject
{
    public PeakChoiceRow(EmissionsPoint point, bool ticked, string source, EmissionsScanResult? scan = null)
    {
        Point = point;
        _ticked = ticked;
        Source = source;
        Scan = scan;
    }

    public EmissionsPoint Point { get; }
    /// <summary>The scan that contains the point (the operator selects the final points from all the scans of the run at one time).</summary>
    public EmissionsScanResult? Scan { get; }
    public string Band => Scan?.Band ?? "";
    public string Polarization => Scan?.Polarization ?? "";
    public double Hz => Point.Hz;
    public string Mhz => (Point.Hz / 1e6).ToString("F3", CultureInfo.InvariantCulture);
    public string Level => Point.CorrectedDb.ToString("F1", CultureInfo.InvariantCulture);
    public string Margin => Point.MarginDb is { } m ? m.ToString("F1", CultureInfo.InvariantCulture) : "—";
    public bool IsOverLimit => Point.MarginDb is < 0;
    /// <summary>"suggested" (a peak of the prescan), "added" (the operator added it), "measured" (the run measured this final before: the window does not offer it again).</summary>
    public string Source { get; }
    public bool CanTick => Source != "measured";

    private bool _ticked;
    public bool Ticked { get => _ticked; set { if (CanTick && Set(ref _ticked, value)) Raise(nameof(CanRemove)); } }
    /// <summary>The right-click of the chip can remove it from the list: a candidate that is not marked and not measured (the lab's list of 2026-10-23, item 8).</summary>
    public bool CanRemove => CanTick && !Ticked;

    /// <summary>"634.740 H": the first line of the chip.</summary>
    public string Chip => $"{Mhz} {Polarization}";
    /// <summary>"−1.7 dB" (red when it is more than the limit), "3.6 dB", or "measured".</summary>
    public string ChipMargin => Source == "measured" ? "measured" : Point.MarginDb is { } m ? $"{m:+0.0;-0.0} dB" : "";
    /// <summary>"2.00 m · 90°": the mast and turntable position at which the prescan saw this point highest (the run moved them). "" if the run did not move them.</summary>
    public string ChipWhere => Scan?.BestPositionAt(Hz)?.Short() ?? "";
    /// <summary>The same in words ("mast 2.00 m, turntable 90°"), "" if the run did not move the positioner.</summary>
    public string Where => Scan?.BestPositionAt(Hz)?.Describe() ?? "";
    /// <summary>The tooltip of the chip: the band, and where the prescan saw the point highest.</summary>
    public string ChipTip => Where.Length > 0 ? $"{Band} · {Where}" : Band;

    private bool _isCurrent;
    /// <summary>The cursor is on this candidate (the row that the operator looks at).</summary>
    public bool IsCurrent { get => _isCurrent; set => Set(ref _isCurrent, value); }
}

/// <summary>What the chart can show: one band, or (Band null) every band of the template on one axis.</summary>
public sealed record EmissionsChartBandChoice(string Name, EmissionsBand? Band);

/// <summary>
/// One limit line across one band, for the chart: the scan limit (drawn from the trace, solid) or the limit of a final
/// (dashed). The chart writes its <see cref="Label"/> at the right end of the line and in the legend, and draws the line
/// in its <see cref="Colour"/>. Both come from Settings → Emissions if the lab set them. If not, they are the file name of
/// the line and the palette of Caffeinated EMC (<see cref="EmissionsLimitStyles"/>; the lab's list of 2026-10-23, item 2).
/// </summary>
public sealed record ChartLimit(string Band, string Name, string Label, bool IsScanLimit, IReadOnlyList<(double Hz, double Db)> Points)
{
    /// <summary>A colour name or #RRGGBB. "" = the red of the chart.</summary>
    public string Colour { get; init; } = "";

    /// <summary>
    /// Samples of the line across the band: its value at each edge and its own points between the edges. The steps
    /// stay. A point of 500 dB or more means that the line is off there. Null if the line does not cover the band:
    /// the plan says so.
    /// </summary>
    public static ChartLimit? Sample(EmissionsBand band, string name, string label, bool isScan, LimitLine line)
    {
        try
        {
            var pts = new List<(double Hz, double Db)> { (band.StartHz, line.DbAt(band.StartHz)) };
            pts.AddRange(line.Points.Where(p => p.FrequencyHz > band.StartHz && p.FrequencyHz < band.StopHz).Select(p => (p.FrequencyHz, p.ValueDb)));
            pts.Add((band.StopHz, line.DbAt(band.StopHz)));
            return new ChartLimit(band.Name, name, label, isScan, pts);
        }
        catch (Exception) { return null; }
    }
}

/// <summary>One record in Results\Emissions.</summary>
public sealed record EmissionsRecordRow(string Name, string Verdict, string When, string Folder)
{
    /// <summary>The newest amendment after a note is added. If there is none, the report issued at close.</summary>
    public string ReportPath => SessionReport.LatestIn(Folder);

    /// <summary>The name of the template (and "rehearsal" if it was a rehearsal). The folder name stays the ID, in the tooltip.</summary>
    public string Title { get; init; } = Name;
    public string Operator { get; init; } = "";

    // the shared record line (App.xaml RecordLineTemplate, UX audit §6)
    public string Id => Name;
    public string Kind => "emissions";
    public string Glyph => RecordLook.Glyph(Kind);
    public string State => RecordLook.State(Verdict);
    public string Detail => $"{Name} · {Verdict}" + (Operator.Length > 0 ? $" · {Operator}" : "");
}

/// <summary>
/// The Emissions window (radiated emissions on the Keysight MXE, PRELIMINARY). The operator selects a template, sees
/// what it must have and if CaffeinatedData has it, and does a read-only check of the receiver. The operator then does a
/// rehearsal on the simulated receiver or a run on the real receiver, sees each scan and final measurement when it
/// arrives, and opens the record. The EmissionsRunner of Caffeinated.Engine does the scan (caffeinated-emissions runs
/// the same runner). Thus the window adds nothing to the measured data.
/// </summary>
public sealed class EmissionsViewModel : ObservableObject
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

    /// <summary>The contents of CaffeinatedData, as loaded (the template editor and the tests read them).</summary>
    public IReadOnlyDictionary<string, EmissionsFactor> Factors => _factors;
    public IReadOnlyDictionary<string, LimitLine> Limits => _limits;
    public EquipmentRegister? Equipment => _equipment;
    private CancellationTokenSource? _cancel;

    public EmissionsViewModel(CaffeinatedDataLayout data, AppSettings settings, AuditLog audit, MainViewModel? main = null)
    {
        _data = data;
        _settings = settings;
        _audit = audit;
        _main = main;
        _address = settings.EmiReceiverAddress ?? "";
        // the sources that this PC used last: the chamber PC opens on its real receiver and controller (a real run
        // still asks before it touches the receiver). A new PC does rehearsals until a person selects the real sources
        _source = settings.EmiReceiverSource == SourceNetwork ? SourceNetwork : SourceSimulated;
        _positionerSource = settings.EmiPositionerSource == PositionerGpib ? PositionerGpib : PositionerSimulated;
        if (!IsPositionerReal) _positionerSummary = "Simulated controller: the program does not connect to a real instrument."; else _positionerSummary = "Not read yet.";

        RunCommand = new RelayCommand(async () => await RunAsync(), () => IsIdle && Plan is { Ok: true } && CanReachReceiver);
        StopCommand = new RelayCommand(Stop, () => IsRunning && !_stopping);
        CheckCommand = new RelayCommand(async () => await CheckReceiverAsync(), () => IsIdle && CanReachReceiver);
        ImportCommand = new RelayCommand(Import, () => IsIdle);
        ReloadCommand = new RelayCommand(Reload, () => IsIdle);
        NewTemplateCommand = new RelayCommand(() => EditTemplate(blank: true), () => IsIdle);
        EditTemplateCommand = new RelayCommand(() => EditTemplate(blank: false), () => IsIdle && SelectedTemplate is not null);
        DuplicateTemplateCommand = new RelayCommand(() => EditTemplate(blank: false, copy: true), () => IsIdle && SelectedTemplate is not null);
        OpenReportCommand = new ParamCommand(p => { if (p is EmissionsRecordRow r) Shell.Open(r.ReportPath, "the report"); });
        OpenFolderCommand = new ParamCommand(p => { if (p is EmissionsRecordRow r) Shell.Open(r.Folder, "the record folder"); });
        AddNoteCommand = new ParamCommand(p => { if (p is EmissionsRecordRow r) AddNote(r); });
        OpenTemplatesFolderCommand = new RelayCommand(() => Shell.Open(_data.Templates, "the templates folder"));
        // a read-only check, thus it is also permitted at a pause of a run (what the check reads there: where the mast is)
        CheckPositionerCommand = new RelayCommand(async () => await CheckPositionerAsync(),
            () => CanMovePositioner && (!IsPositionerReal || Channels.Any(c => c.Address.Length > 0)));
        _loadingChannels = true;
        foreach (var c in settings.PositionerChannels()) Channels.Add(NewChannel(c));
        _loadingChannels = false;
        _selectedMast = Masts.FirstOrDefault();
        _selectedTurntable = Turntables.FirstOrDefault();
        AddMastCommand = new RelayCommand(() => AddChannel(turntable: false), () => IsIdle);
        AddTurntableCommand = new RelayCommand(() => AddChannel(turntable: true), () => IsIdle);
        InitJog();
        InitChoice();
        _peakSelection = settings.EmiPeakSelection == SelectAutomatic ? SelectAutomatic : SelectManual;
        _askForMore = settings.EmiAskForMore;
        _antennaTurnS = settings.EmiAntennaTurnS.ToString("G4", CultureInfo.InvariantCulture);
        _mastSpeed = settings.EmiMastSpeed?.ToString(CultureInfo.InvariantCulture) ?? "";
        _turntableSpeed = settings.EmiTurntableSpeed?.ToString(CultureInfo.InvariantCulture) ?? "";
        OpenLastReportCommand = new RelayCommand(() => Shell.Open(SessionReport.LatestIn(LastRecord), "the report"), () => LastRecord.Length > 0);
        ReportCommand = new RelayCommand(() => WriteReport(LastRecord), () => LastRecord.Length > 0 && IsIdle);
        ReportRecordCommand = new ParamCommand(p => { if (p is EmissionsRecordRow r) WriteReport(r.Folder); });
        OpenLastFolderCommand = new RelayCommand(() => Shell.Open(LastRecord, "the record folder"), () => LastRecord.Length > 0);
        FindInstrumentsCommand = new RelayCommand(FindInstruments, () => IsIdle);
        Reload();
    }

    // ---- what the window asks of the person (set by the window; the tests answer them) ----

    /// <summary>Asks a yes/no question (start the run, continue with TDK open). Default: no.</summary>
    public Func<string, string, bool> Confirm { get; set; } = (_, _) => false;

    /// <summary>
    /// A replacement for the pauses of the run (set the position; maximise) that answers immediately: true continues,
    /// false stops. Null (the window): the pause bar above the tabs shows the question and waits, and the operator can
    /// use the Positioner tab during that time. A modal dialog would be in front of the jog buttons that the question
    /// is about.
    /// </summary>
    public Func<string, bool>? PromptPosition { get; set; }

    // ---- the run's pauses: set the position, maximise ----

    private bool _isPaused;
    /// <summary>A jog or Go to ran during a pause of the run: the next move asks for the chamber clear again.</summary>
    internal bool _movedDuringPause;
    private int _overLimitSuggested;
    /// <summary>The run waits for the operator at a position or maximise prompt (the bar above the tabs).</summary>
    public bool IsPaused { get => _isPaused; private set { if (Set(ref _isPaused, value)) { Raise(nameof(CanJog)); Raise(nameof(CanMovePositioner)); Raise(nameof(CanTurnAntenna)); Requery(); } } }

    private string _pauseTitle = "";
    public string PauseTitle { get => _pauseTitle; private set => Set(ref _pauseTitle, value); }

    private string _pauseText = "";
    public string PauseText { get => _pauseText; private set => Set(ref _pauseText, value); }

    private string _pauseButton = "Continue";
    /// <summary>What the primary button does: "Scan" at a position prompt, "Measure" at a maximise prompt.</summary>
    public string PauseButton { get => _pauseButton; private set => Set(ref _pauseButton, value); }

    public RelayCommand PauseContinueCommand { get; private set; } = null!;

    /// <summary>Measure all, at a maximise prompt: this final now, and the other selected points without the pause.</summary>
    public RelayCommand PauseMeasureAllCommand { get; private set; } = null!;

    private bool _measureRest;
    /// <summary>The operator selected Measure all: the run measures the remaining finals without the maximise pause, until the operator selects the points again (or until the next run).</summary>
    public bool MeasureRest { get => _measureRest; private set => Set(ref _measureRest, value); }

    /// <summary>The pause is a maximise prompt. The window offers Measure all there.</summary>
    public bool IsMaximisePause => IsPaused && PauseButton == "Measure";

    private TaskCompletionSource<bool>? _pause;

    private string _liveReading = "";
    /// <summary>While the operator maximises: the level of the meters at this time, corrected, with the margin (the thread of the runner reads it between its checks for the answer).</summary>
    public string LiveReading { get => _liveReading; private set => Set(ref _liveReading, value); }

    private void BeginPause(string title, string text, string button, string band)
    {
        ShowBand(band);
        (PauseTitle, PauseText, PauseButton) = (title, text, button);
        IsPaused = true;
        Raise(nameof(IsMaximisePause)); Raise(nameof(CanTurnAntenna));
        if (CanJog && !IsMoving) _ = RefreshReadingsAsync(); // the bar shows where the mast and turntable are
    }

    /// <summary>Reads the mast and turntable in the background and shows them (the pause bar, the Positioner tab). Nothing moves. If a read fails, the old reading stays.</summary>
    public Task RefreshReadingsAsync() => Task.Run(() =>
    {
        var bench = IsPositionerReal ? null : PositionerTwin;
        foreach (var axis in new[] { Sc99vAxis.Tower, Sc99vAxis.Turntable })
        {
            if (ChannelUri(axis) is not { } uri) continue;
            try
            {
                using var p = new Sc99vPositioner(Sc99vPositioner.ProfileFor(axis, uri), TransportFactory.Create(uri, bench), axis);
                p.Connect();
                var at = p.ReadPosition();
                var pol = axis == Sc99vAxis.Tower ? p.ReadPolarization() : null;
                UiThread.Post(() => ShowPosition(axis, at, pol));
            }
            catch (Exception) { /* not read: the readout keeps its last value */ }
        }
    });

    private void EndPause(bool ok)
    {
        if (!IsPaused) return;
        IsPaused = false;
        Raise(nameof(IsMaximisePause)); Raise(nameof(CanTurnAntenna));
        _pause?.TrySetResult(ok);
    }

    /// <summary>
    /// The chart follows the run. With every band on one axis, it shows the band of the run without a change. If it
    /// shows only a different band, it moves to the band of the run. Thus the operator never reads a pause or a
    /// selection from the chart of a different band.
    /// </summary>
    private void ShowBand(string band)
    {
        if (SelectedBand is null) return;
        if (Bands.FirstOrDefault(b => b.Name == band) is { } b && !ReferenceEquals(SelectedBand, b)) SelectedBand = b;
    }

    /// <summary>A folder selection dialog for Import TDK… (null = cancelled).</summary>
    public Func<string?> PickFolder { get; set; } = () => null;

    /// <summary>A plain message.</summary>
    public Action<string, string> Tell { get; set; } = (_, _) => { };
    /// <summary>Opens the Test details dialog (a real run that has no EUT name asks for one first). The window sets it.</summary>
    public Action? AskTestDetails { get; set; }

    // ---- the receiver ----

    public IReadOnlyList<string> Sources { get; } = new[] { SourceSimulated, SourceNetwork };

    private string _source;
    public string Source
    {
        get => _source;
        set
        {
            if (!Set(ref _source, value)) return;
            Raise(nameof(IsSimulated));
            Raise(nameof(CanReachReceiver));
            ReceiverFacts.Clear();
            ReceiverSummary = IsSimulated ? "Simulated receiver: the program does not connect to a real instrument." : "Not checked yet.";
            if (_settings.EmiReceiverSource != value) { _settings.EmiReceiverSource = value; _settings.TrySave(_data); }
            RefreshSummary();
            Requery();
        }
    }

    public bool IsSimulated => Source == SourceSimulated;

    private string _address;
    /// <summary>visa://TCPIP0::&lt;ip&gt;::inst0::INSTR, visa://GPIB0::18::INSTR or tcp://&lt;ip&gt;:5025. An IP address only becomes the VISA LAN address.</summary>
    public string Address
    {
        get => _address;
        set
        {
            if (!Set(ref _address, value.Trim())) return;
            Raise(nameof(CanReachReceiver));
            Raise(nameof(ReceiverUri));
            RefreshSummary(); // the banner gives the address: it follows the typed text
            Requery();        // Check receiver and Run depend on it (a pasted address gives WPF no input event, and thus WPF does not ask again)
        }
    }

    public string ReceiverUri => Address.Contains("://", StringComparison.Ordinal) ? Address : $"visa://TCPIP0::{Address}::inst0::INSTR";

    public bool CanReachReceiver => IsSimulated || Address.Length > 0;

    /// <summary>In a rehearsal, still show the position prompt at each polarisation (off: the simulation turns the antenna automatically).</summary>
    private bool _promptInRehearsal;
    public bool PromptInRehearsal { get => _promptInRehearsal; set => Set(ref _promptInRehearsal, value); }

    // ---- choosing the final points ----

    public const string SelectAutomatic = "Automatic", SelectManual = "Manual";
    /// <summary>The old name of Manual in a saved setting: the program still loads it.</summary>
    public const string SelectReview = "Review";
    public IReadOnlyList<string> PeakSelections { get; } = new[] { SelectAutomatic, SelectManual };

    private string _peakSelection = SelectManual;
    /// <summary>
    /// Automatic: the peaks of the prescan go to finals as the prescan selected them. Review: the run pauses after each
    /// scan with the peaks ticked. The operator can remove them, add to them (click the chart) or keep them. The run asks
    /// for more points after the finals. Manual: the same pause with nothing ticked. A rehearsal without prompts is
    /// automatic for all values of this setting.
    /// </summary>
    public string PeakSelection
    {
        get => _peakSelection;
        set
        {
            if (!PeakSelections.Contains(value) || !Set(ref _peakSelection, value)) return;
            if (_settings.EmiPeakSelection != value) { _settings.EmiPeakSelection = value; _settings.TrySave(_data); }
        }
    }

    private bool _askForMore;
    /// <summary>In Review or Manual: after the finals of each scan, ask one more time for other points (off: one selection for each scan, no extra click).</summary>
    public bool AskForMore
    {
        get => _askForMore;
        set { if (Set(ref _askForMore, value) && _settings.EmiAskForMore != value) { _settings.EmiAskForMore = value; _settings.TrySave(_data); } }
    }

    private string _antennaTurnS = "10";
    /// <summary>
    /// The time that the real boom continues to turn after the controller says that the turn is complete, s (0–120).
    /// The run and the H/V buttons wait for this time before they continue. The SC110V of the lab answers P? with the
    /// new polarisation immediately, while the boom still turns (a scan started while the antenna turned, 2026-10-22).
    /// This PC keeps the value.
    /// </summary>
    public string AntennaTurnS
    {
        get => _antennaTurnS;
        set
        {
            if (!Set(ref _antennaTurnS, value ?? "")) return;
            if (double.TryParse(_antennaTurnS, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && s >= 0 && s <= 120 && _settings.EmiAntennaTurnS != s)
            {
                _settings.EmiAntennaTurnS = s;
                _settings.TrySave(_data);
            }
        }
    }

    /// <summary>The turn time of the boom as set (the saved value if the box does not contain a value that the program can use).</summary>
    public TimeSpan AntennaTurn => TimeSpan.FromSeconds(double.TryParse(_antennaTurnS, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && s >= 0 && s <= 120 ? s : _settings.EmiAntennaTurnS);

    private string _mastSpeed = "", _turntableSpeed = "";
    /// <summary>
    /// The speed of the station for the mast: 0 (slowest) to 3 (fastest) of the SC110V, written and read back before
    /// every move. Empty means that the speed of the controller does not change. This is the box of the Positioner tab,
    /// and this PC keeps it (the lab's list of 2026-10-23, item 14). The speed in a template has priority. The program
    /// does not keep other typed text.
    /// </summary>
    public string MastSpeed { get => _mastSpeed; set { if (Set(ref _mastSpeed, value ?? "")) SaveSpeed(_mastSpeed, Sc99vAxis.Tower); } }
    /// <summary>The speed of the station for the turntable. See <see cref="MastSpeed"/>.</summary>
    public string TurntableSpeed { get => _turntableSpeed; set { if (Set(ref _turntableSpeed, value ?? "")) SaveSpeed(_turntableSpeed, Sc99vAxis.Turntable); } }

    /// <summary>"" is no speed (null). "0"–"3" is a speed. All other text is not a speed (false).</summary>
    private static bool TryParseSpeed(string text, out int? speed)
    {
        speed = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) || n is < 0 or > 3) return false;
        speed = n;
        return true;
    }

    private void SaveSpeed(string text, Sc99vAxis axis)
    {
        if (!TryParseSpeed(text, out var speed)) return;
        if (axis == Sc99vAxis.Tower) { if (_settings.EmiMastSpeed == speed) return; _settings.EmiMastSpeed = speed; }
        else { if (_settings.EmiTurntableSpeed == speed) return; _settings.EmiTurntableSpeed = speed; }
        _settings.TrySave(_data);
    }

    /// <summary>The speed of the station for <paramref name="axis"/> as set: the box if it contains a speed. If not, the saved value.</summary>
    private int? StationSpeed(Sc99vAxis axis) =>
        TryParseSpeed(axis == Sc99vAxis.Tower ? _mastSpeed : _turntableSpeed, out var typed) ? typed
        : axis == Sc99vAxis.Tower ? _settings.EmiMastSpeed : _settings.EmiTurntableSpeed;

    /// <summary>The speed of a move on <paramref name="axis"/>: the speed in the selected template. If there is none, the speed of the station. null = the speed of the controller does not change.</summary>
    public int? SpeedFor(Sc99vAxis axis)
    {
        var limits = SelectedTemplate?.Template.Positioner;
        return (axis == Sc99vAxis.Tower ? limits?.MastSpeed : limits?.TurntableSpeed) ?? StationSpeed(axis);
    }

    private bool _isChoosingPeaks;
    /// <summary>The run waits for the operator to select the final points (the Chart tab shows the list).</summary>
    public bool IsChoosingPeaks { get => _isChoosingPeaks; private set { if (Set(ref _isChoosingPeaks, value)) Requery(); } }

    private string _choiceTitle = "";
    public string ChoiceTitle { get => _choiceTitle; private set => Set(ref _choiceTitle, value); }

    private string _choiceHint = "";
    public string ChoiceHint { get => _choiceHint; private set => Set(ref _choiceHint, value); }

    /// <summary>The candidates, in frequency order: the suggestions of the prescan, the points that the operator added, and the finals measured before (grey).</summary>
    public ObservableCollection<PeakChoiceRow> PeakChoices { get; } = new();

    private PeakChoiceRow? _selectedChoice;
    /// <summary>The row that the operator looks at (the chart puts it in the centre).</summary>
    public PeakChoiceRow? SelectedChoice
    {
        get => _selectedChoice;
        set
        {
            var before = _selectedChoice;
            if (!Set(ref _selectedChoice, value)) return;
            if (before is not null) before.IsCurrent = false;
            if (value is not null) value.IsCurrent = true;
            if (value is null || _cursorFollowing) return;
            // the cursor goes to the row that the operator looks at, on the band of that row
            _cursorScan = value.Scan;
            _cursorFollowing = true;
            try { CursorPolarization = value.Polarization; CursorHz = value.Hz; }
            finally { _cursorFollowing = false; }
        }
    }

    // ---- the cursor: one point of one trace, walked with the arrow keys, marked with Space (TDK's marker, with keys) ----

    private bool _cursorFollowing;
    private double _cursorHz;
    /// <summary>The frequency of the cursor, Hz. 0 = none.</summary>
    public double CursorHz { get => _cursorHz; set { if (Set(ref _cursorHz, value)) { Raise(nameof(CursorText)); Requery(); } } }
    private string _cursorPolarization = "";
    /// <summary>The trace that the cursor is on, "H" or "V".</summary>
    public string CursorPolarization { get => _cursorPolarization; set { if (Set(ref _cursorPolarization, value ?? "")) Raise(nameof(CursorText)); } }

    /// <summary>The cursor in words: frequency, polarisation, level, margin, and if the point is marked.</summary>
    public string CursorText
    {
        get
        {
            if (CursorScan() is not { } scan || EmissionsPeaks.Nearest(scan.Points, CursorHz) is not { } p) return IsChoosingPeaks ? "No cursor: click a trace, or press an arrow key." : "";
            var mark = RowAtCursor() is { Ticked: true } ? "marked for a final" : "not marked";
            var where = scan.BestPositionAt(p.Hz) is { } at ? $" · {at.Describe()}" : ""; // where the prescan saw the point highest, if the run moved the positioner
            return $"{p.Hz / 1e6:F3} MHz · {scan.Polarization} · {scan.Band} · {p.CorrectedDb:F1} dBµV/m" + (p.MarginDb is { } m ? $" · margin {m:F1} dB" : "") + where + $" · {mark}";
        }
    }

    /// <summary>
    /// The scan that the cursor is on: the scan on which it was put. Two bands share their edge frequency (3600 MHz),
    /// and the frequency alone gave the lower band. Thus → never went past it, and a click there marked the point of the
    /// other band. If there is no such scan: the polarisation of the cursor in the band that contains its frequency.
    /// </summary>
    private EmissionsScanResult? CursorScan() =>
        _cursorScan is { } on && on.Polarization.Equals(CursorPolarization, StringComparison.OrdinalIgnoreCase) && on.Points.Count > 0
            && CursorHz >= on.Points[0].Hz - 1 && CursorHz <= on.Points[^1].Hz + 1 && _choiceCandidates.Any(c => ReferenceEquals(c.Scan, on))
            ? on
            : _choiceCandidates.Select(c => c.Scan).FirstOrDefault(s => s.Polarization.Equals(CursorPolarization, StringComparison.OrdinalIgnoreCase)
                                                                     && s.Points.Count > 0 && CursorHz >= s.Points[0].Hz - 1 && CursorHz <= s.Points[^1].Hz + 1);

    /// <summary>The scan on which the cursor was put last (a click, an arrow, a candidate).</summary>
    private EmissionsScanResult? _cursorScan;

    /// <summary>Every point of the polarisation of the cursor, band after band, in frequency order: the arrow keys move through these points.</summary>
    private List<(EmissionsScanResult Scan, EmissionsPoint Point)> CursorTrace() =>
        _choiceCandidates.Select(c => c.Scan).Where(s => s.Polarization.Equals(CursorPolarization, StringComparison.OrdinalIgnoreCase))
            .SelectMany(s => s.Points.Select(p => (s, p))).OrderBy(x => x.p.Hz).ToList();

    private PeakChoiceRow? RowAtCursor() =>
        CursorScan() is { } scan ? PeakChoices.FirstOrDefault(c => ReferenceEquals(c.Scan, scan) && Math.Abs(c.Hz - CursorHz) < 0.5) : null;

    /// <summary>The cursor was put at a position (a click, a selected candidate): the chart zooms on it, so that the arrows can then adjust the point.</summary>
    public event Action<double>? CursorPlaced;

    /// <summary>Puts the cursor on the nearest point of its trace at this frequency (a click on the chart). If there is no polarisation at this time: the trace that is on top there.</summary>
    public void PlaceCursor(double hz)
    {
        if (!IsChoosingPeaks) return;
        // the polarisation of the cursor in the band that contains the click, not the band that the cursor is in now. With
        // every band on one axis, that band stops at 3.6 GHz, and a click at 5 GHz went to its last point (the review of 2026-10-22)
        var scan = (CursorPolarization.Length > 0 ? ScanAt(hz, CursorPolarization) : null) ?? ScanAt(hz);
        if (scan is null || EmissionsPeaks.Nearest(scan.Points, hz) is not { } p) return;
        // a click on the ring of a candidate selects that row
        var half = scan.Points.Count > 1 ? Math.Abs(scan.Points[1].Hz - scan.Points[0].Hz) * 0.5 : 1;
        SetCursor(scan, p);
        SelectedChoice = PeakChoices.FirstOrDefault(c => ReferenceEquals(c.Scan, scan) && Math.Abs(c.Hz - p.Hz) <= half);
        CursorPlaced?.Invoke(p.Hz);
    }

    private void SetCursor(EmissionsScanResult scan, EmissionsPoint p)
    {
        _cursorScan = scan;
        _cursorFollowing = true;
        try { CursorPolarization = scan.Polarization; CursorHz = p.Hz; }
        finally { _cursorFollowing = false; }
    }

    /// <summary>Moves the cursor this number of points along its trace (negative: back). The cursor stops at the ends.</summary>
    public void MoveCursor(int steps)
    {
        if (!IsChoosingPeaks) return;
        var trace = CursorTrace();
        if (trace.Count == 0) { if (_choiceCandidates.Count > 0) { CursorPolarization = _choiceCandidates[0].Polarization; trace = CursorTrace(); } if (trace.Count == 0) return; }
        // from the point that the cursor is on: the point of its band, where two bands share the edge frequency
        var on = CursorScan();
        var i = CursorHz <= 0 ? -1
            : trace.FindIndex(x => ReferenceEquals(x.Scan, on) && Math.Abs(x.Point.Hz - CursorHz) < 0.5) is var exact and >= 0 ? exact
            : trace.FindIndex(x => x.Point.Hz >= CursorHz - 0.5);
        if (i < 0) i = steps >= 0 ? -1 : trace.Count;
        var j = Math.Clamp(i + steps, 0, trace.Count - 1);
        SetCursor(trace[j].Scan, trace[j].Point);
        SelectedChoice = RowAtCursor();
    }

    /// <summary>Moves the cursor to the previous or next candidate (any polarisation), in frequency order.</summary>
    public void JumpCursor(int direction)
    {
        if (!IsChoosingPeaks || PeakChoices.Count == 0) return;
        var rows = PeakChoices.OrderBy(c => c.Hz).ThenBy(c => c.Polarization).ToList();
        var i = rows.FindIndex(c => ReferenceEquals(c, SelectedChoice));
        if (i < 0) i = direction > 0 ? rows.FindIndex(c => c.Hz > CursorHz) - 1 : rows.FindLastIndex(c => c.Hz < CursorHz) + 1;
        var j = Math.Clamp(i + direction, 0, rows.Count - 1);
        SelectedChoice = rows[j];
        CursorPlaced?.Invoke(rows[j].Hz);
    }

    /// <summary>Moves the cursor to the trace of the other polarisation, to the point nearest to its position.</summary>
    public void TogglePolarization()
    {
        if (!IsChoosingPeaks) return;
        var pols = _choiceCandidates.Select(c => c.Polarization).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (pols.Count < 2) return;
        var i = pols.FindIndex(p => p.Equals(CursorPolarization, StringComparison.OrdinalIgnoreCase));
        var next = pols[(i + 1) % pols.Count];
        var hz = CursorHz;
        CursorPolarization = next;
        var scan = CursorScan() ?? _choiceCandidates.Select(c => c.Scan).First(s => s.Polarization.Equals(next, StringComparison.OrdinalIgnoreCase));
        var p = EmissionsPeaks.Nearest(scan.Points, hz > 0 ? hz : scan.Points[0].Hz) ?? scan.Points[0];
        SetCursor(scan, p);
        SelectedChoice = RowAtCursor();
    }

    /// <summary>Marks the point at the cursor for a final, or unmarks it. A point that is not in the list goes into the list, marked.</summary>
    public void MarkAtCursor()
    {
        if (!IsChoosingPeaks || CursorScan() is not { } scan || EmissionsPeaks.Nearest(scan.Points, CursorHz) is not { } p) return;
        if (RowAtCursor() is { } row)
        {
            if (row.CanTick) row.Ticked = !row.Ticked;
            SelectedChoice = row;
        }
        else
        {
            var added = new PeakChoiceRow(p, true, "added", scan);
            Track(added);
            PeakChoices.Add(added);
            SortChoices();
            SelectedChoice = added;
        }
        Raise(nameof(CursorText));
        Raise(nameof(MeasureMarkedText));
    }

    /// <summary>Marks every suggested point (the peaks of the prescan): the points that Automatic would measure.</summary>
    public void AutoSelect()
    {
        foreach (var c in PeakChoices.Where(c => c.Source == "suggested")) c.Ticked = true;
        Raise(nameof(CursorText));
        Raise(nameof(MeasureMarkedText));
    }

    public void ClearMarks()
    {
        foreach (var c in PeakChoices.Where(c => c.CanTick)) c.Ticked = false;
        Raise(nameof(CursorText));
        Raise(nameof(MeasureMarkedText));
    }

    /// <summary>
    /// Removes an unmarked candidate from the list: the right-click of a chip, or Delete with the cursor on it (the lab's
    /// list of 2026-10-23, item 8). A marked candidate stays, and the message says to unmark it first. A measured
    /// candidate stays. The cursor moves to the next chip. False if nothing was removed.
    /// </summary>
    public bool RemoveCandidate(PeakChoiceRow? row)
    {
        if (!IsChoosingPeaks || row is null || !PeakChoices.Contains(row)) return false;
        if (!row.CanRemove)
        {
            ChoiceError = row.Source == "measured" ? $"{row.Chip} is measured: it stays in the list." : $"{row.Chip} is marked. To remove it, unmark it first (click it, or press Space).";
            return false;
        }
        var i = PeakChoices.IndexOf(row);
        PeakChoices.Remove(row);
        ChoiceError = "";
        if (ReferenceEquals(SelectedChoice, row)) SelectedChoice = PeakChoices.Count == 0 ? null : PeakChoices[Math.Min(i, PeakChoices.Count - 1)];
        Raise(nameof(CursorText));
        Raise(nameof(MeasureMarkedText));
        Requery();
        return true;
    }

    /// <summary>Delete in the chart: removes from the list the candidate that the operator looks at. If there is none, the candidate at the cursor.</summary>
    public bool RemoveAtCursor() => IsChoosingPeaks && RemoveCandidate(SelectedChoice ?? RowAtCursor());

    /// <summary>Removes every unmarked candidate from the list and keeps the marked and the measured candidates: the chips are then the finals to measure. Returns the number removed.</summary>
    public int RemoveUnmarked()
    {
        if (!IsChoosingPeaks) return 0;
        var gone = PeakChoices.Where(c => c.CanRemove).ToList();
        if (gone.Count == 0) return 0;
        foreach (var c in gone) PeakChoices.Remove(c);
        if (SelectedChoice is { } looked && gone.Contains(looked)) SelectedChoice = PeakChoices.FirstOrDefault(c => c.CanTick) ?? PeakChoices.FirstOrDefault();
        ChoiceError = "";
        Raise(nameof(CursorText));
        Raise(nameof(MeasureMarkedText));
        Requery();
        return gone.Count;
    }

    /// <summary>"Measure marked (3)": the text of the button, which follows the marks.</summary>
    public string MeasureMarkedText => $"Measure marked ({PeakChoices.Count(c => c.Ticked && c.CanTick)})";

    /// <summary>Monitors the marks of a candidate row, so that the count and the state of the button follow them.</summary>
    private void Track(PeakChoiceRow row) =>
        row.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(PeakChoiceRow.Ticked)) { Raise(nameof(MeasureMarkedText)); Raise(nameof(CursorText)); Requery(); } };

    public RelayCommand MarkAtCursorCommand { get; private set; } = null!;
    public RelayCommand AutoSelectCommand { get; private set; } = null!;
    public RelayCommand ClearMarksCommand { get; private set; } = null!;
    public RelayCommand RemoveUnmarkedCommand { get; private set; } = null!;
    public RelayCommand TogglePolarizationCommand { get; private set; } = null!;

    private string _addPeakMhz = "";
    /// <summary>A frequency to add, MHz (moved to the nearest point of the scan).</summary>
    public string AddPeakMhz { get => _addPeakMhz; set => Set(ref _addPeakMhz, value ?? ""); }

    private string _choiceError = "";
    public string ChoiceError { get => _choiceError; private set => Set(ref _choiceError, value); }

    private string _choiceNoneLabel = "Measure none";
    /// <summary>"Measure none" on the first selection, "Continue" when the run asks for more.</summary>
    public string ChoiceNoneLabel { get => _choiceNoneLabel; private set => Set(ref _choiceNoneLabel, value); }

    public RelayCommand AddPeakCommand { get; private set; } = null!;
    public RelayCommand MeasureChosenCommand { get; private set; } = null!;
    public RelayCommand MeasureNoneCommand { get; private set; } = null!;

    private TaskCompletionSource<IReadOnlyList<PeakChoice>?>? _choice;
    /// <summary>The scans from which the operator selects the final points, in the order of the runner (the answer goes back in that order).</summary>
    private IReadOnlyList<FinalCandidates> _choiceCandidates = Array.Empty<FinalCandidates>();

    private void InitChoice()
    {
        // a mast that still moves is not a position for a measurement: the move stops (or STOP) first
        PauseContinueCommand = new RelayCommand(() => { if (!IsMoving) EndPause(true); }, () => IsPaused && !IsMoving);
        PauseMeasureAllCommand = new RelayCommand(() => { if (!IsMoving) { MeasureRest = true; EndPause(true); } }, () => IsMaximisePause && !IsMoving);
        AddPeakCommand = new RelayCommand(() => AddPeak(AddPeakMhz), () => IsChoosingPeaks);
        MeasureChosenCommand = new RelayCommand(() => AnswerChoice(PeakChoices.Where(c => c.Ticked && c.CanTick).ToList()), () => IsChoosingPeaks && PeakChoices.Any(c => c.Ticked && c.CanTick));
        MeasureNoneCommand = new RelayCommand(() =>
        {
            if (_overLimitSuggested > 0 && !Confirm($"{_overLimitSuggested} suggested point(s) are over the limit. If you do not measure them, the run is INCOMPLETE.\n\nMeasure none?", "Caffeinated EMC — Final points")) return;
            AnswerChoice(Array.Empty<PeakChoiceRow>());
        }, () => IsChoosingPeaks);
        MarkAtCursorCommand = new RelayCommand(MarkAtCursor, () => IsChoosingPeaks && CursorHz > 0);
        AutoSelectCommand = new RelayCommand(AutoSelect, () => IsChoosingPeaks && PeakChoices.Any(c => c.Source == "suggested"));
        ClearMarksCommand = new RelayCommand(ClearMarks, () => IsChoosingPeaks);
        RemoveUnmarkedCommand = new RelayCommand(() => RemoveUnmarked(), () => IsChoosingPeaks && PeakChoices.Any(c => c.CanRemove));
        TogglePolarizationCommand = new RelayCommand(TogglePolarization, () => IsChoosingPeaks);
    }

    /// <summary>
    /// The question of the runner, shown on the UI thread: the final points from all the scans of the run at one time,
    /// with every band on the chart. The answer completes <see cref="_choice"/>, one selection for each candidate scan.
    /// </summary>
    private void BeginChoices(IReadOnlyList<FinalCandidates> candidates, int round)
    {
        _choiceCandidates = candidates;
        SelectedBand = null; // the full run on one chart
        PeakChoices.Clear();
        const bool tickSuggested = false; // nothing is marked at the start: Auto-select marks the suggestions with one click
        foreach (var c in candidates)
        {
            var measured = Finals.Where(f => f.Band == c.Band.Name && f.Polarization == c.Polarization).Select(f => f.ScanHz > 0 ? f.ScanHz : f.Hz).Distinct().ToList();
            foreach (var hz in measured)
                if (EmissionsPeaks.Nearest(c.Scan.Points, hz) is { } p && !PeakChoices.Any(r => ReferenceEquals(r.Scan, c.Scan) && r.Hz == p.Hz))
                    PeakChoices.Add(new PeakChoiceRow(p, false, "measured", c.Scan));
            foreach (var p in c.Suggested.Where(s => !PeakChoices.Any(r => ReferenceEquals(r.Scan, c.Scan) && r.Hz == s.Hz)))
                PeakChoices.Add(new PeakChoiceRow(p, tickSuggested, "suggested", c.Scan));
        }
        foreach (var row in PeakChoices) Track(row);
        Raise(nameof(MeasureMarkedText));
        SortChoices();
        ChoiceError = "";
        AddPeakMhz = "";
        var suggested = candidates.Sum(c => c.Suggested.Count);
        // more than the LOWEST limit that a line of the chain sets (the average limit of a final is less than the
        // quasi-peak limit of the scan): the same rule as the INCOMPLETE verdict of the run, not the scan limit alone
        var over = candidates.Sum(c => c.OverLimit);
        _overLimitSuggested = over;
        var scans = candidates.Count;
        ChoiceTitle = round == 0
            ? $"Every band and polarisation is scanned: select the final points ({suggested} suggested in {scans} scan(s){(over > 0 ? $", {over} over the limit" : "")})"
            : $"Measure more? ({suggested} suggested point(s) not measured, in {scans} scan(s))";
        ChoiceHint = "← →: move along the trace (Shift: ten points, Ctrl: next candidate) · Tab: other polarisation · Space: mark · Delete or right-click: remove a candidate. " +
                     "If you do not measure a point that is over the limit, the run is INCOMPLETE. When you click Measure marked or Measure none, you also tell the program that the chamber is clear for the next move of the run." +
                     (round == 0 ? "" : " If you click Continue, the run stops.");
        ChoiceNoneLabel = round == 0 ? "Measure none" : "Continue";
        RunText = "every band and polarisation is scanned: the run waits for the final points";
        IsChoosingPeaks = true;
        // the cursor starts on the candidate nearest to the limit, so that one Space marks the worst point
        _cursorHz = 0; _cursorPolarization = "";
        var first = PeakChoices.Where(c => c.CanTick).OrderBy(c => c.Point.MarginDb ?? double.MaxValue).ThenBy(c => c.Hz).FirstOrDefault();
        if (first is not null) SelectedChoice = first;
        else if (candidates.Count > 0 && candidates[0].Scan.Points.Count > 0) SetCursor(candidates[0].Scan, candidates[0].Scan.Points[0]);
        Raise(nameof(CursorText));
    }

    private void SortChoices()
    {
        var sorted = PeakChoices.OrderBy(c => c.Hz).ThenBy(c => c.Polarization).ToList();
        for (var i = 0; i < sorted.Count; i++)
            if (!ReferenceEquals(PeakChoices[i], sorted[i])) PeakChoices.Move(PeakChoices.IndexOf(sorted[i]), i);
    }

    /// <summary>Gives back the ticked rows as one selection for each candidate scan, in the order of the runner.</summary>
    private void AnswerChoice(IReadOnlyList<PeakChoiceRow> rows)
    {
        if (!IsChoosingPeaks) return;
        IsChoosingPeaks = false;
        CursorHz = 0;
        var answers = _choiceCandidates
            .Select(c => new PeakChoice(rows.Where(r => ReferenceEquals(r.Scan, c.Scan)).Select(r => r.Point).ToList(), PeakChoice.Operator))
            .ToList();
        _choice?.TrySetResult(answers);
    }

    /// <summary>
    /// The scan for a clicked or typed frequency: of the scans with a band that contains it, the scan with the highest
    /// reading there. That is the trace on top, and the operator looks at that trace.
    /// </summary>
    private EmissionsScanResult? ScanAt(double hz, string? polarization = null)
    {
        // a scan contains a frequency up to half a step outside its ends: a click immediately after the last point still belongs to this scan
        var holding = _choiceCandidates.Select(c => c.Scan)
            .Where(s => polarization is null || s.Polarization.Equals(polarization, StringComparison.OrdinalIgnoreCase))
            .Where(s => s.Points.Count > 0 && hz >= s.Points[0].Hz - Half(s) && hz <= s.Points[^1].Hz + Half(s)).ToList();
        static double Half(EmissionsScanResult s) => s.Points.Count > 1 ? Math.Abs(s.Points[1].Hz - s.Points[0].Hz) * 0.5 : 1;
        return holding.MaxBy(s => EmissionsPeaks.Nearest(s.Points, hz)?.CorrectedDb ?? double.NegativeInfinity);
    }

    /// <summary>Moves the typed frequency (MHz) to the nearest point of the scan that is on top there, and ticks it. The program refuses a frequency that is outside every scan.</summary>
    public void AddPeak(string mhzText)
    {
        if (!IsChoosingPeaks) return;
        if (!EmissionsBandEditor.TryNum(mhzText, out var mhz) || mhz <= 0) { ChoiceError = $"'{mhzText}' is not a frequency in MHz."; return; }
        var hz = mhz * 1e6;
        if (ScanAt(hz) is not { } scan)
        {
            var lo = _choiceCandidates.Select(c => c.Scan).Where(s => s.Points.Count > 0).Select(s => s.Points[0].Hz).DefaultIfEmpty(0).Min();
            var hi = _choiceCandidates.Select(c => c.Scan).Where(s => s.Points.Count > 0).Select(s => s.Points[^1].Hz).DefaultIfEmpty(0).Max();
            ChoiceError = $"{mhz:G6} MHz is outside the scans ({lo / 1e6:G6}–{hi / 1e6:G6} MHz).";
            return;
        }
        ChoiceError = "";
        var p = EmissionsPeaks.Nearest(scan.Points, hz)!;
        if (PeakChoices.FirstOrDefault(c => ReferenceEquals(c.Scan, scan) && c.Hz == p.Hz) is { } same) { same.Ticked = true; SelectedChoice = same; }
        else { var row = new PeakChoiceRow(p, true, "added", scan); Track(row); PeakChoices.Add(row); SortChoices(); SelectedChoice = row; }
        AddPeakMhz = "";
        Raise(nameof(MeasureMarkedText));
    }

    private string _receiverSummary = "Simulated receiver: the program does not connect to a real instrument.";
    public string ReceiverSummary { get => _receiverSummary; private set => Set(ref _receiverSummary, value); }

    public ObservableCollection<KeyValuePair<string, string>> ReceiverFacts { get; } = new();

    // ---- templates and the plan ----

    public ObservableCollection<EmissionsTemplateChoice> Templates { get; } = new();

    /// <summary>What the selected template does, as chips below the selection list: standard, polarisations, each band and how it scans, the motion, the finals, and if a run would start.</summary>
    public ObservableCollection<TemplateChip> TemplateChips { get; } = new();

    /// <summary>"30 MHz", "1 GHz", "3.6 GHz": a frequency as a person says it.</summary>
    public static string FreqText(double hz) =>
        hz >= 1e9 ? (hz / 1e9).ToString("0.##", CultureInfo.InvariantCulture) + " GHz"
        : hz >= 1e6 ? (hz / 1e6).ToString("0.##", CultureInfo.InvariantCulture) + " MHz"
        : (hz / 1e3).ToString("0.##", CultureInfo.InvariantCulture) + " kHz";

    private EmissionsTemplateChoice? _selectedTemplate;
    public EmissionsTemplateChoice? SelectedTemplate
    {
        get => _selectedTemplate;
        set
        {
            if (!Set(ref _selectedTemplate, value)) return;
            if (value is not null && _settings.LastEmissionsTemplate != System.IO.Path.GetFileName(value.Path))
            {
                _settings.LastEmissionsTemplate = System.IO.Path.GetFileName(value.Path);
                _settings.TrySave(_data);
            }
            CheckPlan();
            FollowTemplatePositioner();
        }
    }

    private EmissionsPlan? _plan;
    public EmissionsPlan? Plan { get => _plan; private set => Set(ref _plan, value); }

    public ObservableCollection<string> PlanProblems { get; } = new();
    public ObservableCollection<string> PlanWarnings { get; } = new();
    /// <summary>The same, one line each for the Plan pane (the full message in the tooltip, a link to the place where the operator corrects it).</summary>
    public ObservableCollection<ReadinessItem> PlanProblemLines { get; } = new();
    public ObservableCollection<ReadinessItem> PlanWarningLines { get; } = new();

    public const string GoPositioner = "Positioner";
    /// <summary>The window uses this to go to a tab that a line of the plan names (<see cref="GoPositioner"/>).</summary>
    public Action<string>? GoTo { get; set; }

    /// <summary>A plan line with its link: the Positioner tab for what the station does not have, the editor for what the template says.</summary>
    private ReadinessItem PlanLine(IssueSeverity severity, string message)
    {
        if (message.Contains("Positioner tab", StringComparison.Ordinal))
            return ReadinessItem.Of(severity, message, "Positioner", () => GoTo?.Invoke(GoPositioner));
        if (message.StartsWith("band '", StringComparison.Ordinal) || message.StartsWith("polarisation '", StringComparison.Ordinal) ||
            message.StartsWith("the template", StringComparison.Ordinal) || message.Contains("prescan", StringComparison.Ordinal))
        {
            var band = message.StartsWith("band '", StringComparison.Ordinal) && message.IndexOf('\'', 6) is var end and > 6 ? message[6..end] : null;
            return ReadinessItem.Of(severity, message, "Edit…", () => { if (EditTemplateCommand.CanExecute(null)) EditTemplate(blank: false, band: band); });
        }
        return ReadinessItem.Of(severity, message);
    }
    public ObservableCollection<string> PlanBands { get; } = new();
    /// <summary>A picture of what corrects the reading: one chain for each different set of tables, with its bands as the caption.</summary>
    public ObservableCollection<CorrectionChain> Chains { get; } = new();

    private double _towerM = double.NaN, _turntableDegValue = double.NaN;
    /// <summary>The last reading of the mast, m (NaN until a read): the marker of the picture.</summary>
    public double TowerM { get => _towerM; private set => Set(ref _towerM, value); }
    /// <summary>The last reading of the turntable, ° (NaN until a read): the needle of the picture.</summary>
    public double TurntableDegValue { get => _turntableDegValue; private set => Set(ref _turntableDegValue, value); }
    private Caffeinated.App.PositionerFacts _livePositioner = Caffeinated.App.PositionerFacts.Default;
    /// <summary>The heights, angles and ranges of the selected template, for the pictures of the Positioner tab.</summary>
    public Caffeinated.App.PositionerFacts LivePositioner { get => _livePositioner; private set => Set(ref _livePositioner, value); }
    public ObservableCollection<EmissionsTableRow> Tables { get; } = new();
    public ObservableCollection<EmissionsBand> Bands { get; } = new();

    /// <summary>What the chart can show: every band of the template on one axis (first, and the default), or one band.</summary>
    public ObservableCollection<EmissionsChartBandChoice> ChartBands { get; } = new();

    /// <summary>The limit lines of the bands of the template for the chart: the scan limit of each band and the limits of its finals (peak, average…), as samples across the band.</summary>
    public ObservableCollection<ChartLimit> ChartLimits { get; } = new();

    private EmissionsChartBandChoice? _selectedChartBand;
    /// <summary>The selection of the chart: "All bands" (its Band null) or one band.</summary>
    public EmissionsChartBandChoice? SelectedChartBand
    {
        get => _selectedChartBand;
        set { if (Set(ref _selectedChartBand, value)) Raise(nameof(SelectedBand)); }
    }

    /// <summary>The one band that the chart shows, null when it shows every band. If you set a band, the chart shows only that band. null makes it show all bands.</summary>
    public EmissionsBand? SelectedBand
    {
        get => SelectedChartBand?.Band;
        set => SelectedChartBand = ChartBands.FirstOrDefault(c => ReferenceEquals(c.Band, value)) ?? ChartBands.FirstOrDefault();
    }

    private string _templateSummary = "";
    public string TemplateSummary { get => _templateSummary; private set => Set(ref _templateSummary, value); }

    private string _storeSummary = "";
    /// <summary>The contents of CaffeinatedData for emissions: "241 factors, 457 limit lines".</summary>
    public string StoreSummary { get => _storeSummary; private set => Set(ref _storeSummary, value); }

    /// <summary>Reads the factors, limits, templates and records from CaffeinatedData again.</summary>
    public void Reload()
    {
        var store = LabStore.Load(_data);
        _factors = store.EmissionsFactors.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);
        _limits = store.LimitLines.ToDictionary(l => l.Name, StringComparer.OrdinalIgnoreCase);
        _equipment = store.Equipment;
        StoreSummary = _factors.Count + _limits.Count == 0
            ? "No emissions tables are available. Use Import TDK… first."
            : $"CaffeinatedData: {_factors.Count} emissions factor(s), {_limits.Count} limit line(s)" +
              (_equipment is { } e ? $", equipment register: {e.Paths.Count} signal path(s), {e.Instruments.Count} instrument(s)." : "; no equipment register.");

        var keep = SelectedTemplate?.Path ?? "";
        Templates.Clear();
        foreach (var (folder, example) in new[] { (_data.Templates, false), (System.IO.Path.Combine(AppContext.BaseDirectory, "emissions"), true) })
        {
            if (!Directory.Exists(folder)) continue;
            foreach (var file in Directory.EnumerateFiles(folder, "*.emissions.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var t = JsonStore.Load<EmissionsTemplate>(file);
                    Templates.Add(new EmissionsTemplateChoice(example ? $"{t.Name}  (example)" : t.Name, file, t, example));
                }
                catch (Exception ex) { Log($"the program cannot read the template {System.IO.Path.GetFileName(file)}: {ex.Message}"); }
            }
        }
        SelectedTemplate = Templates.FirstOrDefault(t => t.Path == keep)
                           ?? Templates.FirstOrDefault(t => System.IO.Path.GetFileName(t.Path) == _settings.LastEmissionsTemplate)
                           ?? Templates.FirstOrDefault();
        CheckPlan();
        RefreshRecords();
    }

    /// <summary>The plan for the selected template, and every table that it names, and if CaffeinatedData has each table.</summary>
    public void CheckPlan()
    {
        PlanProblems.Clear(); PlanWarnings.Clear(); PlanProblemLines.Clear(); PlanWarningLines.Clear(); PlanBands.Clear(); Chains.Clear(); Tables.Clear(); Bands.Clear(); ChartBands.Clear(); ChartLimits.Clear(); TemplateChips.Clear();
        if (SelectedTemplate?.Template is not { } t)
        {
            Plan = null;
            TemplateSummary = "";
            RefreshSummary();
            return;
        }
        Plan = EmissionsPlan.Check(t, _factors, _limits, _equipment);
        LivePositioner = new Caffeinated.App.PositionerFacts(t.PrescanHeightsM, t.PrescanAnglesDeg, t.AutoMastRange.LowM, t.AutoMastRange.HighM, t.Positioner?.TurntableMinDeg, t.Positioner?.TurntableMaxDeg);
        foreach (var p in Plan.Problems) { PlanProblems.Add(p); PlanProblemLines.Add(PlanLine(IssueSeverity.Error, p)); }
        foreach (var w in Plan.Warnings.Concat(StationWarnings(t))) { PlanWarnings.Add(w); PlanWarningLines.Add(PlanLine(IssueSeverity.Warning, w)); }
        TemplateSummary = $"{t.Standard}{(t.MeasurementDistance.Length > 0 ? " · " + t.MeasurementDistance : "")} · polarisations {string.Join(", ", t.Polarizations)}" +
                          (t.Mast.Length > 0 ? $" · mast '{t.Mast}'" : "") + (t.Turntable.Length > 0 ? $" · turntable '{t.Turntable}'" : "") +
                          (t.PrescanIsContinuous ? $" · the run moves the positioner: prescan {t.DescribePrescanMotion()}"
                           : t.MovesPositioner ? $" · the run moves the positioner: prescan at {t.PrescanPositions().Count} position(s), {t.DescribePrescanPositions()}" : "");
        var limitOrder = new List<string>(); // the different limit lines of the template in the order found: the position of a line selects a palette colour if Settings gives none
        foreach (var b in t.Bands)
        {
            Bands.Add(b);
            var s = EmiScanSettings.Of(b);
            PlanBands.Add($"{b.Name}: {Mhz(b.StartHz)}–{Mhz(b.StopHz)} MHz · RBW {b.RbwHz / 1e3:G6} kHz · step {b.StepHz / 1e3:G6} kHz · {s.Points:N0} points · " +
                          (s.Analyzer ? $"analyzer, {s.SweepCount} sweep(s) of ≥ {s.SweepS:G3} s in max hold" : s.Swept ? $"swept, ≥ {s.Expected.TotalSeconds:G3} s per sweep" : $"stepped, ≥ {s.Expected.TotalSeconds:F0} s of dwell per scan") + $" · att {b.AttenuationDb:G4} dB · " +
                          (b.Finals.Count == 0 ? "no finals" : "finals " + string.Join(", ", b.Finals.Select(f => $"{Detector(f.Detector)} {f.DwellS:G4} s"))) + $" · up to {b.MaxPeaks} peaks");
            // the picture below (Chains) shows what corrects the reading: a preamp that is not in the chain shows there, not in a level that is incorrect by 47 dB
            if (b.InternalPreamp) PlanBands.Add("   the receiver's internal preamp ON");
            // the limit lines of the chart: the scan limit, then the limit of each final where it is different. Each line has the colour
            // and the label that Settings → Emissions gives it. If there is none: the palette (by its position in the lines of the template) and its file name
            foreach (var (name, label, isScan) in new[] { (b.ScanLimitName, "scan", true) }.Concat(b.Finals.Select(f => (f.LimitName, Detector(f.Detector), false)))
                         .Where(x => x.Item1.Length > 0).DistinctBy(x => x.Item1, StringComparer.OrdinalIgnoreCase))
                if (_limits.TryGetValue(name, out var line) && ChartLimit.Sample(b, name, label, isScan, line) is { } cl)
                {
                    var at = limitOrder.FindIndex(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
                    if (at < 0) { limitOrder.Add(name); at = limitOrder.Count - 1; }
                    var style = _settings.LimitStyle(name);
                    ChartLimits.Add(cl with { Label = EmissionsLimitStyles.LabelFor(name, line.Source?.File, style?.Label), Colour = EmissionsLimitStyles.ColourFor(style?.Colour, at) });
                }
        }
        ChartBands.Add(new EmissionsChartBandChoice(Bands.Count > 1 ? $"All bands · {Mhz(Bands.Min(b => b.StartHz))}–{Mhz(Bands.Max(b => b.StopHz))} MHz" : "All bands", null));
        foreach (var b in Bands) ChartBands.Add(new EmissionsChartBandChoice(b.Name, b));
        SelectedChartBand = ChartBands.FirstOrDefault();
        foreach (var chip in ChipsOf(t, Plan, StationWarnings(t).Count())) TemplateChips.Add(chip);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Row(string use, string name, Func<string, (bool Found, string Status, string Source)> look)
        {
            if (name.Trim().Length == 0 || !seen.Add(use + "|" + name)) return;
            var (found, status, source) = look(name);
            Tables.Add(new EmissionsTableRow(use, name, status, source, found));
        }
        (bool, string, string) Table(string name)
        {
            var hits = t.Polarizations.Select(p => _factors.TryGetValue($"{name} ({p})", out var f) ? f : null).OfType<EmissionsFactor>().ToList();
            if (hits.Count == 0 && _factors.TryGetValue(name, out var plain)) hits.Add(plain);
            if (hits.Count == 0) return (false, "missing from CaffeinatedData", "");
            var columns = hits.Where(h => h.Column.Length > 0).Select(h => h.Column).ToList();
            var span = $"{hits[0].Points[0].FrequencyHz / 1e6:G6}–{hits[0].Points[^1].FrequencyHz / 1e6:G6} MHz";
            return (true, columns.Count > 0 ? $"{span}, columns {string.Join(" + ", columns)}" : span, hits[0].Source?.File ?? "");
        }
        // a signal path: the table of its current calibration, with the calibration and the equipment that it names
        (bool, string, string) Factor(string name)
        {
            if (_equipment?.PathNamed(name) is not { } path) return Table(name);
            if (path.Current is not { } cal) return (false, "signal path with no current calibration", "");
            var (found, status, source) = Table(cal.Table);
            var who = string.Join(", ", _equipment.Describe(path.Instruments));
            var validity = cal.ValidUntil is { } v ? $"valid to {v:yyyy-MM-dd}" : "no validity stated";
            var swept = cal.SweptThroughOther(path) ? $" · SWEPT THROUGH {string.Join(", ", _equipment.Describe(cal.Instruments))}, not the path as it is now" : "";
            return (found, $"signal path · calibration {cal.MeasuredOn:yyyy-MM-dd}, {validity} · {(found ? status : $"table '{cal.Table}' missing from CaffeinatedData")}{(who.Length > 0 ? $" · {who}" : "")}{swept}", source);
        }
        (bool, string, string) Limit(string name) =>
            _limits.TryGetValue(name, out var l) && l.Points.Count > 0
                ? (true, $"{l.Points[0].FrequencyHz / 1e6:G6}–{l.Points[^1].FrequencyHz / 1e6:G6} MHz, {l.Points.Count} points", l.Source?.File ?? "")
                : (false, "missing from CaffeinatedData", "");
        foreach (var b in t.Bands)
        {
            Row("Antenna factor", b.AntennaFactor, Factor);
            foreach (var f in b.Factors)
                Row(_equipment?.PathNamed(f) is { } p ? EmissionsFactorKinds.Describe(p.Kind) : _factors.TryGetValue(f, out var ff) ? EmissionsFactorKinds.Describe(ff.Kind) : "Factor", f, Factor);
            Row("Scan limit", b.ScanLimitName, Limit);
            foreach (var f in b.Finals) Row($"{Detector(f.Detector)} limit", f.LimitName, Limit);
        }

        // the picture of the chain: one picture for each different set of tables, with the bands that use it as the caption
        var chains = new List<(List<string> Bands, CorrectionChain Chain)>();
        foreach (var b in t.Bands)
        {
            CorrectionNode Node(string role, string name)
            {
                if (name.Trim().Length == 0) return new CorrectionNode(role, "—", "none named", false, $"{role}: no table named");
                var (found, status, source) = Factor(name);
                var detail = _equipment?.PathNamed(name)?.Current is { } cal ? $"cal {cal.MeasuredOn:yyyy-MM-dd}" : found ? status.Split(',')[0] : "missing";
                return new CorrectionNode(role, name, detail, found, $"{name}\n{status}{(source.Length > 0 ? "\n" + source : "")}");
            }
            var nodes = new List<CorrectionNode> { Node("ANTENNA", b.AntennaFactor) };
            foreach (var f in b.Factors)
            {
                var kind = _equipment?.PathNamed(f)?.Kind ?? (_factors.TryGetValue(f, out var ff) ? ff.Kind : (EmissionsFactorKind?)null);
                var role = kind switch
                {
                    EmissionsFactorKind.PreampGain => "PREAMP −",
                    EmissionsFactorKind.CableLoss => "CABLE +",
                    EmissionsFactorKind.AntennaFactor => "ANTENNA",
                    null => "TABLE",
                    _ => EmissionsFactorKinds.Describe(kind.Value).ToUpperInvariant() + " +",
                };
                nodes.Add(Node(role, f));
            }
            nodes.Add(new CorrectionNode("RECEIVER", "MXE", $"RF in {b.RfInput} · att {b.AttenuationDb:G4} dB{(b.InternalPreamp ? " · preamp" : "")}", true,
                                         "The settings of the receiver for this band: RF input, attenuation and internal preamp"));
            var key = string.Join("|", nodes.Select(n => n.Role + "=" + n.Name + "=" + n.Detail));
            var same = chains.FindIndex(c => string.Join("|", c.Chain.Nodes.Select(n => n.Role + "=" + n.Name + "=" + n.Detail)) == key);
            if (same >= 0) chains[same].Bands.Add(b.Name); else chains.Add((new List<string> { b.Name }, new CorrectionChain("", nodes)));
        }
        foreach (var (bands, chain) in chains) Chains.Add(chain with { Caption = t.Bands.Count > 1 ? string.Join(", ", bands) : "" });
        RefreshSummary();
    }

    // ---- the run ----

    private bool _isRunning;
    public bool IsRunning { get => _isRunning; private set { if (Set(ref _isRunning, value)) { if (!value && _motionConfirmedUntil == DateTime.MaxValue) _motionConfirmedUntil = DateTime.MinValue; Raise(nameof(IsIdle)); Raise(nameof(CanJog)); Raise(nameof(CanMovePositioner)); Raise(nameof(CanTurnAntenna)); RefreshSummary(); Requery(); } } }

    /// <summary>
    /// The buttons ask again if they apply. WPF asks again on input, not when a run stops on a different thread.
    /// Without this, Run stayed disabled (and Stop enabled) after a run until the mouse moved across the window.
    /// </summary>
    private static void Requery() => UiThread.Post(System.Windows.Input.CommandManager.InvalidateRequerySuggested);
    public bool IsIdle => !IsRunning && !_busy && !IsMoving;

    /// <summary>
    /// The operator is permitted to move the mast, turntable and antenna manually: when there is no run, or while a run
    /// waits at a position or maximise pause. That pause is there for this purpose. Never during a scan or a measurement.
    /// </summary>
    public bool CanMovePositioner => (!IsRunning || IsPaused) && !_busy && !IsMoving;

    /// <summary>
    /// H / V manually: when there is no run. Also in a run that does not turn the antenna automatically, at its "set the
    /// position" and "turn the antenna" pauses, which ask for this. Never at a maximise pause: the maximisation uses the
    /// mast and the turntable only. The run measured with an antenna turned there and recorded the result as the
    /// polarisation of the run (the review of 2026-10-22). Never in a run that turns the antenna automatically.
    /// </summary>
    public bool CanTurnAntenna => CanMovePositioner && (!IsRunning || (IsPaused && !IsMaximisePause && _runPositioner is null));

    /// <summary>The jog buttons stay enabled while their own move is in progress: a disabled button would release the mouse capture that it has, and thus the hold.</summary>
    public bool CanJog => (!IsRunning || IsPaused) && !_busy;

    private bool _busy;
    private bool _stopping;

    public RelayCommand RunCommand { get; }
    public RelayCommand StopCommand { get; }
    public RelayCommand CheckCommand { get; }
    public RelayCommand ImportCommand { get; }
    public RelayCommand ReloadCommand { get; }
    public RelayCommand NewTemplateCommand { get; }
    public RelayCommand EditTemplateCommand { get; }
    /// <summary>A copy of the selected template (an example or a template of the lab) in the editor, saved with a new name.</summary>
    public RelayCommand DuplicateTemplateCommand { get; }
    public RelayCommand OpenTemplatesFolderCommand { get; }
    public ParamCommand OpenReportCommand { get; }
    public ParamCommand OpenFolderCommand { get; }
    /// <summary>The last run: its report and folder, from the run strip (it is not necessary to go to the Records tab).</summary>
    public RelayCommand OpenLastReportCommand { get; }
    /// <summary>A report with selected sections from the last record (Report… on the run strip).</summary>
    public RelayCommand ReportCommand { get; }
    /// <summary>The same for a record in the list.</summary>
    public ParamCommand ReportRecordCommand { get; }

    /// <summary>The report dialog: which report template, its sections as ticked, PNGs only, and if the program keeps the ticks. null = cancelled. The tests replace it.</summary>
    public Func<string, string, ReportSettings, ReportPreviewer, ReportChoice<EmissionsReportOptions>?> AskReportOptions { get; set; } = (_, _, _, _) => null;

    /// <summary>Draws a chart to a PNG file (the drawing of the window). A test replaces it.</summary>
    public Action<EmissionsRun, IReadOnlyList<EmissionsBand>, EmissionsBand?, string> RenderChartPng { get; set; } = (run, bands, band, path) => EmissionsChartExport.Png(run, bands, band, path);

    /// <summary>Open the written page (or the folder, for PNGs only) when the report is complete. Off in tests.</summary>
    public bool OpenReports { get; set; } = true;

    /// <summary>The path of the last report (or folder) that this procedure wrote.</summary>
    public string LastWrittenReport { get; private set; } = "";

    /// <summary>
    /// Report… on a record: one of the report templates of the lab (Settings → Reports), with its sections as ticked here.
    /// The program writes it to CaffeinatedData\Reports\&lt;record&gt;\&lt;report template&gt;\. The program reads the full
    /// record and does not change it. With PNG charts (or PNGs only), the control of the window draws each chart into
    /// charts\ adjacent to the page.
    /// </summary>
    public void WriteReport(string recordDir)
    {
        if (recordDir.Length == 0 || !EmissionsRecords.IsRecord(recordDir)) { Tell($"This folder is not an emissions record: {recordDir}", "Caffeinated EMC —Report"); return; }
        var settings = _settings.Reports;
        using var previewer = new ReportPreviewer(_data, settings, ReportKind.Emissions, recordDir, RenderChartPng);
        if (AskReportOptions(System.IO.Path.GetFileName(recordDir), EmissionsReportWriter.DefaultFolder(_data, recordDir), settings, previewer) is not { } choice) return;
        if (choice.SaveToTemplate)
        {
            var i = settings.Emissions.FindIndex(t => t.Name.Equals(choice.Template.Name, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) settings.Emissions[i] = choice.Template.Copy(); else settings.Emissions.Add(choice.Template.Copy());
            _settings.TrySave(_data);
        }
        try
        {
            var written = ReportGeneration.Emissions(_data, recordDir, choice.Template, settings.Header, choice.PngsOnly, RenderChartPng);
            LastWrittenReport = written;
            Log($"report '{choice.Template.Name}' written: {written}");
            if (OpenReports) Shell.Open(written, "the report");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            Tell($"The program could not write the report:\n\n{ex.Message}", "Caffeinated EMC —Report");
        }
    }
    public RelayCommand OpenLastFolderCommand { get; }

    public ObservableCollection<EmissionsScanResult> Scans { get; } = new();
    public ObservableCollection<EmissionsFinalResult> Finals { get; } = new();

    /// <summary>
    /// The title line above a printed chart (the lab's list of 2026-10-23, item 10): the template, and the run that the
    /// chart shows (EUT, verdict, start time, operator, "simulated receiver" for a rehearsal). "live" during a run.
    /// </summary>
    public (string Title, string Subtitle) ChartPrintTitle()
    {
        var run = LastRun;
        var name = SelectedTemplate?.Template.Name ?? run?.Template.Name ?? "Emissions";
        var title = $"{name} — radiated emissions";
        if (IsRunning) return (title, $"live, {DateTime.Now:yyyy-MM-dd HH:mm}");
        if (run is null) return (title, "");
        var parts = new List<string>();
        if (run.Eut.Length > 0) parts.Add(run.Eut);
        if (run.Verdict.Length > 0) parts.Add(run.Verdict);
        parts.Add(run.StartedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        if (run.Operator.Length > 0) parts.Add(run.Operator);
        if (run.Simulated) parts.Add("simulated receiver");
        return (title, string.Join(" · ", parts));
    }
    public ObservableCollection<string> LogLines { get; } = new();

    private string _summary = "";
    public string Summary { get => _summary; private set => Set(ref _summary, value); }

    /// <summary>"good", "warn", "crit" or "idle": the colour of the banner.</summary>
    private string _severity = "idle";
    public string Severity { get => _severity; private set => Set(ref _severity, value); }

    private string _runText = "";
    public string RunText { get => _runText; private set => Set(ref _runText, value); }

    private double _runFraction;
    public double RunFraction { get => _runFraction; private set => Set(ref _runFraction, value); }

    private EmissionsRun? _lastRun;
    public EmissionsRun? LastRun { get => _lastRun; private set => Set(ref _lastRun, value); }

    private string _lastRecord = "";
    public string LastRecord { get => _lastRecord; private set => Set(ref _lastRecord, value); }

    /// <summary>What the banner says when nothing is running: the state of the plan, or the verdict of the last run.</summary>
    private void RefreshSummary()
    {
        if (IsRunning) return;
        // the verdict of the last run stays (this includes an abort before the first scan) until the operator selects a different template
        if (LastRun is { } r && r.Template.Id == SelectedTemplate?.Template.Id)
        {
            (Summary, Severity) = (VerdictLine(r), r.Verdict switch { "PASS" => "good", "FAIL" => "crit", "PRESCAN ONLY" or "INCOMPLETE" => "warn", _ => "crit" });
            return;
        }
        if (SelectedTemplate is null) { (Summary, Severity) = ("There is no emissions template. New… makes one. Edit… on an example saves a copy for the lab.", "warn"); return; }
        // a new PC: every table is missing because none was imported, which one line says better than a list of problems
        if (_factors.Count + _limits.Count == 0) { (Summary, Severity) = ("No emissions tables are available. Use Import TDK… first.", "warn"); return; }
        if (Plan is { Ok: false } p) { (Summary, Severity) = ($"The run cannot start: this template has {p.Problems.Count} problem(s). Refer to Plan.", "crit"); return; }
        (Summary, Severity) = IsSimulated
            ? ("Ready to rehearse on the simulated receiver.", "idle")
            : Address.Length == 0
                ? ("Type the address of the receiver (its IP, or a VISA address). Then click Check receiver. Check receiver only reads the receiver.", "warn")
                : ($"Ready to run on {ReceiverUri}.", "idle");
    }

    private static string VerdictLine(EmissionsRun r)
    {
        var over = r.Finals.Where(f => !f.Pass).OrderBy(f => f.MarginDb).FirstOrDefault();
        var least = r.Finals.Where(f => f.Limited).OrderBy(f => f.MarginDb).FirstOrDefault();
        var uncovered = r.Scans.SelectMany(s => s.Uncovered.Select(p => (s.Band, s.Polarization, p))).ToList();
        var overloaded = r.Scans.Count(s => s.Integrity.Length > 0) + r.Finals.Where(f => f.Integrity.Length > 0).DistinctBy(f => (f.Band, f.Polarization, f.Hz)).Count();
        return r.Verdict switch
        {
            "PASS" when r.Finals.Count == 0 => $"PASS{(r.Simulated ? " (rehearsal)" : "")} — every prescan point is under the lowest limit. No finals are necessary.",
            "PASS" when least is null => $"PASS{(r.Simulated ? " (rehearsal)" : "")} — {r.Finals.Count} final measurement(s), all at frequencies where the limit line sets no limit",
            "PASS" => $"PASS{(r.Simulated ? " (rehearsal)" : "")} — {r.Finals.Count} final measurement(s), least margin {least?.MarginDb:F1} dB at {least?.Hz / 1e6:F3} MHz {least?.Polarization}",
            "INCOMPLETE" when overloaded > 0 => $"INCOMPLETE{(r.Simulated ? " (rehearsal)" : "")} — the receiver reported an overload in {overloaded} measurement(s). " +
                            "The program cannot use those measurements for the verdict. Add attenuation and do the run again." + (uncovered.Count > 0 ? $" Also, {uncovered.Count} part(s) of the prescan over the limit have no final." : ""),
            "INCOMPLETE" when r.FinalsNotMeasured.Count > 0 => $"INCOMPLETE{(r.Simulated ? " (rehearsal)" : "")} — the run could not measure {r.FinalsNotMeasured.Count} selected final(s) " +
                            $"(for example {r.FinalsNotMeasured[0]})." + (uncovered.Count > 0 ? $" Also, {uncovered.Count} part(s) of the prescan over the limit have no final." : ""),
            "INCOMPLETE" when uncovered.Count == 0 => $"INCOMPLETE{(r.Simulated ? " (rehearsal)" : "")} — the run cannot give a verdict. Refer to the warnings.",
            "INCOMPLETE" => $"INCOMPLETE{(r.Simulated ? " (rehearsal)" : "")} — {uncovered.Count} part(s) of the prescan over the limit have no final " +
                            $"(for example {uncovered[0].p.Hz / 1e6:F3} MHz {uncovered[0].Polarization}). All the measured finals pass. Increase Max peaks of the band and do the run again.",
            "FAIL" => $"FAIL{(r.Simulated ? " (rehearsal)" : "")} — {r.Finals.Count(f => !f.Pass)} over the limit; worst {over!.MarginDb:F1} dB at {over.Hz / 1e6:F3} MHz {over.Polarization} ({Detector(over.Detector)})",
            _ => $"{r.Verdict}{(r.Simulated ? " (rehearsal)" : "")} — {r.OutcomeDetail}"
        };
    }

    public async Task RunAsync()
    {
        if (!IsIdle || SelectedTemplate?.Template is not { } template || Plan is not { Ok: true }) return;
        var simulated = IsSimulated;
        var uri = simulated ? "virtual://mxe" : ReceiverUri;
        // a run moves the mast and turntable of the template, or reads the position of a final from them
        FollowTemplatePositioner();
        var moving = template.UsesPositioner;
        // a run that moves the real mast and turntable automatically asks first: one time for the full run, not for each move
        var moves = moving && IsPositionerReal ? MovingText(template) : "";

        if (!simulated)
        {
            // a real run gives the name of its EUT: the dialog opens first if there is no EUT name
            // (no main view model, as in a headless test or tool, means that there are no details to ask for)
            var noEutNamed = _main is { } m && !m.Run.Details.HasEut;
            if (noEutNamed) { AskTestDetails?.Invoke(); noEutNamed = !_main!.Run.Details.HasEut; }
            var tdk = TdkProcesses();
            var noEut = noEutNamed ? "\n\n⚠ No EUT is named (Test details…). The record will name no EUT." : "";
            var message = $"Run '{template.Name}' on {uri}?\n\nThe run CHANGES the receiver's settings." +
                          (tdk.Count > 0 ? $"\n\nTDK Emissions Lab is running ({string.Join(", ", tdk)}). Close it first, or continue only if it is idle." : "") +
                          moves + noEut;
            if (!Confirm(message, "Caffeinated EMC — Start an emissions run")) return;
            if (_settings.EmiReceiverAddress != Address) { _settings.EmiReceiverAddress = Address; _settings.TrySave(_data); }
        }
        // a rehearsal on the simulated receiver with the real controller moves the real mast: it asks the same question
        else if (moves.Length > 0 && !Confirm($"Rehearse '{template.Name}' on the simulated receiver, with the REAL controller?{moves}", "Caffeinated EMC — Start a rehearsal that moves the positioner"))
            return;
        if (moves.Length > 0) _motionConfirmedUntil = DateTime.MaxValue; // for the pauses of this run. After the run, the program asks again

        Scans.Clear(); Finals.Clear(); LogLines.Clear();
        LastRun = null; LastRecord = "";
        _cancel = new CancellationTokenSource();
        _stopping = false;
        _movedDuringPause = false; // a jog in the last pause of the last run does not belong to this run
        IsRunning = true;
        var totalScans = template.Bands.Count * template.Polarizations.Count;
        RunFraction = 0;
        RunText = "Connection in progress…";
        Summary = simulated ? $"Rehearsal of '{template.Name}' on the simulated receiver in progress…" : $"Run of '{template.Name}' on {uri} in progress…";
        Severity = "warn";

        var details = _main?.Run.Details;
        var run = new EmissionsRun
        {
            ReceiverUri = uri, Simulated = simulated,
            Eut = details is { HasEut: true } ? details.Eut + (details.JobReference.Length > 0 ? $" · {details.JobReference}" : "") : (simulated ? "simulated EUT" : ""),
            Operator = _main?.Run.OperatorName ?? Environment.UserName,
            WindowsAccount = $"{Environment.UserName}@{Environment.MachineName}",
            AmbientTempC = _main?.Run.AmbientTempC.Trim() ?? "",
            HumidityPct = _main?.Run.HumidityPct.Trim() ?? "",
            Positioner = PositionerDescription(),
            Station = _settings.StationId,
            Details = details is { HasEut: true } ? details.Copy() : null,
        };
        run.Warnings.AddRange(StationWarnings(template));
        var positionerBench = IsPositionerReal ? null : PositionerTwin;
        // a rehearsal with the simulated controller: the receiver twin on the same bench sees its emissions from the position where the run puts the mast
        VirtualBench? bench = simulated ? positionerBench ?? new VirtualBench() : null;
        var twinScale = PositionerTwin.Sc99v.Tower.TimeScale;
        MxeScanner scanner;
        IEmissionsPositioner? positioner = null;
        try
        {
            if (moving)
            {
                // the mover of the run for the mast and turntable of the template, for the full time of the run. The run refuses a mast that is not set up, and gives the reason
                var mast = UriOf(SelectedMast) is { } mastUri ? (mastUri, SelectedMast!.Name) : ((string, string)?)null;
                var table = UriOf(SelectedTurntable) is { } tableUri ? (tableUri, SelectedTurntable!.Name) : ((string, string)?)null;
                // the turn time of the real boom after the controller says that the turn is complete. The boom of the twin uses its own 4 s
                var mastTiming = PositionerTiming.For(Sc99vAxis.Tower) with { Poll = TimeSpan.FromMilliseconds(100), AntennaTurn = positionerBench is null ? AntennaTurn : TimeSpan.Zero };
                var tableTiming = PositionerTiming.For(Sc99vAxis.Turntable) with { Poll = TimeSpan.FromMilliseconds(100) };
                // the speed of each mover: the speed in the template. If there is none, the speed of the station (the boxes of the Positioner tab)
                var (mastSpeed, tableSpeed) = (StationSpeed(Sc99vAxis.Tower), StationSpeed(Sc99vAxis.Turntable));
                // the travel of the mast from the equipment set-up of the station: the hard limit of every move. The template can only make it narrower
                var travel = SelectedMast?.Travel;
                FitTwinToMast(SelectedMast);
                positioner = await Task.Run(() => Sc99vRunPositioner.Open(template, mast, table, positionerBench, mastTiming, tableTiming, mastSpeed, tableSpeed, travel));
                positioner.PositionRead += (axis, at) => UiThread.Post(() => ShowPosition(axis, at, null));
                // the mast of the twin moves faster than a real mast, so that a rehearsal does not wait for it
                if (positionerBench is not null && twinScale < RehearsalTimeScale) PositionerTwin.Sc99v.TimeScale = RehearsalTimeScale;
            }
            var profile = new DeviceProfile
            {
                Name = "MXE", Class = DeviceClass.EmiReceiver, Model = "Keysight N9038A MXE", TransportUri = uri,
                Mode = simulated ? DeviceMode.Virtual : DeviceMode.Physical, Quirks = { ["settleMs"] = "0", ["timeoutMs"] = "10000" }
            };
            if (simulated)
            {
                EmissionsRehearsal.Stage(bench!.Mxe, template, _factors, _limits);
                scanner = new MxeScanner(profile, TransportFactory.Create(uri, bench));
            }
            else scanner = await Task.Run(() => new MxeScanner(profile, TransportFactory.Create(uri)));
            await Task.Run(scanner.Connect);
        }
        catch (Exception ex)
        {
            // the program could not connect to the receiver (or the positioner): the run measured nothing, and there is nothing to record
            positioner?.Dispose();
            if (positionerBench is not null) PositionerTwin.Sc99v.TimeScale = twinScale;
            Log($"not started: {ex.Message}");
            _cancel.Dispose(); _cancel = null;
            IsRunning = false; // first: the change out of the running state refreshes the banner, and the banner must then give the reason
            var why = simulated ? $"The rehearsal could not start: {ex.Message}" : $"The program cannot connect to the receiver{(moving ? " or the positioner" : "")} at {uri}: {ex.Message}";
            (Summary, Severity, RunText) = (why, "crit", "");
            Tell(why + (simulated ? "" : "\n\nMake sure that the address is correct (NI MAX, or the MXE's System > I/O Config). Make sure that the receiver is on and that VISA is installed."),"Caffeinated EMC — Emissions");
            return;
        }

        // the alignment of the receiver, before the first scan (the lab's list of 2026-10-23, item 5). A rehearsal has nothing to align
        if (!simulated && !await SettleAlignmentAsync(scanner, run))
        {
            scanner.Release(); // all that the question changed goes back
            scanner.Dispose();
            positioner?.Dispose();
            if (positionerBench is not null) PositionerTwin.Sc99v.TimeScale = twinScale;
            _cancel.Dispose(); _cancel = null;
            IsRunning = false; // first: the change out of the running state refreshes the banner, and the banner must then give the reason
            (Summary, Severity, RunText) = ("The run did not start. The alignment of the receiver stays as it is.", "warn", "");
            return;
        }

        // the runner records every outcome (refused, aborted, bus-fault, error, complete) and releases the receiver
        var token = _cancel.Token;
        MeasureRest = false; // a new run: every final pauses again, as the template says
        var op = new WindowOperator(this, bench?.Mxe, simulated && !PromptInRehearsal, totalScans, token);
        // the run reads the max hold of a rehearsal frequently, so that the chart fills in while the mast of the twin moves at 50×
        // the real speed. The run reads the real max hold every second. Each read also gives the position of the positioner, and
        // thus where the run first saw each emission. At 5 s, that position was incorrect by up to 100° of turntable (the review
        // of 2026-10-22). The chart draws again at most every 5 s (WindowOperator)
        var runner = new EmissionsRunner(_factors, _limits, _equipment) { PeekEvery = TimeSpan.FromMilliseconds(simulated ? 50 : 1000) };
        _runPositioner = positioner;
        try { using (scanner) run = await Task.Run(() => runner.Run(template, scanner, op, run, token, positioner)); }
        finally
        {
            _runPositioner = null;
            positioner?.Dispose();
            if (positionerBench is not null) PositionerTwin.Sc99v.TimeScale = twinScale;
        }
        _cancel.Dispose(); _cancel = null;
        IsChoosingPeaks = false;
        IsPaused = false;
        PeakChoices.Clear();
        LastRun = run;
        try
        {
            var dir = EmissionsRecords.Save(_data, run, _audit, _main?.Records.AnchorFolder ?? "");
            LastRecord = dir;
            Log($"record: {dir}");
            // the report templates that the test template names, adjacent to the record (never in it)
            ReportGeneration.AtClose(_data, dir, template.ReportTemplates, _settings.Reports, Log, RenderChartPng);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"THE PROGRAM COULD NOT WRITE THE RECORD: {ex.Message}");
            Tell($"The run stopped ({run.Verdict}), but the program could not write its record to {EmissionsRecords.Root(_data)}:\n\n{ex.Message}", "Caffeinated EMC —Emissions record");
        }

        IsRunning = false;
        if (run.Outcome == "complete") RunFraction = 1; // the bar of an aborted run stays where it stopped
        RunText = $"{run.Outcome}: {run.OutcomeDetail}";
        RefreshSummary();
        RefreshRecords();
    }

    /// <summary>
    /// A question with named answers (the alignment of the receiver at the start of a run): the selected answer, or null
    /// to not start. The window shows a dialog (Yes = the first answer, No = the second, Cancel = null). A test answers
    /// immediately. Default: null.
    /// </summary>
    public Func<string, string, IReadOnlyList<string>, string?> Choose { get; set; } = (_, _, _) => null;

    public const string AlignThenRun = "Align now, then run with auto align off";
    public const string RunWithAutoAlignOff = "Run with auto align off, no alignment now";

    /// <summary>
    /// The alignment of the receiver before a real run (the lab's list of 2026-10-23, item 5). The program reads the state
    /// and writes it to the log. If the receiver aligns automatically (auto align ON or PARTial) or says that an alignment
    /// is overdue, the program first offers Align Now, All to the operator. The program sets auto align to off for the run
    /// (Release sets it back at the end of the run): an alignment during a scan stops the scan. False: the operator
    /// selected not to start, or the alignment did not pass. The run scans nothing, and the receiver stays as it was.
    /// </summary>
    private async Task<bool> SettleAlignmentAsync(MxeScanner scanner, EmissionsRun run)
    {
        EmiAlignment? a;
        try { a = await Task.Run(scanner.Alignment); }
        catch (Exception ex) { Log($"the program could not read the alignment state of the receiver ({ex.Message}): the run continues with the receiver as it is"); return true; }
        if (a is null) return true;
        Log($"receiver alignment: {a.Describe()}");
        if (a.Plan == AlignmentPlan.Nothing) return true;
        // the program asks the question only if the receiver says that an alignment is due (the lab, 2026-10-23). If a receiver
        // aligns automatically and is current, the program only prevents an alignment during a scan: auto align is off for the
        // run, and goes back at the end of the run
        var choice = RunWithAutoAlignOff;
        if (a.Plan == AlignmentPlan.Ask)
        {
            var text = $"The MXE reports that an alignment is overdue (auto align {a.AutoAlign}). The program sets auto align to off during the run and sets it back after the run.\n\n" +
                       $"Yes — {AlignThenRun} (one or two minutes).\n" +
                       $"No — {RunWithAutoAlignOff}: the receiver measures as it is, not aligned.\n" +
                       "Cancel — do not start.";
            choice = Choose("Caffeinated EMC — The receiver's alignment", text, new[] { AlignThenRun, RunWithAutoAlignOff });
            if (choice is null) { Log("not started: the alignment of the receiver stays as it is"); return false; }
        }
        if (choice == AlignThenRun)
        {
            RunText = "Alignment of the receiver (Align Now, All) — one or two minutes…";
            string failed;
            try { failed = await Task.Run(scanner.Align); }
            catch (Exception ex) { failed = ex.Message; }
            if (failed.Length > 0)
            {
                Log($"not started: {failed}");
                Tell($"The run did not start because the alignment of the receiver did not pass:\n\n{failed}", "Caffeinated EMC —The receiver's alignment");
                return false;
            }
            Log("receiver aligned: Align Now, All passed");
            run.Warnings.Add("The receiver was aligned (Align Now, All, passed) before the first scan.");
        }
        try { await Task.Run(() => scanner.SetAutoAlign(false)); }
        catch (Exception ex)
        {
            Log($"not started: the program could not set auto align to off ({ex.Message})");
            Tell($"The run did not start because the program could not set the auto align of the receiver to off:\n\n{ex.Message}", "Caffeinated EMC —The receiver's alignment");
            return false;
        }
        Log($"auto align is off for the run (it was {a.AutoAlign}{(a.Expired == false ? ", alignments current" : a.Expired is null ? ", the program could not read if an alignment is due" : "")}; the program sets it back at the end)");
        return true;
    }

    /// <summary>The mast and turntable that the run in progress moves automatically. null while no run moves them.</summary>
    private IEmissionsPositioner? _runPositioner;

    /// <summary>The speed factor of the simulated mast and turntable, relative to the real speed, during a rehearsal that moves them (a test decreases it).</summary>
    public double RehearsalTimeScale { get; set; } = 50;

    /// <summary>
    /// What a run that moves the real positioner asks before it starts: which channels move, where, and if the chamber
    /// is clear for the full run. One question for the run, as an alternative to the question of the jog for each session.
    /// </summary>
    private string MovingText(EmissionsTemplate t)
    {
        var tdk = TdkProcesses();
        var turns = t.PrescanAnglesDeg.Count > 0 || (t.AutoMaximiseFinals && t.AutoTurntableRange is not null);
        var which = new[] { SelectedMast is { } m ? $"the mast '{m.Name}'" : "the mast", turns ? (SelectedTurntable is { } tt ? $"the turntable '{tt.Name}'" : "the turntable") : null }
            .OfType<string>().ToList();
        var prescan = t.MovesPositioner ? $"the prescan {t.DescribePrescanMotion()} for each band and polarisation (the run turns the antenna), then each final at the position of its prescan maximum" : "";
        var auto = t.AutoMaximiseFinals ? $"{(prescan.Length > 0 ? ", and " : "")}EACH FINAL MAXIMISED AUTOMATICALLY — the run sweeps the {EmissionsPlan.DescribeAutoMaximise(t)} for every emission" : "";
        return $"\n\n{string.Join(" and ", which)} WILL MOVE BY {(which.Count > 1 ? "THEMSELVES" : "ITSELF")} {(t.MovesPositioner ? "for the whole run" : "during the finals")}: {prescan}{auto}.\n\n" +
               "• Is the chamber clear — no person at the mast, the turntable or the EUT's cables — and will it stay clear for the whole run?\n" +
               (tdk.Count > 0 ? $"• TDK Emissions Lab is running ({string.Join(", ", tdk)}): close it, or make sure that it is idle — only one program can use the GPIB bus at a time.\n" : "") +
               "\nStop, or STOP in the Positioner tab (Esc there), stops a move, aborts the receiver's scan and stops the run. The controller's own stop always has priority.";
    }

    private void Stop()
    {
        if (!IsRunning) return;
        _stopping = true;
        Requery();
        _cancel?.Cancel();
        // a run that waits at a pause or for the final points stops immediately: the answer becomes "stop"
        if (IsChoosingPeaks) { IsChoosingPeaks = false; _choice?.TrySetResult(null); }
        EndPause(false);
        Log("stop asked: the program tells the receiver to stop (a scan or sweep in progress aborts), stops a move in progress (ST, read back) and stops the run. The program keeps the record.");
        RunText = "Stop in progress — the program tells the receiver and the positioner to stop…";
    }

    /// <summary>Stops a run and waits for it (the window closes during a run).</summary>
    public async Task StopAndWaitAsync()
    {
        Stop();
        while (IsRunning) await Task.Delay(100);
    }

    /// <summary>The link of the runner to the window: prompts on the UI thread, and all other events posted to it when they occur.</summary>
    private sealed class WindowOperator(EmissionsViewModel vm, VirtualMxe? mxe, bool autoPosition, int totalScans, CancellationToken cancel) : IEmissionsOperator
    {
        public bool MovedDuringPause { get { var moved = vm._movedDuringPause; vm._movedDuringPause = false; return moved; } }
        private int _scans, _finals, _finalsExpected;

        /// <summary>The completed scans, then the completed finals, divided by all of them: the bar continues through the finals after the operator selects them.</summary>
        private void ShowProgress() =>
            vm.RunFraction = totalScans + _finalsExpected == 0 ? 1 : Math.Min(1, (double)(_scans + _finals) / (totalScans + _finalsExpected));

        /// <summary>
        /// Review or Manual: the Chart tab shows the candidates and the thread of the runner waits until Measure,
        /// Nothing/Continue, or Stop. This is not a dialog: the operator can continue to zoom and click on the chart.
        /// Automatic, and a rehearsal without prompts: the suggestions without a change.
        /// </summary>
        /// <summary>The operator selected Measure all at a maximise prompt: the run measures the other finals without the pause (until the operator selects the points again).</summary>
        public bool MeasureRestWithoutPause => vm.MeasureRest;

        public IReadOnlyList<PeakChoice>? ChooseFinals(IReadOnlyList<FinalCandidates> candidates, int round)
        {
            UiThread.Post(() => vm.MeasureRest = false); // a new selection: every final pauses again, as the template says
            var mode = vm.PeakSelection;
            if (autoPosition || mode == SelectAutomatic)
            {
                var automatic = candidates.Select(c => new PeakChoice(round == 0 ? c.Suggested : Array.Empty<EmissionsPoint>(), PeakChoice.Automatic)).ToList();
                Expect(candidates, automatic);
                return automatic;
            }
            // the "more?" round occurs only if the operator set it: one selection for each run is the usual case, and it is one click less
            if (round > 0 && !vm.AskForMore) return candidates.Select(_ => new PeakChoice(Array.Empty<EmissionsPoint>(), PeakChoice.Automatic)).ToList();
            if (cancel.IsCancellationRequested) return null;
            var tcs = new TaskCompletionSource<IReadOnlyList<PeakChoice>?>(TaskCreationOptions.RunContinuationsAsynchronously);
            vm._choice = tcs;
            using var stop = cancel.Register(() => tcs.TrySetResult(null));
            UiThread.Post(() => vm.BeginChoices(candidates, round));
            var answer = tcs.Task.GetAwaiter().GetResult();
            vm._choice = null;
            if (answer is not null) Expect(candidates, answer);
            return answer;
        }

        /// <summary>What the selection adds to the bar: each selected point, measured with each of the final detectors of its band.</summary>
        private void Expect(IReadOnlyList<FinalCandidates> candidates, IReadOnlyList<PeakChoice> answer)
        {
            _finalsExpected += candidates.Zip(answer).Sum(z => z.Second.Points.Count * Math.Max(z.First.Band.Finals.Count, 1));
            UiThread.Post(ShowProgress);
        }

        /// <summary>The finals of the other polarisation: the operator turns the antenna manually (the run turns it automatically if it has the mast).</summary>
        public bool ConfirmPolarization(EmissionsBand band, string polarization)
        {
            if (mxe is not null) mxe.AntennaPolarization = polarization;
            UiThread.Post(() => vm.RunText = $"{band.Name} · {polarization}: {(autoPosition ? "finals (simulated antenna)" : "the run waits for the antenna")}");
            if (autoPosition) return true;
            var ok = AskWithAntenna(polarization, wrong => Ask($"{wrong}Finals in {polarization} polarisation: turn the antenna, then click Continue",
                         $"The {polarization} finals are next. Set the antenna to {polarization} and make sure that the EUT operates.{(vm.SelectedTemplate?.Template.MaximiseEachFinal == true ? " The run pauses at each final with the receiver live, so that you can maximise." : "")} If you click Stop, the run stops. The program keeps the record.",
                         "Continue", band.Name));
            return ok;
        }

        /// <summary>After a pause, before the REAL mast and turntable move again: is the chamber clear? (The positioner of the twin moves nothing real: there is no question.)</summary>
        public bool ConfirmChamberClear(string next)
        {
            if (!vm.IsPositionerReal || vm._runPositioner is null) return true;
            return Ask($"Chamber clear? Next: {next}",
                       "The REAL mast, turntable or antenna moves next. If there is no person in the chamber, click Continue. If you click Stop, the run stops. The program keeps the record.",
                       "Continue", "");
        }

        public bool ConfirmPosition(EmissionsBand band, string polarization)
        {
            if (mxe is not null) mxe.AntennaPolarization = polarization;
            UiThread.Post(() => vm.RunText = $"{band.Name} · {polarization}: {(autoPosition ? "scan in progress (simulated antenna)" : "the run waits for the operator")}");
            if (autoPosition) return true;
            var ok = AskWithAntenna(polarization, wrong => Ask($"{wrong}{band.Name} · {polarization}: set the position, then click Scan",
                         $"Set the antenna to {polarization}. Set the mast and the turntable (the Positioner tab moves them). Make sure that the EUT operates. If you click Stop, the run stops. The program keeps the record.",
                         "Scan", band.Name));
            if (ok) UiThread.Post(() => vm.RunText = $"{band.Name} · {polarization}: scan in progress");
            return ok;
        }

        /// <summary>
        /// A pause that asks for the antenna in <paramref name="polarization"/>, in a run that does not turn it
        /// automatically. If a mast channel is set up, the program reads its P? after the answer. If the antenna is in the
        /// other polarisation, the pause stays open and says so (the review of 2026-10-22: a V final measured with the
        /// antenna H was recorded as V). Without a mast, or with a mast that does not answer, the answer stays.
        /// </summary>
        private bool AskWithAntenna(string polarization, Func<string, bool> ask)
        {
            var wrong = "";
            for (var asked = 1; ; asked++)
            {
                if (!ask(wrong)) return false;
                if (vm._runPositioner is not null || vm.ReadAntennaQuietly() is not { } now || now.Equals(polarization, StringComparison.OrdinalIgnoreCase)) return true;
                // the pause asks one more time. After a second answer with the antenna still in the other polarisation, the run
                // continues and writes this to the log. It is possible that the mast that the program read is not the mast of the
                // antenna (the channel of a different mast is selected), and a pause that never releases the run helps no person
                if (asked >= 2)
                {
                    UiThread.Post(() => vm.Log($"the antenna still reads {now}, not {polarization}, and the run continued: make sure that the selected mast channel is that of the antenna"));
                    return true;
                }
                wrong = $"The antenna reads {now}, not {polarization}: turn it — ";
            }
        }

        /// <summary>
        /// A pause for the operator: the replacement in the tests answers immediately. The window shows the pause bar and
        /// waits, and the operator can use the other parts of the window (most importantly the Positioner tab). Stop, or
        /// a cancellation, answers false.
        /// </summary>
        private bool Ask(string title, string text, string button, string band, Func<string>? live = null)
        {
            if (vm.PromptPosition is { } f)
            {
                var msg = $"[{title}] {text}";
                var dispatcher = System.Windows.Application.Current?.Dispatcher;
                return dispatcher is null || dispatcher.CheckAccess() ? f(msg) : dispatcher.Invoke(() => f(msg));
            }
            if (cancel.IsCancellationRequested) return false;
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            vm._pause = tcs;
            using var stop = cancel.Register(() => tcs.TrySetResult(false));
            UiThread.Post(() => vm.BeginPause(title, text, button, band));
            // the thread of the runner owns the receiver: while it waits for the answer, it reads the meters twice a second for the bar
            while (!tcs.Task.Wait(live is null ? Timeout.Infinite : 500))
            {
                string reading;
                try { reading = live!(); } catch (Exception ex) { reading = $"live reading failed: {ex.Message}"; }
                UiThread.Post(() => vm.LiveReading = reading);
            }
            var answer = tcs.Task.Result;
            vm._pause = null;
            UiThread.Post(() => vm.LiveReading = "");
            return answer;
        }

        public void Progress(string message) => UiThread.Post(() => vm.Log(message));

        /// <summary>The run moved the mast and turntable automatically: the simulated antenna is where the run turned it, and the strip gives the position of the scan.</summary>
        public void Positioned(EmissionsBand band, string polarization, EmissionsScanPosition position, int index, int count)
        {
            if (mxe is not null) mxe.AntennaPolarization = polarization;
            UiThread.Post(() =>
            {
                vm.ShowBand(band.Name);
                vm.RunText = $"{band.Name} · {polarization}: {position.Describe()} ({index} of {count}) — scan in progress";
            });
        }

        /// <summary>The chart shows the maximum up to this time: the scan goes into the list at its first position, and the chart draws it again at each position.</summary>
        public void PositionScanned(EmissionsScanResult scan, EmissionsScanPosition position)
        {
            // the run reads the max hold during a move every second (where it saw each emission). On the real receiver the chart
            // draws again at most every 5 s (the lab's "refresh max hold every 5 seconds", 2026-10-22). The chart draws a position
            // at which the positioner stopped every time
            if (position.Sampled && mxe is null)
            {
                var now = Environment.TickCount64;
                if (now - _lastDrawn < ChartEveryMs) return;
                _lastDrawn = now;
            }
            UiThread.Post(() => Show(scan));
        }

        /// <summary>The interval at which the chart draws again the max hold of a moving prescan on the real receiver, while the max hold increases.</summary>
        private const long ChartEveryMs = 5000;
        private long _lastDrawn = long.MinValue / 2;

        private void Show(EmissionsScanResult scan)
        {
            var i = vm.Scans.IndexOf(scan);
            if (i < 0) vm.Scans.Add(scan); else vm.Scans[i] = scan;
            vm.ShowBand(scan.Band); // the chart follows the run
        }

        public void ScanDone(EmissionsScanResult scan) => UiThread.Post(() =>
        {
            Show(scan);
            _scans++;
            ShowProgress();
            vm.RunText = $"{scan.Band} · {scan.Polarization}: {scan.Peaks.Count} peak(s) to measure";
        });

        public void FinalDone(EmissionsFinalResult final) => UiThread.Post(() => { vm.Finals.Add(final); _finals++; ShowProgress(); });

        /// <summary>
        /// CISPR 32 C.3.4 / ANSI C63.4 8.3.2.1: each final at the maximum of the emission. During that time the receiver
        /// follows it live (its meters, or the analyzer with a zoom on it). The Positioner tab moves the mast and turntable.
        /// On OK, the program reads the positioner, if one is set up.
        /// </summary>
        public string? MaximiseAt(EmissionsBand band, string polarization, double hz) => MaximiseAt(band, polarization, hz, () => "");

        public string? MaximiseAt(EmissionsBand band, string polarization, double hz, Func<string> live)
        {
            if (autoPosition) return "rehearsal: not maximised (the simulated antenna)";
            var mhz = (hz / 1e6).ToString("F3", CultureInfo.InvariantCulture);
            UiThread.Post(() => vm.RunText = $"{band.Name} · {polarization}: maximise at {mhz} MHz");
            var ok = Ask($"{band.Name} · {polarization}: maximise at {mhz} MHz, then click Measure",
                         "The receiver is live on this frequency. This bar shows the level two times each second. Maximise the emission (turntable, mast, cables) and keep it at the maximum. Then click Measure. " +
                         "When you click Measure, you also tell the program that the chamber is clear for the next move. If you click Stop, the run stops. The program keeps the record.",
                         "Measure", band.Name, live);
            if (!ok) return null;
            var where = vm.ReadPositionQuietly();
            return "maximised by the operator" + (where.Length > 0 ? $" — {where}" : "");
        }
    }

    private void Log(string line) => LogLines.Add($"{DateTime.Now:HH:mm:ss}  {line}");

    // ---- check the receiver (read-only) ----

    public async Task CheckReceiverAsync()
    {
        if (!IsIdle) return;
        _busy = true;
        Raise(nameof(IsIdle)); Raise(nameof(CanJog)); Raise(nameof(CanMovePositioner)); Raise(nameof(CanTurnAntenna));
        ReceiverFacts.Clear();
        ReceiverSummary = "Read in progress…";
        try
        {
            var uri = IsSimulated ? "virtual://mxe" : ReceiverUri;
            var bench = IsSimulated ? new VirtualBench() : null;
            var profile = new DeviceProfile { Name = "MXE", Class = DeviceClass.EmiReceiver, TransportUri = uri, Quirks = { ["settleMs"] = "0", ["timeoutMs"] = "5000" } };
            var snapshot = await Task.Run(() =>
            {
                using var rx = new MxeReceiver(profile, TransportFactory.Create(uri, bench));
                rx.Connect();
                return rx.ReadSnapshot();
            });
            void Fact(string k, string v) => ReceiverFacts.Add(new(k, v));
            Fact("Receiver", snapshot.Idn);
            Fact("Mode", snapshot.Mode);
            Fact("Amplitude unit", snapshot.AmplitudeUnit);
            Fact("Sweep", snapshot.ContinuousSweep is { } c ? (c ? "continuous" : "single") : "?");
            if (snapshot.AutoAlign.Length > 0) Fact("Auto align", snapshot.AutoAlign + (snapshot.AutoAlign.StartsWith("ON", StringComparison.OrdinalIgnoreCase) || snapshot.AutoAlign.StartsWith("PART", StringComparison.OrdinalIgnoreCase) ? " — it is possible that the receiver aligns itself during a scan. Run offers to align first and to set auto align to off for the run." : ""));
            if (snapshot.Scan is { } s) Fact("Scan table 1", $"{Mhz(s.StartHz)}–{Mhz(s.StopHz)} MHz, RBW {s.ResolutionBandwidthHz / 1e3:G6} kHz");
            if (snapshot.FinalDetector.Length > 0) Fact("Final detector 1", $"{snapshot.FinalDetector}, dwell {snapshot.FinalDwellS:G4} s");
            if (snapshot.Marker is { } m) Fact("Marker", $"{Mhz(m.FrequencyHz)} MHz: {m.Level}");
            ReceiverSummary = $"Read {DateTime.Now:HH:mm:ss}{(IsSimulated ? " (simulated)" : "")} — nothing was changed.";
            RefreshSummary(); // the red banner of an earlier failed check goes away after the receiver answers
            if (!IsSimulated && _settings.EmiReceiverAddress != Address) { _settings.EmiReceiverAddress = Address; _settings.TrySave(_data); }
        }
        catch (Exception ex)
        {
            ReceiverSummary = $"The program could not read the receiver: {ex.Message}";
            // the message shows where the operator sees it, not only in the small text of the pane
            (Summary, Severity) = ($"Check receiver: {ex.Message}", "crit");
        }
        finally
        {
            _busy = false;
            Raise(nameof(IsIdle)); Raise(nameof(CanJog)); Raise(nameof(CanMovePositioner)); Raise(nameof(CanTurnAntenna));
            Requery();
        }
    }

    // ---- the mast and turntable (Sunol SC99V): read-only ----

    public const string PositionerSimulated = "Simulated SC99V";
    public const string PositionerGpib = "SC99V (GPIB)";
    public IReadOnlyList<string> PositionerSources { get; } = new[] { PositionerSimulated, PositionerGpib };

    private string _positionerSource = PositionerSimulated;
    public string PositionerSource
    {
        get => _positionerSource;
        set
        {
            if (!Set(ref _positionerSource, value)) return;
            Raise(nameof(IsPositionerReal));
            PositionerFacts.Clear();
            PositionerSummary = IsPositionerReal ? "Not read yet." : "Simulated controller: the program does not connect to a real instrument.";
            if (_settings.EmiPositionerSource != value) { _settings.EmiPositionerSource = value; _settings.TrySave(_data); }
            // a different controller: its first move asks again, and the program discards all that it read from the last controller
            _motionConfirmedUntil = DateTime.MinValue;
            (TowerReading, TurntableReading, MotionText, MotionFailed, _towerPolarization) = ("—", "—", "", false, "");
            (TowerM, TurntableDegValue) = (double.NaN, double.NaN);
            Requery();
        }
    }

    public bool IsPositionerReal => PositionerSource == PositionerGpib;

    // ---- the station's positioner channels: each mast and turntable by the lab's name for it ----

    /// <summary>Every positioner channel of this station (the settings of this PC), masts and turntables, each with a name.</summary>
    public ObservableCollection<PositionerChannelRow> Channels { get; } = new();

    public IReadOnlyList<PositionerChannelRow> Masts => Channels.Where(c => !c.IsTurntable).ToList();
    public IReadOnlyList<PositionerChannelRow> Turntables => Channels.Where(c => c.IsTurntable).ToList();
    public IReadOnlyList<string> ChannelKinds { get; } = new[] { PositionerChannelRow.KindMast, PositionerChannelRow.KindTurntable };

    private PositionerChannelRow? _selectedMast;
    /// <summary>The mast that the tab moves and a run reads: the mast of the selected template, unless the operator selects a different mast here.</summary>
    public PositionerChannelRow? SelectedMast
    {
        get => _selectedMast;
        set { if (Set(ref _selectedMast, value)) SelectedChannelChanged(Sc99vAxis.Tower); }
    }

    private PositionerChannelRow? _selectedTurntable;
    public PositionerChannelRow? SelectedTurntable
    {
        get => _selectedTurntable;
        set { if (Set(ref _selectedTurntable, value)) SelectedChannelChanged(Sc99vAxis.Turntable); }
    }

    public RelayCommand AddMastCommand { get; private set; } = null!;
    public RelayCommand AddTurntableCommand { get; private set; } = null!;

    private bool _loadingChannels;

    private PositionerChannelRow NewChannel(EmiPositionerChannel c) => new(c, ChannelsChanged, RemoveChannel);

    /// <summary>The channels as the settings keep them (the finder keeps the name of a channel that it found).</summary>
    public IReadOnlyList<EmiPositionerChannel> ChannelSettings() => Channels.Select(c => c.ToSetting()).ToList();

    private void AddChannel(bool turntable)
    {
        var kind = turntable ? "Turntable" : "Mast";
        var n = 1;
        while (Channels.Any(c => c.Name.Equals(n == 1 ? kind : $"{kind} {n}", StringComparison.OrdinalIgnoreCase))) n++;
        var row = NewChannel(new EmiPositionerChannel { Name = n == 1 ? kind : $"{kind} {n}", IsTurntable = turntable });
        Channels.Add(row);
        ChannelsChanged();
        if (turntable) SelectedTurntable ??= row; else SelectedMast ??= row;
    }

    private void RemoveChannel(PositionerChannelRow row)
    {
        if (!IsIdle) return;
        Channels.Remove(row);
        ChannelsChanged();
    }

    /// <summary>A channel was added or removed, or its name, address or kind changed: the selection lists follow, and the settings keep the change.</summary>
    private void ChannelsChanged()
    {
        if (_loadingChannels) return;
        Raise(nameof(Masts));
        Raise(nameof(Turntables));
        if (SelectedMast is { } m && (m.IsTurntable || !Channels.Contains(m))) SelectedMast = null;
        if (SelectedTurntable is { } t && (!t.IsTurntable || !Channels.Contains(t))) SelectedTurntable = null;
        SelectedMast ??= Masts.FirstOrDefault();
        SelectedTurntable ??= Turntables.FirstOrDefault();
        _settings.EmiPositioners = ChannelSettings().ToList();
        _settings.TrySave(_data);
        if (SelectedTemplate is not null) CheckPlan(); // it is possible that a mast with a new name is now the mast of the template, or is not that mast now
        Requery();
    }

    /// <summary>A different mast or turntable: the program discards all that it read from the last one.</summary>
    private void SelectedChannelChanged(Sc99vAxis axis)
    {
        if (axis == Sc99vAxis.Tower) { TowerReading = "—"; _towerPolarization = ""; TowerM = double.NaN; }
        else { TurntableReading = "—"; TurntableDegValue = double.NaN; }
        Requery();
    }

    /// <summary>The mast and turntable of the selected template, by name, become those of the tab. A mast or turntable that the station does not have changes nothing.</summary>
    private void FollowTemplatePositioner()
    {
        if (SelectedTemplate?.Template is not { } t) return;
        if (t.Mast.Length > 0 && Masts.FirstOrDefault(m => m.Name.Equals(t.Mast, StringComparison.OrdinalIgnoreCase)) is { } mast) SelectedMast = mast;
        if (t.Turntable.Length > 0 && Turntables.FirstOrDefault(m => m.Name.Equals(t.Turntable, StringComparison.OrdinalIgnoreCase)) is { } table) SelectedTurntable = table;
    }

    /// <summary>What the template asks of the positioner of this station that the positioner does not have.</summary>
    private IEnumerable<string> StationWarnings(EmissionsTemplate t)
    {
        if (t.Mast.Length > 0 && !Masts.Any(m => m.Name.Equals(t.Mast, StringComparison.OrdinalIgnoreCase)))
            yield return $"this station has no mast named '{t.Mast}' (Positioner tab: {(Masts.Count == 0 ? "no masts" : "masts " + string.Join(", ", Masts.Select(m => $"'{m.Name}'")))}) — " +
                         "the finals' positions are read from the mast chosen there; name the mast so, or choose another in the template";
        if (t.Turntable.Length > 0 && !Turntables.Any(m => m.Name.Equals(t.Turntable, StringComparison.OrdinalIgnoreCase)))
            yield return $"this station has no turntable named '{t.Turntable}' (Positioner tab) — the finals' positions are read from the turntable chosen there";
        // a moving prescan must have the channels that it moves: without them the run refuses, and this warning says so first
        if (t.MovesPositioner && Masts.Count == 0)
            yield return $"the template takes its prescan at {t.DescribePrescanPositions()} by moving the mast, and this station has no mast (Positioner tab → Channels): the run will refuse";
        if (t.AutoMaximiseFinals && Masts.Count == 0)
            yield return "the template maximises each final automatically by moving the mast, and this station has no mast (Positioner tab → Channels): the run will refuse";
        if (t.AutoMaximiseFinals && t.AutoTurntableRange is not null && Turntables.Count == 0)
            yield return "the template maximises each final automatically through its turntable range, and this station has no turntable (Positioner tab → Channels): the run will refuse";
        if (t.MovesPositioner && t.PrescanAnglesDeg.Count > 0 && Turntables.Count == 0)
            yield return $"the template takes its prescan at {t.DescribePrescanPositions()}, and this station has no turntable (Positioner tab → Channels): the run will refuse";
    }

    /// <summary>For the record: which mast and turntable, by name and address ("" if none is set up).</summary>
    private string PositionerDescription()
    {
        string Of(string kind, PositionerChannelRow? row) =>
            row is null ? "" : $"{kind} '{row.Name}' at {(UriOf(row) is { } u ? u : "no address")}";
        var parts = new[] { Of("mast", SelectedMast), Of("turntable", SelectedTurntable) }.Where(p => p.Length > 0).ToList();
        return parts.Count == 0 ? "" : string.Join("; ", parts) + (IsPositionerReal ? "" : " (the simulated controller)");
    }

    /// <summary>
    /// The address of a channel: on the real controller, its own address. On the simulated controller, the channel of the
    /// twin at the same position in the masts (two simulated) or turntables (one) of the station. Null if there is none.
    /// </summary>
    private string? UriOf(PositionerChannelRow? row)
    {
        if (row is null) return null;
        if (IsPositionerReal) return row.Address.Length > 0 ? GpibUri(row.Address) : null;
        if (row.IsTurntable) return Turntables.FirstOrDefault() == row ? VirtualSc99v.TurntableUri : null;
        var i = Masts.ToList().IndexOf(row);
        return i >= 0 && i < VirtualSc99v.TowerUris.Count ? VirtualSc99v.TowerUris[i] : null;
    }

    private string _positionerSummary = "Simulated controller: the program does not connect to a real instrument.";
    public string PositionerSummary { get => _positionerSummary; private set => Set(ref _positionerSummary, value); }

    public ObservableCollection<KeyValuePair<string, string>> PositionerFacts { get; } = new();

    public RelayCommand CheckPositionerCommand { get; private set; } = null!;

    /// <summary>The address of a channel as typed: a full URI without a change, "22" or "GPIB0::22" as the VISA GPIB resource.</summary>
    public static string GpibUri(string address)
    {
        var a = address.Trim();
        if (a.Contains("://", StringComparison.Ordinal)) return a;
        if (int.TryParse(a, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) return $"visa://GPIB0::{n}::INSTR";
        return "visa://" + a + (a.EndsWith("::INSTR", StringComparison.OrdinalIgnoreCase) ? "" : "::INSTR");
    }

    /// <summary>
    /// Reads every channel of the station as caffeinated-emissions check --positioner does: identity, position,
    /// polarisation (a mast), motion, soft limits, events. The program writes nothing. A read of the event register
    /// clears it, and that is the only effect of the check. The line of a channel that does not answer says so.
    /// </summary>
    public async Task CheckPositionerAsync()
    {
        if (!CanMovePositioner) return;
        var channels = Channels.Select(c => (Row: c, Uri: UriOf(c))).Where(c => c.Uri is not null).Select(c => (c.Row, Uri: c.Uri!)).ToList();
        if (channels.Count == 0)
        {
            PositionerSummary = IsPositionerReal ? "First type the GPIB address of a mast or of the turntable (or use Find instruments…)." : "Add a mast or a turntable first.";
            return;
        }
        if (IsPositionerReal && TdkProcesses() is { Count: > 0 } tdk &&
            !Confirm($"TDK Emissions Lab is running on this PC ({string.Join(", ", tdk)}). Only one program can use the GPIB bus at a time. If the program reads the controller while TDK Emissions Lab sends commands to it, the data of the two programs can become incorrect.\n\nRead the positioner (only if you are sure that TDK Emissions Lab is idle)?",
                     "Caffeinated EMC — Check the positioner"))
            return;

        _busy = true;
        Raise(nameof(IsIdle)); Raise(nameof(CanJog)); Raise(nameof(CanMovePositioner)); Raise(nameof(CanTurnAntenna));
        Requery();
        PositionerFacts.Clear();
        PositionerSummary = "Read in progress…";
        var bench = IsPositionerReal ? null : PositionerTwin;
        var failed = 0;
        try
        {
            foreach (var (row, uri) in channels)
            {
                var axis = row.Axis;
                try
                {
                    var st = await Task.Run(() =>
                    {
                        using var p = new Sc99vPositioner(Sc99vPositioner.ProfileFor(axis, uri), TransportFactory.Create(uri, bench), axis);
                        p.Connect();
                        return p.ReadStatus();
                    });
                    PositionerFacts.Add(new(row.Name, $"{st}\n{st.Idn} at {uri}"));
                    if (row == SelectedMast || row == SelectedTurntable) ShowPosition(axis, st.Position, axis == Sc99vAxis.Tower ? st.Polarization : null);
                }
                catch (Exception ex)
                {
                    failed++;
                    PositionerFacts.Add(new(row.Name, $"no valid reading at {uri} — {ex.Message}"));
                }
            }
            var unreached = IsPositionerReal ? 0 : Channels.Count - channels.Count;
            PositionerSummary = $"Read {DateTime.Now:HH:mm:ss}{(IsPositionerReal ? "" : " (simulated)")} — nothing was changed" +
                                (failed > 0 ? $"; {failed} channel(s) did not answer." : ".") +
                                (unreached > 0 ? $" The simulated controller has two masts and one turntable: {unreached} channel(s) have no twin." : "");
        }
        finally
        {
            _busy = false;
            Raise(nameof(IsIdle)); Raise(nameof(CanJog)); Raise(nameof(CanMovePositioner)); Raise(nameof(CanTurnAntenna));
            Requery();
        }
    }

    // ---- find instruments: the receiver and the positioner's channels, from a bus scan ----

    /// <summary>The Find instruments dialog: the selected roles, or null if cancelled. The tests replace it.</summary>
    public Func<bool, EmissionsAssignment?> AskFindInstruments { get; set; } = _ => null;

    public RelayCommand FindInstrumentsCommand { get; private set; } = null!;

    private void FindInstruments()
    {
        if (!IsIdle) return;
        // the real bus first: that is the purpose of the finder at the chamber (the dialog offers the simulated bus)
        if (AskFindInstruments(false) is { } a) ApplyInstruments(a);
    }

    /// <summary>
    /// Fills in the address of the receiver and the positioner channels of the station that the finder selected, and
    /// changes to the real receiver and controller for them (the twins for a scan of the simulated chamber). A channel
    /// that is at a found address gets the given name and kind. The program adds a new address. A channel that the
    /// finder did not find stays (it can be off). The program keeps them in the settings immediately: the operator
    /// selected them. The program sends nothing to any instrument.
    /// </summary>
    public void ApplyInstruments(EmissionsAssignment a)
    {
        if (a.Simulated)
        {
            if (a.Receiver is not null) Source = SourceSimulated;
            if (a.Channels.Count > 0) PositionerSource = PositionerSimulated;
            return;
        }
        if (a.Receiver is { } rx)
        {
            Source = SourceNetwork;
            Address = rx;
            _settings.EmiReceiverAddress = Address;
        }
        if (a.Channels.Count > 0)
        {
            PositionerSource = PositionerGpib;
            _loadingChannels = true;
            foreach (var found in a.Channels)
            {
                var row = Channels.FirstOrDefault(c => c.Address.Length > 0 && GpibUri(c.Address).Equals(found.Uri, StringComparison.OrdinalIgnoreCase));
                if (row is null) Channels.Add(NewChannel(new EmiPositionerChannel { Name = found.Name, IsTurntable = found.IsTurntable, Address = found.Uri }));
                else { row.Name = found.Name; row.IsTurntable = found.IsTurntable; row.Address = found.Uri; }
            }
            _loadingChannels = false;
            ChannelsChanged();
            FollowTemplatePositioner();
        }
        _settings.TrySave(_data);
        var said = (a.Receiver is null ? Array.Empty<string>() : new[] { $"receiver {Address}" })
            .Concat(a.Channels.Select(c => $"{(c.IsTurntable ? "turntable" : "mast")} '{c.Name}' {c.Uri}"));
        Log($"instruments selected: {string.Join("; ", said)}");
        RefreshSummary();
    }

    // ---- manual jog: an operator at the controls moves the mast, the turntable and the antenna ----
    // Every move is a GOTO with limits through Sc99vMover, with all its checks (the range of the template, with the
    // mast in 1–4 m; the controller's soft limits; continuous rotation off; nothing in motion at that time). The
    // program monitors the move and stops it with ST on any error. A held button moves to the end of the permitted
    // range in that direction and stops (ST, read back) when the operator releases it. A click moves one step. Never
    // UP/DN/CW/CC: those continue to the controller's soft limit. Thus a lost connection or a missed release would
    // let the positioner continue to move.

    private VirtualBench? _positionerTwin;
    /// <summary>The simulated SC99V, kept while the window is open: a jog, then a check, see the same mast.</summary>
    public VirtualBench PositionerTwin => _positionerTwin ??= new VirtualBench();

    private bool _isMoving;
    /// <summary>A jog, a GOTO or an antenna turn is in progress (STOP stops it).</summary>
    public bool IsMoving
    {
        get => _isMoving;
        private set { if (Set(ref _isMoving, value)) { Raise(nameof(IsIdle)); Raise(nameof(CanJog)); Raise(nameof(CanMovePositioner)); Raise(nameof(CanTurnAntenna)); Requery(); } }
    }

    private CancellationTokenSource? _motionCts;
    /// <summary>
    /// The time until which a "the chamber is clear" answer lets the jog move and not ask again: 10 minutes after the
    /// last move (a jog hours later, or after a person went into the chamber, asks again: the positioner review of
    /// 2026-10-26). If the run asked, the answer applies for the full run, and the program resets it when the run stops.
    /// </summary>
    private DateTime _motionConfirmedUntil = DateTime.MinValue;
    private static readonly TimeSpan MotionConfirmationLasts = TimeSpan.FromMinutes(10);
    private string _towerPolarization = "";

    private string _towerReading = "—";
    public string TowerReading { get => _towerReading; private set => Set(ref _towerReading, value); }

    private string _turntableReading = "—";
    public string TurntableReading { get => _turntableReading; private set => Set(ref _turntableReading, value); }

    private string _motionText = "";
    /// <summary>What the last move did, or why the program refused or stopped it.</summary>
    public string MotionText { get => _motionText; private set => Set(ref _motionText, value); }

    private bool _motionFailed;
    public bool MotionFailed { get => _motionFailed; private set => Set(ref _motionFailed, value); }

    private string _towerStepCm = "10";
    public string TowerStepCm { get => _towerStepCm; set => Set(ref _towerStepCm, value); }
    private string _turntableStepDeg = "10";
    public string TurntableStepDeg { get => _turntableStepDeg; set => Set(ref _turntableStepDeg, value); }
    private string _towerGotoM = "";
    /// <summary>The mast height to go to, in metres.</summary>
    public string TowerGotoM { get => _towerGotoM; set => Set(ref _towerGotoM, value); }
    private string _turntableGotoDeg = "";
    public string TurntableGotoDeg { get => _turntableGotoDeg; set => Set(ref _turntableGotoDeg, value); }

    public ParamCommand NudgeCommand { get; private set; } = null!;
    public ParamCommand PolarizeCommand { get; private set; } = null!;
    public RelayCommand GotoTowerCommand { get; private set; } = null!;
    public RelayCommand GotoTurntableCommand { get; private set; } = null!;
    public RelayCommand StopMotionCommand { get; private set; } = null!;

    private void InitJog()
    {
        NudgeCommand = new ParamCommand(p => { if (p is string dir) _ = NudgeAsync(dir); });
        PolarizeCommand = new ParamCommand(p => { if (p is string pol) _ = PolarizeAsync(pol); });
        GotoTowerCommand = new RelayCommand(async () => await GotoAsync(Sc99vAxis.Tower), () => CanMovePositioner);
        GotoTurntableCommand = new RelayCommand(async () => await GotoAsync(Sc99vAxis.Turntable), () => CanMovePositioner);
        // always enabled: it also stops a positioner that something other than this window started
        StopMotionCommand = new RelayCommand(async () => await StopMotionAsync());
    }

    /// <summary>The address of the mast or turntable selected in the tab.</summary>
    private string? ChannelUri(Sc99vAxis axis) => UriOf(axis == Sc99vAxis.Tower ? SelectedMast : SelectedTurntable);

    private static string Name(Sc99vAxis axis) => axis == Sc99vAxis.Tower ? "mast" : "turntable";

    private void ShowPosition(Sc99vAxis axis, double at, string? polarization)
    {
        if (axis == Sc99vAxis.Tower)
        {
            if (polarization is { Length: > 0 }) _towerPolarization = polarization;
            TowerReading = $"{(at / 100).ToString("F2", CultureInfo.InvariantCulture)} m" + (_towerPolarization.Length > 0 ? $" · antenna {_towerPolarization}" : "");
            TowerM = at / 100;
        }
        else { TurntableReading = $"{at.ToString("F1", CultureInfo.InvariantCulture)}°"; TurntableDegValue = at; }
    }

    /// <summary>
    /// The mast of the simulated controller gets the travel of the station as its soft limits (and its vertical limits).
    /// Thus a 5.6 m mast is also 5.6 m in the simulation. The limits of the real controller are its own, set at the
    /// controller.
    /// </summary>
    private void FitTwinToMast(PositionerChannelRow? mast)
    {
        if (IsPositionerReal || mast is null || mast.IsTurntable || UriOf(mast) is not { } uri) return;
        var tower = uri.Equals(VirtualSc99v.TowerUris[1], StringComparison.OrdinalIgnoreCase) ? PositionerTwin.Sc99v.Tower2 : PositionerTwin.Sc99v.Tower;
        var (lo, hi) = (mast.Travel.MinM * 100, mast.Travel.MaxM * 100);
        (tower.LowerLimit, tower.UpperLimit, tower.HardLower, tower.HardUpper) = (lo, hi, lo - 5, hi + 5);
        (tower.VerticalLower, tower.VerticalUpper) = (lo, hi);
        tower.Position = Math.Clamp(tower.Position, lo, hi);
    }

    /// <summary>
    /// The range that a jog is permitted to use: the range of the selected template (the mast in its travel, 1–4 m
    /// without a template). For the turntable: the range of the template or, without a template range, the controller's
    /// own soft limits. An operator at the controls does the jog, not a run. Opens the channel for motion.
    /// </summary>
    private Sc99vMover OpenMover(Sc99vAxis axis, string uri, VirtualBench? bench)
    {
        var limits = SelectedTemplate?.Template.Positioner;
        PositionerRange range;
        if (axis == Sc99vAxis.Tower) { FitTwinToMast(SelectedMast); range = PositionerRange.For(axis, limits, SelectedMast?.Travel); }
        else if (limits is { TurntableMinDeg: not null, TurntableMaxDeg: not null })
            range = PositionerRange.For(axis, limits);
        else
        {
            using var look = new Sc99vPositioner(Sc99vPositioner.ProfileFor(axis, uri), TransportFactory.Create(uri, bench), axis);
            look.Connect();
            var (lo, hi) = look.ReadSoftLimits();
            range = new PositionerRange(lo, hi, 1) { Overshoot = PositionerRange.OvershootFor(axis) };
        }
        var timing = PositionerTiming.For(axis) with { Poll = TimeSpan.FromMilliseconds(100), AntennaTurn = IsPositionerReal ? AntennaTurn : TimeSpan.Zero }; // a release stops the move in less than a tenth of a second
        var mover = new Sc99vMover(Sc99vPositioner.ProfileFor(axis, uri), TransportFactory.Create(uri, bench), axis, range, timing) { Speed = SpeedFor(axis) };
        mover.Connect();
        return mover;
    }

    /// <summary>
    /// One motion: the first motion on a real controller asks (chamber clear, TDK closed). The motion then runs on a
    /// thread that is not the UI thread, shows the position while it changes, and says what it did, or why the program
    /// refused or stopped it.
    /// </summary>
    private async Task MoveAsync(Sc99vAxis axis, string what, Func<Sc99vMover, CancellationToken, PositionerMove?> act)
    {
        if (!CanMovePositioner) return;
        // every move from the window during a pause (a nudge, a held jog, a Go to) makes the run ask for the chamber clear again
        if (IsPaused) _movedDuringPause = true;
        if (ChannelUri(axis) is not { } uri)
        {
            var row = axis == Sc99vAxis.Tower ? SelectedMast : SelectedTurntable;
            (MotionText, MotionFailed) = (row is null ? $"Add a {Name(axis)} first (Channels, below)."
                : IsPositionerReal ? $"First type the GPIB address of the {Name(axis)} '{row.Name}'."
                : $"The simulated controller has two masts and one turntable: the {Name(axis)} '{row.Name}' has no twin.", true);
            return;
        }
        if (IsPositionerReal && DateTime.Now > _motionConfirmedUntil)
        {
            var tdk = TdkProcesses();
            if (!Confirm("The mast, the turntable and the antenna will MOVE.\n\n" +
                         "• Is the chamber clear — no person at the mast, the turntable or the EUT's cables?\n" +
                         (tdk.Count > 0 ? $"• TDK Emissions Lab is running ({string.Join(", ", tdk)}): close it, or make sure that it is idle — only one program can use the GPIB bus at a time.\n" : "") +
                         "\nIf you hold a button, the move continues until you release the button. A click moves one step. STOP stops all moves. The controller's own stop always has priority.",
                         "Caffeinated EMC — Move the positioner"))
                return;
        }
        if (IsPositionerReal && _motionConfirmedUntil != DateTime.MaxValue) _motionConfirmedUntil = DateTime.Now + MotionConfirmationLasts; // each move makes it longer

        var cts = _motionCts = new CancellationTokenSource();
        IsMoving = true;
        (MotionText, MotionFailed) = ($"{what}…", false);
        var bench = IsPositionerReal ? null : PositionerTwin;
        try
        {
            var (move, at, polarization, left) = await Task.Run(() =>
            {
                using var m = OpenMover(axis, uri, bench);
                m.PositionRead += p => UiThread.Post(() => ShowPosition(axis, p, null));
                PositionerMove? result;
                // set the speed of the controller back to the value found, after the move is complete (if it moved or not)
                try { result = act(m, cts.Token); }
                catch { m.RestoreSpeed(); throw; }
                var speed = m.RestoreSpeed();
                return (result, m.ReadPosition(), axis == Sc99vAxis.Tower ? m.ReadPolarization() : null, speed);
            });
            ShowPosition(axis, at, polarization);
            var unit = Sc99vPositioner.UnitOf(axis);
            MotionText = move is null ? $"{what}: done."
                : $"{what}: {(move.Released ? "stopped at" : "at")} {Sc99vPositioner.Format(move.Reached)} {unit}" +
                  (move.Released ? " (released, stop read back)." : ".");
            if (left.Length > 0) (MotionText, MotionFailed) = ($"{MotionText} {left}", true);
        }
        catch (OperationCanceledException) { (MotionText, MotionFailed) = ($"{what}: stopped.", false); }
        catch (Exception ex) { (MotionText, MotionFailed) = ($"{what}: {ex.Message}", true); }
        finally
        {
            _motionCts = null;
            cts.Dispose();
            IsMoving = false;
        }
    }

    private static (Sc99vAxis Axis, int Sign, string Label) Direction(string dir) => dir.ToLowerInvariant() switch
    {
        "up" => (Sc99vAxis.Tower, +1, "Mast up"),
        "down" => (Sc99vAxis.Tower, -1, "Mast down"),
        "cw" => (Sc99vAxis.Turntable, +1, "Turntable CW"),
        "ccw" => (Sc99vAxis.Turntable, -1, "Turntable CCW"),
        _ => throw new ArgumentException($"'{dir}' is not a jog direction (up, down, cw, ccw)")
    };

    /// <summary>The end of the permitted range in the given direction, in the controller's soft limits.</summary>
    private static double Edge(Sc99vMover m, int sign)
    {
        var (lo, hi) = m.ReadSoftLimits();
        return sign > 0 ? Math.Min(m.Range.Max, hi) : Math.Max(m.Range.Min, lo);
    }

    private static void RefuseAtEdge(Sc99vMover m, int sign, double at, double edge)
    {
        if (sign > 0 ? at >= edge - 0.005 : at <= edge + 0.005)
            throw new SafetyException($"already at the {(sign > 0 ? "upper" : "lower")} end of the allowed range ({Sc99vPositioner.Format(edge)} {Sc99vPositioner.UnitOf(m.Axis)})");
    }

    /// <summary>A click: one step in that direction, never out of the permitted range.</summary>
    public Task NudgeAsync(string dir)
    {
        if (IsPaused) _movedDuringPause = true;
        var (axis, sign, label) = Direction(dir);
        var stepText = axis == Sc99vAxis.Tower ? TowerStepCm : TurntableStepDeg;
        if (!EmissionsBandEditor.TryNum(stepText, out var step) || step <= 0 || step > (axis == Sc99vAxis.Tower ? 300 : 360))
        {
            (MotionText, MotionFailed) = ($"The {Name(axis)} step '{stepText}' is not a step ({(axis == Sc99vAxis.Tower ? "cm, up to 300" : "°, up to 360")}).", true);
            return Task.CompletedTask;
        }
        return MoveAsync(axis, $"{label} {Sc99vPositioner.Format(step)} {Sc99vPositioner.UnitOf(axis)}", (m, token) =>
        {
            var at = m.ReadPosition();
            var (lo, hi) = m.ReadSoftLimits();
            var (low, high) = (Math.Max(m.Range.Min, lo), Math.Min(m.Range.Max, hi));
            RefuseAtEdge(m, sign, at, sign > 0 ? high : low);
            // never out of the permitted range: a step that would go out of the range stops at its end
            return m.MoveTo(Math.Clamp(at + sign * step, low, high), token);
        });
    }

    /// <summary>A held button: a move to the end of the permitted range until <see cref="ReleaseHold"/> (ST, read back).</summary>
    public Task HoldAsync(string dir)
    {
        var (axis, sign, label) = Direction(dir);
        return MoveAsync(axis, label, (m, token) =>
        {
            var at = m.ReadPosition();
            var edge = Edge(m, sign);
            RefuseAtEdge(m, sign, at, edge);
            return m.Jog(edge, token);
        });
    }

    /// <summary>
    /// Where the selected mast and turntable are, for the record of a final ("mast '3 m' 1.52 m, antenna H; turntable
    /// 135.0°"), read-only. "" if no positioner is set up or it does not answer: the positioner never delays a final.
    /// </summary>
    /// <summary>The polarisation of the antenna as the mast of the station reads it (P?), read-only. null without a mast channel or if the mast does not answer.</summary>
    public string? ReadAntennaQuietly()
    {
        if (ChannelUri(Sc99vAxis.Tower) is not { } uri) return null;
        var bench = IsPositionerReal ? null : PositionerTwin;
        try
        {
            using var p = new Sc99vPositioner(Sc99vPositioner.ProfileFor(Sc99vAxis.Tower, uri), TransportFactory.Create(uri, bench), Sc99vAxis.Tower);
            p.Connect();
            return p.ReadPolarization();
        }
        catch (Exception) { return null; } // not read: the answer of the operator stays
    }

    public string ReadPositionQuietly()
    {
        var bench = IsPositionerReal ? null : PositionerTwin;
        var parts = new List<string>();
        foreach (var axis in new[] { Sc99vAxis.Tower, Sc99vAxis.Turntable })
        {
            if (ChannelUri(axis) is not { } uri) continue;
            var name = axis == Sc99vAxis.Tower ? SelectedMast?.Name : SelectedTurntable?.Name;
            var called = name is { Length: > 0 } && !name.Equals(axis == Sc99vAxis.Tower ? "Mast" : "Turntable", StringComparison.OrdinalIgnoreCase) ? $" '{name}'" : "";
            try
            {
                using var p = new Sc99vPositioner(Sc99vPositioner.ProfileFor(axis, uri), TransportFactory.Create(uri, bench), axis);
                p.Connect();
                var at = p.ReadPosition();
                parts.Add(axis == Sc99vAxis.Tower
                    ? $"mast{called} {(at / 100).ToString("F2", CultureInfo.InvariantCulture)} m, antenna {p.ReadPolarization()}"
                    : $"turntable{called} {at.ToString("F1", CultureInfo.InvariantCulture)}°");
            }
            catch (Exception) { /* not read: the record says only what the operator confirmed */ }
        }
        return string.Join("; ", parts);
    }

    /// <summary>The operator releases the held button: the move in progress stops (ST, read back).</summary>
    public void ReleaseHold() => _motionCts?.Cancel();

    public Task GotoAsync(Sc99vAxis axis)
    {
        if (IsPaused) _movedDuringPause = true;
        var text = axis == Sc99vAxis.Tower ? TowerGotoM : TurntableGotoDeg;
        if (!EmissionsBandEditor.TryNum(text, out var value))
        {
            (MotionText, MotionFailed) = ($"Type the {(axis == Sc99vAxis.Tower ? "height in metres" : "angle in degrees")} of the target position.", true);
            return Task.CompletedTask;
        }
        var target = axis == Sc99vAxis.Tower ? value * 100 : value; // the controller uses cm for the mast
        var shown = axis == Sc99vAxis.Tower ? $"{Sc99vPositioner.Format(value)} m" : $"{Sc99vPositioner.Format(value)}°";
        return MoveAsync(axis, $"{(axis == Sc99vAxis.Tower ? "Mast" : "Turntable")} to {shown}", (m, token) => m.MoveTo(target, token));
    }

    public Task PolarizeAsync(string polarization) => !CanTurnAntenna ? Task.CompletedTask :
        MoveAsync(Sc99vAxis.Tower, $"Antenna to {polarization}", (m, token) => { m.SetPolarization(polarization, token); return null; });

    /// <summary>
    /// STOP: the move in progress stops (ST, read back). If there is no move in progress, the program still sends ST to
    /// every channel of the station (every mast and turntable): it is possible that the controller moves for a
    /// different reason (its front panel, a different program).
    /// </summary>
    public async Task StopMotionAsync()
    {
        if (_motionCts is { } cts) { cts.Cancel(); (MotionText, MotionFailed) = ("Stop in progress…", false); return; }
        // a run that moves the positioner automatically: the run stops. Its move sends ST in less than one poll interval, then
        // reads back the stop while the axis coasts (up to 15 s for the turntable at speed 3). After the run releases the
        // channels, the program still sends ST to every channel. It does not send ST before that: a second session that
        // reads CP at the same time as the session of the run would read the replies of the run
        if (IsRunning && _runPositioner is not null)
        {
            Stop();
            (MotionText, MotionFailed) = ("STOP — the run stops its move and then stops…", false);
            for (var i = 0; i < 400 && _runPositioner is not null; i++) await Task.Delay(50);
        }
        var bench = IsPositionerReal ? null : PositionerTwin;
        var said = new List<string>();
        foreach (var row in Channels.ToList())
        {
            if (UriOf(row) is not { } uri) continue;
            var axis = row.Axis;
            try { said.Add($"{row.Name}: {(await Task.Run(() => Sc99vMover.StopChannel(uri, axis, bench)) ? "stopped" : "ST sent, the channel still moves — use the controller's stop")}"); }
            catch (Exception ex) { said.Add($"{row.Name}: {ex.Message}"); }
        }
        (MotionText, MotionFailed) = said.Count == 0 ? ("STOP — no positioner channel is set up.", true)
            : ($"STOP — {string.Join("; ", said)}.", said.Any(s => !s.EndsWith("stopped")));
    }

    // ---- templates and tables ----

    /// <summary>The chips below the template selection list: what this template does, and if a run would start.</summary>
    public static List<TemplateChip> ChipsOf(EmissionsTemplate t, EmissionsPlan plan, int stationWarnings)
    {
        var chips = new List<TemplateChip>();
        var problems = plan.Problems.Count;
        var warnings = plan.Warnings.Count + stationWarnings;
        chips.Add(problems > 0 ? new TemplateChip($"✖ {problems} problem{(problems == 1 ? "" : "s")} — a run would refuse", "crit", "The Plan pane lists them")
                : warnings > 0 ? new TemplateChip($"✔ ready · {warnings} warning{(warnings == 1 ? "" : "s")}", "warn", "The Plan pane lists them")
                : new TemplateChip("✔ ready", "good", "Every table is in CaffeinatedData and covers its band"));
        if (t.Standard.Length > 0) chips.Add(new TemplateChip(t.Standard + (t.MeasurementDistance.Length > 0 && !t.Standard.EndsWith(t.MeasurementDistance, StringComparison.OrdinalIgnoreCase) ? $" · {t.MeasurementDistance}" : "")));
        else if (t.MeasurementDistance.Length > 0) chips.Add(new TemplateChip(t.MeasurementDistance));
        chips.Add(new TemplateChip(t.Polarizations.Count == 2 ? "H + V" : t.Polarizations.Count == 1 ? $"{t.Polarizations[0]} only" : "no polarisation", t.Polarizations.Count == 0 ? "crit" : ""));
        foreach (var b in t.Bands)
        {
            var s = EmiScanSettings.Of(b);
            var how = s.Analyzer ? $"analyzer, {s.SweepCount} sweeps" : s.Swept ? "swept" : $"stepped, {b.DwellS * 1e3:G3} ms";
            chips.Add(new TemplateChip($"{FreqText(b.StartHz)}–{FreqText(b.StopHz)} · {how}", "accent",
                $"{b.Name}: RBW {b.RbwHz / 1e3:G6} kHz, step {b.StepHz / 1e3:G6} kHz, {s.Points:N0} points, {s.ExpectedText}, attenuation {b.AttenuationDb:G4} dB"));
        }
        var detectors = t.Bands.SelectMany(b => b.Finals.Select(f => f.Detector)).Distinct().Select(Detector).ToList();
        chips.Add(new TemplateChip(detectors.Count == 0 ? "no finals (prescan only)" : $"finals: {string.Join(" + ", detectors)}", detectors.Count == 0 ? "warn" : ""));
        chips.Add(t.PrescanIsContinuous
            ? new TemplateChip($"continuous movement: {t.DescribePrescanPositions()}, max hold", "accent", "The run moves the mast and the turntable. The trace of the receiver stays in max hold during the full movement.")
            : t.MovesPositioner
                ? new TemplateChip($"stops at {t.PrescanPositions().Count} positions: {t.DescribePrescanPositions()}", "accent", "The run moves the mast and the turntable and scans at each position. The program keeps the maximum.")
                : new TemplateChip("antenna set manually at each prompt", "", "No prescan positions: the run asks you to set the antenna before each scan (the Positioner tab moves it)"));
        if (t.MaximiseEachFinal) chips.Add(new TemplateChip("finals maximised by the operator", "", "Before each final, the run pauses with the receiver live on the emission, and you find the maximum"));
        if (t.AutoMaximiseFinals) chips.Add(new TemplateChip("finals maximised automatically", "", $"For each final, the run sweeps the {EmissionsPlan.DescribeAutoMaximise(t)} and measures at the highest reading"));
        var prescan = EmissionsPlan.EstimatedPrescan(t);
        if (prescan > TimeSpan.Zero)
            chips.Add(new TemplateChip($"prescan ≈ {(prescan.TotalMinutes >= 1 ? $"{Math.Ceiling(prescan.TotalMinutes):F0} min" : $"{prescan.TotalSeconds:F0} s")}", "",
                "The approximate total time of the prescan (every band, every polarisation, and the moves when the run makes them). The finals add time, and that time changes with the emissions that the run finds."));
        var mastNamed = t.Mast.Length > 0 && !t.Mast.Equals("Mast", StringComparison.OrdinalIgnoreCase);
        var tableNamed = t.Turntable.Length > 0 && !t.Turntable.Equals("Turntable", StringComparison.OrdinalIgnoreCase);
        if (mastNamed || tableNamed)
            chips.Add(new TemplateChip(string.Join(" · ", new[] { mastNamed ? $"mast '{t.Mast}'" : null, tableNamed ? $"turntable '{t.Turntable}'" : null }.OfType<string>()), "",
                "The station's names for the mast and the turntable that this template uses (the Positioner tab gives the names)"));
        return chips;
    }

    /// <summary>The template editor: the edited template, or null if cancelled. The tests replace it.</summary>
    public Func<EmissionsTemplateEditorViewModel, EmissionsTemplate?> AskEditTemplate { get; set; } = _ => null;

    /// <summary>
    /// Opens the editor on a new template, on a copy of the selected example (the example never changes), or on the
    /// selected lab template. The save goes to CaffeinatedData\Templates through the audit log. A change of name writes the
    /// new file and deletes the old file, and the program records the two operations in the log.
    /// </summary>
    public void EditTemplate(bool blank, bool copy = false, string? band = null)
    {
        if (!IsIdle) return;
        var labNames = Templates.Where(t => !t.IsExample).Select(t => t.Template.Name).ToList();
        EmissionsTemplate start;
        string? oldPath = null;
        string detail;
        if (copy && SelectedTemplate is { } source)
        {
            // a copy of any template (an example or a template of the lab) with a new name: the source never changes
            try { start = JsonStore.Load<EmissionsTemplate>(source.Path); }
            catch (Exception ex) { Tell($"The program cannot read {source.Path}: {ex.Message}", "Caffeinated EMC —Emissions template"); return; }
            start.Id = Guid.NewGuid().ToString("n");
            start.Name = LabStore.UniqueName(source.IsExample ? start.Name : start.Name + " (copy)", labNames);
            detail = $"copied from {(source.IsExample ? "the example " : "")}{System.IO.Path.GetFileName(source.Path)}";
        }
        else if (blank)
        {
            start = new EmissionsTemplate
            {
                Name = LabStore.UniqueName("New emissions test", labNames), MeasurementDistance = "3 m",
                Bands =
                {
                    new EmissionsBand
                    {
                        Name = "30 MHz - 1 GHz", StartHz = 30e6, StopHz = 1e9, RbwHz = 120e3, StepHz = 60e3,
                        Finals = { new EmissionsFinal { Detector = EmissionsDetector.QuasiPeak, DwellS = 1 } }
                    }
                }
            };
            detail = "made in the template editor";
        }
        else if (SelectedTemplate is not { } choice) return;
        else
        {
            try { start = JsonStore.Load<EmissionsTemplate>(choice.Path); } // a new copy: Cancel does not change the copy in the list
            catch (Exception ex) { Tell($"The program cannot read {choice.Path}: {ex.Message}", "Caffeinated EMC —Emissions template"); return; }
            if (choice.IsExample)
            {
                start.Id = Guid.NewGuid().ToString("n");
                start.Name = LabStore.UniqueName(start.Name, labNames);
                detail = $"copied from the example {System.IO.Path.GetFileName(choice.Path)}";
            }
            else
            {
                oldPath = choice.Path;
                detail = "edited in the template editor";
            }
        }

        var taken = Templates.Where(t => !t.IsExample && t.Path != oldPath).Select(t => t.Template.Name).ToList();
        var context = copy ? "a copy, saved as the lab's own" : blank ? "new" : SelectedTemplate is { IsExample: true } ? "a copy of the example, saved as the lab's own" : "";
        var editor = new EmissionsTemplateEditorViewModel(start, _factors, _limits, taken, _equipment,
                                                          _settings.Reports.Emissions.Select(r => (r.Name, r.Description)))
        {
            Context = context,
            MastNames = Masts.Select(m => m.Name).Where(n => n.Length > 0).ToList(),
            TurntableNames = Turntables.Select(m => m.Name).Where(n => n.Length > 0).ToList(),
        };
        if (band is not null) editor.Selected = editor.Bands.FirstOrDefault(b => b.Name.Equals(band, StringComparison.OrdinalIgnoreCase)) ?? editor.Selected;
        if (AskEditTemplate(editor) is not { } edited) return;

        var path = System.IO.Path.Combine(_data.Templates, CaffeinatedDataLayout.SafeFile(edited.Name) + ".emissions.json");
        var renamed = oldPath is not null && !string.Equals(System.IO.Path.GetFullPath(oldPath), System.IO.Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);
        if ((oldPath is null || renamed) && File.Exists(path))
        {
            Tell($"{path} already exists (the name of a different template gives the same file name). Use a different name.", "Caffeinated EMC —Emissions template");
            return;
        }
        try
        {
            Directory.CreateDirectory(_data.Templates);
            _audit.Write(path, "emissions-template", edited.Name, () => JsonStore.Save(path, edited), detail);
            if (renamed) _audit.Delete(oldPath!, "emissions-template", edited.Name, $"renamed to {System.IO.Path.GetFileName(path)}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Tell($"The program could not save the template to {path}:\n\n{ex.Message}", "Caffeinated EMC —Emissions template");
            return;
        }
        Reload();
        SelectedTemplate = Templates.FirstOrDefault(t => t.Path == path);
        Log($"template saved: {path}");
        _main?.BuildTree(); // the Explorer of the radiated window lists the emissions templates of the lab
    }

    private void Import()
    {
        var folder = PickFolder();
        if (folder is null) return;
        var result = TdkImporter.ImportFolder(folder);
        var log = result.SaveTo(_data, _audit);
        Reload();
        var templates = result.Templates.Count + result.TemplatesRefused > 0
            ? $"\n\n{result.Templates.Count} template(s) from TDK test set-ups (.set){(result.TemplatesRefused > 0 ? $", {result.TemplatesRefused} set-up(s) refused" : "")}: " +
              "the description of each template tells you what Caffeinated EMC could not import from TDK. Open each template in the editor and examine it before you use it for a run."
            : "";
        Tell($"{result.Factors.Count} factor(s) and {result.Limits.Count} limit line(s) read; {result.Written} written, {result.Kept} already in CaffeinatedData (kept), {result.Refused} refused.{templates}{(result.Refused + result.TemplatesRefused > 0 ? $"\n\nThe import log gives the reason for each refused file:\n{log}" : $"\n\nThe import log: {log}")}",
             "Caffeinated EMC — Import TDK");
    }

    // ---- records ----

    public ObservableCollection<EmissionsRecordRow> Records { get; } = new();

    public ParamCommand AddNoteCommand { get; }

    /// <summary>Asks for the text of a note (null or empty = cancelled). The tests replace it.</summary>
    public Func<string?> AskNote { get; set; } = () => null;

    /// <summary>
    /// Adds a note to a record after the run, as on every other record. notes.log gets a line with a date and a
    /// signature. The program writes a numbered amended report adjacent to the report issued at close (it keeps the
    /// two), writes the manifest again, and the audit log (and the anchor) record the amendment. The program adds
    /// nothing to a record that does not verify now.
    /// </summary>
    public void AddNote(EmissionsRecordRow row)
    {
        if (!IsIdle) return;
        var text = AskNote();
        if (string.IsNullOrWhiteSpace(text)) return;
        try
        {
            SessionAmendments.AddNote(row.Folder, _main?.Run.OperatorName ?? Environment.UserName, text, _audit, _main?.Records.AnchorFolder ?? "");
            Log($"note added to {row.Name}; amended report {System.IO.Path.GetFileName(row.ReportPath)}");
        }
        catch (Exception ex)
        {
            Tell($"The program could not add the note to {row.Name}:\n\n{ex.Message}", "Caffeinated EMC —Add a note");
        }
    }

    public void RefreshRecords()
    {
        Records.Clear();
        var root = EmissionsRecords.Root(_data);
        if (!Directory.Exists(root)) return;
        foreach (var dir in new DirectoryInfo(root).GetDirectories().OrderByDescending(d => d.Name).Take(200))
        {
            string verdict, title = dir.Name, who = "";
            var when = dir.CreationTime;
            try
            {
                var run = JsonStore.Load<EmissionsRun>(System.IO.Path.Combine(dir.FullName, "run.json"));
                verdict = run.Verdict;
                title = run.Template.Name + (run.Simulated ? " · rehearsal" : "");
                who = run.Operator;
                when = run.StartedAt.LocalDateTime;
            }
            catch { verdict = "?"; }
            Records.Add(new EmissionsRecordRow(dir.Name, verdict, when.ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture), dir.FullName) { Title = title, Operator = who });
        }
    }

    // ---- helpers ----

    private static List<string> TdkProcesses()
    {
        static string Safe(Func<string> f) { try { return f() ?? ""; } catch { return ""; } }
        return Process.GetProcesses()
            .Where(p => Safe(() => p.ProcessName).Contains("TDK", StringComparison.OrdinalIgnoreCase) ||
                        Safe(() => p.MainWindowTitle).Contains("TDK Emissions", StringComparison.OrdinalIgnoreCase))
            .Select(p => Safe(() => p.ProcessName)).Distinct().ToList();
    }

    public static string Detector(EmissionsDetector d) => EmissionsDetectors.Long(d);

    private static string Mhz(double hz) => (hz / 1e6).ToString("G9", CultureInfo.InvariantCulture);
}
