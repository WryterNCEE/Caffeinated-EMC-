using System.ComponentModel;
using System.IO;
using System.Windows;
using Caffeinated.Core;

namespace Caffeinated.App;

/// <summary>
/// The front door: it opens the tool windows and contains the items that are common to
/// them. There is one for each process. A close of this window closes Caffeinated EMC. The window refuses to
/// close while a run is live in one of the tool windows.
/// </summary>
public partial class HomeWindow : Window
{
    private readonly MainViewModel _vm;

    public HomeWindow(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
        // the version, sufficiently short for a header: the tag, and the first 8 characters of the commit of the build
        var v = SoftwareIdentity.Version;
        var plus = v.IndexOf('+');
        VersionText.Text = "Caffeinated EMC " + (plus > 0 && v.Length > plus + 9 ? v[..(plus + 9)] : v);
        BuildText.Text = SoftwareIdentity.BuildState;
        Refresh();
        Activated += (_, _) => Refresh();
        Closing += OnClosing;
        // The messages of the first window after it shows: the location of the data if the program could not
        // write to the install folder, and the opt-in update check.
        Loaded += (_, _) => Dispatcher.BeginInvoke(_vm.ShowDataFallbackNotice, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        // the first start on this PC: shortcuts that open Caffeinated EMC directly in a tool window. The program offers them one time.
        Loaded += (_, _) => Dispatcher.BeginInvoke(OfferShortcutsOnce, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Loaded += async (_, _) => await _vm.Updates.StartupCheckAsync();
    }

    /// <summary>
    /// The shortcuts offer: one time for each PC (and for the settings of each data folder). The code marks the
    /// offer as made BEFORE it shows the offer. Thus a crash or a closed dialog never shows it again at every start.
    /// Settings → Desktop shortcuts… gets the offer back. The program does not make the offer if one of its own
    /// shortcuts started Caffeinated EMC (a tool switch): that PC already has the shortcuts.
    /// </summary>
    private void OfferShortcutsOnce()
    {
        if (_vm.Settings.ShortcutsOffered || !IsVisible) return;
        _vm.Settings.ShortcutsOffered = true;
        _vm.Settings.TrySave(_vm.Data);
        var args = Environment.GetCommandLineArgs();
        if (args.Any(a => a is "--radiated" or "--emissions" or "--conducted")) return;
        try { ShortcutsWindow.Offer(this, _vm, firstStart: true); Refresh(); } // the footer shows a station that the operator named there
        catch (Exception ex)
        {
            Dialogs.Show(this, $"The program could not show the shortcuts dialog: {ex.Message}\n\nTo try again, use Settings → Desktop shortcuts….",
                "Caffeinated EMC — Shortcuts", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>The footer: the station, the operator, the data folder, the records that there are. The window reads them again each time it comes to the front.</summary>
    public void Refresh()
    {
        StationRun.Text = _vm.StationUnnamed ? "Station not named" : _vm.StationId;
        StationRun.FontWeight = _vm.StationUnnamed ? FontWeights.Normal : FontWeights.SemiBold;
        OperatorRun.Text = _vm.Run.OperatorName.Length > 0 ? _vm.Run.OperatorName : "no operator signed in";
        DataText.Text = _vm.Data.Root;
        // the tile shows the location of the folder, not its full path (that wrapped to three lines); the tooltip shows the path
        DataTileText.Text = ShortPath(_vm.Data.Root);
        DataTile.ToolTip = _vm.Data.Root + "\n\nThis tile opens the data folder in Explorer.";
        var live = new List<string>();
        if (_vm.Run.IsRunning) live.Add("a radiated run is in progress");
        if (_vm.Calibrate.IsRunning) live.Add("a calibration is in progress");
        if (App.Emissions is { IsRunning: true }) live.Add("an emissions run is in progress");
        if (App.Conducted is { IsRunning: true }) live.Add("a conducted emissions run is in progress");
        LiveText.Text = live.Count == 0 ? "" : "LIVE: " + string.Join(" · ", live);
        try
        {
            var dirs = Directory.Exists(_vm.Data.Results)
                ? new DirectoryInfo(_vm.Data.Results).GetDirectories().Where(d => d.Name.StartsWith("S-")).ToList()
                : new List<DirectoryInfo>();
            var radiated = dirs.Count;
            var emissionsRoot = Caffeinated.Data.EmissionsRecords.Root(_vm.Data);
            var emissions = Directory.Exists(emissionsRoot) ? new DirectoryInfo(emissionsRoot).GetDirectories().ToList() : new List<DirectoryInfo>();
            var conductedRoot = Caffeinated.Data.ConductedRecords.Root(_vm.Data);
            var conducted = Directory.Exists(conductedRoot) ? new DirectoryInfo(conductedRoot).GetDirectories().ToList() : new List<DirectoryInfo>();
            RecordsText.Text = dirs.Count + emissions.Count + conducted.Count == 0 ? "No records yet."
                : $"Records: {radiated} radiated" + (emissions.Count > 0 ? $" · {emissions.Count} emissions" : "")
                  + (conducted.Count > 0 ? $" · {conducted.Count} conducted" : "");
            var last = dirs.Concat(emissions).Concat(conducted).OrderByDescending(d => d.LastWriteTimeUtc).FirstOrDefault();
            LastRecordText.Text = last is null ? "" : $"Last: {last.Name} · {last.LastWriteTime:yyyy-MM-dd HH:mm}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            RecordsText.Text = $"Records: the program cannot read them ({ex.Message})";
            LastRecordText.Text = "";
        }
    }

    /// <summary>The last two segments of a path with an ellipsis before them ("…\CaffeinatedData\bench"). A path of two segments or fewer stays as it is.</summary>
    public static string ShortPath(string path)
    {
        var parts = path.TrimEnd('\\', '/').Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length <= 2 ? path : "…" + Path.DirectorySeparatorChar + string.Join(Path.DirectorySeparatorChar, parts[^2..]);
    }

    private void Radiated_Click(object sender, RoutedEventArgs e) => App.OpenRadiated();

    private void Records_Click(object sender, RoutedEventArgs e) => App.OpenRadiated(" Review ");

    private void Emissions_Click(object sender, RoutedEventArgs e)
    {
        try { App.OpenEmissions(); }
        catch (Exception ex)
        {
            Dialogs.Show(this, $"The program could not open the Emissions window:\n\n{ex.Message}","Caffeinated EMC — Emissions", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Conducted_Click(object sender, RoutedEventArgs e)
    {
        try { App.OpenConducted(); }
        catch (Exception ex)
        {
            Dialogs.Show(this, $"The program could not open the Conducted emissions window:\n\n{ex.Message}","Caffeinated EMC — Conducted emissions", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Settings_Click(object sender, RoutedEventArgs e) => EditSettings(this, _vm, Refresh);

    private void Guide_Click(object sender, RoutedEventArgs e) => App.OpenGuide(null);

    private void Data_Click(object sender, RoutedEventArgs e) => Shell.Open(_vm.Data.Root, "the data folder");

    /// <summary>The one Settings window that is open, if there is one.</summary>
    private static SettingsWindow? _settingsOpen;

    /// <summary>
    /// The Settings window and the steps after a Save, the same from each window. The code writes the file (and
    /// tells the operator if it cannot). It logs the records settings if they changed. It applies the theme. It
    /// refreshes the defaults and the operators. Then it calls <paramref name="then"/>. Settings is a window of
    /// its own, not a dialog (the lab's list of 2026-10-23, item 13): a modal Settings blocked every other window.
    /// The operator could not drag, minimise or use a window while it was open. Only one Settings window is open
    /// at a time. A second open command brings it to the front.
    /// </summary>
    public static void EditSettings(Window owner, MainViewModel vm, Action? then = null)
    {
        if (_settingsOpen is { IsLoaded: true } open)
        {
            if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
            open.Activate();
            return;
        }
        // the limit lines of the emissions chart, for the Emissions tab: every line that CaffeinatedData contains (if the program cannot read the store, the tab has the styled names only)
        IReadOnlyList<(string Name, string File)>? limitLines = null;
        try { limitLines = Caffeinated.Data.LabStore.Load(vm.Data).LimitLines.Select(l => (l.Name, l.Source?.File ?? "")).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { /* the tab shows this: its list is empty */ }
        var dialog = new SettingsWindow(vm.Settings, vm.Records, limitLines, App.LabLink, App.LabLinkNote) { Owner = owner };
        dialog.MakeShortcuts = () => ShortcutsWindow.Offer(dialog, vm, firstStart: false);
        dialog.ImportEquipment = source => Caffeinated.Data.EquipmentRegisters.Import(vm.Data, source, vm.Audit);
        // the preview of the layout editor: the newest record of that kind, drawn with the heading of the lab as saved until now
        dialog.MakePreviewer = kind => new ReportPreviewer(vm.Data, vm.Settings.Reports, kind);
        dialog.Closed += (_, _) =>
        {
            _settingsOpen = null;
            if (!dialog.Saved) return;
            ApplySavedSettings(vm);
            if (dialog.LinkSettings is { } link) ApplySavedLink(vm, link, dialog.NewSecret, dialog.ForgetSecret);
            then?.Invoke();
        };
        _settingsOpen = dialog;
        dialog.Show();
    }

    /// <summary>The steps after a Save in Settings: write the file, log the records settings, apply the theme, refresh the windows.</summary>
    private static void ApplySavedSettings(MainViewModel vm)
    {
        if (!vm.Settings.TrySave(vm.Data))
            Dialogs.Show("The settings apply now, but the program could not save them: it cannot write to the data folder. At the next start, " +
                         "the settings will have their old values.","Caffeinated EMC — Settings", MessageBoxButton.OK, MessageBoxImage.Warning);
        // the folder that gets a copy of the hash of every record is a part of the records system: the program logs a change
        var recordsPath = Caffeinated.Data.RecordSettings.PathIn(vm.Data);
        var recordsBefore = Caffeinated.Data.AuditLog.HashOf(recordsPath);
        try
        {
            vm.Records.Save(vm.Data);
            if (Caffeinated.Data.AuditLog.HashOf(recordsPath) != recordsBefore)
                vm.Audit.Record("record-settings.saved", "records.settings.json", recordsPath, recordsBefore,
                    $"anchor folder: {(vm.Records.AnchorFolder.Length > 0 ? vm.Records.AnchorFolder : "none")}; " +
                    $"equipment register source: {(vm.Records.EquipmentRegisterSource.Length > 0 ? vm.Records.EquipmentRegisterSource : "the local file")}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Dialogs.Show($"The program could not save the records settings (the anchor folder). They did not change:\n\n{ex.Message}",
                "Caffeinated EMC — Settings", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        ThemeManager.Apply(vm.Settings.Theme);
        vm.Calibrate.ApplyDefaults(vm.Settings);
        vm.Run.RefreshOperators();
        vm.RefreshStation(); // a station that the operator named in Settings shows immediately, in every window
        App.Emissions?.SettingsChanged(); // the colours and labels of the limit lines show on the chart immediately
        App.Conducted?.SettingsChanged();
    }

    /// <summary>
    /// The save of the Lab tab. The code writes the addresses of the link (lab-link.json). It logs them the same as
    /// the records settings: the destination of a record is a part of the records system. The code stores or forgets
    /// the secret. (The secret is never in the log and never in the data folder.)
    /// </summary>
    private static void ApplySavedLink(MainViewModel vm, Caffeinated.Data.LabLinkSettings settings, string? newSecret, bool forget)
    {
        if (App.LabLink is not { } link) return;
        try
        {
            var before = Caffeinated.Data.AuditLog.HashOf(link.SettingsPath);
            link.Save(settings);
            if (Caffeinated.Data.AuditLog.HashOf(link.SettingsPath) != before)
                vm.Audit.Record("lab-link.saved", System.IO.Path.GetFileName(link.SettingsPath), link.SettingsPath, before,
                    $"platform: {(settings.ServiceUrl.Length > 0 ? settings.ServiceUrl : "none")}; database: {(settings.DatabaseUrl.Length > 0 ? settings.DatabaseUrl : "none")}");
            if (newSecret is not null) link.StoreSecret(newSecret);
            else if (forget) link.ForgetSecret();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            Dialogs.Show($"The program could not save the settings of the lab link. They did not change:\n\n{ex.Message}",
                "Caffeinated EMC — Settings", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ── closing the front door: if a tool window is open, the program hides the front door. (Caffeinated EMC continues in the
    //    tool windows; the ⌂ button in their station bar shows the front door again, and Caffeinated EMC closes when the last tool
    //    window closes.) If no tool window is open, the close of the front door closes Caffeinated EMC — never during a run, and
    //    each tool window keeps its own close guards. The lab's list of 2026-10-23, item 12. ──
    private bool _exiting;

    /// <summary>Closes Caffeinated EMC fully (File → Exit, or the last tool window closed): the guards below decide. The window is not hidden.</summary>
    public void Exit()
    {
        _exiting = true;
        try { Close(); }
        finally { _exiting = false; }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_exiting && new Window?[] { App.Radiated, App.Emissions, App.Conducted }.Any(w => w is { IsLoaded: true }))
        {
            e.Cancel = true;
            Hide();
            return;
        }
        if (_vm.Run.IsRunning || _vm.Calibrate.IsRunning)
        {
            e.Cancel = true;
            Dialogs.Show(this, "A radiated run or calibration is in progress.\n\nStop it in the radiated window (Stop or RF KILL) before you close Caffeinated EMC.",
                "Caffeinated EMC — Close during a run", MessageBoxButton.OK, MessageBoxImage.Warning);
            App.OpenRadiated();
            return;
        }
        if (App.Emissions is { IsRunning: true } emissions)
        {
            e.Cancel = true;
            Dialogs.Show(this, "An emissions run is in progress in the Emissions window.\n\nStop it there before you close Caffeinated EMC.",
                "Caffeinated EMC — Close during an emissions run", MessageBoxButton.OK, MessageBoxImage.Warning);
            emissions.Activate();
            return;
        }
        if (App.Conducted is { IsRunning: true } conducted)
        {
            e.Cancel = true;
            Dialogs.Show(this, "A conducted emissions run is in progress in the Conducted emissions window.\n\nStop it there before you close Caffeinated EMC.",
                "Caffeinated EMC — Close during a conducted emissions run", MessageBoxButton.OK, MessageBoxImage.Warning);
            conducted.Activate();
            return;
        }
        // a tool window with an unsaved edit asks the operator when it closes; if it stays open, Caffeinated EMC stays open
        foreach (var w in new Window?[] { App.Radiated, App.Emissions, App.Conducted })
        {
            if (w is not { IsLoaded: true }) continue;
            w.Close();
            if (w.IsLoaded) { e.Cancel = true; w.Activate(); return; }
        }
        _vm.Rehearse.Stop(); // the capture thread must not continue after the process stops
        Caffeinated.Drivers.TransportTrace.Current?.Dispose();
    }
}
