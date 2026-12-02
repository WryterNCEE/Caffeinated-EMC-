using System.Globalization;
using System.Windows;
using Caffeinated.Core;
using Caffeinated.Data;

namespace Caffeinated.App;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly RecordSettings _records;
    private readonly string _themeBefore;

    // the report templates of the lab, edited on copies until Save
    private readonly ReportTemplatesEditorViewModel<RadiatedReportOptions> _radiated;
    private readonly ReportTemplatesEditorViewModel<EmissionsReportOptions> _emissions;
    private readonly ReportTemplatesEditorViewModel<ConductedReportOptions> _conducted;

    private static readonly (GridNumbering Value, string Label)[] Numberings =
    {
        (GridNumbering.TopRight, "P01 top-right, then leftwards"),
        (GridNumbering.TopLeft, "P01 top-left, then rightwards"),
        (GridNumbering.BottomLeft, "P01 bottom-left, then rightwards"),
        (GridNumbering.BottomRight, "P01 bottom-right, then leftwards"),
    };

    /// <summary>The limit lines of the emissions chart: each line that CaffeinatedData has, and each line that Settings styles and that CaffeinatedData does not have now, each with its colour and label as typed.</summary>
    private readonly System.Collections.ObjectModel.ObservableCollection<EmiLimitStyleRow> _limitStyles = new();

    /// <summary>The colour names that the limit-line picker shows (the rows of the ItemsControl bind to it through the window).</summary>
    public IReadOnlyList<string> ColourNames => EmissionsLimitStyles.NamedColourNames;

    // the link module of the lab: the tab shows only if a module is adjacent to the program (loaded, or there and refused)
    private readonly ILabLink? _link;
    private bool _forgetSecret;
    private CancellationTokenSource? _linkTest;

    /// <param name="limitLines">The limit lines that CaffeinatedData has (name, source file), for the Emissions tab; null if the opener of Settings could not read them.</param>
    /// <param name="link">The link module of the lab, if one is loaded; <paramref name="linkNote"/> says why a module that is there did not load.</param>
    public SettingsWindow(AppSettings settings, RecordSettings records, IReadOnlyList<(string Name, string File)>? limitLines = null,
                          ILabLink? link = null, string linkNote = "")
    {
        InitializeComponent();
        DataContext = this;
        _settings = settings;
        _records = records;
        _link = link;
        if (link is not null || linkNote.Length > 0)
        {
            LabTab.Visibility = Visibility.Visible;
            LinkDescribeText.Text = link?.Describe() ?? "";
            LinkNoteText.Text = linkNote;
            LinkNoteText.Visibility = linkNote.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            LinkFields.Visibility = link is null ? Visibility.Collapsed : Visibility.Visible;
            if (link is not null)
            {
                ServiceUrlBox.Text = link.Settings.ServiceUrl;
                DatabaseUrlBox.Text = link.Settings.DatabaseUrl;
                ShowSecretState();
            }
        }
        foreach (var (name, file) in (limitLines ?? Array.Empty<(string, string)>()).OrderBy(l => l.Name, StringComparer.CurrentCulture))
        {
            var style = settings.LimitStyle(name);
            _limitStyles.Add(new EmiLimitStyleRow(name, file, style?.Colour ?? "", style?.Label ?? ""));
        }
        // a styled line that CaffeinatedData does not have now (renamed, not imported on this PC): shown, so that its style can be cleared or kept
        foreach (var s in settings.EmiLimitStyles.Where(s => !_limitStyles.Any(r => r.Name.Equals(s.Name, StringComparison.OrdinalIgnoreCase))))
            _limitStyles.Add(new EmiLimitStyleRow(s.Name, "", s.Colour, s.Label));
        LimitStylesList.ItemsSource = _limitStyles;
        NoLimitsText.Visibility = _limitStyles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        AnchorBox.Text = records.AnchorFolder;
        _themeBefore = settings.Theme;
        (settings.Theme == "light" ? LightRadio : DarkRadio).IsChecked = true;
        RowsBox.Text = settings.GridRows.ToString();
        ColumnsBox.Text = settings.GridColumns.ToString();
        SpacingBox.Text = settings.GridSpacingCm.ToString("0.##", CultureInfo.InvariantCulture);
        foreach (var n in Numberings) NumberingBox.Items.Add(new NumberingChoice(n.Value, n.Label));
        NumberingBox.SelectedIndex = Array.FindIndex(Numberings, n => n.Value == settings.GridNumbering);
        if (NumberingBox.SelectedIndex < 0) NumberingBox.SelectedIndex = 0;
        OperatorsBox.Text = string.Join(Environment.NewLine, settings.Operators);
        StationBox.Text = settings.StationId;
        EquipmentSourceBox.Text = records.EquipmentRegisterSource;

        var reports = settings.Reports;
        LabNameBox.Text = reports.Header.LabName;
        SubtitleBox.Text = reports.Header.Subtitle;
        FooterBox.Text = reports.Header.Footer;
        LogoBox.Text = reports.Header.LogoFile;
        ShowLogo(); // an empty path changes nothing, thus the state line is also set here
        RadiatedTab.Content = _radiated = new ReportTemplatesEditorViewModel<RadiatedReportOptions>(reports.Radiated) { EditLayout = EditLayoutNow };
        EmissionsTab.Content = _emissions = new ReportTemplatesEditorViewModel<EmissionsReportOptions>(reports.Emissions) { EditLayout = EditLayoutNow };
        ConductedTab.Content = _conducted = new ReportTemplatesEditorViewModel<ConductedReportOptions>(reports.Conducted) { EditLayout = EditLayoutNow };
    }

    /// <summary>A previewer for the layout editor that draws from the newest record of a kind (the opener of Settings sets it: the data folder is necessary for it); null = no preview.</summary>
    public Func<ReportKind, ReportPreviewer?>? MakePreviewer { get; set; }

    private List<ReportBlock>? EditLayoutNow(ReportKind kind, string name, List<ReportBlock> blocks)
    {
        using var previewer = MakePreviewer?.Invoke(kind);
        return ReportLayoutWindow.Ask(this, kind, name, blocks, previewer);
    }

    /// <summary>Opens on the Reports tab (Settings → Reports of the launcher, the Report… hint of a window).</summary>
    public void ShowReports() => Tabs.SelectedItem = ReportsTab;

    public bool Saved { get; private set; }

    /// <summary>Opens the shortcuts dialog (the opener of Settings sets it: the data and the audit log of the station are necessary for it).</summary>
    public Func<bool>? MakeShortcuts { get; set; }

    /// <summary>Imports the equipment register at a source into CaffeinatedData\Equipment (the opener of Settings sets it: the audit log is necessary for it); returns what it did.</summary>
    public Func<string, string>? ImportEquipment { get; set; }

    private void Shortcuts_Click(object sender, RoutedEventArgs e) => MakeShortcuts?.Invoke();

    // ── the lab's logo on the Reports tab: dropped, browsed or typed; previewed as the report will print it ──

    /// <summary>The file types that ReportWriter.CopyLogo copies adjacent to a report. All other types are refused here, where they can be corrected.</summary>
    private static readonly string[] LogoExtensions = { ".png", ".jpg", ".jpeg", ".gif", ".svg", ".webp" };

    private static bool IsLogoFile(string path) => LogoExtensions.Contains(System.IO.Path.GetExtension(path).ToLowerInvariant());

    private void Logo_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => ShowLogo();

    private void LogoClear_Click(object sender, RoutedEventArgs e) => LogoBox.Text = "";

    private void LogoBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "The logo of the lab — on every report that has a Lab logo block in its layout",
            Filter = "Images (*.png;*.jpg;*.jpeg;*.gif;*.webp;*.svg)|*.png;*.jpg;*.jpeg;*.gif;*.webp;*.svg|All files (*.*)|*.*",
        };
        var current = LogoBox.Text.Trim();
        if (current.Length > 0 && System.IO.Directory.Exists(System.IO.Path.GetDirectoryName(current) ?? ""))
            dialog.InitialDirectory = System.IO.Path.GetDirectoryName(current);
        if (dialog.ShowDialog(this) == true) LogoBox.Text = dialog.FileName;
    }

    private void Logo_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Logo_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files) return;
        var file = files[0];
        if (!IsLogoFile(file)) { LogoState.Text = $"'{System.IO.Path.GetFileName(file)}' is not an image type that the reports accept (PNG, JPEG, GIF, WebP or SVG)."; return; }
        LogoBox.Text = file;
    }

    /// <summary>The preview and the line below the path: the image as it will print, or why there is none.</summary>
    private void ShowLogo()
    {
        var path = LogoBox.Text.Trim();
        LogoPreview.Source = null;
        if (path.Length == 0) { LogoHint.Text = "Drop an image here"; LogoHint.Visibility = Visibility.Visible; LogoState.Text = "The reports have no logo."; return; }
        var name = System.IO.Path.GetFileName(path);
        if (!System.IO.File.Exists(path)) { LogoHint.Text = "Not found"; LogoHint.Visibility = Visibility.Visible; LogoState.Text = $"The program cannot find '{path}'. The reports will have no logo until the file is there."; return; }
        if (!IsLogoFile(path)) { LogoHint.Text = "Not an image"; LogoHint.Visibility = Visibility.Visible; LogoState.Text = $"'{name}' is not an image type that the reports accept (PNG, JPEG, GIF, WebP or SVG). The reports will not include it."; return; }
        var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".svg" or ".webp")
        {
            LogoHint.Text = ext == ".svg" ? "SVG — no preview here" : "WebP — no preview here";
            LogoHint.Visibility = Visibility.Visible;
            LogoState.Text = $"{name}: the program copies it into the folder of each report as logo{ext}. The browser preview shows it.";
            return;
        }
        try
        {
            // loaded fully and then released: the file is not held open, so that it can be replaced while Settings is open
            var image = new System.Windows.Media.Imaging.BitmapImage();
            image.BeginInit();
            image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            image.CreateOptions = System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreImageCache;
            image.UriSource = new Uri(path, UriKind.Absolute);
            image.EndInit();
            image.Freeze();
            LogoPreview.Source = image;
            LogoHint.Visibility = Visibility.Collapsed;
            LogoState.Text = $"{name}: {image.PixelWidth} × {image.PixelHeight} px. The program copies it into the folder of each report as logo{ext}.";
        }
        catch (Exception ex) when (ex is NotSupportedException or System.IO.IOException or UnauthorizedAccessException or UriFormatException or ArgumentException)
        {
            LogoHint.Text = "Cannot be read";
            LogoHint.Visibility = Visibility.Visible;
            LogoState.Text = $"The program cannot read '{name}' as an image: {ex.Message}";
        }
    }

    // ── the Lab tab ──

    /// <summary>The link settings as this window saved them, for the opener of the window to write (null = not changed, or no link).</summary>
    public LabLinkSettings? LinkSettings { get; private set; }

    /// <summary>A secret typed at Save, to store; null = none typed.</summary>
    public string? NewSecret { get; private set; }

    /// <summary>Forget was pressed and saved: the stored secret is removed.</summary>
    public bool ForgetSecret { get; private set; }

    private void ShowSecretState()
    {
        if (_link is null) return;
        var stored = _link.HasSecret && !_forgetSecret;
        SecretStateText.Text = stored ? "stored for this account" : "none stored";
        ForgetSecretButton.IsEnabled = stored;
    }

    private void ForgetSecret_Click(object sender, RoutedEventArgs e)
    {
        _forgetSecret = true;
        SecretBox.Clear();
        ShowSecretState();
    }

    private LabLinkSettings TypedLinkSettings()
    {
        var s = _link!.Settings.Clone();
        s.ServiceUrl = ServiceUrlBox.Text.Trim();
        s.DatabaseUrl = DatabaseUrlBox.Text.Trim();
        return s;
    }

    // the test runs off the UI thread (a platform that is away answers in seconds, never on the thread of the window), one
    // at a time; the test stops when the window closes
    private async void TestLink_Click(object sender, RoutedEventArgs e)
    {
        if (_link is null) return;
        var typed = TypedLinkSettings();
        if ((LabLinkSettings.Problem("Platform address", typed.ServiceUrl) ?? LabLinkSettings.Problem("Database address", typed.DatabaseUrl)) is { } problem)
        { LinkResultText.Text = problem; return; }
        _linkTest?.Cancel();
        var cts = _linkTest = new CancellationTokenSource();
        TestLinkButton.IsEnabled = false;
        LinkResultText.Text = "The test is in progress…";
        try
        {
            var link = _link;
            var result = await Task.Run(() => link.TestConnection(typed, cts.Token), cts.Token);
            if (!cts.IsCancellationRequested) LinkResultText.Text = result.Text;
        }
        catch (OperationCanceledException) { /* the window closed, or another test started */ }
        finally
        {
            if (ReferenceEquals(_linkTest, cts)) { _linkTest = null; TestLinkButton.IsEnabled = true; }
        }
    }

    private void ImportEquipment_Click(object sender, RoutedEventArgs e)
    {
        var source = EquipmentSourceBox.Text.Trim();
        if (source.Length == 0) { ErrorText.Text = "Type the path of the signal-paths.json file, or of the folder that contains it. Then click Import now."; return; }
        try { ErrorText.Text = ImportEquipment?.Invoke(source) ?? ""; }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException or System.Text.Json.JsonException)
        { ErrorText.Text = $"Not imported: {ex.Message}"; }
    }

    // the theme shows a live preview; Cancel sets the theme back
    private void Theme_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        ThemeManager.Apply(LightRadio.IsChecked == true ? "light" : "dark");
    }

    // shown as a window of its own, not a dialog (the lab's list of 2026-10-23, item 13: a modal Settings held all other
    // windows — nothing could be dragged, minimised or used while it was open). Save and Cancel close it, and the opener
    // of the window learns of the save from its Closed event through Saved
    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    // Cancel, Esc and the X of the window all come here: a previewed theme that was not saved is set back (A-5)
    protected override void OnClosed(EventArgs e)
    {
        _linkTest?.Cancel();
        if (!Saved && ThemeManager.Current != _themeBefore) ThemeManager.Apply(_themeBefore);
        base.OnClosed(e);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(RowsBox.Text, out var rows) || rows < 1 || rows > 12 ||
            !int.TryParse(ColumnsBox.Text, out var cols) || cols < 1 || cols > 12)
        { ErrorText.Text = "Rows and columns must be whole numbers from 1 to 12."; return; }
        if (!double.TryParse(SpacingBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var spacing) || spacing <= 0 || spacing > 500)
        { ErrorText.Text = "Spacing must be a number of centimetres greater than zero."; return; }
        foreach (var (kind, problem) in new[] { ("radiated immunity", _radiated.Problem()), ("radiated emissions", _emissions.Problem()), ("conducted emissions", _conducted.Problem()) })
            if (problem.Length > 0) { ErrorText.Text = $"Reports, {kind}: {problem}"; ShowReports(); return; }
        // a colour that names no colour draws nothing: refused here, where it can be corrected
        if (_limitStyles.FirstOrDefault(r => r.Colour.Trim().Length > 0 && EmissionsLimitStyles.TryParse(r.Colour) is null) is { } bad)
        {
            ErrorText.Text = $"Emissions, limit line '{bad.Name}': '{bad.Colour}' is not a colour. Use a name from the list (Red, Violet, Teal…), a WPF colour name, or #RRGGBB.";
            Tabs.SelectedItem = EmissionsSettingsTab;
            return;
        }
        if (_link is not null)
        {
            var typed = TypedLinkSettings();
            if ((LabLinkSettings.Problem("Platform address", typed.ServiceUrl) ?? LabLinkSettings.Problem("Database address", typed.DatabaseUrl)) is { } problem)
            { ErrorText.Text = $"Lab: {problem}"; Tabs.SelectedItem = LabTab; return; }
            LinkSettings = typed;
            NewSecret = SecretBox.Password.Length > 0 ? SecretBox.Password : null;
            ForgetSecret = _forgetSecret && NewSecret is null;
        }

        _settings.Theme = LightRadio.IsChecked == true ? "light" : "dark";
        _settings.EmiLimitStyles = _limitStyles.Where(r => r.IsSet).Select(r => r.ToSetting()).ToList();
        _settings.GridRows = rows;
        _settings.GridColumns = cols;
        _settings.GridSpacingCm = spacing;
        _settings.GridNumbering = Numberings[Math.Max(0, NumberingBox.SelectedIndex)].Value;
        _settings.Operators = OperatorsBox.Text.Split('\n').Select(o => o.Trim()).Where(o => o.Length > 0).Distinct().ToList();
        _settings.StationId = StationBox.Text.Trim();
        _settings.Reports = new ReportSettings
        {
            Header = new ReportHeader { LabName = LabNameBox.Text.Trim(), Subtitle = SubtitleBox.Text.Trim(), Footer = FooterBox.Text.Trim(), LogoFile = LogoBox.Text.Trim() },
            Radiated = _radiated.Result(), Emissions = _emissions.Result(), Conducted = _conducted.Result(),
        };
        _records.AnchorFolder = AnchorBox.Text.Trim();
        _records.EquipmentRegisterSource = EquipmentSourceBox.Text.Trim();
        Saved = true;
        Close();
    }
}
