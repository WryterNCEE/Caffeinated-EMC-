using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Data.Emc32Import;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.App;

public enum TreeNodeKind { Folder, Device, Setup, CalTable, Template, Session, GainReference, LinearityRecord, CorrectionTable, EmissionsTemplate, ConductedTemplate }

public sealed class TreeNode
{
    public string Name { get; }
    public ObservableCollection<TreeNode> Children { get; } = new();

    /// <summary>The file or folder that a double-click opens (session reports). null = the node cannot open.</summary>
    public string? OpenPath { get; init; }

    /// <summary>The kind of this node and the object behind it. The context menu uses them.</summary>
    public TreeNodeKind Kind { get; init; } = TreeNodeKind.Folder;
    public object? Item { get; init; }

    /// <summary>
    /// The problem with this item, if there is one. The tree shows it as the ⚠ glyph before the name and gives it in
    /// the tooltip. (The tree never adds a word after the name: the names then fit the pane.)
    /// </summary>
    public string? Warning { get; init; }

    public string ToolTip => Warning is null ? Name : $"{Name}\n⚠ {Warning}";

    public TreeNode(string name) => Name = name;
}

public sealed record EventRow(string Time, string Type, string Detail);

public sealed record PointRow(string Mhz, string SetDbm, string ExpectedW, string MeasuredW, string ReflectedW, string Verdict)
{
    /// <summary>The witness probe reading in V/m (the unit of the record). "—" = no probe or no reading, never 0.</summary>
    public string FieldVm { get; init; } = "—";
}

/// <summary>A numeric sweep sample for the live charts (the verdict sets the colour).</summary>
public sealed record SweepSample(
    double FrequencyHz,
    double ExpectedW,
    double MeasuredW,
    double ReflectedW,
    double SetLevelDbm,
    PointVerdict Verdict)
{
    /// <summary>The witness probe reading, V/m. null = no probe or no reading (never 0).</summary>
    public double? FieldVm { get; init; }
    /// <summary>The level that this point was to produce, V/m. It is the reference of the field charts.</summary>
    public double TargetVm { get; init; }
    /// <summary>The chain gain that a survey measured, dB. null when the sample is not from a survey.</summary>
    public double? GainDb { get; init; }
}

public sealed class MainViewModel : ObservableObject
{
    public CaffeinatedDataLayout Data { get; }

    public ObservableCollection<DeviceProfile> Devices { get; } = new();
    public ObservableCollection<HardwareSetup> Setups { get; } = new();
    public ObservableCollection<CalTable> Cals { get; } = new();
    public ObservableCollection<CorrectionTable> Corrections { get; } = new();
    /// <summary>The measured chain-gain references (Tables/*.gain.json). See <see cref="GainReference"/>.</summary>
    public ObservableCollection<GainReference> GainReferences { get; } = new();

    /// <summary>The IEC 61000-4-3 Annex D linearity records (Tables/*.linearity.json), for each setup. See <see cref="LinearityRecord"/>.</summary>
    public ObservableCollection<LinearityRecord> LinearityRecords { get; } = new();
    public ObservableCollection<PreCheckRecord> PreChecks { get; } = new();
    public ObservableCollection<TestTemplate> Templates { get; } = new();
    public ObservableCollection<TreeNode> Tree { get; } = new();

    public DevicesTabViewModel DevicesTab { get; }
    public SetupsTabViewModel SetupsTab { get; }
    public TemplatesTabViewModel TemplatesTab { get; }
    public RunViewModel Run { get; }
    public CalibrateViewModel Calibrate { get; }
    /// <summary>What is live on the radiated side. The station bar that the windows share shows it.</summary>
    public LiveTestsViewModel Live { get; }

    /// <summary>§8.2 one bus owner: a run and a calibration never share the bus.</summary>
    public bool BusBusy => Run.IsRunning || Calibrate.IsRunning;
    public RehearseViewModel Rehearse { get; }
    public ReviewViewModel Review { get; }
    public GuideViewModel Guide { get; }
    /// <summary>The target of the link of a readiness line (a tab, or the EUT dialog). The window sets it. See <see cref="ReadinessItem"/>.</summary>
    public Action<string>? GoTo { get; set; }
    public UpdateViewModel Updates { get; }

    public string StationId { get; private set; } = "unconfigured";
    public string SoftwareVersion { get; } = new TestSession().SoftwareVersion;
    public string DataRoot => Data.Root;

    /// <summary>The data folder for the status bar, with a mark when it is the per-user fallback (A-2).</summary>
    public string DataRootText => Data.Origin == DataOrigin.LocalAppData ? $"{Data.Root}  (fallback)" : Data.Root;
    public string DataRootTip => Data.FallbackReason is { } why
        ? $"{why}\nCaffeinated EMC uses this per-user folder as an alternative. To select the folder yourself, set CAFFEINATED_DATA."
        : Data.Origin == DataOrigin.Environment ? "This is the data folder that CAFFEINATED_DATA gives." : "This is the data folder in the folder of caffeinated.exe.";

    /// <summary>
    /// Tells the operator where the data goes as an alternative, and why (A-2). The program tells this one time
    /// for each reason. But while the folder adjacent to caffeinated.exe contains data that this account cannot
    /// write, the program tells it at every start.
    /// </summary>
    public void ShowDataFallbackNotice()
    {
        if (Data.FallbackReason is not { } why) return;
        TransportTrace.Current?.Mark("data.fallback", $"{Data.Root}: {why}");
        if (!Data.FallbackHidesData && Settings.DataFallbackShown == why) return;
        Dialogs.Show(
            $"{why}\n\nCaffeinated EMC uses this folder as an alternative, for this Windows account only:\n{Data.Root}" + Dialogs.More +
            "To keep the data of the lab in a different folder, set the CAFFEINATED_DATA environment variable to that folder. " +
            "Use a folder that all accounts and all versions share. Then start Caffeinated EMC again." +
            (Data.FallbackHidesData ? "" : "\n\nCaffeinated EMC shows this message one time only."),
            "Caffeinated EMC — Data folder", System.Windows.MessageBoxButton.OK,
            Data.FallbackHidesData ? System.Windows.MessageBoxImage.Warning : System.Windows.MessageBoxImage.Information);
        Settings.DataFallbackShown = why;
        Settings.TrySave(Data);
    }

    /// <summary>The result of the startup for the journals that remained (§8.1): the records that it built again, and the closes that a crash interrupted.</summary>
    public SessionClose.Startup Recovery { get; }

    /// <summary>The recorder of the bench: the raw wire traffic and the events for all of this launch of the app.</summary>
    public string TracePath { get; }
    public string DiagnosticsFolder { get; }

    /// <summary>The settings of this PC (theme, grid defaults): File → Settings.</summary>
    public AppSettings Settings { get; }

    /// <summary>
    /// The simulated bench, one for each launch (roadmap T-6). A run, a survey, a calibration or an
    /// idle RF KILL leaves it in a state: the level, RF, the pulse state, the relays. The next one
    /// finds that state, the same as on the rack.
    /// </summary>
    public VirtualBench Bench { get; } = new();

    public MainViewModel() : this(App.Data ?? CaffeinatedDataLayout.Resolve(AppContext.BaseDirectory), App.Settings) { }

    /// <summary>Uses a given data folder and given settings. The tests of the app layer start here (T-3).</summary>
    public MainViewModel(CaffeinatedDataLayout data, AppSettings settings)
    {
        Data = data;
        Settings = settings;
        Audit = new AuditLog(Data);
        Records = RecordSettings.Load(Data);
        if (Records.LoadError is { } recordsError)
        {
            try { Audit.Record("record-settings.unreadable", "records.settings.json", null, null, $"no anchor folder in use: {recordsError}"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a read-only data folder: the notice still shows */ }
        }
        // a new installation starts empty. To get the simulated bench, use Help → Load the simulated bench

        // the full diagnostic trace for all of the session. (The I/O of every transport goes through it
        // after TransportFactory sees TransportTrace.Current.) The trace flushes each line
        DiagnosticsFolder = Path.Combine(Data.Root, "diagnostics");
        TracePath = Path.Combine(DiagnosticsFolder, $"session-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
        try
        {
            var trace = new TransportTrace(TracePath);
            trace.Mark("app.start", $"Caffeinated EMC {SoftwareVersion}");
            TransportTrace.Current = trace;
        }
        catch { /* a read-only data dir must not stop the app: the app then has no trace */ }

        // journals from a run that did not finish: the startup builds them again, logs them and anchors
        // them. The startup never writes again a record that was already written (roadmap R-1)
        try { Recovery = SessionClose.RecoverAtStartup(Data.Results, Audit, Records.AnchorFolder); }
        catch (Exception ex)
        {
            Recovery = new SessionClose.Startup(Array.Empty<SessionClose.Result>(), Array.Empty<SessionClose.Result>(),
                new[] { $"journal recovery failed: {ex.Message}" });
        }
        Load();

        DevicesTab = new DevicesTabViewModel(this);
        SetupsTab = new SetupsTabViewModel(this);
        TemplatesTab = new TemplatesTabViewModel(this);
        Run = new RunViewModel(this);
        Calibrate = new CalibrateViewModel(this);
        Live = new LiveTestsViewModel(this);
        Rehearse = new RehearseViewModel(this);
        Review = new ReviewViewModel(this);
        Guide = new GuideViewModel(this);
        Updates = new UpdateViewModel(this);
        BuildTree();
    }

    /// <summary>The files that the last load could not use (not readable, or a second file for one id/name). The Event Log shows them. They are never fatal.</summary>
    public IReadOnlyList<LabStore.Problem> LoadProblems { get; private set; } = Array.Empty<LabStore.Problem>();

    public void Load()
    {
        Devices.Clear(); Setups.Clear(); Cals.Clear(); Corrections.Clear(); Templates.Clear(); GainReferences.Clear(); LinearityRecords.Clear(); PreChecks.Clear();

        // the load reports one bad or duplicated file and does not use it. Such a file never prevents the start of Caffeinated EMC (R-3, A-1)
        var contents = LabStore.Load(Data);
        foreach (var x in contents.Devices) Devices.Add(x);
        foreach (var x in contents.Setups) Setups.Add(x);
        foreach (var x in contents.Cals) Cals.Add(x);
        foreach (var x in contents.Corrections) Corrections.Add(x);
        foreach (var x in contents.GainReferences) GainReferences.Add(x);
        foreach (var x in contents.Templates) Templates.Add(x);
        foreach (var x in contents.LinearityRecords) LinearityRecords.Add(x);
        foreach (var x in contents.PreChecks) PreChecks.Add(x);
        LoadProblems = contents.Problems;
        LoadLibraries();
        LoadProblems = LoadProblems.Concat(LibraryProblems).ToList();
        // records.settings.json names the anchor folder. If the program cannot read it, every record closes
        // without an anchor and Verify records has no anchor to compare with. The program says that and
        // never ignores it
        if (Records.LoadError is { } recordsError)
            LoadProblems = LoadProblems.Append(new LabStore.Problem(RecordSettings.PathIn(Data),
                $"the program cannot read the records settings ({recordsError}) — NO ANCHOR FOLDER is in use until you set them again in File → Settings. " +
                "The program does not anchor the records that it closes during this time")).ToList();

        RefreshStation();
    }

    public const string UnconfiguredStation = "unconfigured";

    /// <summary>
    /// The station. The first radiated setup gives its name. If there is no such setup, Settings gives the name
    /// (a PC for emissions only has no setup). If Settings gives no name, the station is unconfigured.
    /// </summary>
    public void RefreshStation()
    {
        // the order that every hint gives: first the station of a radiated setup, then Settings for a PC that has no setup
        StationId = Setups.FirstOrDefault(s => s.StationId.Length > 0)?.StationId is { Length: > 0 } fromSetup ? fromSetup
                  : Settings.StationId is { Length: > 0 } fromSettings ? fromSettings : UnconfiguredStation;
        Raise(nameof(StationId));
        Raise(nameof(StationUnnamed));
    }

    /// <summary>No setup and no Setting gives a name to the station of this PC: every record will then say "unconfigured".</summary>
    public bool StationUnnamed => StationId == UnconfiguredStation;

    /// <summary>
    /// Gives the station its name in Settings. (A PC with no radiated setup uses this name. The station of a
    /// setup continues to have priority.) Saves the settings file and logs the change. False if the name is
    /// empty or the program cannot write the file.
    /// </summary>
    public bool NameStation(string name)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0 || name.Equals(UnconfiguredStation, StringComparison.OrdinalIgnoreCase)) return false;
        var before = Settings.StationId;
        Settings.StationId = name;
        var saved = Settings.TrySave(Data);
        if (saved) Audit.Record("settings.station", name, null, null, before.Length > 0 ? $"was '{before}'" : "first named");
        RefreshStation();
        return saved;
    }

    /// <summary>
    /// The objects of the lab as a run takes them: its own deep copies, which it makes when it starts. The
    /// Save of an editor commits into the object of the lab in place (EditBuffer). That is correct for
    /// everything that is idle and incorrect for a run in progress. Without copies, the dwell, the meter
    /// channels and the generator drive ceiling of the run change during the run, and its record gives
    /// settings that the run did not use. With copies, a Save during a run changes the next run. There is
    /// one copy for each object, for any number of keys.
    /// </summary>
    public static Dictionary<string, T> Frozen<T>(Dictionary<string, T> live) where T : class
    {
        var copies = new Dictionary<T, T>(ReferenceEqualityComparer.Instance);
        var frozen = new Dictionary<string, T>(live.Comparer);
        foreach (var (key, value) in live)
            frozen[key] = copies.TryGetValue(value, out var copy) ? copy : copies[value] = ModelCopy.Clone(value);
        return frozen;
    }

