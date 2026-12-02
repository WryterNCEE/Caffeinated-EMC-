using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace Caffeinated.App;

public partial class App : Application
{
    public App()
    {
        // This call comes before the program reads or writes a number: 3.0 is also 3.0 on a German PC (roadmap R-4).
        Caffeinated.Core.Invariant.PinProcess();
        // Crash logging (design-plan §12.1 "everything observed gets recorded"): exceptions on the UI
        // thread, and exceptions on any other thread. The second type is the dangerous type: such an
        // exception stops the process, and it is possible that a run has RF keyed at that time.
        DispatcherUnhandledException += OnUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnBackgroundThreadDied;
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            WriteCrash("unobserved task exception", e.Exception);
            e.SetObserved();
        };
    }

    /// <summary>
    /// Set while a run, a survey or a calibration owns a generator: the action sends RF OFF on its connection.
    /// The last-resort handler calls the action before the process stops.
    /// </summary>
    public static Action? EmergencyRfOff { get; set; }

    /// <summary>The program calls this action on the UI thread to stop all that is running at the time when Windows stops the session (the main window sets the action).</summary>
    public static Action? StopRunsForSessionEnd { get; set; }

    /// <summary>
    /// Windows logs off, shuts down or restarts (an update at night, a person at the Start menu).
    /// The Closing handler of a window cannot refuse that, and the thread of the run would stop with
    /// the process. RF would stay keyed at test level, and nothing would control it. Thus RF OFF goes
    /// out NOW, on this thread, before all other steps. The result is true if something was live. The program then
    /// refuses the session end one time, so that the exit path of the run itself can read back the
    /// state, park the level and write its record. Windows shows Caffeinated EMC as the reason, and the
    /// operator shuts down again after the run stops.
    /// </summary>
    public static bool EndSessionSafely()
    {
        var live = EmergencyRfOff is not null;
        try { EmergencyRfOff?.Invoke(); } catch { /* the program can do nothing more from here */ }
        if (!live) return false;
        WriteCrash("Windows asked to end the session during a run — RF OFF sent; the session end was refused once so the run can close its record", null);
        try { StopRunsForSessionEnd?.Invoke(); } catch { /* RF is off: the journal becomes the record if the stop is not successful */ }
        return true;
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        if (EndSessionSafely()) e.Cancel = true;
        base.OnSessionEnding(e);
    }

    private static void OnBackgroundThreadDied(object sender, UnhandledExceptionEventArgs e)
    {
        // The process stops: first set RF to off, then record the reason.
        try { EmergencyRfOff?.Invoke(); } catch { /* the program can do nothing more from here */ }
        WriteCrash("unhandled exception on a background thread — Caffeinated EMC is closing (RF OFF was sent if a run was active)",
            e.ExceptionObject as Exception);
    }

    /// <summary>
    /// The program writes caffeinated-crash.log in CaffeinatedData\diagnostics. If it cannot, it writes the file adjacent to the exe,
    /// and if it cannot do that, in LocalAppData. Thus there is always a location where the program can write.
    /// </summary>
    private static string? WriteCrash(string what, Exception? ex)
    {
        var text = $"{DateTimeOffset.Now:O}  {what}\n{ex}\n\n";
        var candidates = new List<string>();
        try { if (Data is not null) candidates.Add(Path.Combine(Data.Root, "diagnostics")); } catch { }
        candidates.Add(AppContext.BaseDirectory);
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CaffeinatedEMC"));
        foreach (var dir in candidates)
        {
            try
            {
                Directory.CreateDirectory(dir);
                var path = Path.Combine(dir, "caffeinated-crash.log");
                File.AppendAllText(path, text);
                return path;
            }
            catch { /* try the next location */ }
        }
        return null;
    }

    /// <summary>
    /// A fault that did not stop the app (a chart that the app could not draw…). The app records it in caffeinated-crash.log the same as
    /// a crash. The result is the path that the app wrote to, or null.
    /// </summary>
    public static string? LogFault(string what, Exception? ex) => WriteCrash(what, ex);

    /// <summary>The settings of the operator for this PC. The program loads them before the first window, so that the theme is correct from the first frame.</summary>
    public static AppSettings Settings { get; private set; } = new();
    public static Caffeinated.Data.CaffeinatedDataLayout Data { get; private set; } = null!;

    /// <summary>The link to the management platform of the lab, if its module is adjacent to the program; null in a build that has no module.</summary>
    public static Caffeinated.Data.ILabLink? LabLink { get; private set; }

    /// <summary>The reason why a module that is there did not load ("" if no module is there, or if it loaded): the Lab tab shows the reason.</summary>
    public static string LabLinkNote { get; private set; } = "";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Startup never causes a process that has no window (roadmap A-1): this method opens the data
        // folder, the settings and the main window, and a failure gives the reason and exits. (With
        // StartupUri, a window that threw during its construction caused caffeinated.exe to continue to
        // run: it was not visible and it held the folder.)
        try
        {
            Data = Caffeinated.Data.CaffeinatedDataLayout.Resolve(AppContext.BaseDirectory);
        }
        catch (Exception ex)
        {
            FailStartup("Caffeinated EMC cannot open its data folder. The program uses the first of these folders that it can use: the folder in CAFFEINATED_DATA, CaffeinatedData in the folder of caffeinated.exe, " +
                        "%LOCALAPPDATA%\\CaffeinatedEMC\\CaffeinatedData. " +
                        "Make sure that the folder exists and that this Windows account can write to it.", ex);
            return;
        }

        // One Caffeinated EMC for each data folder (roadmap R-7). The program gets the lock before anything reads the
        // folder. Most important, it gets the lock before startup recovery: without the lock, startup recovery would
        // build again a run that is in progress in a different window.
        try
        {
            WaitForPredecessor(e.Args);
            DataLock = Caffeinated.Data.CaffeinatedDataLock.Acquire(Data, "Caffeinated EMC", TimeSpan.FromSeconds(2));
        }
        catch (Caffeinated.Data.CaffeinatedDataInUseException busy)
        {
            try
            {
                MessageBox.Show(
                    $"Caffeinated EMC is already open on this data folder:\n\n{busy.Root}\n\n" +
                    (busy.Holder is null ? "" : $"Held by: {busy.Holder}\n\n") +
                    "Only one Caffeinated EMC (or caffeinated-import) can write to a data folder at a time. Two programs would overwrite the changes of " +
                    "each other. Go to the open window. As an alternative, close that window and start Caffeinated EMC again.",
                    "Caffeinated EMC is already open", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch { /* there is no desktop on which to show it */ }
            Shutdown(2);
            return;
        }
        catch (Exception ex)
        {
            FailStartup("Caffeinated EMC cannot lock its data folder (the program could not make CaffeinatedData\\caffeinated.lock). " +
                        "Make sure that this Windows account can write to the data folder.", ex);
            return;
        }

        Settings = AppSettings.Load(Data);
        ThemeManager.Apply(Settings.Theme);
        // The link module of the lab, if it is adjacent to the program (docs/toolbox-integration.md §4): one load, no network.
        LabLink = Caffeinated.Data.LabLinkLoader.Load(AppContext.BaseDirectory, Data, out var linkNote);
        LabLinkNote = linkNote;
        try
        {
            // One model for the full process: the data, the records, and the live state that the two tool windows share.
            Vm = new MainViewModel();
            // Windows stops the session during a run (EndSessionSafely): RF is already off; this action stops the runs.
            StopRunsForSessionEnd = () =>
            {
                if (Vm.Run.IsRunning) Vm.Run.NoteSessionEnding();   // the reason for the stop goes into the record of the run itself, not only into the crash log
                if (Vm.Run.IsRunning) Vm.Run.StopCommand.Execute(null);
                if (Vm.Calibrate.IsRunning) Vm.Calibrate.StopCommand.Execute(null);
                if (Emissions is { IsRunning: true } emissions) emissions.StopRun();
                if (Conducted is { IsRunning: true } conducted) conducted.StopRun();
            };
            var home = new HomeWindow(Vm);
            Home = home;
            MainWindow = home;
            home.Show();
        }
        catch (Exception ex)
        {
            FailStartup("Caffeinated EMC could not open its window.", ex);
            return;
        }
        // caffeinated.exe --radiated / --emissions / --conducted: a bench PC starts directly in its tool window (the front door stays behind it)
        if (e.Args.Any(a => a.Equals("--radiated", StringComparison.OrdinalIgnoreCase)))
        {
            try { OpenRadiated(); }
            catch (Exception ex) { WriteCrash("the radiated window could not open (Caffeinated EMC stays open)", ex); SayCouldNotOpen("radiated", ex); }
        }
        if (e.Args.Any(a => a.Equals("--emissions", StringComparison.OrdinalIgnoreCase)))
        {
            try { OpenEmissions(); }
            catch (Exception ex) { WriteCrash("the Emissions window could not open (Caffeinated EMC stays open)", ex); SayCouldNotOpen("Emissions", ex); }
        }
        if (e.Args.Any(a => a.Equals("--conducted", StringComparison.OrdinalIgnoreCase)))
        {
            try { OpenConducted(); }
            catch (Exception ex) { WriteCrash("the Conducted emissions window could not open (Caffeinated EMC stays open)", ex); SayCouldNotOpen("Conducted emissions", ex); }
        }
    }

    private static void SayCouldNotOpen(string which, Exception ex) =>
        Dialogs.Show(Home, $"The program could not open the {which} window:\n\n{ex.Message}\n\nCaffeinated EMC stays open.", $"Caffeinated EMC — {which}", MessageBoxButton.OK, MessageBoxImage.Warning);

    // ── the windows: the front door, and one of each tool window at a time ──

    /// <summary>The one model for the process (null only before startup got to that point).</summary>
    public static MainViewModel Vm { get; private set; } = null!;

    /// <summary>The front door.</summary>
    public static HomeWindow? Home { get; private set; }

    /// <summary>The radiated tool window while it is open.</summary>
    public static MainWindow? Radiated { get; private set; }

    private static HelpWindow? _guide;

    /// <summary>
    /// Puts the launcher back on screen (the ⌂ button in the station bar of a tool window). If the launcher was put away, the
    /// program shows it again. If the launcher is open, the program moves it to the front. The lab's list of 2026-10-23, item 12
    /// ("launcher should be able to be closed"): if the operator closes the launcher while a tool window is open, the program
    /// puts the launcher away and does not close Caffeinated EMC.
    /// </summary>
    public static void ShowHome()
    {
        if (Home is not { IsLoaded: true } home) return;
        home.Show();
        if (home.WindowState == WindowState.Minimized) home.WindowState = WindowState.Normal;
        home.Activate();
    }

    /// <summary>
    /// A tool window closed: the footer of the launcher follows. If the launcher is put away and no tool window remains, Caffeinated EMC
    /// closes (through the guards of the launcher itself).
    /// </summary>
    private static void ToolWindowClosed()
    {
        Home?.Refresh();
        if (Home is { IsLoaded: true, IsVisible: false } home && Radiated is null && Emissions is null && Conducted is null) home.Exit();
    }

    /// <summary>Opens the radiated window (or moves it to the front), on a tab if the caller names one by its header (" Review ").</summary>
    public static MainWindow OpenRadiated(string? tab = null)
    {
        if (Radiated is not { IsLoaded: true })
        {
            Radiated = new MainWindow(Vm, hub: true);
            Radiated.Closed += (_, _) => { Radiated = null; ToolWindowClosed(); };
            Radiated.Show();
        }
        else
        {
            if (Radiated.WindowState == WindowState.Minimized) Radiated.WindowState = WindowState.Normal;
            Radiated.Activate();
        }
        if (tab is not null) Radiated.ShowTab(tab);
        return Radiated;
    }

    /// <summary>The radiated-emissions window while it is open.</summary>
    public static EmissionsWindow? Emissions { get; private set; }

    /// <summary>Opens the radiated-emissions window, or moves it to the front (preliminary).</summary>
    public static EmissionsWindow OpenEmissions()
    {
        if (Emissions is { IsLoaded: true })
        {
            if (Emissions.WindowState == WindowState.Minimized) Emissions.WindowState = WindowState.Normal;
            Emissions.Activate();
            return Emissions;
        }
        Emissions = new EmissionsWindow(Vm);
        Emissions.Closed += (_, _) => { Emissions = null; ToolWindowClosed(); };
        Emissions.Show();
        return Emissions;
    }

    /// <summary>The conducted-emissions window while it is open.</summary>
    public static ConductedWindow? Conducted { get; private set; }

    /// <summary>Opens the conducted-emissions window, or moves it to the front (preliminary).</summary>
    public static ConductedWindow OpenConducted()
    {
        if (Conducted is { IsLoaded: true })
        {
            if (Conducted.WindowState == WindowState.Minimized) Conducted.WindowState = WindowState.Normal;
            Conducted.Activate();
            return Conducted;
        }
        Conducted = new ConductedWindow(Vm);
        Conducted.Closed += (_, _) => { Conducted = null; ToolWindowClosed(); };
        Conducted.Show();
        return Conducted;
    }

    /// <summary>
    /// The user guide, one window: that of the radiated window if that window is open (the guide follows its tabs). If that window is not
    /// open, one that belongs to the front door.
    /// </summary>
    public static void OpenGuide(string? topic)
    {
        if (Radiated is { IsLoaded: true } radiated) { radiated.OpenUserGuide(topic); return; }
        if (_guide is { IsVisible: true })
        {
            if (topic is not null) _guide.ShowTopic(topic);
            _guide.Activate();
            return;
        }
        // The launcher owns the guide only while the launcher is on screen: an owned window goes away together with a hidden owner.
        _guide = new HelpWindow(topic) { Owner = Home is { IsVisible: true } ? Home : null };
        _guide.Closed += (_, _) => _guide = null;
        _guide.Show();
    }

    /// <summary>Closes Caffeinated EMC the same as the close button of the front door does when no tool window is open: the guards of the front door make the decision.</summary>
    public static void ExitAll()
    {
        if (Home is { IsLoaded: true } home) home.Exit();
        else Current.Shutdown();
    }

    /// <summary>The hold of this process on the data folder. Caffeinated EMC releases the hold when it exits (and Windows releases the hold if the process stops suddenly).</summary>
    public static Caffeinated.Data.CaffeinatedDataLock? DataLock { get; private set; }

    /// <summary>The argument that the updater gives to the version that it starts: the id of the process that the new version replaces.</summary>
    public const string AfterPidArgument = "--after-pid";

    /// <summary>
    /// The updater started this process: the old window is not fully closed and holds the data folder.
    /// Wait for that process (30 s maximum), and do not tell the operator that Caffeinated EMC is already open.
    /// </summary>
    private static void WaitForPredecessor(string[] args)
    {
        var at = Array.FindIndex(args, a => a.Equals(AfterPidArgument, StringComparison.OrdinalIgnoreCase));
        if (at < 0 || at + 1 >= args.Length || !int.TryParse(args[at + 1], out var pid)) return;
        try
        {
            using var old = System.Diagnostics.Process.GetProcessById(pid);
            old.WaitForExit(30_000);
        }
        catch (ArgumentException) { /* already gone */ }
        catch (InvalidOperationException) { /* already gone */ }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // The last protection: on each path that comes here while a run is still live, RF does not stay on after the process stops.
        try { EmergencyRfOff?.Invoke(); } catch { /* the program can do nothing more from here */ }
        DataLock?.Dispose();
        base.OnExit(e);
    }

    /// <summary>
    /// A startup that cannot continue: the program logs the failure, shows it in a dialog, and the process stops. The process never
    /// continues to run without a window.
    /// </summary>
    private void FailStartup(string what, Exception ex)
    {
        var path = WriteCrash($"startup failed: {what}", ex);
        try
        {
            MessageBox.Show($"{what}\n\n{ex.GetBaseException().Message}\n\n" +
                            (path is not null ? $"Details: {path}" : "The program could not write the details to a file."),
                "Caffeinated EMC could not start", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch { /* there is no desktop on which to show it: there is only the crash log */ }
        Shutdown(1);
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Before the main window is open there is nothing to go back to: give the reason and exit.
        var starting = MainWindow is not { IsLoaded: true };
        try
        {
            var path = WriteCrash(starting ? "unhandled exception while starting" : "unhandled exception on the UI thread", e.Exception);
            MessageBox.Show($"An unexpected error occurred in Caffeinated EMC{(starting ? " during the start" : "")}:\n\n{e.Exception.Message}\n\n" +
                            (path is not null ? $"The program logged the error to {path}" : "The program could not log the error to a file.") +
                            (starting ? "\n\nCaffeinated EMC will close." : ""),
                "Caffeinated EMC error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch { /* last-resort: never throw from the handler */ }
        e.Handled = true;
        if (starting) Shutdown(1);
    }
}
