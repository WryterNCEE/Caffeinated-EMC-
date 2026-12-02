using System.ComponentModel;
using System.Windows;

namespace Caffeinated.App;

/// <summary>The radiated-emissions window (preliminary). The front door opens it, together with the other tool windows.</summary>
public partial class EmissionsWindow : Window
{
    private readonly EmissionsViewModel _vm;
    private readonly MainViewModel _main;

    private string? _lastReportTemplate;
    private ReportChoice<Caffeinated.Core.EmissionsReportOptions> Remember(ReportChoice<Caffeinated.Core.EmissionsReportOptions> c) { _lastReportTemplate = c.Template.Name; return c; }

    public EmissionsWindow(MainViewModel main)
    {
        InitializeComponent();
        _main = main;
        DataContext = _vm = new EmissionsViewModel(main.Data, main.Settings, main.Audit, main)
        {
            Confirm = (text, title) => Dialogs.Show(this, text, title, MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes,
            // a question with two named answers (the alignment of the receiver): Yes is the first, No is the second, Cancel is none
            Choose = (title, text, options) => Dialogs.Show(this, text, title, MessageBoxButton.YesNoCancel, MessageBoxImage.Question) switch
            {
                MessageBoxResult.Yes => options.Count > 0 ? options[0] : null,
                MessageBoxResult.No => options.Count > 1 ? options[1] : null,
                _ => null,
            },
            // the pauses of the run (set the position, maximise) are the bar above the tabs, not a dialog: the operator can continue to use the jog
            PickFolder = PickFolder,
            Tell = (text, title) => Dialogs.Show(this, text, title, MessageBoxButton.OK, MessageBoxImage.Information),
            AskTestDetails = () => TestDetails_Click(this, new RoutedEventArgs()),
            AskEditTemplate = editor => EmissionsTemplateWindow.Edit(this, editor),
            AskFindInstruments = simulated => InstrumentFinderWindow.Ask(this, _vm!.PositionerTwin, simulated, _vm.ChannelSettings()),
            AskNote = () => PromptWindow.Ask(this, "Add a note to the record",
                "The program adds the note to notes.log with the name of the Operator and the time. The data that the run recorded does not change. The program keeps the report that it issued at close, adds a numbered amendment, and writes the change in the audit log."),
        };
        // the operator and the station belong to the station: one operator, one station, every window
        StationBar.DataContext = main;
        PlaceWindow();
        ShowDetails();
        // Ctrl+C stops a run, but not where it is the copy command (a text box, the log, the finals list)
        StopKey.Bind(this, () => _vm.StopCommand);
        _vm.GoTo = target => { if (target == EmissionsViewModel.GoPositioner) Tabs.SelectedIndex = 3; };
        // the live log follows the newest line
        _vm.LogLines.CollectionChanged += (_, e) =>
        {
            if (e.NewItems is { Count: > 0 } && LogList.Items.Count > 0) LogList.ScrollIntoView(LogList.Items[^1]);
        };
        LogListTools.Attach(LogList, () => _vm.LastRecord, "emissions-log");
        Activated += (_, _) => ShowDetails();
        Closing += OnClosing;
        Closed += (_, _) => RememberPlacement();
        // if the operator goes out of the window (Alt+Tab, a dialog) with a jog button held, that is a release of the button
        Deactivated += (_, _) => EndHold();
        // the report dialog. This window is its owner
        _vm.AskReportOptions = (record, folder, settings, preview) => ReportWindow.Ask(this, record, folder, settings.Emissions, _lastReportTemplate, preview) is { } c ? Remember(c) : null;
        // the cursor while the run waits for the final points: a click puts it in position, the keys move it in steps, Space marks (the marker of TDK, with keys)
        Chart.PointPicked += hz => _vm.PlaceCursor(hz);
        Chart.CursorMoveRequested += steps => _vm.MoveCursor(steps);
        Chart.CursorJumpRequested += direction => _vm.JumpCursor(direction);
        Chart.MarkRequested += () => _vm.MarkAtCursor();
        Chart.RemoveRequested += () => _vm.RemoveAtCursor();
        Chart.PolarizationToggleRequested += () => _vm.TogglePolarization();
        // the operator selects the final points on the Chart tab: it comes to the front, with the keyboard, when the run asks
        _vm.PropertyChanged += (_, e) =>
        {
            // an answer to a pause (Scan, Continue, Measure) shows the chart again. The scan or the final then shows there
            if (e.PropertyName == nameof(EmissionsViewModel.IsPaused) && !_vm.IsPaused && _vm.IsRunning) Tabs.SelectedIndex = 0;
            if (e.PropertyName != nameof(EmissionsViewModel.IsChoosingPeaks) || !_vm.IsChoosingPeaks) return;
            Tabs.SelectedIndex = 0;
            Dispatcher.BeginInvoke(new Action(() => Chart.Focus()), System.Windows.Threading.DispatcherPriority.Background);
        };
    }

    private void ShowPositioner_Click(object sender, RoutedEventArgs e) => Tabs.SelectedIndex = 3;

    /// <summary>A double-click on a record in the list opens its report (the newest amendment, or the report issued at close).</summary>
    private void RecordsList_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (RecordsList.SelectedItem is EmissionsRecordRow row) _vm.OpenReportCommand.Execute(row);
    }

