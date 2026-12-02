using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace Caffeinated.App;

public partial class MainWindow : Window
{
    /// <summary>A radiated window that is independent (the old single-window start: tests, a tool that embeds it).</summary>
    public MainWindow() : this(new MainViewModel(), hub: false) { }

    /// <param name="hub">The front door (<see cref="HomeWindow"/>) opened this window: the notices and the session-end hook belong to the front door, and a close of this window goes back to the front door.</param>
    public MainWindow(MainViewModel vm, bool hub)
    {
        InitializeComponent();
        _hub = hub;
        DataContext = vm;
        PlaceWindow();
        // Ctrl+S saves the editor that is on the screen (A-5)
        InputBindings.Add(new System.Windows.Input.KeyBinding(new RelayCommand(SaveCurrentEditor),
            System.Windows.Input.Key.S, System.Windows.Input.ModifierKeys.Control));
        // Ctrl+C stops a run, but not where it is the copy command (a text box, the event log)
        StopKey.Bind(this, () => Vm.Run.StopCommand);
        // the Guide card moves away from the Save buttons of the editors (A-5)
        MainTabs.SelectionChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.OriginalSource, MainTabs)) return;
            Vm.Guide.OnEditorTab = MainTabs.SelectedIndex is >= 4 and <= 6;
            // the first time the Rehearse tab opens, the code lists the cameras by name, not on the UI thread (A-6)
            if (MainTabs.SelectedIndex == 2 && !_camerasListed) { _camerasListed = true; _ = Vm.Rehearse.RefreshCamerasAsync(); }
            // the records written after the last read of the list (a run in a different window, a rehearsal) are there when Review opens
            if (MainTabs.SelectedIndex == 3) Vm.Review.Refresh();
        };
        // The operator comes back to this window while Review is open (and a record closed in a different window
        // during that time): read the list again. To select the tab that is already selected is not a tab change.
        // Thus the tab hook alone did not get it.
        Activated += (_, _) => { if (MainTabs.SelectedIndex == 3) Vm.Review.Refresh(); };
        Vm.Run.PropertyChanged += OnRunPropertyChanged;
        Vm.Guide.OnNavigate = GuideNavigate;
        Vm.GoTo = target =>
        {
            switch (target)
            {
                case ReadinessItem.GoEut: TestDetails_Click(this, new RoutedEventArgs()); break;
                case ReadinessItem.GoTemplates: MainTabs.SelectedIndex = 6; break;
                case ReadinessItem.GoSetups: MainTabs.SelectedIndex = 5; break;
                case ReadinessItem.GoDevices: MainTabs.SelectedIndex = 4; break;
            }
        };
        // when a run stops, before its record closes: the result of the EUT at each position (R-9)
        Vm.Run.AskEutResults = (session, scale, template) => EutResultWindow.Ask(this, session, scale, template);
        ApplyPaneVisibility();
        Vm.Rehearse.Rois.CollectionChanged += (_, _) => RedrawRois();
        Loaded += (_, _) => RedrawRois();
        if (!_hub)
        {
            Loaded += async (_, _) => await Vm.Updates.StartupCheckAsync(); // opt-in; no message when offline
            // the program could not write to the install folder: after the window shows, tell the operator where the data goes (A-2)
            Loaded += (_, _) => Dispatcher.BeginInvoke(Vm.ShowDataFallbackNotice, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
        Vm.Calibrate.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(CalibrateViewModel.IsRunning)) CloseIfStopped(); };
        // one handler, not more than one: every Closing handler runs, even after one handler cancels
        Closing += OnWindowClosing;
        // a number box with a red outline: Save asks before it writes (EditorTabViewModel.Commit)
        Vm.HasEntryErrors = tab => AnyEntryError(ScopeOf(this, tab) ?? this);
        // Windows stops the session during a run (App.EndSessionSafely): RF is already off; this stops the runs.
        // (If the front door opened this window, the front door sets the same hook for the full process.)
        if (!_hub)
            App.StopRunsForSessionEnd = () =>
            {
                // the reason for the stop goes into the record of the run itself, not only into the crash log
                if (Vm.Run.IsRunning) Vm.Run.NoteSessionEnding();
                if (Vm.Run.IsRunning) Vm.Run.StopCommand.Execute(null);
                if (Vm.Calibrate.IsRunning) Vm.Calibrate.StopCommand.Execute(null);
                if (App.Emissions is { IsRunning: true } emissions) emissions.StopRun();
                if (App.Conducted is { IsRunning: true } conducted) conducted.StopRun();
            };
    }

    private readonly bool _hub;
    private MainViewModel Vm => (MainViewModel)DataContext;

    /// <summary>Selects a main tab by its header (" Review "), for the tiles of the front door.</summary>
    public void ShowTab(string header)
    {
        foreach (var item in MainTabs.Items)
            if (item is System.Windows.Controls.TabItem { Header: string h } tab && h.Trim().Equals(header.Trim(), StringComparison.OrdinalIgnoreCase))
            { MainTabs.SelectedItem = tab; return; }
    }
    private bool _camerasListed;

    /// <summary>
    /// True if a text box below <paramref name="root"/> has a binding that refused the typed text. The code
    /// goes through the two trees. A row made from an item template (the Start / Stop / Step of a band) is a
    /// visual child of its list and a logical child of nothing. A tab that does not show keeps its logical
    /// children.
    /// </summary>
    public static bool AnyEntryError(DependencyObject root) => AnyEntryError(root, new HashSet<DependencyObject>());

    private static bool AnyEntryError(DependencyObject node, HashSet<DependencyObject> seen)
    {
        if (!seen.Add(node)) return false;
        if (node is System.Windows.Controls.TextBox box && System.Windows.Controls.Validation.GetHasError(box)) return true;
        foreach (var child in LogicalTreeHelper.GetChildren(node))
            if (child is DependencyObject element && AnyEntryError(element, seen)) return true;
        if (node is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D)
            for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(node); i++)
                if (AnyEntryError(System.Windows.Media.VisualTreeHelper.GetChild(node, i), seen)) return true;
        return false;
    }

    /// <summary>The part of the window that shows <paramref name="tab"/> (the element that has it as its DataContext): a red box on a different tab does not belong to this form.</summary>
    public static DependencyObject? ScopeOf(DependencyObject root, object tab)
    {
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            if (node is FrameworkElement element && ReferenceEquals(element.DataContext, tab)) return element;
            foreach (var child in LogicalTreeHelper.GetChildren(node))
                if (child is DependencyObject next) queue.Enqueue(next);
        }
        return null;
    }

    // ── Closing during a run: if the process stopped during a sweep, RF would stay keyed
    // at test level with nobody in control of it. Stop the run (its exit path sends RF OFF),
    // then close after the run is fully complete. ───────────────────────────────
    private bool _closeWhenStopped;

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (Vm.Run.IsRunning || Vm.Calibrate.IsRunning)
        {
            e.Cancel = true;
            if (_closeWhenStopped) return; // the stop is already in progress — the close follows
            if (Dialogs.Show(this,
                    "A run or calibration is in progress.\n\nStop it now (RF off) and close Caffeinated EMC?",
                    "Caffeinated EMC — Close during a run", MessageBoxButton.YesNo, MessageBoxImage.Warning)
                != MessageBoxResult.Yes) return;
            // It is possible that the run stopped while the question showed: then there is nothing to wait for.
            // When the flag stayed set, it cancelled the next close with no message. After the next run, it closed
            // Caffeinated EMC although the operator did not ask for that.
            if (!Vm.Run.IsRunning && !Vm.Calibrate.IsRunning)
            {
                _closeWhenStopped = false;
                Dispatcher.BeginInvoke(Close);
                return;
            }
            _closeWhenStopped = true;
            if (Vm.Run.IsRunning) Vm.Run.StopCommand.Execute(null);
            if (Vm.Calibrate.IsRunning) Vm.Calibrate.StopCommand.Execute(null);
            return;
        }

        // an edit in a form that the operator never saved: Save, Discard, or stay open (R-6)
        if (!Vm.ConfirmUnsavedEdits())
        {
            e.Cancel = true;
            _closeWhenStopped = false;
            return;
        }

        Vm.Rehearse.Stop(); // the capture thread must not continue after the window closes
        RememberPlacement();
        if (_hub) return;    // the front door stays: the trace and the other window belong to it
        Caffeinated.Drivers.TransportTrace.Current?.Dispose();
    }

    /// <summary>
    /// Ctrl+S: first, the code pushes the field that has the typed text to the form (most fields commit when
    /// they lose the focus). Then the Device List, Hardware Setups or Test Templates editor that is on the
    /// screen saves. On the other tabs, Ctrl+S does nothing.
    /// </summary>
    private void SaveCurrentEditor()
    {
        if (System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.TextBox box)
            box.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
        var save = MainTabs.SelectedIndex switch
        {
            4 => Vm.DevicesTab.SaveCommand,
            5 => Vm.SetupsTab.SaveCommand,
            6 => Vm.TemplatesTab.SaveCommand,
            _ => null
        };
        if (save?.CanExecute(null) == true) save.Execute(null);
    }

    // ── the position in which the window opens (A-5): its last position, if that position is on a screen now ──

    private void PlaceWindow()
    {
        var virtualScreen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        var place = WindowPlacement.Fit(Vm.Settings.Window, virtualScreen, SystemParameters.WorkArea,
            new Size(Width, Height), new Size(MinWidth > 0 ? MinWidth : 640, MinHeight > 0 ? MinHeight : 420));
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = place.Left; Top = place.Top; Width = place.Width; Height = place.Height;
        // maximised on the monitor that got the restored window, after Windows knows which monitor that is
        if (place.Maximized) SourceInitialized += (_, _) => WindowState = WindowState.Maximized;
    }

    private void RememberPlacement()
    {
        var restored = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        if (restored.IsEmpty || !(restored.Width > 0)) return;
        Vm.Settings.Window = new WindowPlacement(restored.Left, restored.Top, restored.Width, restored.Height,
            WindowState == WindowState.Maximized);
        Vm.Settings.TrySave(Vm.Data);   // a preference: it never makes the close fail
    }

    private void CloseIfStopped()
    {
        if (_closeWhenStopped && !Vm.Run.IsRunning && !Vm.Calibrate.IsRunning)
            Dispatcher.BeginInvoke(Close); // after the completion work of the run itself is done
    }

    // ── Pane show/hide (View menu). The sizes stay the same after a hide and a show.
    // This is in code-behind because GridSplitter drags write local values, and these
    // would break each Width/Height binding on the definitions. ───────────────
    private GridLength _savedExplorerW = new(235);
    private GridLength _savedPointsW = new(360);
    private GridLength _savedLogH = new(180);

    private void OnRunPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(RunViewModel.ShowExplorer)
            or nameof(RunViewModel.ShowPoints) or nameof(RunViewModel.ShowEventLog))
            ApplyPaneVisibility();
        else if (e.PropertyName == nameof(RunViewModel.IsRunning))
            CloseIfStopped();
    }

    private void ApplyPaneVisibility()
    {
        Toggle(Vm.Run.ShowExplorer, ExplorerCol, ExplorerSplitCol, ref _savedExplorerW,
               ExplorerPane, ExplorerSplitter, col => col.Width, (col, w) => col.Width = w);
        Toggle(Vm.Run.ShowPoints, PointsCol, PointsSplitCol, ref _savedPointsW,
               PointsPane, PointsSplitter, col => col.Width, (col, w) => col.Width = w);

        // event log (row-based)
        if (Vm.Run.ShowEventLog)
        {
            LogRow.Height = _savedLogH;
            LogSplitRow.Height = new GridLength(8);
        }
        else
        {
            if (LogRow.Height.Value > 0) _savedLogH = LogRow.Height;
            LogRow.Height = new GridLength(0);
            LogSplitRow.Height = new GridLength(0);
        }
        EventLogPane.Visibility = Vm.Run.ShowEventLog ? Visibility.Visible : Visibility.Collapsed;
        LogSplitter.Visibility = EventLogPane.Visibility;
    }

    private static void Toggle(bool show,
        System.Windows.Controls.ColumnDefinition col, System.Windows.Controls.ColumnDefinition splitCol,
        ref GridLength saved, UIElement pane, UIElement splitter,
        Func<System.Windows.Controls.ColumnDefinition, GridLength> get,
        Action<System.Windows.Controls.ColumnDefinition, GridLength> set)
    {
        if (show)
        {
            set(col, saved);
            splitCol.Width = new GridLength(8);
        }
        else
        {
            if (get(col).Value > 0) saved = get(col);
            set(col, new GridLength(0));
            splitCol.Width = new GridLength(0);
        }
        pane.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        splitter.Visibility = pane.Visibility;
    }

    // File → Exit closes Caffeinated EMC (the guards of the front door decide); an independent window only closes itself
    private void Exit_Click(object sender, RoutedEventArgs e) { if (_hub) App.ExitAll(); else Close(); }

    private void Settings_Click(object sender, RoutedEventArgs e) => HomeWindow.EditSettings(this, Vm);

    // ── records: verify against the manifest and the audit log; add a note and change nothing ──

    private void VerifyRecords_Click(object sender, RoutedEventArgs e)
    {
        // archived records are still records: the check verifies them with the others, and names them with their folder
        var archive = Caffeinated.Data.SessionArchive.ArchiveRoot(Vm.Data);
        // emissions records are one level down (Results\Emissions\<record>, Archive\Emissions\<record>): each one is a record, but the folder is not
        var dirs = new[] { Vm.Data.Results, archive }
            .SelectMany(root => Caffeinated.Data.SessionIntegrity.RecordFoldersIn(root)
                .Select(d => (Dir: d, Name: (root == archive ? "Archive\\" : "") + System.IO.Path.GetRelativePath(root, d))))
            .ToList();
        var results = dirs.Select(d => (d.Name, Result: Caffeinated.Data.SessionIntegrity.Verify(d.Dir, Vm.Audit, Vm.Records.AnchorFolder))).ToList();
        var notLogged = results.Count(r => r.Result.Ok && r.Result.NotInAuditLog);
        var verified = results.Count(r => r.Result.Ok) - notLogged;
        var noManifest = results.Count(r => r.Result.NoManifest);
        var failed = results.Where(r => !r.Result.Ok && !r.Result.NoManifest).ToList();
        var anchor = Vm.Records.AnchorFolder;
        var gone = !string.IsNullOrWhiteSpace(anchor) && Directory.Exists(anchor)
            ? Caffeinated.Data.SessionIntegrity.AnchoredButMissing(anchor, Vm.Data.Results, Caffeinated.Data.SessionArchive.ArchiveRoot(Vm.Data))
            : Array.Empty<string>();
        var text = $"{results.Count} record(s): {verified} verified, {noManifest} without a manifest (older records), {failed.Count} FAILED." +
                   (notLogged > 0 ? $"\n\n{notLogged} more agree with their own manifest, but the audit log does not confirm them from the time of their close. " +
                                    "The audit log has no entry for them, or its first entry for them is from a later time (a first note, an archive operation). " +
                                    "These are records from before the audit log, or records from a different PC." : "") +
                   (Vm.Records.LoadError is { } settingsError ? $"\n\nThe program could not read the records settings ({settingsError}). The anchor folder is not known, " +
                                    "thus the program compared NO record with its anchor. Set the anchor folder again in File → Settings." : "") +
                   (failed.Count > 0 ? "\n\n" + string.Join("\n", failed.Take(12).Select(f => $"{f.Name}: {f.Result.Describe()}")) : "") +
                   (gone.Count > 0 ? $"\n\n{gone.Count} anchored record(s) are in neither Results nor Archive: {string.Join(", ", gone.Take(12))}" +
                                     (gone.Count > 12 ? ", ..." : "") + ". If only this PC uses the anchor folder, they were deleted or moved." : "") +
                   "\n\ncaffeinated-selftest --verify does the same check from the command line.";
        var allGood = failed.Count == 0 && Vm.Records.LoadError is null;
        Dialogs.Show(text, allGood ? "Records verified" : "Records NOT verified", MessageBoxButton.OK,
            allGood ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private void VerifyRecord(TreeNode node)
    {
        var r = Caffeinated.Data.SessionIntegrity.Verify(SessionFolderOf(node.OpenPath!), Vm.Audit, Vm.Records.AnchorFolder);
        // a record that agrees with its own manifest is not "verified" if the audit log cannot confirm the record from its close
        Dialogs.Show($"{node.Name}\n\n{r.Describe()}",
            !r.Ok ? "Record NOT verified" : r.NotInAuditLog ? "Record agrees with its own manifest — the audit log does not confirm it" : "Record verified",
            MessageBoxButton.OK, r.Ok && !r.NotInAuditLog ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private void TestDetails_Click(object sender, RoutedEventArgs e)
    {
        if (TestDetailsWindow.Edit(this, Vm.Run.Details)) Vm.Run.DetailsChanged();
    }

    /// <summary>A person checked the record (17025 7.5.1): an amendment that gives the name of the reviewer (the Operator box) and the date.</summary>
    private void ReviewRecord(TreeNode node)
    {
        var folder = SessionFolderOf(node.OpenPath!);
        var reviewer = Vm.Run.OperatorName;
        var comment = PromptWindow.Ask(this, "Review the record",
            $"The program records the review by {reviewer} (the Operator box in the station bar), with the date of today. A comment is optional.",
            "", "The data recorded during the run does not change. The program adds the review as it adds a note, with a numbered report amendment and an audit line.");
        if (comment is null) return;
        try
        {
            Caffeinated.Data.SessionAmendments.AddReview(folder, reviewer, comment, Vm.Audit, Vm.Records.AnchorFolder);
            Vm.BuildTree();
        }
        catch (Exception ex)
        {
            Dialogs.Show($"The program could not record the review: {ex.Message}", "Review", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void AddNote(TreeNode node)
    {
        var folder = SessionFolderOf(node.OpenPath!);
        var text = PromptWindow.Ask(this, "Add a note to the record",
            "The program adds the note to notes.log with your name and the time. The record does not change, and the program adds a numbered amended report.");
        if (string.IsNullOrWhiteSpace(text)) return;
        try
        {
            Caffeinated.Data.SessionAmendments.AddNote(folder, Vm.Run.OperatorName, text, Vm.Audit, Vm.Records.AnchorFolder);
            Vm.BuildTree();
        }
        catch (Exception ex)
        {
            Dialogs.Show($"The program could not add the note: {ex.Message}", "Add note", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // Test Templates → Safety margins: one click sets the tight defaults again
    private void ResetMargins_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is TemplateEditViewModel edit) edit.ResetMargins();
    }

    // Test Templates → "＋ New from a standard ▾": the templates of the standards as a drop-down menu
    private void NewFromStandard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { ContextMenu: { } menu } button) return;
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.DataContext = button.DataContext;
        menu.IsOpen = true;
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e) =>
        Shell.Open("explorer.exe", "the data folder", arguments: $"\"{Vm.DataRoot}\"");

    private void OpenTrace_Click(object sender, RoutedEventArgs e)
    {
        // the program writes the trace live; open the file if there is one, or the folder if there is not
        var target = File.Exists(Vm.TracePath) ? Vm.TracePath : Vm.DiagnosticsFolder;
        if (File.Exists(target) || Directory.Exists(target))
            Shell.Open(target, "the diagnostic trace");
        else
            Dialogs.Show("There is no diagnostic trace at this time.", "Diagnostic trace",
                MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void ImportEmc32_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select an EMC32 data folder (or a backup/export) to import"
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var summary = Vm.ImportEmc32Folder(dialog.FolderName);
            Dialogs.Show(summary, "EMC32 import complete", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            Dialogs.Show($"Import failed:\n{ex.Message}", "EMC32 import",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ScanDevices_Click(object sender, RoutedEventArgs e) =>
        new ScanWindow(Vm) { Owner = this }.ShowDialog();

    private void EmissionsWindow_Click(object sender, RoutedEventArgs e)
    {
        // a failure of the emissions window must never cause the radiated window to fail also
        try { App.OpenEmissions(); }
        catch (Exception ex)
        {
            Dialogs.Show(this, $"The Emissions window could not open:\n\n{ex.Message}\n\nThis has no effect on the radiated window.",
                         "Caffeinated EMC — Emissions", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ConductedWindow_Click(object sender, RoutedEventArgs e)
    {
        // a failure of the conducted emissions window must never cause the radiated window to fail also
        try { App.OpenConducted(); }
        catch (Exception ex)
        {
            Dialogs.Show(this, $"The Conducted emissions window could not open:\n\n{ex.Message}\n\nThis has no effect on the radiated window.",
                         "Caffeinated EMC — Conducted emissions", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ── the signal-path picture is the editor: a click on a box or a switch opens its choices ──
    private void Diagram_PartClicked(object sender, SignalPathPartEventArgs e)
    {
        if (Vm.SetupsTab.Edit is not { } edit) return;
        var choices = Caffeinated.Engine.SignalPathEditor.ChoicesFor(edit.Model, Vm.Devices, e.Part);
        var menu = new System.Windows.Controls.ContextMenu
        {
            PlacementTarget = (UIElement)sender,
            Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint
        };
        foreach (var choice in choices)
        {
            if (choice.Kind == Caffeinated.Engine.PathChoiceKind.Separator) { menu.Items.Add(new System.Windows.Controls.Separator()); continue; }
            var item = new System.Windows.Controls.MenuItem
            {
                Header = choice.Label.Replace("_", "__"),   // "K1_NC" is a relay state, not an access key
                IsEnabled = choice.IsEnabled,
                IsChecked = choice.IsCurrent
            };
            var (part, pick) = (e.Part, choice);
            item.Click += (_, _) => ApplyPathChoice(edit, part, pick);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void ApplyPathChoice(SetupEditViewModel edit, Caffeinated.Engine.SignalPathPart part, Caffeinated.Engine.PathChoice choice)
    {
        switch (choice.Kind)
        {
            case Caffeinated.Engine.PathChoiceKind.Note:
                return;
            case Caffeinated.Engine.PathChoiceKind.NewDevice:
                // a new profile of the class, opened in Device List; the setup binds it from here after the operator fills it in
                Vm.DevicesTab.NewDevice(Enum.Parse<Caffeinated.Core.DeviceClass>(choice.Value));
                MainTabs.SelectedIndex = 4;
                return;
            case Caffeinated.Engine.PathChoiceKind.Rename:
                var name = PromptWindow.Ask(this, "Antenna", "The antenna or transducer at the end of this path:", choice.Value,
                    "This is a name for the report and the picture. Caffeinated EMC controls no equipment with it.");
                if (name is null) return;
                Caffeinated.Engine.SignalPathEditor.Apply(edit.Model, Vm.Devices, part, choice with { Value = name });
                break;
            case Caffeinated.Engine.PathChoiceKind.DefinePath:
                var unit = Vm.Devices.FirstOrDefault(d => d.Id == edit.Model.SwitchUnitProfileId);
                if (unit is null) return;
                var isLink = Caffeinated.Engine.SignalPathEditor.IsLink(part);
                var dialog = new SwitchPathWindow(Vm, unit, choice.Value.Length > 0 ? choice.Value : null, createNew: isLink && choice.Value.Length == 0) { Owner = this };
                if (dialog.ShowDialog() != true) return;
                // the dialog itself saved the paths of the unit: an open Device List form follows, and keeps its own edits
                Vm.DevicesTab.SavedElsewhere(unit, (live, copy) =>
                    copy.SwitchMap = live.SwitchMap is null ? null : Caffeinated.Data.ModelCopy.Clone(live.SwitchMap));
                if (isLink && dialog.ChosenPath is { Length: > 0 } chosen)
                    Caffeinated.Engine.SignalPathEditor.AssignPath(edit.Model, Vm.Devices, part, chosen);
                break;
            default:
                Caffeinated.Engine.SignalPathEditor.Apply(edit.Model, Vm.Devices, part, choice);
                break;
        }
        edit.RaiseAll();
    }

    // ── Caffeinated EMC Guide navigation (go to the tab / dialog for a checklist step) ──
    private void GuideNavigate(Caffeinated.Engine.GuideStepId id)
    {
        switch (id)
        {
            case Caffeinated.Engine.GuideStepId.AddDevices:
                new ScanWindow(Vm) { Owner = this }.ShowDialog();
                break;
            case Caffeinated.Engine.GuideStepId.BindSetup: MainTabs.SelectedIndex = 5; break;   // Hardware Setups
            case Caffeinated.Engine.GuideStepId.HaveCal: MainTabs.SelectedIndex = 1; break;      // Calibrate
            case Caffeinated.Engine.GuideStepId.RunnableTemplate: MainTabs.SelectedIndex = 6; break; // Test Templates
            case Caffeinated.Engine.GuideStepId.RunTest: MainTabs.SelectedIndex = 0; break;      // Test Run
        }
    }

    private void GettingStarted_Click(object sender, RoutedEventArgs e) => Vm.Guide.Show();

    private void LoadSimBench_Click(object sender, RoutedEventArgs e)
    {
        var again = SampleData.IsLoaded(Vm.Data);
        var answer = Dialogs.Show(
            (again ? "The simulated bench is already loaded. This operation writes its files again as the originals.\n\n" : "") +
            "Load the simulated bench into your data folder? The program does not connect to a real instrument." + Dialogs.More +
            "This operation adds these items to your data folder:\n" +
            "  • SIM-GEN-1, SIM-METER-1, SIM-AMP-500W, SIM-PROBE-1 (virtual devices)\n" +
            "  • SIM-80M-230M hardware setup, bound and ready\n" +
            "  • SIM-CAL-18Vm calibration table\n" +
            "  • a runnable 10 V/m 80–230 MHz template\n\n" +
            "You can delete the SIM-* objects at any time.",
            "Load the simulated bench", MessageBoxButton.OKCancel, MessageBoxImage.Information);
        if (answer != MessageBoxResult.OK) return;
        Vm.LoadSimulatedBench();
        MainTabs.SelectedIndex = 0;
    }

    private void UserGuide_Click(object sender, RoutedEventArgs e) => OpenUserGuide();

    // F1 (ApplicationCommands.Help): the guide at the topic for the tab that is on the screen (A-8)
    private void Help_Executed(object sender, System.Windows.Input.ExecutedRoutedEventArgs e) => OpenUserGuide(TopicForTab());

    /// <summary>The topic of the guide for each tab, in the sequence of the tabs: 0 Test Run · 1 Calibrate · 2 Rehearse · 3 Review · 4 Device List · 5 Setups · 6 Templates.</summary>
    public static readonly string[] TabTopics =
    {
        "Test Run", "Calibration", "Rehearse (video monitoring)", "Review (evidence clips)",
        "Device List", "Hardware Setups", "Test Templates"
    };

    private string? TopicForTab() => MainTabs.SelectedIndex is var i && i >= 0 && i < TabTopics.Length ? TabTopics[i] : null;

    private HelpWindow? _help;
    public void OpenUserGuide(string? topic = null)
    {
        // one guide window; if it is already open, bring it to the front at the requested topic
        if (_help is { IsVisible: true })
        {
            if (topic is not null) _help.ShowTopic(topic);
            _help.Activate();
            return;
        }
        _help = new HelpWindow(topic) { Owner = this };
        _help.Closed += (_, _) => _help = null;
        _help.Show();
    }

    private void ExplorerTree_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (((System.Windows.Controls.TreeView)sender).SelectedItem is not TreeNode node) return;
        if (node is { Kind: TreeNodeKind.EmissionsTemplate, Item: string emissionsFile }) App.OpenEmissions().SelectTemplate(emissionsFile);
        else if (node is { Kind: TreeNodeKind.ConductedTemplate, Item: string conductedFile }) App.OpenConducted().SelectTemplate(conductedFile);
        else if (node.OpenPath is not null) Shell.Open(node.OpenPath, node.Name);
        else if (Vm.ViewOf(node) is not null) ViewTable(node);
    }

    // ── tables (A-4): a read-only view, and a delete that keeps the file in Tables\Deleted ──

    private void ViewTable(TreeNode node)
    {
        if (Vm.ViewOf(node) is { } view) new TableViewWindow(view) { Owner = this }.Show();
    }

    private void DeleteTable(TreeNode node)
    {
        if (Vm.DeleteQuestion(node) is not { } question) return;
        if (Dialogs.Show(question, "Caffeinated EMC — Delete table", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
            != MessageBoxResult.Yes) return;
        try
        {
            Vm.Run.AddEvent("table.deleted", Vm.DeleteTable(node));
            Vm.Run.EvaluateReadiness();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Dialogs.Show($"The table was not deleted: {ex.Message}", "Caffeinated EMC — Delete table", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ── Explorer context menu ────────────────────────────────────────────────

    /// <summary>By default, the WPF TreeView does not select on a right-click. Correct that first.</summary>
    private void ExplorerTree_PreviewMouseRightButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        var d = e.OriginalSource as DependencyObject;
        while (d is not null and not System.Windows.Controls.TreeViewItem)
            d = System.Windows.Media.VisualTreeHelper.GetParent(d);
        if (d is System.Windows.Controls.TreeViewItem item) item.IsSelected = true;
    }

    private void ExplorerTree_ContextMenuOpening(object sender, System.Windows.Controls.ContextMenuEventArgs e)
    {
        var menu = ExplorerTree.ContextMenu!;
        menu.Items.Clear();

        if (ExplorerTree.SelectedItem is not TreeNode node) { e.Handled = true; return; }

        void Add(string header, Action action)
        {
            var mi = new System.Windows.Controls.MenuItem { Header = header };
            mi.Click += (_, _) => action();
            menu.Items.Add(mi);
        }

        switch (node)
        {
            // the sequence of the tabs: 0 Test Run · 1 Calibrate · 2 Rehearse · 3 Review · 4 Device List · 5 Setups · 6 Templates
            case { Kind: TreeNodeKind.Device, Item: Caffeinated.Core.DeviceProfile p }:
                Add("Edit in Device List", () => { MainTabs.SelectedIndex = 4; Vm.DevicesTab.Selected = p; });
                Add("Duplicate", () => { var c = Vm.DuplicateDevice(p); MainTabs.SelectedIndex = 4; Vm.DevicesTab.Selected = c; });
                break;

            case { Kind: TreeNodeKind.Setup, Item: Caffeinated.Core.HardwareSetup s }:
                Add("Edit in Hardware Setups", () => { MainTabs.SelectedIndex = 5; Vm.SetupsTab.Selected = s; });
                Add("Duplicate", () => { var c = Vm.DuplicateSetup(s); MainTabs.SelectedIndex = 5; Vm.SetupsTab.Selected = c; });
                Add("Calibrate this setup", () => { MainTabs.SelectedIndex = 1; Vm.Calibrate.SelectedSetup = s; });
                break;

            case { Kind: TreeNodeKind.Template, Item: Caffeinated.Core.TestTemplate t }:
                Add("Select for Test Run", () => { MainTabs.SelectedIndex = 0; Vm.Run.SelectedTemplate = t; });
                Add("Edit in Test Templates", () => { MainTabs.SelectedIndex = 6; Vm.TemplatesTab.Selected = t; });
                Add("Duplicate", () => { var c = Vm.DuplicateTemplate(t); MainTabs.SelectedIndex = 6; Vm.TemplatesTab.Selected = c; });
                break;

            case { Kind: TreeNodeKind.EmissionsTemplate, Item: string emissionsFile }:
                Add("Select in the Emissions window", () => App.OpenEmissions().SelectTemplate(emissionsFile));
                Add("Edit…", () => { var w = App.OpenEmissions(); w.SelectTemplate(emissionsFile); w.EditSelected(); });
                Add("Open templates folder", () => Open(Vm.Data.Templates));
                break;

            case { Kind: TreeNodeKind.ConductedTemplate, Item: string conductedFile }:
                Add("Select in the Conducted emissions window", () => App.OpenConducted().SelectTemplate(conductedFile));
                Add("Edit…", () => { var w = App.OpenConducted(); w.SelectTemplate(conductedFile); w.EditSelected(); });
                Add("Open templates folder", () => Open(Vm.Data.Templates));
                break;

            case { Kind: TreeNodeKind.Session, OpenPath: not null }:
                Add("Open report", () => Open(node.OpenPath));
                Add("Open session folder", () => Open(SessionFolderOf(node.OpenPath)));
                Add("Verify record", () => VerifyRecord(node));
                Add("Add note to record…", () => AddNote(node));
                Add("Review record…", () => ReviewRecord(node));
                Add("Archive session…", () => ArchiveSession(node));
                break;

            case { Kind: TreeNodeKind.CalTable or TreeNodeKind.CorrectionTable or TreeNodeKind.GainReference }:
                Add("View…", () => ViewTable(node));
                Add("Delete…", () => DeleteTable(node));
                Add("Open data folder", () => Open(Vm.DataRoot));
                break;

            case { Kind: TreeNodeKind.Folder }:
                Add("Open data folder", () => Open(Vm.DataRoot));
                break;
        }

        if (menu.Items.Count == 0) e.Handled = true;
    }

    private static void Open(string path) => Shell.Open(path, Path.GetFileName(path));

    // ── the record actions of the Review tab: those of the Explorer, on the record that is selected in the list ──
    private TreeNode? ReviewNode() => Vm.Review.SelectedRecord is { } r ? new TreeNode(r.Id) { Kind = TreeNodeKind.Session, OpenPath = r.ReportPath ?? r.Folder } : null;
    private void More_Click(object sender, RoutedEventArgs e) => MoreMenu.Open(sender);

    /// <summary>A right-click first selects the record below the pointer, so that the menu acts on the row that the operator sees.</summary>
    private void ReviewList_PreviewMouseRightButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        var d = e.OriginalSource as DependencyObject;
        while (d is not null and not System.Windows.Controls.ListBoxItem)
            d = System.Windows.Media.VisualTreeHelper.GetParent(d);
        if (d is System.Windows.Controls.ListBoxItem item) item.IsSelected = true;
    }

    private void ReviewOpenReport_Click(object sender, RoutedEventArgs e) { if (ReviewNode() is { OpenPath: { } p }) Open(p); }
    private void ReviewOpenFolder_Click(object sender, RoutedEventArgs e) { if (Vm.Review.SelectedRecord is { } r) Open(r.Folder); }
    private void ReviewReport_Click(object sender, RoutedEventArgs e)
    {
        if (Vm.Review.SelectedRecord is { } r)
            ReportGeneration.AskAndWrite(this, Vm.Data, Vm.Settings, r.Folder, m => Dialogs.Show(this, m, "Caffeinated EMC — Report", MessageBoxButton.OK, MessageBoxImage.Warning));
    }
    private void ReviewVerify_Click(object sender, RoutedEventArgs e) { if (ReviewNode() is { } n) VerifyRecord(n); }
    private void ReviewAddNote_Click(object sender, RoutedEventArgs e)
    {
        if (ReviewNode() is { } n) { AddNote(n); Vm.Review.Refresh(); }
    }

    private void ReviewArchive_Click(object sender, RoutedEventArgs e)
    {
        if (ReviewNode() is { } n) { ArchiveSession(n); Vm.Review.Refresh(); }
    }

    private static string SessionFolderOf(string openPath) =>
        File.Exists(openPath) ? System.IO.Path.GetDirectoryName(openPath)! : openPath;

    // Caffeinated EMC never deletes a record: the full record moves to CaffeinatedData\Archive, and the program logs the move
    private void ArchiveSession(TreeNode node)
    {
        var path = node.OpenPath!;
        var folder = path.EndsWith(".session.json", StringComparison.OrdinalIgnoreCase) ? path : SessionFolderOf(path);
        if (Dialogs.Show(
                $"Move session '{node.Name}' out of the Results list into CaffeinatedData\\Archive?" + Dialogs.More +
                "The program deletes nothing. The full folder moves, and the audit log records the move with the hash of the record. " +
                "To get the session back, move the folder back into Results.",
                "Archive session", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        try
        {
            var target = Caffeinated.Data.SessionArchive.Archive(Vm.Data, folder, Vm.Audit);
            Vm.Run.AddEvent("session.archived", target);
        }
        catch (Exception ex)
        {
            Dialogs.Show($"The program could not archive the session: {ex.Message}", "Archive session", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        Vm.BuildTree();
    }

    // ── Rehearse: ROI drawing on the 640×480 overlay canvas ─────────────────
    // The Viewbox has a uniform scale. Thus the canvas coordinates always map 1:1 to the frame,
    // independently of the resolution of the window or camera: normalized = pos / (640,480).

    private System.Windows.Point _roiDragStart;
    private System.Windows.Shapes.Rectangle? _rubberBand;

    private void RoiOverlay_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        _roiDragStart = e.GetPosition(RoiOverlay);
        _rubberBand = new System.Windows.Shapes.Rectangle
        {
            Stroke = (System.Windows.Media.Brush)FindResource("AccentBrush"),
            StrokeThickness = 2,
            StrokeDashArray = new System.Windows.Media.DoubleCollection { 4, 3 }
        };
        System.Windows.Controls.Canvas.SetLeft(_rubberBand, _roiDragStart.X);
        System.Windows.Controls.Canvas.SetTop(_rubberBand, _roiDragStart.Y);
        RoiOverlay.Children.Add(_rubberBand);
        RoiOverlay.CaptureMouse();
    }

    private void RoiOverlay_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_rubberBand is null) return;
        var p = e.GetPosition(RoiOverlay);
        System.Windows.Controls.Canvas.SetLeft(_rubberBand, Math.Min(p.X, _roiDragStart.X));
        System.Windows.Controls.Canvas.SetTop(_rubberBand, Math.Min(p.Y, _roiDragStart.Y));
        _rubberBand.Width = Math.Abs(p.X - _roiDragStart.X);
        _rubberBand.Height = Math.Abs(p.Y - _roiDragStart.Y);
    }

    private void RoiOverlay_MouseUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        RoiOverlay.ReleaseMouseCapture();
        if (_rubberBand is null) return;
        var w = _rubberBand.Width;
        var h = _rubberBand.Height;
        var x = System.Windows.Controls.Canvas.GetLeft(_rubberBand);
        var y = System.Windows.Controls.Canvas.GetTop(_rubberBand);
        RoiOverlay.Children.Remove(_rubberBand);
        _rubberBand = null;

        if (w >= 8 && h >= 8) // accidental clicks are not ROIs
            Vm.Rehearse.AddRoi(x / 640.0, y / 480.0, w / 640.0, h / 480.0);
        RedrawRois();
    }

    private void RedrawRois()
    {
        RoiOverlay.Children.Clear();
        foreach (var card in Vm.Rehearse.Rois)
        {
            var r = card.Config;
            var rect = new System.Windows.Shapes.Rectangle
            {
                Width = r.W * 640, Height = r.H * 480,
                Stroke = (System.Windows.Media.Brush)FindResource("AccentBrush"),
                StrokeThickness = 2
            };
            System.Windows.Controls.Canvas.SetLeft(rect, r.X * 640);
            System.Windows.Controls.Canvas.SetTop(rect, r.Y * 480);
            RoiOverlay.Children.Add(rect);

            var label = new System.Windows.Controls.TextBlock
            {
                Text = r.Name,
                Foreground = System.Windows.Media.Brushes.White,
                Background = (System.Windows.Media.Brush)FindResource("AccentBrush"),
                FontSize = 11,
                Padding = new Thickness(4, 1, 4, 1)
            };
            System.Windows.Controls.Canvas.SetLeft(label, r.X * 640);
            System.Windows.Controls.Canvas.SetTop(label, Math.Max(0, r.Y * 480 - 18));
            RoiOverlay.Children.Add(label);
        }
    }

    // ── Event log context menu ───────────────────────────────────────────────

    private void EventCopyDetail_Click(object sender, RoutedEventArgs e)
    {
        if (EventLogList.SelectedItem is EventRow row) Shell.Copy(row.Detail);
    }

    private void EventCopyRow_Click(object sender, RoutedEventArgs e)
    {
        if (EventLogList.SelectedItem is EventRow row)
            Shell.Copy($"{row.Time}\t{row.Type}\t{row.Detail}");
    }

    private void CheckUpdates_Click(object sender, RoutedEventArgs e) =>
        new UpdateWindow(Vm.Updates) { Owner = this }.ShowDialog();

    private void About_Click(object sender, RoutedEventArgs e) =>
        Dialogs.Show(
            $"Caffeinated EMC — EMS immunity test automation\nVersion {Vm.SoftwareVersion}\n\n" +
            $"Source and releases: github.com/{Caffeinated.Data.Updates.UpdateChecker.DefaultRepository}\n" +
            "Apache-2.0. This software is not validated. For accredited tests, EMC32 (or your accredited system) " +
            "has authority until Caffeinated EMC is validated for these tests.\n\n" +
            // the safety statement (roadmap O-3): the same words as in the README
            "SAFETY: Caffeinated EMC keys RF power amplifiers, and it is possible that a laser-powered field probe is connected. Its " +
            "limits, watchdog and RF KILL are software interlocks. They are not a substitute for the hardware interlocks " +
            "of the chamber (door switches, the interlock of the amplifier, an emergency stop that cuts RF). " +
            "Validate Caffeinated EMC on your own bench, at low level first, before you rely on it.",
            "About Caffeinated EMC", MessageBoxButton.OK, MessageBoxImage.Information);
}
