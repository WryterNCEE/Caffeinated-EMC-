using System.ComponentModel;
using System.Windows;

namespace Caffeinated.App;

/// <summary>The conducted-emissions window (preliminary), opened from the front door the same as the other tool windows.</summary>
public partial class ConductedWindow : Window
{
    private readonly ConductedViewModel _vm;
    private readonly MainViewModel _main;

    private string? _lastReportTemplate;
    private ReportChoice<Caffeinated.Core.ConductedReportOptions> Remember(ReportChoice<Caffeinated.Core.ConductedReportOptions> c) { _lastReportTemplate = c.Template.Name; return c; }

    public ConductedWindow(MainViewModel main)
    {
        InitializeComponent();
        _main = main;
        DataContext = _vm = new ConductedViewModel(main.Data, main.Settings, main.Audit, main)
        {
            Confirm = (text, title) => Dialogs.Show(this, text, title, MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes,
            Choose = (title, text, options) => Dialogs.Show(this, text, title, MessageBoxButton.YesNoCancel, MessageBoxImage.Question) switch
            {
                MessageBoxResult.Yes => options.Count > 0 ? options[0] : null,
                MessageBoxResult.No => options.Count > 1 ? options[1] : null,
                _ => null,
            },
            PickFolder = PickFolder,
            Tell = (text, title) => Dialogs.Show(this, text, title, MessageBoxButton.OK, MessageBoxImage.Information),
            AskTestDetails = () => TestDetails_Click(this, new RoutedEventArgs()),
            AskEditTemplate = editor => ConductedTemplateWindow.Edit(this, editor),
            AskNote = () => PromptWindow.Ask(this, "Add a note to the record",
                "The program adds the note to notes.log with the Operator's name and the time. The data recorded during the run does not change. The program keeps the report issued at close, adds a numbered amendment, and records the note in the audit log."),
        };
        StationBar.DataContext = main;
        PlaceWindow();
        ShowDetails();
        StopKey.Bind(this, () => _vm.StopCommand);
        _vm.LogLines.CollectionChanged += (_, e) =>
        {
            if (e.NewItems is { Count: > 0 } && LogList.Items.Count > 0) LogList.ScrollIntoView(LogList.Items[^1]);
        };
        LogListTools.Attach(LogList, () => _vm.LastRecord, "conducted-log");
        Activated += (_, _) => ShowDetails();
        Closing += OnClosing;
        Closed += (_, _) => RememberPlacement();
        _vm.AskReportOptions = (record, folder, settings, preview) => ReportWindow.Ask(this, record, folder, settings.Conducted, _lastReportTemplate, preview) is { } c ? Remember(c) : null;
        // When the operator answers a pause (Scan), the chart comes back, and the scan of the line then shows there.
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ConductedViewModel.IsPaused) && !_vm.IsPaused && _vm.IsRunning) Tabs.SelectedIndex = 0;
        };
    }

    private void New_Click(object sender, RoutedEventArgs e) => MoreMenu.Open(sender);

    private void RecordsList_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (RecordsList.SelectedItem is ConductedRecordRow row) _vm.OpenReportCommand.Execute(row);
    }

    private void More_Click(object sender, RoutedEventArgs e) => MoreMenu.Open(sender);

    private void RecordsList_PreviewMouseRightButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        var d = e.OriginalSource as DependencyObject;
        while (d is not null and not System.Windows.Controls.ListBoxItem)
            d = System.Windows.Media.VisualTreeHelper.GetParent(d);
        if (d is System.Windows.Controls.ListBoxItem item) item.IsSelected = true;
    }

    private ConductedRecordRow? RowOf(object sender) =>
        (sender as FrameworkElement)?.DataContext as ConductedRecordRow ?? RecordsList.SelectedItem as ConductedRecordRow;

    private void RecordReport_Click(object sender, RoutedEventArgs e) { if (RowOf(sender) is { } r) _vm.OpenReportCommand.Execute(r); }
    private void RecordReportWith_Click(object sender, RoutedEventArgs e) { if (RowOf(sender) is { } r) _vm.ReportRecordCommand.Execute(r); }
    private void RecordNote_Click(object sender, RoutedEventArgs e) { if (RowOf(sender) is { } r) _vm.AddNoteCommand.Execute(r); }
    private void RecordFolder_Click(object sender, RoutedEventArgs e) { if (RowOf(sender) is { } r) _vm.OpenFolderCommand.Execute(r); }

    /// <summary>A conducted run is in progress in this window.</summary>
    public bool IsRunning => _vm.IsRunning;

    /// <summary>Stops the run in this window (Windows stops the session): the method tells the receiver to stop and keeps the record.</summary>
    public void StopRun() { if (_vm.StopCommand.CanExecute(null)) _vm.StopCommand.Execute(null); }

    /// <summary>Settings were saved: the program reads the plan again — between runs, never during a run.</summary>
    public void SettingsChanged() { if (_vm.IsIdle) _vm.CheckPlan(); }

    /// <summary>Opens the selected template in the editor (the Edit… of the Explorer).</summary>
    public void EditSelected() => _vm.EditTemplate(blank: false);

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
            ? $"EUT: {d.Eut}{(d.JobReference.Length > 0 ? " · " + d.JobReference : "")} — a run copies it into its record"
            : "No EUT named (Test details…)";
    }

    private void TestDetails_Click(object sender, RoutedEventArgs e)
    {
        if (TestDetailsWindow.Edit(this, _main.Run.Details)) _main.Run.DetailsChanged();
        ShowDetails();
    }

    private bool _closeWhenStopped;

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_vm.IsRunning) return;
        e.Cancel = true;
        if (_closeWhenStopped) return;
        if (Dialogs.Show(this, "A conducted emissions run is in progress.\n\nStop it now and close this window?" + Dialogs.More + "The program aborts the receiver's scan. The program keeps the record of the run and marks it ABORTED.",
                "Caffeinated EMC — Close during a run", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        _closeWhenStopped = true;
        await _vm.StopAndWaitAsync();
        Close();
    }

    private void Help_Executed(object sender, System.Windows.Input.ExecutedRoutedEventArgs e) => App.OpenGuide("Conducted emissions window");

    private void Radiated_Click(object sender, RoutedEventArgs e) => App.OpenRadiated();
    private void Emissions_Click(object sender, RoutedEventArgs e) => App.OpenEmissions();

    /// <summary>Selects the template saved at this path; nothing occurs while a run is in progress.</summary>
    public void SelectTemplate(string path)
    {
        if (!_vm.IsIdle) return;
        _vm.Reload();
        if (_vm.Templates.FirstOrDefault(t => string.Equals(t.Path, path, StringComparison.OrdinalIgnoreCase)) is { } choice) _vm.SelectedTemplate = choice;
    }

    private void PlaceWindow()
    {
        var virtualScreen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        var place = WindowPlacement.Fit(_main.Settings.ConductedWindow, virtualScreen, SystemParameters.WorkArea,
            new Size(Width, Height), new Size(MinWidth, MinHeight));
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = place.Left; Top = place.Top; Width = place.Width; Height = place.Height;
        if (place.Maximized) SourceInitialized += (_, _) => WindowState = WindowState.Maximized;
    }

    private void RememberPlacement()
    {
        var restored = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        if (restored.IsEmpty || !(restored.Width > 0)) return;
        _main.Settings.ConductedWindow = new WindowPlacement(restored.Left, restored.Top, restored.Width, restored.Height, WindowState == WindowState.Maximized);
        _main.Settings.TrySave(_main.Data);
    }
}