    // ---- a row's actions: one ⋯ per row (its menu's DataContext is the row), and the list's right-click (the selected row) ----

    private void More_Click(object sender, RoutedEventArgs e) => MoreMenu.Open(sender);

    private void RecordsList_PreviewMouseRightButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        var d = e.OriginalSource as DependencyObject;
        while (d is not null and not System.Windows.Controls.ListBoxItem)
            d = System.Windows.Media.VisualTreeHelper.GetParent(d);
        if (d is System.Windows.Controls.ListBoxItem item) item.IsSelected = true;
    }

    private EmissionsRecordRow? RowOf(object sender) =>
        (sender as FrameworkElement)?.DataContext as EmissionsRecordRow ?? RecordsList.SelectedItem as EmissionsRecordRow;

    private void RecordReport_Click(object sender, RoutedEventArgs e) { if (RowOf(sender) is { } r) _vm.OpenReportCommand.Execute(r); }
    private void RecordReportWith_Click(object sender, RoutedEventArgs e) { if (RowOf(sender) is { } r) _vm.ReportRecordCommand.Execute(r); }
    private void RecordNote_Click(object sender, RoutedEventArgs e) { if (RowOf(sender) is { } r) _vm.AddNoteCommand.Execute(r); }
    private void RecordFolder_Click(object sender, RoutedEventArgs e) { if (RowOf(sender) is { } r) _vm.OpenFolderCommand.Execute(r); }

    /// <summary>A click on a candidate chip: the toggle marks or unmarks it. The cursor goes to it, and the keys work again.</summary>
    private void Candidate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Primitives.ToggleButton { DataContext: PeakChoiceRow row }) _vm.SelectedChoice = row;
        Chart.Focus();
    }

    /// <summary>The right-click menu of a chip: remove this candidate from the list (an unmarked candidate), or every unmarked candidate. The keys work again afterwards.</summary>
    private void RemoveCandidate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PeakChoiceRow row }) _vm.RemoveCandidate(row);
        Chart.Focus();
    }

    private void RemoveUnmarked_Click(object sender, RoutedEventArgs e) { _vm.RemoveUnmarked(); Chart.Focus(); }

    private void CursorLeft_Click(object sender, RoutedEventArgs e) { _vm.MoveCursor(-1); Chart.Focus(); }
    private void CursorRight_Click(object sender, RoutedEventArgs e) { _vm.MoveCursor(1); Chart.Focus(); }
    private void ZoomIn_Click(object sender, RoutedEventArgs e) => Chart.ZoomIn();
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => Chart.ZoomOut();
    private void ResetZoom_Click(object sender, RoutedEventArgs e) => Chart.ResetView();

    /// <summary>The chart as the window shows it, on paper (the lab's list of 2026-10-23, item 10): the standard print dialog, then the page.</summary>
    private void PrintChart_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Scans.Count == 0)
        {
            Dialogs.Show(this, "There is nothing to print: do a run, or open a record.", "Print chart", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var (title, subtitle) = _vm.ChartPrintTitle();
        try { EmissionsChartPrint.Print(title, subtitle, _vm.Scans, _vm.Finals, _vm.ChartLimits, _vm.Bands, _vm.SelectedBand, Chart.ShowMargin); }
        catch (Exception ex) { Dialogs.Show(this, $"The print failed: {ex.Message}", "Print chart", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    /// <summary>A double-click on a final in the list: the chart shows its band, with the zoom on the final.</summary>
    private void FinalsList_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (FinalsList.SelectedItem is not Caffeinated.Core.EmissionsFinalResult f) return;
        if (_vm.Bands.FirstOrDefault(b => b.Name == f.Band) is { } band) _vm.SelectedBand = band;
        Tabs.SelectedIndex = 0;
        Chart.ZoomTo(f.Hz);
    }

    /// <summary>An emissions run is in progress in this window.</summary>
    public bool IsRunning => _vm.IsRunning;

    /// <summary>Stops the run in this window (Windows closes the session): the program tells the receiver and the positioner to stop, and keeps the record.</summary>
    public void StopRun() { if (_vm.StopCommand.CanExecute(null)) _vm.StopCommand.Execute(null); }

    /// <summary>The settings were saved (these include the colours and labels of the limit lines). The program reads the plan and the lines of the chart again: between runs, never during a run.</summary>
    public void SettingsChanged() { if (_vm.IsIdle) _vm.CheckPlan(); }

    private string? PickFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "The TDK factors and limits folder (e.g. [share]\\TDK Factors and Limits)",
        };
        return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
    }

    private void ShowDetails()
    {
        var d = _main.Run.Details;
        DetailsText.Text = d.HasEut
            ? $"EUT: {d.Eut}{(d.JobReference.Length > 0 ? " · " + d.JobReference : "")} — the record will show it"
            : "No EUT named (Test details…)";
    }

    private void TestDetails_Click(object sender, RoutedEventArgs e)
    {
        if (TestDetailsWindow.Edit(this, _main.Run.Details)) _main.Run.DetailsChanged();
        ShowDetails();
    }

    // a close during a run: stop the receiver and the positioner, keep the record, then close
    private bool _closeWhenStopped;

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        // the program stops a manual move of a mast or turntable (ST, read back) before the window closes
        if (_vm.IsMoving)
        {
            e.Cancel = true;
            await _vm.StopMotionAsync();
            while (_vm.IsMoving) await Task.Delay(100);
            Close();
            return;
        }
        if (!_vm.IsRunning) return;
        e.Cancel = true;
        if (_closeWhenStopped) return;
        if (Dialogs.Show(this, "An emissions run is in progress.\n\nStop it now and close this window?" + Dialogs.More + "The program aborts the receiver's scan and stops a move. The program keeps the record of the run and marks it ABORTED.",
                "Caffeinated EMC — Close during a run", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        _closeWhenStopped = true;
        await _vm.StopAndWaitAsync();
        Close();
    }

    private void Help_Executed(object sender, System.Windows.Input.ExecutedRoutedEventArgs e) => App.OpenGuide("Emissions window");

    private void Radiated_Click(object sender, RoutedEventArgs e) => App.OpenRadiated();

    private void ConductedEmissions_Click(object sender, RoutedEventArgs e) => App.OpenConducted();

    // ── the Positioner tab's jog buttons: a click is one step; held for longer than a click, a move that lasts until
    //    the button is let go (the mouse up, the capture lost, the window left) ──

    private System.Windows.Threading.DispatcherTimer? _holdTimer;
    private bool _holding;

    private void Jog_PreviewDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { Tag: string dir } button || !_vm.CanJog) return; // idle, or a pause of a run: the hold also maximises there
        _holding = false;
        _holdTimer?.Stop();
        _holdTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _holdTimer.Tick += (_, _) =>
        {
            _holdTimer?.Stop();
            if (!button.IsPressed || !_vm.CanJog) return;
            _holding = true;
            _ = _vm.HoldAsync(dir);
        };
        _holdTimer.Start();
    }

    private void Jog_PreviewUp(object sender, System.Windows.Input.MouseButtonEventArgs e) => EndHold();

    private void Jog_LostCapture(object sender, System.Windows.Input.MouseEventArgs e) => EndHold();

    private void EndHold()
    {
        _holdTimer?.Stop();
        if (_holding) _vm.ReleaseHold(); // the code below ignores the Click that follows a hold
    }

    private void Jog_Click(object sender, RoutedEventArgs e)
    {
        if (_holding) { _holding = false; return; }
        if (sender is System.Windows.Controls.Button { Tag: string dir }) _ = _vm.NudgeAsync(dir);
    }

    /// <summary>Selects the template saved at this path (from the Explorer of the radiated window). Nothing occurs while a run is in progress.</summary>
    public void SelectTemplate(string path)
    {
        if (!_vm.IsIdle) return;
        _vm.Reload(); // the file can be newer than the list
        if (_vm.Templates.FirstOrDefault(t => string.Equals(t.Path, path, StringComparison.OrdinalIgnoreCase)) is { } choice) _vm.SelectedTemplate = choice;
    }

    /// <summary>Opens the template editor on the selected template.</summary>
    public void EditSelected() => _vm.EditTemplateCommand.Execute(null);

    // ── where the window opens: where it was, as long as that is on a screen now ──
    private void PlaceWindow()
    {
        var virtualScreen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        var place = WindowPlacement.Fit(_main.Settings.EmissionsWindow, virtualScreen, SystemParameters.WorkArea,
            new Size(Width, Height), new Size(MinWidth, MinHeight));
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = place.Left; Top = place.Top; Width = place.Width; Height = place.Height;
        if (place.Maximized) SourceInitialized += (_, _) => WindowState = WindowState.Maximized;
    }

    private void RememberPlacement()
    {
        var restored = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        if (restored.IsEmpty || !(restored.Width > 0)) return;
        _main.Settings.EmissionsWindow = new WindowPlacement(restored.Left, restored.Top, restored.Width, restored.Height, WindowState == WindowState.Maximized);
        _main.Settings.TrySave(_main.Data);
    }
}