    public Dictionary<string, HardwareSetup> SetupLookup()
    {
        var d = new Dictionary<string, HardwareSetup>();
        foreach (var s in Setups) { d[s.Id] = s; d[s.Name] = s; }
        return d;
    }
    // a duplicate key in memory is permitted: the last one has priority, the same as in the load, and there is no exception
    public Dictionary<string, CalTable> CalLookup() => Cals.GroupBy(c => c.Name).ToDictionary(g => g.Key, g => g.Last());
    public Dictionary<string, CorrectionTable> CorrectionLookup() => Corrections.GroupBy(c => c.Name).ToDictionary(g => g.Key, g => g.Last());
    public Dictionary<string, DeviceProfile> ProfileLookup() => Devices.GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.Last());
    public List<GainReference> GainReferenceList() => GainReferences.ToList();
    public List<LinearityRecord> LinearityList() => LinearityRecords.ToList();
    public List<PreCheckRecord> PreCheckList() => PreChecks.ToList();

    /// <summary>A pre-test check (S-15). The program keeps it with the cal tables and audits it the same as them.</summary>
    public string SavePreCheck(PreCheckRecord record)
    {
        var path = Path.Combine(Data.Tables, $"{SafeFile(record.Name)}.precheck.json");
        for (var i = 2; File.Exists(path); i++) path = Path.Combine(Data.Tables, $"{SafeFile(record.Name)}-{i}.precheck.json");
        SaveAudited(path, record, "pre-check", record.Name, record.Passed ? "passed" : "FAILED");
        PreChecks.Add(record);
        return path;
    }

    public string SaveLinearityRecord(LinearityRecord record)
    {
        var path = Path.Combine(Data.Tables, $"{SafeFile(record.Name)}.linearity.json");
        SaveAudited(path, record, "linearity-record", record.Name, record.Summary);
        LinearityRecords.Add(record);
        return path;
    }

    public string SaveGainReference(GainReference reference)
    {
        var path = Path.Combine(Data.Tables, $"{SafeFile(reference.Name)}.gain.json");
        SaveAudited(path, reference, "gain-reference", reference.Name, $"{reference.Points.Count} points");
        GainReferences.Add(reference);
        return path;
    }

    public static string SafeFile(string name) => CaffeinatedDataLayout.SafeFile(name);

    /// <summary>Every change to the data of the lab. The log appends each change when it occurs (CaffeinatedData/audit.log): who, when, what, hash before → after.</summary>
    public AuditLog Audit { get; }

    /// <summary>The settings for the records of the lab (the anchor folder): CaffeinatedData/records.settings.json. caffeinated-selftest also reads this file.</summary>
    public RecordSettings Records { get; private set; } = new();

    /// <summary>The uncertainty budgets: the example that comes with the app and those of the lab (uncertainty\ adjacent to the app, CaffeinatedData\Uncertainty).</summary>
    public List<UncertaintyBudget> Budgets { get; private set; } = new();
    public Dictionary<string, UncertaintyBudget> BudgetLookup() => Budgets.GroupBy(b => b.Id).ToDictionary(g => g.Key, g => g.Last());

    /// <summary>The calibration methods: the presets that come with the app and those of the lab (calmethods\ adjacent to the app, CaffeinatedData\CalMethods).</summary>
    public List<CalibrationMethod> CalMethods { get; private set; } = new();

    /// <summary>The method and budget files that the last load could not use, or that do not obey the rules (A-7).</summary>
    public IReadOnlyList<LabStore.Problem> LibraryProblems { get; private set; } = Array.Empty<LabStore.Problem>();

    private void LoadLibraries()
    {
        var problems = new List<LabStore.Problem>();
        try { Budgets = UncertaintyLibrary.All(Data, problems); }
        catch (Exception ex) { Budgets = new(); problems.Add(new LabStore.Problem(UncertaintyLibrary.UserDirectory(Data), ex.Message)); }
        try { CalMethods = CalMethodLibrary.All(Data, problems); }
        catch (Exception ex) { CalMethods = new(); problems.Add(new LabStore.Problem(CalMethodLibrary.UserDirectory(Data), ex.Message)); }
        LibraryProblems = problems;
    }

    /// <summary>
    /// Reads the method and budget folders again after the lab edited a file there (A-7). The Calibrate
    /// tab and the setup editor update, and each problem that it finds goes to the Event Log.
    /// </summary>
    public void ReloadLibraries()
    {
        LoadLibraries();
        foreach (var p in LibraryProblems) Run?.AddEvent("data.skipped", p.ToString());
        Calibrate?.LoadMethods();
        SetupsTab?.Edit?.LibraryChanged();
    }

    /// <summary>The problems with the library files that match <paramref name="pattern"/>, one line for each. "" if there is no problem.</summary>
    public string LibraryProblemsText(string pattern)
    {
        var ext = pattern.TrimStart('*');
        var lines = LibraryProblems.Where(p => p.File.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            .Select(p => $"⚠ {Path.GetFileName(p.File)}: {p.Reason}").ToList();
        return string.Join("\n", lines);
    }

    /// <summary>Opens the folder of the lab for a library. (It makes the folder first, so that there is a place for a file.)</summary>
    public void OpenLibraryFolder(string folder, string what)
    {
        try { Directory.CreateDirectory(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Dialogs.Show($"The program could not make the folder {folder}: {ex.Message}", "Caffeinated EMC — Open folder", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        Shell.Open(folder, what);
    }

    /// <summary>Write one lab-data file and log the change with the hash of the file before and after.</summary>
    private void SaveAudited<T>(string path, T value, string kind, string name, string detail = "")
    {
        var before = AuditLog.HashOf(path);
        JsonStore.Save(path, value);
        Audit.Record(before is null ? $"{kind}.created" : $"{kind}.saved", name, path, before, detail);
    }

    // ── tables: read-only view and audited delete (roadmap A-4) ──

    /// <summary>The template bands that name this calibration table (for V or H), as "template › band".</summary>
    public IReadOnlyList<string> UsersOfCalTable(string name) => Templates
        .SelectMany(t => t.Segments.Where(s => s.CalTableName.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                                               s.CalTableNameH.Equals(name, StringComparison.OrdinalIgnoreCase))
                                   .Select(s => $"{t.Name} › {(s.Name.Length > 0 ? s.Name : s.DescribeFrequencies())}"))
        .ToList();

    /// <summary>The hardware setups that apply this correction table to forward or reflected power.</summary>
    public IReadOnlyList<string> UsersOfCorrection(string name) => Setups
        .Where(s => s.ForwardCorrectionName.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                    s.ReflectedCorrectionName.Equals(name, StringComparison.OrdinalIgnoreCase))
        .Select(s => s.Name).ToList();

    private static (string Pattern, string Kind, string What)? TableKind(TreeNodeKind kind) => kind switch
    {
        TreeNodeKind.CalTable => ("*.cal.json", "cal-table", "calibration table"),
        TreeNodeKind.CorrectionTable => ("*.corr.json", "correction", "correction table"),
        TreeNodeKind.GainReference => ("*.gain.json", "gain-reference", "measured gain reference"),
        _ => null
    };

    private static string NameOf(object? item) => item switch
    {
        CalTable c => c.Name, CorrectionTable c => c.Name, GainReference g => g.Name, _ => ""
    };

    /// <summary>The read-only view of a table node; null for anything that is not a table.</summary>
    public TableView? ViewOf(TreeNode node)
    {
        if (TableKind(node.Kind) is not { } k) return null;
        var files = TableFiles.Named(Data.Tables, k.Pattern, NameOf(node.Item)).Select(Path.GetFileName).ToList()!;
        return node.Item switch
        {
            CalTable c => TableView.Of(c, UsersOfCalTable(c.Name), files!),
            CorrectionTable c => TableView.Of(c, UsersOfCorrection(c.Name), files!),
            GainReference g => TableView.Of(g, files!),
            _ => null
        };
    }

    /// <summary>
    /// The effect of the deletion of this table, for the confirmation: who uses it, and that the program
    /// keeps the file in Tables\Deleted. Null for anything that is not a table.
    /// </summary>
    public string? DeleteQuestion(TreeNode node)
    {
        if (TableKind(node.Kind) is not { } k) return null;
        var name = NameOf(node.Item);
        var users = node.Item switch
        {
            CalTable => UsersOfCalTable(name),
            CorrectionTable => UsersOfCorrection(name),
            _ => Array.Empty<string>()
        };
        var usedBy = users.Count == 0 ? ""
            : $"\n\n⚠ It is in use. These will not run until they use a different {k.What}:\n  " + string.Join("\n  ", users);
        return $"Delete the {k.What} '{name}'?{usedBy}\n\n" +
               "The program does not erase the file. The file moves to CaffeinatedData\\Tables\\Deleted, and the audit log records it with its hash. " +
               "The records that used it keep their own copy. To get the table back, move the file back into Tables.";
    }

    /// <summary>
    /// Removes a table from use (A-4): its file moves to Tables\Deleted, and the program logs the move. The
    /// program refuses while a run or calibration holds the bench. Returns the result, for the event log.
    /// </summary>
    public string DeleteTable(TreeNode node)
    {
        if (TableKind(node.Kind) is not { } k) throw new InvalidOperationException("not a table");
        if (BusBusy) throw new InvalidOperationException("A run or calibration is in progress. Delete the table after the run or calibration is completed.");
        var name = NameOf(node.Item);
        var moved = TableFiles.Named(Data.Tables, k.Pattern, name)
            .Select(f => TableFiles.MoveToDeleted(Data, f, k.Kind, name, Audit)).ToList();
        switch (node.Item)
        {
            case CalTable c: Cals.Remove(c); break;
            case CorrectionTable c: Corrections.Remove(c); break;
            case GainReference g: GainReferences.Remove(g); break;
        }
        BuildTree();
        return moved.Count == 0
            ? $"{k.What} '{name}': no file contained it — the program removed it from the list"
            : $"{k.What} '{name}' → {string.Join(", ", moved.Select(Path.GetFileName))} (Tables\\Deleted)";
    }

    /// <summary>Delete one lab-data file and log it with the hash of the deleted file.</summary>
    public void DeleteAudited(string path, string kind, string name)
    {
        if (!File.Exists(path)) return;
        var before = AuditLog.HashOf(path);
        File.Delete(path);
        Audit.Record($"{kind}.deleted", name, path, before);
    }

    // the save goes by identity (LabStore.SaveNamed): a rename replaces the old file, and the log records it.
    // The save refuses a name that a different object has, with LabStore.NameTakenException. The callers
    // show the message
    public void SaveDevice(DeviceProfile p) =>
        LabStore.SaveNamed(Data.Devices, ".device.json", "device", p.Id, p.Name, p, Audit,
            $"{p.Class}, {p.Mode}" + (p.Limits.MaxDriveDbm is { } d ? $", drive ≤ {d:G4} dBm" : "") +
            (p.Limits.MaxForwardPowerW is { } f ? $", forward ≤ {f:G4} W" : "") + (p.Limits.MaxReflectedPowerW is { } r ? $", reflected ≤ {r:G4} W" : ""));
    public void SaveSetup(HardwareSetup s) =>
        LabStore.SaveNamed(Data.HardwareSetups, ".setup.json", "setup", s.Id, s.Name, s, Audit, $"content hash {s.ContentHash()}");
    public void SaveTemplate(TestTemplate t) =>
        LabStore.SaveNamed(Data.Templates, ".template.json", "template", t.Id, t.Name, t, Audit,
            t.Margins.IsLoosened ? $"MARGINS LOOSENED: {t.Margins.Describe()}" : "margins tight");

    /// <summary>A save that the operator asked for: true if the save was successful, false (the program shows the reason) if the name is already used.</summary>
    /// <summary>Asks the window if a number box on the form of the given editor tab has an error. (The main window sets it. It is null if there is no window.)</summary>
    public Func<object, bool>? HasEntryErrors { get; set; }

    public bool TrySave(Action save)
    {
        try { save(); return true; }
        catch (LabStore.NameTakenException ex)
        {
            Dialogs.Show(ex.Message, "Name already used", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }
    public void SaveCalTable(CalTable table, string fileStem, string detail) =>
        SaveAudited(Path.Combine(Data.Tables, $"{fileStem}.cal.json"), table, "cal-table", table.Name, detail);

    /// <summary>Makes a deep clone through a JSON round-trip, so that the clone shares no reference with the original.</summary>
    private static T CloneJson<T>(T value) =>
        JsonStore.Deserialize<T>(JsonStore.Serialize(value));

    public DeviceProfile DuplicateDevice(DeviceProfile p)
    {
        var copy = CloneJson(p);
        copy.Id = Guid.NewGuid().ToString("n");
        copy.Name = UniqueName(p.Name, Devices.Select(d => d.Name));
        Devices.Add(copy); SaveDevice(copy); BuildTree();
        return copy;
    }

    public HardwareSetup DuplicateSetup(HardwareSetup s)
    {
        var copy = CloneJson(s);
        copy.Id = Guid.NewGuid().ToString("n");
        copy.Name = UniqueName(s.Name, Setups.Select(x => x.Name));
        Setups.Add(copy); SaveSetup(copy); BuildTree();
        return copy;
    }

    public TestTemplate DuplicateTemplate(TestTemplate t)
    {
        var copy = CloneJson(t);
        copy.Id = Guid.NewGuid().ToString("n");
        copy.Name = UniqueName(t.Name, Templates.Select(x => x.Name));
        Templates.Add(copy); SaveTemplate(copy); BuildTree();
        return copy;
    }

    private static string UniqueName(string baseName, IEnumerable<string> existing)
    {
        var taken = existing.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidate = $"{baseName} (copy)";
        for (var i = 2; taken.Contains(candidate); i++) candidate = $"{baseName} (copy {i})";
        return candidate;
    }

    /// <summary>The filter text of the Explorer. An empty text shows everything.</summary>
    private string _explorerFilter = "";
    public string ExplorerFilter { get => _explorerFilter; set { Set(ref _explorerFilter, value); BuildTree(); } }

    public void BuildTree()
    {
        var q = _explorerFilter.Trim();
        bool Show(string name) => q.Length == 0 || name.Contains(q, StringComparison.OrdinalIgnoreCase);

        Tree.Clear();
        var hw = new TreeNode($"Hardware Setups ({Setups.Count})");
        foreach (var s in Setups.Where(s => Show(s.Name)))
            hw.Children.Add(new TreeNode(s.Name)
                { Kind = TreeNodeKind.Setup, Item = s, Warning = s.IsBound(Devices) ? null : "not bound: a role has no device (Hardware Setups shows the role)" });
        var devices = new TreeNode($"Device List ({Devices.Count})");
        foreach (var p in Devices.Where(p => Show(p.Name)))
            devices.Children.Add(new TreeNode($"{p.Name} · {p.Mode}")
                { Kind = TreeNodeKind.Device, Item = p });
        var tables = new TreeNode($"Tables ({Cals.Count + Corrections.Count + GainReferences.Count + LinearityRecords.Count + Math.Min(PreChecks.Count, 20)})");
        foreach (var c in Cals.Where(c => Show(c.Name)))
            tables.Children.Add(new TreeNode($"{c.Name} ({c.Points.Count} pts)")
                { Kind = TreeNodeKind.CalTable, Item = c });
        foreach (var c in Corrections.Where(c => Show(c.Name)).OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
            tables.Children.Add(new TreeNode($"{c.Name} (correction, {c.Points.Count} pts)")
                { Kind = TreeNodeKind.CorrectionTable, Item = c });
        foreach (var g in GainReferences.Where(g => Show(g.Name)).OrderByDescending(g => g.PerformedAt))
            tables.Children.Add(new TreeNode($"{g.Name} (measured gain, {g.Points.Count} pts, {g.PerformedAt.LocalDateTime:yyyy-MM-dd})")
                { Kind = TreeNodeKind.GainReference, Item = g });
        foreach (var r in LinearityRecords.Where(r => Show(r.Name)).OrderByDescending(r => r.PerformedAt))
            tables.Children.Add(new TreeNode($"{r.Name} (Annex D linearity, {(r.Passed ? "passed" : "FAILED")}, {r.PerformedAt.LocalDateTime:yyyy-MM-dd})")
                { Kind = TreeNodeKind.LinearityRecord, Item = r });
        foreach (var r in PreChecks.Where(r => Show(r.Name)).OrderByDescending(r => r.PerformedAt).Take(20))
            tables.Children.Add(new TreeNode($"{r.Name} (pre-test check, {(r.Passed ? "passed" : "FAILED")})"));
        var templates = new TreeNode($"Test Templates ({Templates.Count})");
        foreach (var t in Templates.Where(t => Show(t.Name)))
            templates.Children.Add(new TreeNode($"{t.Name}{(t.ReviewRequired ? " · review" : "")}")
                { Kind = TreeNodeKind.Template, Item = t });
        // the radiated-emissions templates of the lab (the Emissions window edits them). A template that the program cannot read says so
        var emissionsFiles = Directory.Exists(Data.Templates)
            ? Directory.EnumerateFiles(Data.Templates, "*.emissions.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList()
            : new List<string>();
        var emissions = new TreeNode($"Emissions Templates ({emissionsFiles.Count})");
        foreach (var f in emissionsFiles)
        {
            string label;
            try { var et = JsonStore.Load<EmissionsTemplate>(f); label = $"{et.Name} · {et.Bands.Count} band(s)"; }
            catch (Exception ex) { label = $"{Path.GetFileName(f)} (cannot be read: {ex.Message})"; }
            if (Show(label)) emissions.Children.Add(new TreeNode(label) { Kind = TreeNodeKind.EmissionsTemplate, Item = f });
        }
        // the conducted-emissions templates of the lab (the Conducted emissions window edits them)
        var conductedFiles = Directory.Exists(Data.Templates)
            ? Directory.EnumerateFiles(Data.Templates, "*.conducted.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList()
            : new List<string>();
        var conducted = new TreeNode($"Conducted Emissions Templates ({conductedFiles.Count})");
        foreach (var f in conductedFiles)
        {
            string label;
            try { var ct = JsonStore.Load<ConductedTemplate>(f); label = $"{ct.Name} · lines {ct.LinesText} · {ct.Ranges.Count} range(s)"; }
            catch (Exception ex) { label = $"{Path.GetFileName(f)} (cannot be read: {ex.Message})"; }
            if (Show(label)) conducted.Children.Add(new TreeNode(label) { Kind = TreeNodeKind.ConductedTemplate, Item = f });
        }
        // radiated emissions keep their records one level down: the tree lists each record, and the Emissions folder itself is not a record
        var sessionDirs = SessionIntegrity.RecordFoldersIn(Data.Results).ToList();
        var sessionFiles = Directory.EnumerateFiles(Data.Results, "*.session.json").ToList();
        var results = new TreeNode($"Results ({sessionDirs.Count + sessionFiles.Count})");
        foreach (var d in sessionDirs)
        {
            // the newest amendment if notes were added. If not, the report that the close issued (R-8: the program keeps the two)
            var report = SessionReport.LatestIn(d);
            results.Children.Add(new TreeNode(Path.GetFileName(d))
            {
                Kind = TreeNodeKind.Session,
                OpenPath = File.Exists(report) ? report : d
            });
        }
        // sessions that the program saved before the §3 folder layout came into use (flat *.session.json)
        foreach (var f in sessionFiles)
            results.Children.Add(new TreeNode(Path.GetFileNameWithoutExtension(f))
                { Kind = TreeNodeKind.Session, OpenPath = f });
        foreach (var n in new[] { hw, devices, tables, templates, emissions, conducted, results }) Tree.Add(n);
        Guide?.Refresh(); // keep the checklist of the assistant in agreement with the data
        Run?.EvaluateReadiness();
    }

    /// <summary>Read the data folder again after something that is not a tab wrote to it (import, seed).</summary>
    /// <summary>
    /// How an editor asks about unsaved edits: Yes = save, No = discard, Cancel = stay (only when
    /// <c>allowCancel</c>). This is a property so that a test or a scripted caller can answer.
    /// </summary>
    public Func<string, bool, MessageBoxResult> AskUnsaved { get; set; } = (text, allowCancel) =>
        Dialogs.Show(text, "Unsaved changes", allowCancel ? MessageBoxButton.YesNoCancel : MessageBoxButton.YesNo,
            MessageBoxImage.Question, MessageBoxResult.Yes);

    /// <summary>
    /// Every editor with unsaved edits asks Save / Discard / Cancel (roadmap R-6). False if the
    /// operator chose to stay: the window then stays open.
    /// </summary>
    /// <summary>The objects that have unsaved changes in their editor, as "The template 'X'".</summary>
    public IEnumerable<string> UnsavedEdits()
    {
        if (DevicesTab?.IsDirty == true) yield return $"The device '{DevicesTab.Selected?.Name}'";
        if (SetupsTab?.IsDirty == true) yield return $"The setup '{SetupsTab.Selected?.Name}'";
        if (TemplatesTab?.IsDirty == true) yield return $"The template '{TemplatesTab.Selected?.Name}'";
    }

    public bool ConfirmUnsavedEdits(bool allowCancel = true) =>
        DevicesTab.ConfirmLeave(allowCancel) && SetupsTab.ConfirmLeave(allowCancel) && TemplatesTab.ConfirmLeave(allowCancel);

    public void Reload()
    {
        // the program will now read the lists again from disk: first it saves or discards an edit in a form
        ConfirmUnsavedEdits(allowCancel: false);
        Load();
        BuildTree();
        DevicesTab.Refresh();
        SetupsTab.Refresh();
        TemplatesTab.Refresh();
        Calibrate.LoadMethods();
        SetupsTab.Edit?.LibraryChanged();
        // the setup box of the Calibrate tab, in the same way: a setup to calibrate when there is one, with a preference for one that has a probe
        if (Calibrate.SelectedSetup is null || !Setups.Contains(Calibrate.SelectedSetup))
            Calibrate.SelectedSetup = Setups.FirstOrDefault(s => s.FieldProbeProfileId is not null) ?? Setups.FirstOrDefault();
        // the template box of the toolbar: nothing was selected before and now there is something to select.
        // A template with bands and no review flag comes before an empty "New template"
        if (Run.SelectedTemplate is null)
            Run.SelectedTemplate = Templates.FirstOrDefault(t => t.Segments.Count > 0 && !t.ReviewRequired) ?? Templates.FirstOrDefault();
    }

    /// <summary>Help → Load the simulated bench: four SIM-* devices, a setup, a cal table and a template.</summary>
    public void LoadSimulatedBench()
    {
        SampleData.Seed(Data, Audit);
        Reload();
    }

    public string ImportEmc32Folder(string folder)
    {
        var result = Emc32Importer.ImportFolder(folder);
        var logPath = result.SaveTo(Data, Audit);
        Reload();

        return $"The program read {result.TotalImported} object(s) from EMC32:\n" +
               $"  {result.CalTables.Count} calibration table(s)\n" +
               $"  {result.Templates.Count} template(s) — each has the review-required flag\n" +
               $"  {result.Setups.Count} hardware setup(s) — bind their roles in the Hardware Setups tab\n" +
               $"  {result.CorrectionTables.Count} correction table(s)\n\n" +
               $"The program wrote {result.Written} new file(s)." +
               (result.Kept > 0 ? $" The program did not change {result.Kept} file(s) that were already in Caffeinated EMC. An import never overwrites a file (the log gives their names)." : "") +
               $"\n\nImport log: {logPath}";
    }
}

public sealed class RunViewModel : ObservableObject
{
    private readonly MainViewModel _owner;
    private CancellationTokenSource? _cts;

    public ObservableCollection<EventRow> Events { get; } = new();
    public ObservableCollection<PointRow> Points { get; } = new();
    public ObservableCollection<SweepSample> Samples { get; } = new();

    private bool _isRunning;
    public bool IsRunning
    {
        get => _isRunning;
        // the buttons update immediately: WPF asks the commands again only on input, and a run stops without input
        private set { if (Set(ref _isRunning, value)) System.Windows.Input.CommandManager.InvalidateRequerySuggested(); }
    }
    private string _currentMhz = "—";
    public string CurrentMhz { get => _currentMhz; private set => Set(ref _currentMhz, value); }
    private double _forwardW;
    public double ForwardW { get => _forwardW; private set => Set(ref _forwardW, value); }
    private double _reflectedW;
    public double ReflectedW { get => _reflectedW; private set => Set(ref _reflectedW, value); }

    // ── field-probe witness readout: V/m by default (the unit that the standards use), other
    // units on a picker. Display only: the session and points.csv stay in V/m for any selected unit.
    private double? _fieldVm;
    private double _fieldTargetVm;
    private bool _hasWitness;
    private void SetField(double? vm, double targetVm)
    {
        _fieldVm = vm; _fieldTargetVm = targetVm;
        Raise(nameof(FieldText)); Raise(nameof(FieldDeltaText));
    }
    public string FieldText => _hasWitness ? FieldDisplay.Format(_fieldVm, FieldUnit.Unit)
                             : _witnessName.Length > 0 ? "—" : "no probe bound";
    public string FieldDeltaText => _hasWitness ? FieldDisplay.DeltaToTarget(_fieldVm, _fieldTargetVm)
                                  : _witnessName.Length == 0 ? ""
                                  : _witnessStatus.Length > 0 ? $"{_witnessName} · {_witnessStatus}"
                                  : $"{_witnessName} · reads during the run";
    public bool HasWitness { get => _hasWitness; private set { Set(ref _hasWitness, value); Raise(nameof(FieldText)); Raise(nameof(FieldDeltaText)); } }

    /// <summary>The probe that the first setup of the selected template binds as its witness. "" = none.</summary>
    private string _witnessName = "";
    private DeviceProfile? _witnessProfile;
    private string _witnessStatus = "";
    private void EvaluateWitness(TestTemplate? t)
    {
        var setups = _owner.SetupLookup();
        var profiles = _owner.ProfileLookup();
        var setup = t?.Segments.FirstOrDefault() is { } seg ? setups.GetValueOrDefault(seg.HardwareSetupId) : null;
        _witnessProfile = setup?.FieldProbeProfileId is { Length: > 0 } pid ? profiles.GetValueOrDefault(pid) : null;
        _witnessName = _witnessProfile?.Name ?? "";
        _witnessStatus = "";
        Raise(nameof(FieldText)); Raise(nameof(FieldDeltaText)); Raise(nameof(HasWitnessServer));
    }

    /// <summary>The witness connects through a TCP server, and Caffeinated EMC can ask about that server (the LUMILOOP).</summary>
    public bool HasWitnessServer => _witnessProfile is not null && ProbeServerViewModel.AppliesTo(_witnessProfile);

    /// <summary>What the server of the probe says at this time. The check keys nothing.</summary>
    private async Task CheckWitnessAsync()
    {
        if (_witnessProfile is null) return;
        _witnessStatus = "check in progress…"; Raise(nameof(FieldDeltaText));
        var server = new ProbeServerViewModel(_witnessProfile, () => _owner.BusBusy);
        var status = await server.CheckAsync();
        _witnessStatus = status.Reachable
            ? status.Summary
            : status.Summary + " → Device List › " + _witnessName + " › Start server";
        Raise(nameof(FieldDeltaText));
    }

    public sealed record FieldUnitOption(FieldUnit Unit, string Label);
    public IReadOnlyList<FieldUnitOption> FieldUnits { get; } =
        Enum.GetValues<FieldUnit>().Select(u => new FieldUnitOption(u, FieldDisplay.Label(u))).ToList();
    private FieldUnitOption? _fieldUnit;
    public FieldUnitOption FieldUnit
    {
        get => _fieldUnit ??= FieldUnits[0]; // V/m
        set { if (value is null) return; Set(ref _fieldUnit, value); Raise(nameof(FieldText)); SaveChartLayout(); }
    }

    private string _pointProgress = "";
    public string PointProgress { get => _pointProgress; private set => Set(ref _pointProgress, value); }

    private double _progressFraction;
    /// <summary>0..1 through the current run, survey or linearity check (the progress bar of the station bar).</summary>
    public double ProgressFraction { get => _progressFraction; private set => Set(ref _progressFraction, value); }

    private string _runningName = "";
    /// <summary>What the run in progress is: the template, or the survey / linearity check on it.</summary>
    public string RunningName { get => _runningName; private set => Set(ref _runningName, value); }

    private void SetProgress(int index, int total)
    {
        PointProgress = total > 0 ? $"{index} / {total}" : "";
        ProgressFraction = total > 0 ? Math.Clamp((double)index / total, 0, 1) : 0;
    }

    // ── where in the sweep: the Now panel and its picture: which position of how many, which band, the point, what the runner does to it
    // (RF off / the check of CW / the dwell with its signal), the verdict of the EUT, and what comes next ──
    private SweepLayout? _nowLayout;
    public SweepLayout? NowLayout { get => _nowLayout; private set => Set(ref _nowLayout, value); }
    private SweepPosition? _nowPosition;
    public SweepPosition? NowPosition { get => _nowPosition; private set => Set(ref _nowPosition, value); }
    private string _nowStep = "";
    /// <summary>"Point 12 of 23 — dwelling · AM 80 % 1 kHz".</summary>
    public string NowStep { get => _nowStep; private set => Set(ref _nowStep, value); }
    private string _nowWhere = "";
    /// <summary>"Face 1 / V (1 of 2) · 80–230 MHz · point 12 of 23 at this position · 97.24 MHz".</summary>
    public string NowWhere { get => _nowWhere; private set => Set(ref _nowWhere, value); }
    private string _nowTime = "";
    /// <summary>"next: 102.1 MHz · about 2 min left · run 48 %".</summary>
    public string NowTime { get => _nowTime; private set => Set(ref _nowTime, value); }
    private string _nowEut = "";
    public string NowEut { get => _nowEut; private set => Set(ref _nowEut, value); }
    private double _stepFraction;
    /// <summary>The dwell, 0..1 while it runs. 1 after the point gets its verdict.</summary>
    public double StepFraction { get => _stepFraction; private set => Set(ref _stepFraction, value); }

    private PlaybackWhere? _lastWhere;
    private EutVerdict _lastEut = EutVerdict.NotMonitored;
    private DateTimeOffset? _dwellStart;
    private double _dwellSeconds;
    private System.Diagnostics.Stopwatch? _runClock;
    private System.Windows.Threading.DispatcherTimer? _dwellTimer;

    private void ClearNow()
    {
        _dwellTimer?.Stop();
        _lastWhere = null; _lastEut = EutVerdict.NotMonitored; _dwellStart = null; _runClock = null;
        NowLayout = null; NowPosition = null; NowStep = ""; NowWhere = ""; NowTime = ""; NowEut = ""; StepFraction = 0;
    }

    private void ShowWhere(PlaybackWhere w)
    {
        if (NowLayout is null) return;
        _lastWhere = w;
        // the large readouts show the current point, not the last recorded point
        if (w.Stage == PlaybackStage.Setting)
        {
            CurrentMhz = (w.Point.FrequencyHz / 1e6).ToString("F2");
            PointProgress = $"{w.Index} / {w.Total}";
            ProgressFraction = w.Total > 0 ? Math.Clamp((w.Index - 1.0) / w.Total, 0, 1) : 0;
        }
        if (w.Stage == PlaybackStage.Dwelling && w.DwellSeconds > 0)
        {
            _dwellStart = DateTimeOffset.Now;
            _dwellSeconds = w.DwellSeconds;
            _dwellTimer ??= MakeDwellTimer();
            _dwellTimer.Start();
        }
        else { _dwellTimer?.Stop(); _dwellStart = null; }
        RenderNow(w.Stage, w.DriveDbm, 0, w.Note);
    }

    private System.Windows.Threading.DispatcherTimer MakeDwellTimer()
    {
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) =>
        {
            if (_dwellStart is null || _dwellSeconds <= 0) return;
            var f = Math.Clamp((DateTimeOffset.Now - _dwellStart.Value).TotalSeconds / _dwellSeconds, 0, 1);
            RenderNow(PlaybackStage.Dwelling, _lastWhere?.DriveDbm, f, "");
        };
        return timer;
    }

    private void RenderNow(PlaybackStage stage, double? drive, double dwellFraction, string note)
    {
        if (_lastWhere is not { } w || NowLayout is null) return;
        var pos = NowLayout.At(w.Index, stage, _lastEut, drive, dwellFraction);
        NowPosition = pos;
        NowStep = $"Point {w.Index} of {w.Total} — {pos.StageText}";
        NowWhere = pos.Describe();
        StepFraction = stage == PlaybackStage.Dwelling ? dwellFraction : stage >= PlaybackStage.Judging ? 1 : 0;
        var left = TimeLeft(stage == PlaybackStage.Done ? w.Index : w.Index - 1, w.Total);
        NowTime = (stage == PlaybackStage.Prompt && note.Length > 0 ? $"{note} · " : "") + pos.NextText +
                  (left is { } l ? $" · about {l} left" : "") + $" · run {pos.RunFraction * 100:0} %";
    }

    private static string Mhz(double hz) => hz >= 1e9 ? $"{hz / 1e9:0.#} GHz" : $"{hz / 1e6:0.#} MHz";

    /// <summary>Calculated from the rate up to now: "40 s", "3 min", "1.2 h". null until a point is complete.</summary>
    private string? TimeLeft(int done, int total)
    {
        if (_runClock is null || done <= 0 || total <= done) return null;
        var seconds = _runClock.Elapsed.TotalSeconds / done * (total - done);
        return seconds < 1 ? null : seconds < 90 ? $"{seconds:0} s" : seconds < 3600 ? $"{seconds / 60:0} min" : $"{seconds / 3600:0.#} h";
    }

    private void ShowDone(PlaybackProgress p)
    {
        _lastEut = p.Eut;
        if (_lastWhere is null || _lastWhere.Index != p.Index)
            _lastWhere = new PlaybackWhere(p.Index, p.Total, p.Point, PlaybackStage.Done, p.DriveDbm);
        _dwellTimer?.Stop();
        _dwellStart = null;
        RenderNow(PlaybackStage.Done, p.DriveDbm, 1, "");
        NowEut = p.Eut == EutVerdict.NotMonitored ? "" : $"EUT: {p.Eut}";
    }
    private string _outcome = "idle";
    public string Outcome { get => _outcome; private set => Set(ref _outcome, value); }

    // §12.7 environmental conditions: manual entry, written into the session record
    private string _ambientTempC = "";
    public string AmbientTempC { get => _ambientTempC; set => Set(ref _ambientTempC, value); }
    private string _humidityPct = "";
    public string HumidityPct { get => _humidityPct; set => Set(ref _humidityPct, value); }

    // who does the run: selected from the operators of the lab (File → Settings) or typed. The record
    // also gets the Windows account, so that the login supports the name on the record
    private string _operator = "";
    public string Operator { get => _operator; set => Set(ref _operator, value ?? ""); }
    public ObservableCollection<string> Operators { get; } = new();
    public string OperatorName => Operator.Trim().Length > 0 ? Operator.Trim() : Environment.UserName;
    public static string WindowsAccount => $"{Environment.UserName}@{Environment.MachineName}";

    public void RefreshOperators()
    {
        Operators.Clear();
        foreach (var o in _owner.Settings.Operators) Operators.Add(o);
        if (Operator.Length == 0)
            Operator = _owner.Settings.LastOperator.Length > 0 ? _owner.Settings.LastOperator : Environment.UserName;
    }

    // manual EUT-event marking (P1): the live runner receives marks from any thread
    private PlaybackRunner? _liveRunner;

    /// <summary>Windows ends the session during this run. The record of the run says so: without this mark, the record shows only an ordinary stop.</summary>
    public void NoteSessionEnding() =>
        _liveRunner?.Mark("Windows is ending the session (shutdown, restart or logoff): RF OFF was sent and Caffeinated EMC is stopping the run");

    /// <summary>The generator that a run or survey owns at this time. RF KILL gets to it before the run does.</summary>
    private IGenerator? _liveGenerator;

    /// <summary>
    /// An operator prompt that can also stop the run. RF is always off while a prompt is open. But the
    /// modal dialog covers the toolbar, thus Stop must be on the dialog itself.
    /// </summary>
    // the prompt belongs to the radiated window: it holds that window while it is open, and the other windows stay in operation
    // the prompt without a point (the gain survey, the linearity check): words only
    private Task PromptOrStop(string prompt) => PromptAtPointOrStop(null, prompt);

    // the prompt of the radiated run: the point of the prompt gives the picture (its position and band)
    private Task PromptAtPointOrStop(PlaybackWhere? where, string prompt) => UiThread.InvokeAsync(() =>
    {
        var point = where?.Point;
        var band = point is null ? null : NowLayout?.Bands.FirstOrDefault(b => b.Name == point.Segment);
        var bandText = band is null ? point?.Segment ?? "" : $"{Mhz(band.StartHz)}–{Mhz(band.StopHz)} · {band.Name}";
        if (!OperatorPromptWindow.Ask(App.Radiated, prompt, point?.Position ?? "", bandText))
        {
            AddEvent("prompt.stopped", "the operator stopped the run at the prompt");
            _cts?.Cancel();
        }
    });

    /// <summary>
    /// RF KILL during a run or calibration: RF OFF goes on the connection of the generator that is in
    /// operation, before the next transaction of the run. (The delay is at most the timeout of one
    /// transaction, not a full bus-recovery ladder.) The connection latches, so that the run cannot key
    /// RF again. Cancellation, the read-back and the level park follow on the exit path of the run.
    /// </summary>
    private async Task EmergencyOffAsync(IGenerator? generator)
    {
        if (generator is null) return;
        try
        {
            await Task.Run(generator.EmergencyRfOff);
            AddEvent("rf.kill.sent", "the program sent RF OFF ahead of the run. This connection will not key RF again");
        }
        catch (Exception ex)
        {
            AddEvent("rf.kill.failed", $"{ex.Message} — the program stops the run. If RF stays on, use the generator's front-panel RF key");
        }
    }
    private string _markNote = "";
    public string MarkNote { get => _markNote; set => Set(ref _markNote, value); }

    private TestTemplate? _selectedTemplate;
    public TestTemplate? SelectedTemplate
    {
        get => _selectedTemplate;
        set
        {
            Set(ref _selectedTemplate, value); Raise(nameof(TemplateName)); Raise(nameof(TargetText)); EvaluateReadiness();
            // this PC keeps it: the template of the day is there again after a restart
            if (value is not null && _owner.Settings.LastRadiatedTemplateId != value.Id) { _owner.Settings.LastRadiatedTemplateId = value.Id; _owner.Settings.TrySave(_owner.Data); }
        }
    }
    public ObservableCollection<TestTemplate> Templates => _owner.Templates;

    public string TemplateName => SelectedTemplate?.Name ?? "(select a template)";
    // CW when the template says CW. Before, the header gave the AM depth and rate with modulation on
    // or off, so a CW smoke test looked the same as an 80 % AM run
    public string TargetText => SelectedTemplate is null ? "—"
        : $"{SelectedTemplate.TargetValue:F1} V/m · {SelectedTemplate.Modulation.Describe()}" +
          (SelectedTemplate.Segments.Any(s => s.Modulation is not null) ? " · per band" : "");

    // ── Pre-run readiness (§8.3): validate the plan BEFORE the run keys RF. The operator then
    // sees exactly what is missing (and the duration of the run), and does not press Run and
    // get an error dialog ──
    private string _readinessText = "Select a template to do the readiness check.";
    public string ReadinessText { get => _readinessText; private set => Set(ref _readinessText, value); }
    private bool _readinessGood;
    public bool ReadinessGood { get => _readinessGood; private set => Set(ref _readinessGood, value); }
    private bool _readinessHasIssues;
    public bool ReadinessHasIssues { get => _readinessHasIssues; private set => Set(ref _readinessHasIssues, value); }
    /// <summary>The lines of the readiness card: errors first. Each line has a glyph, a short line, the full message as its tooltip, and where to go.</summary>
    public ObservableCollection<ReadinessItem> ReadinessIssues { get; } = new();
    private int _readinessErrors, _readinessWarnings, _readinessInfos;
    public int ReadinessErrors { get => _readinessErrors; private set => Set(ref _readinessErrors, value); }
    public int ReadinessWarnings { get => _readinessWarnings; private set => Set(ref _readinessWarnings, value); }
    public int ReadinessInfos { get => _readinessInfos; private set => Set(ref _readinessInfos, value); }

    private void AddReadiness(IssueSeverity severity, string message, string? target = null, bool first = false)
    {
        var item = ReadinessItem.From(severity, message, SelectedTemplate?.Name, target, _owner.GoTo);
        if (first) ReadinessIssues.Insert(0, item); else ReadinessIssues.Add(item);
    }

    private void SortReadiness()
    {
        var ordered = ReadinessIssues.OrderBy(i => i.Rank).ToList();
        ReadinessIssues.Clear();
        foreach (var i in ordered) ReadinessIssues.Add(i);
        ReadinessErrors = ordered.Count(i => i.Severity == IssueSeverity.Error);
        ReadinessWarnings = ordered.Count(i => i.Severity == IssueSeverity.Warning);
        ReadinessInfos = ordered.Count(i => i.Severity == IssueSeverity.Info);
    }

    // status bar: the bench that Run will actually drive. Before, it was a hard-coded
    // "virtual (SIM)". On a real bench that was incorrect, and incorrect in the dangerous direction.
    private string _benchText = "Bench: —";
    public string BenchText { get => _benchText; private set => Set(ref _benchText, value); }
    private bool _benchIsPhysical;
    public bool BenchIsPhysical { get => _benchIsPhysical; private set => Set(ref _benchIsPhysical, value); }

    private void EvaluateBench(TestTemplate? t)
    {
        var profiles = _owner.ProfileLookup();
        var setups = _owner.SetupLookup();
        var instruments = (t?.Segments ?? new List<BandSegment>())
            .Select(s => setups.TryGetValue(s.HardwareSetupId, out var su) ? su : null)
            .Where(su => su is not null)
            .SelectMany(su => new[] { su!.GeneratorProfileId, su.PowerMeterProfileId })
            .Select(id => profiles.TryGetValue(id, out var p) ? p : null)
            .Where(p => p is not null)
            .Select(p => p!)
            .DistinctBy(p => p.Id)
            .ToList();

        BenchIsPhysical = instruments.Any(p => p.TouchesHardware);
        BenchText = instruments.Count == 0 ? "Bench: — (template not bound to instruments)"
            : BenchIsPhysical ? "Bench: PHYSICAL — real RF · " + string.Join(", ", instruments.Select(p => p.Name))
            : "Bench: virtual (SIM)";
    }

    /// <summary>What is tested (R-9). The program keeps it between runs and through restarts. The operator edits it with Test details….</summary>
    public RunDetails Details => _owner.Settings.LastRunDetails;

    public string DetailsSummary => Details.HasEut
        ? $"EUT: {Details.Eut}" + (Details.JobReference.Length > 0 ? $" · {Details.JobReference}" : "")
        : "Test details…";

    /// <summary>After Test details… changed them: the program keeps them for the next start, shows them and does the check again.</summary>
    public void DetailsChanged()
    {
        _owner.Settings.TrySave(_owner.Data);   // a preference; the run still records the details
        Raise(nameof(DetailsSummary));
        EvaluateReadiness();
    }

    /// <summary>
    /// The window sets it. It asks for the result of the EUT at each position when a run stops, before
    /// the record closes. Returns null for "Later". Null (tests, scripts): the program asks nothing.
    /// </summary>
    public Func<TestSession, EutResultScale, string, List<EutPositionResult>?>? AskEutResults { get; set; }

    /// <summary>Do the readiness check again (called when the template changes and when data changes).</summary>
    public void EvaluateReadiness()
    {
        ReadinessIssues.Clear();
        var t = SelectedTemplate;
        EvaluateBench(t);
        if (!IsRunning) EvaluateWitness(t);
        if (t is null)
        {
            ReadinessText = Templates.Count == 0
                ? "There is no test template. Go to Help → Getting Started."
                : "Select a template to do the readiness check.";
            ReadinessGood = false; ReadinessHasIssues = false;
            return;
        }
        try
        {
            var plan = SweepPlanBuilder.Build(t, _owner.SetupLookup(), _owner.CalLookup(),
                _owner.ProfileLookup(), _owner.CorrectionLookup(), _owner.GainReferenceList(), _owner.BudgetLookup(), _owner.LinearityList(), _owner.PreCheckList());
            foreach (var issue in plan.Issues) AddReadiness(issue.Severity, issue.Message);
            // which build: for an accredited record, a tagged release from a clean tree is necessary. The
            // card says so before the run, and not the report after it
            var release = SoftwareIdentity.ReleaseNote(SoftwareIdentity.Version);
            if (release.Length > 0) AddReadiness(IssueSeverity.Info, release);
            // on the scope of accreditation of the lab or not: the same words that the record will contain
            var scope = Caffeinated.Data.ScopeStore.Assess(_owner.Data, t, DateTimeOffset.UtcNow);
            AddReadiness(scope.Covered ? IssueSeverity.Info : IssueSeverity.Warning, scope.Statement);
            // no EUT named: the record will then say "not recorded" (R-9)
            if (!Details.HasEut)
                AddReadiness(IssueSeverity.Warning, "No EUT named — click Test details… on the toolbar. The record will say that the EUT was not recorded.", ReadinessItem.GoEut, first: true);
            // an editor that holds changes: this check, and a run, use the saved version (R-6). The card says this first
            foreach (var pending in _owner.UnsavedEdits())
                AddReadiness(IssueSeverity.Warning, $"{pending} has changes that are not saved — this check and a run use the saved version.", first: true);
            SortReadiness();
            ReadinessHasIssues = true;

            if (plan.IsRunnable)
            {
                var secs = plan.Points.Count * t.DwellSeconds;
                var eta = TimeSpan.FromSeconds(secs);
                var etaText = eta.TotalMinutes >= 1 ? $"{(int)eta.TotalMinutes}m {eta.Seconds:00}s" : $"{eta.Seconds}s";
                var warns = plan.Issues.Count(i => i.Severity == IssueSeverity.Warning);
                // the headline also gives the margins: tight margins get one word, loosened margins get the numbers
                var margins = t.Margins.IsLoosened
                    ? $"  ·  MARGINS LOOSENED: trip +{t.Margins.OverExpectationTripDb:0.0#} dB, halt −{t.Margins.UnderExpectationHaltDb:0.0#} dB, " +
                      $"tolerance ±{t.Margins.ForwardToleranceDb:0.0#} dB"
                    : $"  ·  margins tight (+{t.Margins.OverExpectationTripDb:0.0#} / −{t.Margins.UnderExpectationHaltDb:0.0#} / ±{t.Margins.ForwardToleranceDb:0.0#} dB)";
                ReadinessText = $"Ready — {plan.Points.Count} points, ≈ {etaText}" +
                                (warns > 0 ? $"  ({warns} warning{(warns == 1 ? "" : "s")})" : "") + margins;
                ReadinessGood = true;
            }
            else
            {
                var errs = plan.Issues.Count(i => i.Severity == IssueSeverity.Error);
                ReadinessText = errs == 0 ? "Not ready" : $"Not ready — correct {errs} error(s) before a run";
                ReadinessGood = false;
            }
        }
        catch (Exception ex)
        {
            ReadinessText = $"The program cannot do the readiness check: {ex.Message}";
            ReadinessGood = false; ReadinessHasIssues = false;
        }
    }

    public RelayCommand RunCommand { get; }
    public RelayCommand CheckWitnessCommand { get; }
    public RelayCommand SurveyCommand { get; }
    public RelayCommand LinearityCommand { get; }
    public RelayCommand PreCheckCommand { get; }
    public RelayCommand StopCommand { get; }
    public RelayCommand KillCommand { get; }
    public RelayCommand MarkEventCommand { get; }
    /// <summary>The operator saw the EUT fail: the current point gets the verdict Fail at test level (no threshold search: that search judges by the monitors).</summary>
    public RelayCommand MarkFailCommand { get; }
    public RelayCommand AddChartCommand { get; }

    public ObservableCollection<ChartViewModel> Charts { get; } = new();
    private const int MaxCharts = 4;
    private bool _loadingLayout;

    // pane visibility (View menu). The program saves it with the chart layout
    private bool _showExplorer = true;
    public bool ShowExplorer { get => _showExplorer; set { Set(ref _showExplorer, value); SaveChartLayout(); } }
    private bool _showPoints = true;
    public bool ShowPoints { get => _showPoints; set { Set(ref _showPoints, value); SaveChartLayout(); } }
    private bool _showEventLog = true;
    public bool ShowEventLog { get => _showEventLog; set { Set(ref _showEventLog, value); SaveChartLayout(); } }

    public RunViewModel(MainViewModel owner)
    {
        _owner = owner;
        SelectedTemplate = owner.Templates.FirstOrDefault(t => t.Id == owner.Settings.LastRadiatedTemplateId && !t.ReviewRequired)
                           ?? owner.Templates.FirstOrDefault(t => !t.ReviewRequired) ?? owner.Templates.FirstOrDefault();
        // one bus owner (§8.2): no run while a calibration holds the instruments
        RefreshOperators();
        RunCommand = new RelayCommand(async () => await RunAsync(),
            () => !IsRunning && _owner.Calibrate?.IsRunning != true && SelectedTemplate is not null);
        // also not during a calibration: the check reads (and thus empties) the error queue of the server.
        // That queue tells a calibration that the probe refused a frequency
        CheckWitnessCommand = new RelayCommand(async () => await CheckWitnessAsync(), () => !_owner.BusBusy && HasWitnessServer);
        SurveyCommand = new RelayCommand(async () => await SurveyAsync(),
            () => !IsRunning && _owner.Calibrate?.IsRunning != true && SelectedTemplate is not null);
        LinearityCommand = new RelayCommand(async () => await LinearityAsync(),
            () => !IsRunning && _owner.Calibrate?.IsRunning != true && SelectedTemplate is not null);
        PreCheckCommand = new RelayCommand(async () => await RunAsync(preCheck: true),
            () => !IsRunning && _owner.Calibrate?.IsRunning != true && SelectedTemplate is not null);
        StopCommand = new RelayCommand(() => _cts?.Cancel(), () => IsRunning);
        // always enabled. During a run: it cancels the run (the exit path of the run sends RF OFF and parks
        // the level). Idle: it connects to the generator of the template itself and does the same. A kill
        // button that becomes disabled at the moment a run stops is not a kill button (bench, 2026-09-22)
        KillCommand = new RelayCommand(async () =>
        {
            AddEvent("ui.rfkill", "the operator pressed RF KILL");
            // a kill that fails says so and says what to do. It never goes to the crash dialog (A-3)
            try
            {
                if (IsRunning) { _cts?.Cancel(); await EmergencyOffAsync(_liveGenerator); return; }
                if (_owner.Calibrate.IsRunning)
                {
                    _owner.Calibrate.StopCommand.Execute(null);
                    await EmergencyOffAsync(_owner.Calibrate.LiveGenerator);
                    return;
                }
                await KillIdleAsync();
            }
            catch (Exception ex)
            {
                AddEvent("rf.kill.failed", $"{ex.GetType().Name}: {ex.Message}");
                Outcome = "RF KILL failed — use the generator's front-panel RF key";
            }
        });
        MarkEventCommand = new RelayCommand(
            () => { _liveRunner?.Mark(MarkNote); MarkNote = ""; },
            () => IsRunning && _liveRunner is not null);
        MarkFailCommand = new RelayCommand(
            () => { _liveRunner?.MarkFail(MarkNote); MarkNote = ""; },
            () => IsRunning && _liveRunner is not null);
        AddChartCommand = new RelayCommand(
            () => { AddChart(ChartMetric.ReflectedW, true); SaveChartLayout(); },
            () => Charts.Count < MaxCharts);
        LoadChartLayout();

        foreach (var r in owner.Recovery.Recovered)
            AddEvent("session.recovered", $"the program made the record of an incomplete run from its journal → {r.Folder}");
        foreach (var r in owner.Recovery.CloseCompleted)
            AddEvent("session.close-completed", $"Caffeinated EMC wrote the record of a run but stopped before it logged the record — the record is logged now and is not changed → {r.Folder}");
        foreach (var e in owner.Recovery.AnchorErrors)
            AddEvent("record.anchor.failed", e);
        foreach (var j in owner.Recovery.UnreadableJournals)
            AddEvent("journal.unreadable", $"the program could not make a record from the journal of a run in Results. The journal stays where it is — {j}. It is possible that it contains the only data of that run: keep the file.");
        foreach (var p in owner.LoadProblems)
            AddEvent("data.skipped", p.ToString());
    }

    private void AddChart(ChartMetric metric, bool showExpected) =>
        Charts.Add(new ChartViewModel(metric, showExpected, RemoveChart, SaveChartLayout,
            () => Charts.Count > 1));

    private void RemoveChart(ChartViewModel chart)
    {
        if (Charts.Count <= 1) return; // always keep one chart
        Charts.Remove(chart);
        SaveChartLayout();
    }

    private void LoadChartLayout()
    {
        _loadingLayout = true;
        try
        {
            var path = ChartLayoutFile.PathIn(_owner.Data);
            if (File.Exists(path))
            {
                var file = JsonStore.Load<ChartLayoutFile>(path);
                foreach (var def in file.Charts.Take(MaxCharts))
                    AddChart(def.Metric, def.ShowExpected);
                _showExplorer = file.ShowExplorer;
                _showPoints = file.ShowPoints;
                _showEventLog = file.ShowEventLog;
                _fieldUnit = FieldUnits.FirstOrDefault(u => u.Unit == file.FieldUnit) ?? FieldUnits[0];
            }
        }
        catch { /* a damaged layout file must never prevent startup: the program uses the default */ }
        finally { _loadingLayout = false; }
        if (Charts.Count == 0) AddChart(ChartMetric.ForwardW, true);
    }

    private void SaveChartLayout()
    {
        if (_loadingLayout) return;
        var file = new ChartLayoutFile
        {
            ShowExplorer = ShowExplorer,
            ShowPoints = ShowPoints,
            ShowEventLog = ShowEventLog,
            FieldUnit = FieldUnit.Unit
        };
        file.Charts.AddRange(Charts.Select(c => new ChartLayoutFile.ChartDef
        {
            Metric = c.Metric,
            ShowExpected = c.ShowExpected
        }));
        try { JsonStore.Save(ChartLayoutFile.PathIn(_owner.Data), file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // a layout preference: the chart changes, but the program does not keep the change
            TransportTrace.Current?.Mark("settings.save.failed", ex.Message);
        }
    }

    /// <param name="preCheck">
    /// Test → Pre-test check (S-15): the same run, limited to the first frequency of each band, CW, with the
    /// field probe in the uniform field area and no EUT. The program judges it and saves it as a pre-check record.
    /// </param>
    private async Task RunAsync(bool preCheck = false)
    {
        if (SelectedTemplate is null) return;
        var template = ModelCopy.Clone(SelectedTemplate);   // the run's own copy (MainViewModel.Frozen)
        // the token exists before the window shows the run as running: a KILL between the two must never do nothing
        _cts = new CancellationTokenSource();
        RunningName = preCheck ? $"Pre-test check · {template.Name}" : template.Name; SetProgress(0, 0); CurrentMhz = "—";
        ClearNow();
        IsRunning = true; Outcome = "running"; Events.Clear(); Points.Clear(); Samples.Clear();

        try
        {
            var setups = MainViewModel.Frozen(_owner.SetupLookup());
            var cals = _owner.CalLookup();
            var profiles = MainViewModel.Frozen(_owner.ProfileLookup());
            var corrections = _owner.CorrectionLookup();

            // for a test, the pre-test check of today is necessary. For the check itself, it is not
            var plan = SweepPlanBuilder.Build(template, setups, cals, profiles, corrections, _owner.GainReferenceList(), _owner.BudgetLookup(),
                _owner.LinearityList(), preCheck ? null : _owner.PreCheckList());
            foreach (var issue in plan.Issues) AddEvent($"plan.{issue.Severity}", issue.Message);
            if (!plan.IsRunnable) { Outcome = "plan rejected"; return; }
            NowLayout = SweepLayout.Of(plan);
            _runClock = System.Diagnostics.Stopwatch.StartNew();
            if (preCheck)
            {
                plan = PreTestCheck.PlanFrom(plan);
                AddEvent("precheck.plan", $"{plan.Points.Count} frequenc{(plan.Points.Count == 1 ? "y" : "ies")}, CW at the test level: " +
                    string.Join(", ", plan.Points.Select(p => $"{p.FrequencyHz / 1e6:0.###} MHz ({p.Segment})")));
            }

            var setup = setups[template.Segments[0].HardwareSetupId];
            var genProfile = profiles[setup.GeneratorProfileId];
            var meterProfile = profiles[setup.PowerMeterProfileId];

            // §8.2 lockout: a session that keys real hardware must never share the bus
            // with EMC32 (the scan wizard applies the same rule)
            if ((genProfile.TouchesHardware || meterProfile.TouchesHardware)
                && System.Diagnostics.Process.GetProcessesByName("EMC32").Length > 0)
            {
                AddEvent("run.refused",
                    "EMC32 is running. Close EMC32, then start the run.");
                Outcome = "refused (EMC32 running)";
                return;
            }

            var bench = _owner.Bench;
            // disposed at scope exit: this closes the VISA session and releases the instrument.
            // (On real hardware, without this each run leaks a session handle.)
            using var gen = new ScpiGenerator(genProfile, TransportFactory.Create(genProfile.TransportUri, bench));
            using var meter = new ScpiPowerMeter(meterProfile, TransportFactory.Create(meterProfile.TransportUri, bench));

            // one context for each hardware setup that the template uses: meter channels, coupler
            // corrections and the limits of the amplifier that is ACTUALLY in that path. (Before,
            // the limits came from "the first amplifier profile in the store". With SIM and real
            // amps loaded together, that was the number of an arbitrary amp.)
            var contexts = template.Segments
                .Select(s => setups[s.HardwareSetupId])
                .DistinctBy(s => s.Id)
                .ToDictionary(s => s.Id, s => SetupContext.Resolve(s, profiles, corrections));
            var first = contexts[setup.Id];

            // the switch unit of the bench, if a setup in this run is routed. (The plan already
            // proved that they all name the same one, and that every route composes.)
            var routedSetup = contexts.Values.Select(c => c.Setup).FirstOrDefault(s => s.IsRouted);
            using var switchUnit = routedSetup is null ? null
                : new RegisterSwitchUnit(profiles[routedSetup.SwitchUnitProfileId!],
                    TransportFactory.Create(profiles[routedSetup.SwitchUnitProfileId!].TransportUri, bench));

            // a field probe that is bound to the setup goes with the run as the witness. Playback never steers
            // on it: it records what the chamber made of each cal level (V/m, CW, for each point)
            var probeProfile = setup.FieldProbeProfileId is { Length: > 0 } pid ? profiles.GetValueOrDefault(pid) : null;
            using var witness = probeProfile is null ? null
                : new ScpiFieldProbe(probeProfile, TransportFactory.Create(probeProfile.TransportUri, bench));
            HasWitness = witness is not null;
            SetField(null, 0);
            if (preCheck && witness is null)
            {
                AddEvent("precheck.refused", $"setup '{setup.Name}' has no field probe bound — the pre-test check measures the field (Hardware Setups → Field probe)");
                Outcome = "refused (no field probe)";
                return;
            }

            var session = new TestSession
            {
                TemplateId = template.Id,
                StationId = setup.StationId,
                Operator = OperatorName,
                WindowsAccount = WindowsAccount,
                AmbientTempC = AmbientTempC.Trim(),
                HumidityPct = HumidityPct.Trim(),
                // the simulated bench makes a rehearsal, and the record says so from its first line
                Simulated = !plan.Snapshot.Profiles.Any(p => p.TouchesHardware),
                // if this test is on the scope of accreditation of the lab, fixed at the start
                ScopeStatement = Caffeinated.Data.ScopeStore.Assess(_owner.Data, template, DateTimeOffset.UtcNow).Statement,
                // what is tested and how (R-9). They are in the header of the journal, so that they also stay after a crash
                Details = Details.Copy(),
                PositionSetups = plan.PositionSetups.ToList(),
                ResultScale = EutResultScale.For(template.Standard).Name,
                Purpose = preCheck ? TestSession.PreCheckPurpose : ""
            };
            // ids have a resolution of one second. A run that starts in the same second in which a different run
            // closed gets its own id. It gets the id before the program makes a journal with it (with the same
            // id, FileMode.Create empties the journal of the other run) or writes a clip
            session.Id = Caffeinated.Data.SessionIds.Unique(_owner.Data.Results, session.Id);
            if (_owner.Settings.LastOperator != OperatorName)
            {
                _owner.Settings.LastOperator = OperatorName;
                _owner.Settings.TrySave(_owner.Data);   // a preference: it is never the reason that a run does not start
            }

            // §8.1 write-ahead journal: a crash or power cut during a sweep loses at most
            // the point in progress (the next startup recovers the journal into a session folder)
            // the method files and uniformity reports behind the cal tables also go into the record (R-9)
            Caffeinated.Data.SnapshotAttachments.AddFor(plan.Snapshot, _owner.Data);
            // and also the camera regions that will judge the EUT: one layout is for every template, and the
            // next edit in Rehearse replaces it. The record keeps the layout that this run used
            if (!preCheck && template.MonitorChannels.Any(c => c.Type == MonitorChannelType.Video))
            {
                var rois = Path.Combine(_owner.Data.Root, "video.rois.json");
                try { if (File.Exists(rois)) plan.Snapshot.Attachments["video-rois.json"] = File.ReadAllText(rois); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AddEvent("monitor.info", $"the program could not copy the ROI layout into the record: {ex.Message}"); }
            }
            using var journal = new SessionJournal(_owner.Data.Results, session, plan.Snapshot);
            // a journal that could not accept its header (the disk is full, the share is gone) is not a
            // journal. The program refuses the run here, before RF, and does not do a run that has nothing
            // to recover it from
            if (journal.Failure is { } deadJournal)
            {
                AddEvent("run.refused", $"the program cannot write the write-ahead journal of the run ({deadJournal}). If a crash occurs, all the data of the run is lost. Make space on the disk or restore the Results folder, then start the run.");
                Outcome = "refused (no journal)";
                // nothing ran: the part of the file that exists must not come back at the next start as a "recovered" run
                try { journal.Complete(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* the file stays. The recovery will say what it is */ }
                return;
            }

            // the run executes on a worker thread (below), so that bus I/O can never freeze the
            // window or block RF KILL. Everything for the UI is marshalled back through here

            // the margins of the template go to BOTH places that hold a run to them: the
            // over-expectation trip of the watchdog and the drift tolerance of the runner. (The plan
            // already refused everything outside the permitted range.)
            var runner = new PlaybackRunner(gen, meter, setup, first.NewWatchdog(template.Margins), new PlaybackOptions
            {
                ForwardToleranceDb = template.Margins.ForwardToleranceDb,
                SetupContexts = contexts,
                SwitchUnit = switchUnit,
                FieldProbe = witness,
                OperatorPrompt = PromptOrStop,
                PositionPrompt = PromptAtPointOrStop,
                Where = new Progress<PlaybackWhere>(ShowWhere),
                Progress = new Progress<PlaybackProgress>(p =>
                {
                    CurrentMhz = (p.Point.FrequencyHz / 1e6).ToString("F2");
                    ForwardW = p.ForwardW; ReflectedW = p.ReflectedW;
                    SetField(p.FieldVm, p.Point.TargetValue);
                    SetProgress(p.Index, p.Total);
                    ShowDone(p);
                    Points.Add(new PointRow(
                        (p.Point.FrequencyHz / 1e6).ToString("F3"),
                        p.Point.GeneratorLevelDbm.ToString("F2"),
                        p.Point.ExpectedForwardW.ToString("F1"),
                        p.ForwardW.ToString("F1"),
                        p.ReflectedW.ToString("F2"),
                        p.Verdict.ToString())
                        { FieldVm = p.FieldVm?.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) ?? "—" });
                    Samples.Add(new SweepSample(p.Point.FrequencyHz, p.Point.ExpectedForwardW, p.ForwardW,
                        p.ReflectedW, p.Point.GeneratorLevelDbm, p.Verdict)
                        { FieldVm = p.FieldVm, TargetVm = p.Point.TargetValue });
                }),
                // the journal first, on the run thread (crash safety). The UI copy goes into a queue in sequence
                EventSink = e => { journal.OnEvent(e); UiThread.Post(() => AddEvent(e.Type, e.Detail)); },
                PointSink = journal.OnPoint,
                ThresholdSink = journal.OnThreshold,
                HeaderSink = journal.OnHeader,
                // a pre-test check runs with the EUT not in position. A ping or port monitor then "fails" every
                // point, the record shows the check as failed, and the program refuses every test on the setup
                // for the day
                Monitors = preCheck ? new List<IMonitorChannel>() : BuildMonitors(template.MonitorChannels, session.Id)
            }, first.Corrections);

            _liveRunner = runner;
            _liveGenerator = gen;
            App.EmergencyRfOff = gen.EmergencyRfOff; // a crash on a different thread also sets RF to off
            var token = _cts.Token;
            session = await Task.Run(() => runner.RunAsync(plan, session, token));
            if (journal.Failure is { } journalFailure)
                session.Log("journal.failed", $"the write-ahead journal stopped taking lines during the run ({journalFailure}); this record is whole, " +
                                              "but a crash mid-run would have lost what followed");

            // the result of the EUT, judged before the record closes (R-9). RF is already off and parked.
            // "Later" closes the record without the result, and a note on the record gives it afterwards
            if (!preCheck && session.Points.Count > 0 && Details.HasEut && AskEutResults is { } askResults)
            {
                try
                {
                    if (askResults(session, EutResultScale.For(template.Standard), template.Name) is { } results)
                    {
                        session.EutResults = results;
                        session.Log("eut.result", Caffeinated.Data.SessionReport.EutResultLine(session));
                    }
                }
                catch (Exception ex) { AddEvent("eut.result.error", ex.Message); }
            }

            // the record, then the journal, then the audit line and the anchor, in that sequence
            // (SessionClose). An edit of the folder AND its manifest continues to show against the audit
            // line (Test → Verify records, caffeinated-selftest --verify). A crash after the program
            // writes the folder cannot now change it into a "recovered" record
            SessionClose.Result close;
            try
            {
                close = SessionClose.Close(session, plan.Snapshot, _owner.Data.Results, journal, _owner.Audit, _owner.Records.AnchorFolder,
                    $"{session.Outcome}, {session.Points.Count} points, template '{template.Name}', operator {session.Operator}");
            }
            catch (Exception ex)
            {
                // the run is complete and RF is off. The write of the record failed (a share that dropped, a full disk,
                // a file that something holds). The run is not lost: the write-ahead journal contains it, and the next
                // start builds the record again from it. But if the journal also stopped, an emergency copy goes to this PC
                var kept = journal.Failure is null
                    ? $"The write-ahead journal contains the run. Caffeinated EMC makes the record from it at the next start (outcome '{session.Outcome}')."
                    : EmergencyCopy(session);
                AddEvent("record.not-written", $"{ex.Message} — {kept}");
                Outcome = $"{session.Outcome} (record NOT written: {ex.Message})";
                Dialogs.Show($"The program could not write the record of this run:\n\n{ex.Message}\n\n{kept}", "Caffeinated EMC — Record not written",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            var dir = close.Folder;
            if (_owner.Records.AnchorFolder.Length > 0)
                AddEvent(close.AnchorError is null ? "record.anchored" : "record.anchor.failed", close.AnchorError ?? _owner.Records.AnchorFolder);
            AddEvent("session.saved", dir);
            // the report templates that the test template names, adjacent to the record (never in it)
            ReportGeneration.AtClose(_owner.Data, dir, template.ReportTemplates, _owner.Settings.Reports, line => AddEvent("report", line));
            _owner.BuildTree();
            if (Directory.Exists(Path.Combine(dir, "clips"))) _owner.Review.Refresh();
            Outcome = session.Outcome;

            if (session.Outcome == "bus-fault") ShowBusFault(session);

            // the verdict of the pre-test check, which the program keeps with the cal tables: the next run looks for it (S-15)
            if (preCheck)
            {
                var record = PreTestCheck.Evaluate(session, plan, setups);
                AddEvent(record.Passed ? "precheck.passed" : "precheck.failed", $"{_owner.SavePreCheck(record)} — {record.Describe()}");
                _owner.BuildTree();
                EvaluateReadiness();
                Dialogs.Show(
                    (record.Passed ? "Pre-test check PASSED." : "Pre-test check FAILED — the system does not operate as calibrated.") +
                    $"\n\n{record.Describe().Replace("; ", "\n")}\n\nWindow: −{record.WindowLowDb:0.#} to +{record.WindowHighDb:0.#} dB relative to the target. " +
                    (record.Passed ? "Tests on these setups can run today." : "The program refuses tests on these setups until a check passes."),
                    "Caffeinated EMC — Pre-test check", MessageBoxButton.OK, record.Passed ? MessageBoxImage.Information : MessageBoxImage.Warning);
            }
        }
        catch (Exception ex) { AddEvent("run.error", ex.Message); Outcome = "error"; }
        finally
        {
            IsRunning = false; _cts?.Dispose(); _cts = null; _liveRunner = null;
            _dwellTimer?.Stop();
            NowPosition = null; StepFraction = 0; NowWhere = ""; NowTime = ""; NowEut = "";
            NowStep = NowLayout is null ? "" : $"Ended — {Outcome}";
            _liveGenerator = null; App.EmergencyRfOff = null;
        }
    }

    /// <summary>
    /// RF KILL when nothing is running: open the generator of the selected template, set RF to OFF, park
    /// the level at the floor, make sure that the two occurred, and log them. This uses the same driver and
    /// the same exit routine as a run.
    /// </summary>
    /// <summary>
    /// RF KILL when nothing is running: every generator that the bands of the selected template use (all
    /// of them, not only the generator of the first band). If there is no template: every generator in the
    /// Device List. The status says what each generator confirmed. It says "parked" only when the program
    /// read back RF off (or sent it to a generator that cannot report it) and the level really went to the
    /// park level.
    /// </summary>
    private async Task KillIdleAsync()
    {
        var setups = _owner.SetupLookup();
        var profiles = _owner.ProfileLookup();
        var generators = (SelectedTemplate?.Segments ?? new List<BandSegment>())
            .Select(seg => setups.GetValueOrDefault(seg.HardwareSetupId))
            .Where(setup => setup is not null)
            .Select(setup => profiles.GetValueOrDefault(setup!.GeneratorProfileId))
            .Where(p => p is not null).Select(p => p!)
            .DistinctBy(p => p.Id).ToList();
        if (generators.Count == 0)
            generators = _owner.Devices.Where(d => d.Class == DeviceClass.Generator).ToList();
        if (generators.Count == 0)
        {
            AddEvent("rf.kill.idle", "there is no generator that the program can connect to: add one in the Device List, or use the generator's front-panel RF key");
            Outcome = "RF KILL: no generator known — use the front-panel RF key";
            return;
        }
        if (generators.Any(g => g.TouchesHardware) && System.Diagnostics.Process.GetProcessesByName("EMC32").Length > 0)
        {
            AddEvent("rf.kill.idle", "EMC32 is running — the program does not share its bus. Use the generator's front-panel RF key");
            Outcome = "RF KILL: EMC32 holds the bus — use the front-panel RF key";
            return;
        }
        Outcome = "RF KILL";
        var results = new List<(DeviceProfile Generator, List<(string Type, string Detail)> Events)>();
        await Task.Run(() =>
        {
            foreach (var genProfile in generators)
            {
                var events = new List<(string Type, string Detail)>();
                results.Add((genProfile, events));
                try
                {
                    // made in the try: an address that is malformed or not supported gives a failed kill with a
                    // reason in the event log, never an unhandled exception from the RF KILL button
                    using var gen = new ScpiGenerator(genProfile, TransportFactory.Create(genProfile.TransportUri, _owner.Bench));
                    gen.Connect();
                    RfSafety.OffOrEscalate(gen, (t, d) => events.Add((t, d)), $"RF KILL while idle ({genProfile.Name})");
                }
                catch (Exception ex) { events.Add(("rf.kill.failed", $"{genProfile.Name}: {ex.Message}")); }
            }
        });
        foreach (var (_, events) in results)
            foreach (var (type, detail) in events) AddEvent(type, detail);
        Outcome = KillOutcome(results.Select(r => (r.Generator.Name, (IReadOnlyList<(string, string)>)r.Events)).ToList());
    }

    /// <summary>What an idle RF KILL is permitted to claim, from what the events of each generator actually say.</summary>
    public static string KillOutcome(IReadOnlyList<(string Generator, IReadOnlyList<(string Type, string Detail)> Events)> results)
    {
        var unconfirmed = results.Where(r => r.Events.Any(e => e.Type is "rf.off.failed" or "rf.kill.failed" or RfSafety.StateUnknownEvent))
            .Select(r => r.Generator).ToList();
        if (unconfirmed.Count > 0)
            return $"RF KILL: RF state NOT confirmed on {string.Join(", ", unconfirmed)} — use the front-panel RF key";
        var parts = results.Select(r =>
        {
            var off = r.Events.Any(e => e.Type == "rf.off.verified") ? "RF off" : "RF off sent";
            var parked = r.Events.Any(e => e.Type == "rf.parked") ? $"level parked at {RfSafety.ParkLevelDbm:0} dBm" : "level NOT parked";
            return $"{off}, {parked} ({r.Generator})";
        });
        return string.Join("; ", parts);
    }

    /// <summary>
    /// Survey chain gain: a low-level CW sweep through the setups of the selected template, at the
    /// frequencies of the template. It records what the chain really does (<see cref="GainReference"/>).
    /// With it, a run can pass a NOMINAL cal column while the margins stay tight: the reference
    /// replaces the expectation, never a drive level.
    /// </summary>
    private async Task SurveyAsync()
    {
        if (SelectedTemplate is null) return;
        var template = ModelCopy.Clone(SelectedTemplate);   // the survey's own copy (MainViewModel.Frozen)

        var drive = GainSurveyOptions.DefaultDriveDbm;
        if (Dialogs.Show(
                $"Survey the chain gain for '{template.Name}'?\n\n" +
                "The antenna radiates during the survey. Close the chamber. Make sure that nobody is in the chamber. Set the amplifier to Operate." + Dialogs.More +
                $"The program sweeps the frequencies of the template one time, CW at {drive:0.#} dBm. It saves a gain reference for each setup (the forward-power expectation; never a drive level).",
                "Caffeinated EMC — Survey chain gain", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

        _cts = new CancellationTokenSource();
        RunningName = $"Gain survey · {template.Name}"; SetProgress(0, 0); CurrentMhz = "—"; ClearNow();
        IsRunning = true; Outcome = "surveying"; Events.Clear(); Points.Clear(); Samples.Clear();
        try
        {
            var setups = MainViewModel.Frozen(_owner.SetupLookup());
            var profiles = MainViewModel.Frozen(_owner.ProfileLookup());
            var corrections = _owner.CorrectionLookup();

            var plan = SweepPlanBuilder.Build(template, setups, _owner.CalLookup(), profiles, corrections, _owner.GainReferenceList(),
                linearity: _owner.LinearityList());
            // the survey runs a plan that the program refused only because its linearity record is missing: the survey comes before that check
            var blocking = plan.Issues.Where(i => i.Severity == IssueSeverity.Error && !LinearityRunner.IsLinearityGap(i)).ToList();
            foreach (var issue in blocking) AddEvent("plan.Error", issue.Message);
            if (blocking.Count > 0) { Outcome = "plan rejected"; return; }

            var setup = setups[template.Segments[0].HardwareSetupId];
            var genProfile = profiles[setup.GeneratorProfileId];
            var meterProfile = profiles[setup.PowerMeterProfileId];
            if ((genProfile.TouchesHardware || meterProfile.TouchesHardware)
                && System.Diagnostics.Process.GetProcessesByName("EMC32").Length > 0)
            {
                AddEvent("run.refused", "EMC32 is running. Two GPIB controllers on one bus are a known cause of failure. Close EMC32 first.");
                Outcome = "refused (EMC32 running)";
                return;
            }

            var bench = _owner.Bench;
            using var gen = new ScpiGenerator(genProfile, TransportFactory.Create(genProfile.TransportUri, bench));
            using var meter = new ScpiPowerMeter(meterProfile, TransportFactory.Create(meterProfile.TransportUri, bench));
            var contexts = template.Segments
                .Select(s => setups[s.HardwareSetupId])
                .DistinctBy(s => s.Id)
                .ToDictionary(s => s.Id, s => SetupContext.Resolve(s, profiles, corrections));
            var routedSetup = contexts.Values.Select(c => c.Setup).FirstOrDefault(s => s.IsRouted);
            using var switchUnit = routedSetup is null ? null
                : new RegisterSwitchUnit(profiles[routedSetup.SwitchUnitProfileId!],
                    TransportFactory.Create(profiles[routedSetup.SwitchUnitProfileId!].TransportUri, bench));

            HasWitness = false;
            var runner = new GainSurveyRunner(gen, meter, contexts[setup.Id].NewWatchdog(), new GainSurveyOptions
            {
                DriveDbm = drive,
                Operator = OperatorName,
                SoftwareVersion = _owner.SoftwareVersion,
                SetupContexts = contexts,
                SwitchUnit = switchUnit,
                OperatorPrompt = PromptOrStop,
                Progress = new Progress<GainSurveyProgress>(p =>
                {
                    CurrentMhz = (p.FrequencyHz / 1e6).ToString("F2");
                    ForwardW = p.ForwardW; ReflectedW = p.ReflectedW;
                    SetProgress(p.Index, p.Total);
                    Points.Add(new PointRow((p.FrequencyHz / 1e6).ToString("F3"), drive.ToString("F2"), "—",
                        p.ForwardW.ToString("F3"), p.ReflectedW.ToString("F3"), $"gain {p.GainDb:F2} dB"));
                    // the shape of the chain as the survey measures it: select "Chain gain (dB)" on a chart to see it
                    Samples.Add(new SweepSample(p.FrequencyHz, double.NaN, p.ForwardW, p.ReflectedW, drive, PointVerdict.Pass)
                        { GainDb = p.GainDb });
                }),
                EventSink = e => UiThread.Post(() => AddEvent(e.Type, e.Detail))
            });

            _liveGenerator = gen;
            App.EmergencyRfOff = gen.EmergencyRfOff;
            var token = _cts.Token;
            var result = await Task.Run(() => runner.RunAsync(plan, token));

            foreach (var reference in result.References)
                AddEvent("survey.saved", _owner.SaveGainReference(reference));
            if (result.References.Count > 0) _owner.BuildTree();
            Outcome = result.References.Count > 0
                ? $"survey {result.Outcome} — {result.References.Count} reference(s) saved"
                : $"survey {result.Outcome} — nothing saved";
            EvaluateReadiness(); // the expectation changed: say so on the card
        }
        catch (Exception ex) { AddEvent("survey.error", ex.Message); Outcome = "error"; }
        finally
        {
            IsRunning = false; _cts?.Dispose(); _cts = null;
            _liveGenerator = null; App.EmergencyRfOff = null;
        }
    }

    /// <summary>
    /// Test → Linearity check (Annex D): the amplifier ladders that IEC 61000-4-3 D.4.2 asks for, at three
    /// frequencies of every setup that the selected template uses, through the output range that the template
    /// makes (roadmap S-3). Each setup that the check measures to the end gets a record, passed or failed. If
    /// a record that passed covers a band, the plan uses it to permit a replayed test far below its level setting.
    /// </summary>
    private async Task LinearityAsync()
    {
        if (SelectedTemplate is null) return;
        var template = ModelCopy.Clone(SelectedTemplate);   // the check's own copy (MainViewModel.Frozen)
        if (Dialogs.Show(
                $"Do the amplifier linearity check for '{template.Name}'?\n\n" +
                "The antenna radiates up to TEST power during the check. Close the chamber. Make sure that nobody is in the chamber. " +
                "Set the amplifier to Operate, with its gain at the setting that you use for tests." + Dialogs.More +
                "The check uses 1 dB CW steps at three frequencies for each setup, through the output range of the template. Pass = gain within ±1 dB.",
                "Caffeinated EMC — Linearity check (Annex D)", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;

        _cts = new CancellationTokenSource();
        RunningName = $"Linearity check · {template.Name}"; SetProgress(0, 0); CurrentMhz = "—"; ClearNow();
        IsRunning = true; Outcome = "linearity check"; Events.Clear(); Points.Clear(); Samples.Clear();
        try
        {
            var setups = MainViewModel.Frozen(_owner.SetupLookup());
            var profiles = MainViewModel.Frozen(_owner.ProfileLookup());
            var corrections = _owner.CorrectionLookup();
            var plan = SweepPlanBuilder.Build(template, setups, _owner.CalLookup(), profiles, corrections, _owner.GainReferenceList(),
                _owner.BudgetLookup(), _owner.LinearityList());
            var blocking = plan.Issues.Where(i => i.Severity == IssueSeverity.Error && !LinearityRunner.IsLinearityGap(i)).ToList();
            foreach (var issue in blocking) AddEvent("plan.Error", issue.Message);
            if (blocking.Count > 0) { Outcome = "plan rejected"; return; }

            var setup = setups[template.Segments[0].HardwareSetupId];
            var genProfile = profiles[setup.GeneratorProfileId];
            var meterProfile = profiles[setup.PowerMeterProfileId];
            if ((genProfile.TouchesHardware || meterProfile.TouchesHardware)
                && System.Diagnostics.Process.GetProcessesByName("EMC32").Length > 0)
            {
                AddEvent("run.refused", "EMC32 is running. Two GPIB controllers on one bus are a known cause of failure. Close EMC32 first.");
                Outcome = "refused (EMC32 running)";
                return;
            }

            var bench = _owner.Bench;
            using var gen = new ScpiGenerator(genProfile, TransportFactory.Create(genProfile.TransportUri, bench));
            using var meter = new ScpiPowerMeter(meterProfile, TransportFactory.Create(meterProfile.TransportUri, bench));
            var contexts = template.Segments.Select(s => setups[s.HardwareSetupId]).DistinctBy(s => s.Id)
                .ToDictionary(s => s.Id, s => SetupContext.Resolve(s, profiles, corrections));
            var routedSetup = contexts.Values.Select(c => c.Setup).FirstOrDefault(s => s.IsRouted);
            using var switchUnit = routedSetup is null ? null
                : new RegisterSwitchUnit(profiles[routedSetup.SwitchUnitProfileId!],
                    TransportFactory.Create(profiles[routedSetup.SwitchUnitProfileId!].TransportUri, bench));

            HasWitness = false;
            var runner = new LinearityRunner(gen, meter, contexts[setup.Id].NewWatchdog(), new LinearityOptions
            {
                Operator = OperatorName,
                SoftwareVersion = _owner.SoftwareVersion,
                SetupContexts = contexts,
                SwitchUnit = switchUnit,
                OperatorPrompt = PromptOrStop,
                Progress = new Progress<LinearityProgress>(p =>
                {
                    CurrentMhz = (p.FrequencyHz / 1e6).ToString("F2");
                    ForwardW = p.ForwardW;
                    SetProgress(p.Index, p.Total);
                    Points.Add(new PointRow((p.FrequencyHz / 1e6).ToString("F3"), p.DriveDbm.ToString("F2"), "—",
                        p.ForwardW.ToString("F3"), "—", $"gain deviation {p.DeviationDb:+0.00;-0.00} dB"));
                }),
                EventSink = e => UiThread.Post(() => AddEvent(e.Type, e.Detail))
            });

            _liveGenerator = gen;
            App.EmergencyRfOff = gen.EmergencyRfOff;
            var token = _cts.Token;
            var result = await Task.Run(() => runner.RunAsync(plan, token));

            foreach (var record in result.Records)
                AddEvent(record.Passed ? "linearity.saved" : "linearity.saved.failed", $"{_owner.SaveLinearityRecord(record)} — {record.Summary}");
            if (result.Records.Count > 0) _owner.BuildTree();
            Outcome = result.Records.Count > 0
                ? $"linearity {result.Outcome} — {result.Records.Count(r => r.Passed)} of {result.Records.Count} setup(s) passed"
                : $"linearity {result.Outcome} — nothing saved";
            EvaluateReadiness();
        }
        catch (Exception ex) { AddEvent("linearity.error", ex.Message); Outcome = "error"; }
        finally
        {
            IsRunning = false; _cts?.Dispose(); _cts = null;
            _liveGenerator = null; App.EmergencyRfOff = null;
        }
    }

    /// <summary>
    /// Builds the monitor channels of the run. Ping/TCP/serial come from the factory.
    /// This method assembles Video from the saved ROI layout of the Rehearse tab, and the
    /// evidence clips go into the session folder.
    /// </summary>
    /// <summary>
    /// The EUT monitor channels that a template asks for, as the run will own them.
    /// Ping/TCP/serial come from the factory. The camera comes from the ROI layout of the Rehearse tab: the thread of
    /// the channel opens it, and its clips go below clips\ of the record. A channel that this PC cannot
    /// run is an <see cref="UnavailableChannel"/>. UI thread.
    /// </summary>
    internal List<IMonitorChannel> BuildMonitors(IEnumerable<MonitorChannelConfig> channels, string sessionId)
    {
        var monitors = new List<IMonitorChannel>();
        foreach (var cfg in channels)
        {
            try
            {
                if (cfg.Type != MonitorChannelType.Video)
                {
                    monitors.Add(MonitorChannelFactory.Create(cfg));
                    continue;
                }

                var roiPath = Path.Combine(_owner.Data.Root, "video.rois.json");
                if (!File.Exists(roiPath))
                {
                    monitors.Add(Unavailable(cfg, "no ROI layout — draw ROIs in the Rehearse tab first"));
                    continue;
                }
                var roiFile = JsonStore.Load<Caffeinated.Video.VideoRoiFile>(roiPath);
                if (roiFile.Rois.Count == 0)
                {
                    monitors.Add(Unavailable(cfg, "the ROI layout is empty — draw ROIs in the Rehearse tab first"));
                    continue;
                }

                // the Rehearse preview and a run cannot share the camera (exclusive open)
                if (_owner.Rehearse.IsRunning)
                {
                    _owner.Rehearse.Stop();
                    AddEvent("monitor.info", "the program stopped the Rehearse preview — the run has exclusive use of the camera now");
                }

                var camera = cfg.Target.Length > 0 ? cfg.Target : roiFile.Camera;
                var isDemo = camera.Equals(Caffeinated.Video.CameraCatalog.Demo, StringComparison.OrdinalIgnoreCase);
                var rehearse = _owner.Rehearse;

                // the capture thread of the channel opens the camera, by name (A-6). This thread never opens it:
                // here a DirectShow open can take seconds or hang. The capture thread opens it only after the
                // Rehearse preview released it
                monitors.Add(new Caffeinated.Video.VideoMonitorChannel(new Caffeinated.Video.VideoChannelConfig
                {
                    Name = cfg.Name.Length > 0 ? cfg.Name : "EUT camera",
                    Policy = cfg.Policy,
                    Rois = roiFile.Rois,
                    ClipDirectory = Path.Combine(_owner.Data.Results, sessionId, "clips")
                }, () =>
                {
                    if (!rehearse.WaitForCameraRelease(TimeSpan.FromSeconds(5)))
                        throw new InvalidOperationException("the Rehearse preview has not let go of the camera");
                    // the demo scene makes itself fail ~10 s after the start and recovers: every demo
                    // run gives one real event and one evidence clip for review
                    return Caffeinated.Video.CameraCatalog.Open(camera, isDemo ? new Caffeinated.Video.DemoSource { AutoFailAtTick = 300 } : null);
                }, isDemo ? "demo" : $"webcam:{camera}"));
            }
            catch (Exception ex)
            {
                monitors.Add(Unavailable(cfg, ex.Message));
            }
        }
        return monitors;
    }

    /// <summary>
    /// A monitor that the template asks for and that this PC cannot run. It goes into the run in spite of
    /// that, as a channel that reads Inconclusive at every point and says why. Thus the record shows that the
    /// camera did not watch. Without the channel, the points were "not monitored" below a header that named
    /// the camera.
    /// </summary>
    private IMonitorChannel Unavailable(MonitorChannelConfig cfg, string why)
    {
        var name = cfg.Name.Length > 0 ? cfg.Name : cfg.Type == MonitorChannelType.Video ? "EUT camera" : cfg.Type.ToString();
        AddEvent("monitor.unavailable", $"{name}: {why}");
        return new UnavailableChannel(name, cfg.Policy, why);
    }

    internal void AddEvent(string type, string detail)
    {
        Events.Insert(0, new EventRow(DateTime.Now.ToString("HH:mm:ss"), type, detail));
        TransportTrace.Current?.Mark(type, detail);
    }

    /// <summary>§8.2: a bus fault is visible to the operator: a dialog, not only a log line.</summary>
    /// <summary>
    /// The program could not write the record AND the journal stopped: the full session goes to the folder of
    /// this PC (never to the Results of the lab, because that is what failed), so that nothing of the run is
    /// lost. The line says where.
    /// </summary>
    private static string EmergencyCopy(TestSession session)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CaffeinatedEMC", "Unsaved");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"{session.Id}.session.json");
            Caffeinated.Data.JsonStore.Save(path, session);
            return $"The write-ahead journal also stopped. The program saved the full session to {path}. Keep this file, and tell the owner.";
        }
        catch (Exception ex)
        {
            return $"The write-ahead journal also stopped, and the program could not write an emergency copy ({ex.Message}). The data of the run is now only in the log of this window. Copy the log before you close the window.";
        }
    }

    private static void ShowBusFault(TestSession session)
    {
        var fault = session.Events.LastOrDefault(e => e.Type == "bus.fault")?.Detail ?? "An instrument did not answer.";
        var rfUnknown = session.Events.Any(e => e.Type == RfSafety.StateUnknownEvent);
        var rfLine = rfUnknown
            ? "⚠ RF OFF COULD NOT BE CONFIRMED. Switch RF off at the generator front panel (or put the amplifier " +
              "in standby) before you go near the test setup."
            : "RF OFF was sent and acknowledged.";
        Dialogs.Show(
            $"A bus fault stopped the run.\n\n{fault}\n\n{rfLine}\n\n" +
            $"The program saved with the session the {session.Points.Count} point(s) that it recorded before the fault. " +
            "The diagnostic trace (File menu) shows the exact exchange.",
            "Caffeinated EMC — Bus fault", MessageBoxButton.OK,
            rfUnknown ? MessageBoxImage.Stop : MessageBoxImage.Warning);
    }
}

/// <summary>
/// One line of the readiness card. The message of the plan is one to three sentences that quote the clause. The
/// card shows the first clause of the message on one line and keeps the full message as the tooltip. If the
/// message names a template, segment, setup or instrument, the line has a link to that tab.
/// </summary>
public sealed class ReadinessItem
{
    public const string GoEut = "EUT", GoTemplates = "Templates", GoSetups = "Setups", GoDevices = "Devices";

    public IssueSeverity Severity { get; init; }
    /// <summary>Errors first, then warnings, then information.</summary>
    public int Rank => Severity switch { IssueSeverity.Error => 0, IssueSeverity.Warning => 1, _ => 2 };
    public string Glyph => Severity switch { IssueSeverity.Error => "Cross", IssueSeverity.Warning => "Warn", _ => "Info" };
    public string Kind => Severity.ToString();
    public string Short { get; init; } = "";
    public string Full { get; init; } = "";
    public string? GoLabel { get; init; }
    public bool HasGo => GoCommand is not null;
    public RelayCommand? GoCommand { get; init; }

    public static ReadinessItem From(IssueSeverity severity, string message, string? templateName, string? target, Action<string>? go)
    {
        target ??= TargetOf(message);
        var label = target switch { GoEut => "EUT…", GoTemplates => "Test Templates", GoSetups => "Hardware Setups", GoDevices => "Device List", _ => null };
        return new ReadinessItem
        {
            Severity = severity, Full = message, Short = Shorten(message, templateName), GoLabel = label,
            GoCommand = target is not null && go is not null ? new RelayCommand(() => go(target)) : null,
        };
    }

    /// <summary>A line for any window: the first clause of the message, the full message as the tooltip, and a link that runs <paramref name="go"/>.</summary>
    public static ReadinessItem Of(IssueSeverity severity, string message, string? goLabel = null, Action? go = null) => new()
    {
        Severity = severity, Full = message, Short = Shorten(message), GoLabel = goLabel,
        GoCommand = go is not null && goLabel is not null ? new RelayCommand(go) : null,
    };

    /// <summary>The tab that a message is about, found from the way the plan builder starts its messages.</summary>
    public static string? TargetOf(string message)
    {
        if (message.StartsWith("Template '", StringComparison.Ordinal) || message.StartsWith("Segment '", StringComparison.Ordinal)) return GoTemplates;
        if (message.StartsWith("Setup '", StringComparison.Ordinal)) return GoSetups;
        if (message.StartsWith("Instrument '", StringComparison.Ordinal)) return GoDevices;
        return null;
    }

    /// <summary>
    /// The first clause: the message up to its first " — ", or its first sentence. The name of the selected
    /// template is removed from the front (it is the one on the toolbar). The full message is the tooltip.
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex ValueWithUnit =
        new(@"\d\s?(dB|dBm|dBµV|mV|V/m|V\b|W\b|s\b|%)", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>A clause with a number and its unit, or a word of consequence, is not detail: it stays on the line.</summary>
    private static bool KeepsItsClause(string clause) =>
        ValueWithUnit.IsMatch(clause) || clause.Contains("damage", StringComparison.OrdinalIgnoreCase) || clause.Contains(" must ", StringComparison.OrdinalIgnoreCase);

    public static string Shorten(string message, string? templateName = null)
    {
        var s = message.Trim();
        if (templateName is { Length: > 0 })
        {
            var prefix = $"Template '{templateName}'";
            if (s.StartsWith(prefix, StringComparison.Ordinal))
            {
                s = s[prefix.Length..].TrimStart(':', ' ');
                if (s.Length > 0) s = char.ToUpperInvariant(s[0]) + s[1..];
            }
        }
        // the clause after the dash stays on screen if it contains a limit or a consequence (200 mV DC, 10 dB,
        // "could damage the receiver input"): the operator acts on the line, not the tooltip
        var dash = s.IndexOf(" — ", StringComparison.Ordinal);
        if (dash > 0 && !KeepsItsClause(s[dash..])) s = s[..dash];
        if (s.Length > 110)
        {
            var stop = s.IndexOf(". ", StringComparison.Ordinal);
            if (stop > 20) s = s[..stop];
        }
        // a "(…)" at the end of a long line is detail that the tooltip keeps
        if (s.Length > 80 && s.EndsWith(')') && s.LastIndexOf(" (", StringComparison.Ordinal) is var open and > 20) s = s[..open];
        s = s.TrimEnd('.', ' ', ':');
        // the plan builders start with a lowercase letter ("band 'A': …"). A line starts with a capital
        return s.Length > 0 && char.IsLower(s[0]) ? char.ToUpperInvariant(s[0]) + s[1..] : s;
    }
}

