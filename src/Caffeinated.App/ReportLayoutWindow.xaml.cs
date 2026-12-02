using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Caffeinated.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Caffeinated.App;

/// <summary>
/// The report layout editor (option C): the blocks of a report template in an outline. A block can be dragged, added
/// from a grouped palette, hidden or removed, and each block has its settings. Adjacent to the outline is a
/// read-only live preview: the page drawn from a real record in a WebView2 pane. The pane draws the page again when
/// the outline changes and outlines the selected block. A click on a section selects its block. Without the
/// WebView2 runtime, the pane says so and "Open in browser" gives the preview.
/// Opened from Settings → Reports (Edit layout…) and from Report… on a record (Change the layout…).
/// </summary>
public partial class ReportLayoutWindow : Window
{
    private readonly ReportLayoutViewModel _vm;
    private readonly ReportPreviewer? _preview;
    private readonly DispatcherTimer _redraw = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private WebView2? _web;
    private bool _webReady;
    private string? _pendingSelect;
    private double _scrollY;
    private List<ReportBlock>? _result;
    private Point _dragStart;
    private ReportBlockRow? _dragging;

    private ReportLayoutWindow(ReportKind kind, string name, IEnumerable<ReportBlock> blocks, ReportPreviewer? preview)
    {
        InitializeComponent();
        _vm = new ReportLayoutViewModel(kind, blocks);
        _preview = preview;
        DataContext = _vm;
        Title = $"Caffeinated EMC — Report layout · {name}";
        CaptionText.Text = $"{name} — {_vm.KindName}";
        PreviewFromText.Text = preview is { HasRecord: true } ? $"from {preview.RecordName}" : "no record of this kind yet";
        _vm.Changed += () => { _redraw.Stop(); _redraw.Start(); };
        _vm.PropertyChanged += OnSelectionChanged;
        _redraw.Tick += (_, _) => { _redraw.Stop(); Redraw(); };
        Loaded += async (_, _) => await StartPreviewAsync();
        Closed += (_, _) => { _redraw.Stop(); _web?.Dispose(); };
    }

    /// <summary>Opens the editor on a copy of <paramref name="blocks"/>. Returns the edited layout, or null if the editor was cancelled.</summary>
    /// <param name="preview">Draws layouts from a record for the pane and for "Open in browser"; null = the editor gives no preview.</param>
    public static List<ReportBlock>? Ask(Window? owner, ReportKind kind, string name, IEnumerable<ReportBlock> blocks, ReportPreviewer? preview = null)
    {
        var w = new ReportLayoutWindow(kind, name, blocks, preview) { Owner = owner };
        return w.ShowDialog() == true ? w._result : null;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        _result = _vm.Result();
        DialogResult = true;
    }

    // ── the preview pane ──

    /// <summary>The folder where WebView2 keeps its profile for Caffeinated EMC: never adjacent to caffeinated.exe (Program Files is read-only).</summary>
    private static string WebViewDataFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CaffeinatedEMC", "WebView2");

    private async Task StartPreviewAsync()
    {
        if (_preview is not { HasRecord: true })
        {
            PreviewFallback.Text = "There is no record of this kind. After you do a run, the preview draws the layout from its record. Until then, Save keeps the layout as you arranged it.";
            return;
        }
        string version;
        try { version = CoreWebView2Environment.GetAvailableBrowserVersionString(); }
        catch (WebView2RuntimeNotFoundException)
        {
            PreviewFallback.Text = "The live preview uses the WebView2 runtime of Microsoft. This runtime is not on this PC. Windows 11 has it. On Windows 10, install the Evergreen runtime one time. " +
                                   "Open in browser still shows the page as you arranged it.";
            StatusText.Text = "No WebView2 runtime: use Open in browser.";
            return;
        }
        try
        {
            _web = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.White };
            PreviewHost.Children.Add(_web);
            var env = await CoreWebView2Environment.CreateAsync(null, WebViewDataFolder);
            await _web.EnsureCoreWebView2Async(env);
            var s = _web.CoreWebView2.Settings;
            s.AreDefaultContextMenusEnabled = false;
            s.AreDevToolsEnabled = false;
            s.IsStatusBarEnabled = false;
            s.IsZoomControlEnabled = true;
            s.AreBrowserAcceleratorKeysEnabled = false;
            _web.CoreWebView2.NewWindowRequested += (_, e) => e.Handled = true; // a link does not open a window: the pane is the page
            _web.CoreWebView2.WebMessageReceived += OnWebMessage;
            _web.CoreWebView2.NavigationCompleted += OnNavigated;
            _webReady = true;
            PreviewFallback.Visibility = Visibility.Collapsed;
            StatusText.Text = $"Live preview (WebView2 {version}).";
            Redraw();
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or IOException or UnauthorizedAccessException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            _web?.Dispose();
            _web = null;
            PreviewFallback.Text = $"The live preview could not start: {ex.Message}\n\nOpen in browser still shows the page as you arranged it.";
            StatusText.Text = "No live preview: use Open in browser.";
        }
    }

    /// <summary>Draws the page again from the record with the layout as it is now, and keeps the pane at its position.</summary>
    private void Redraw()
    {
        if (!_webReady || _web is null || _preview is null) return;
        try
        {
            var page = _preview.Render(_vm.Result(), anchors: true);
            if (page is null) return;
            _pendingSelect = SelectedIndexScript(scroll: false);
            _web.CoreWebView2.Navigate(new Uri(page).AbsoluteUri);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            StatusText.Text = $"The program could not draw the preview: {ex.Message}";
        }
    }

    private async void OnNavigated(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (_web is null || !e.IsSuccess) return;
        try
        {
            if (_scrollY > 0) await _web.ExecuteScriptAsync($"window.scrollTo(0, {_scrollY.ToString(System.Globalization.CultureInfo.InvariantCulture)});");
            if (_pendingSelect is not null) await _web.ExecuteScriptAsync(_pendingSelect);
            _pendingSelect = null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { /* the pane closed during the call */ }
    }

    /// <summary>The script that outlines the selected block (and scrolls to it), or removes the outline if nothing is selected.</summary>
    private string SelectedIndexScript(bool scroll)
    {
        var i = _vm.Selected is null ? -1 : _vm.Blocks.IndexOf(_vm.Selected);
        return $"window.caffeinatedSelect && window.caffeinatedSelect({i}, {(scroll ? "true" : "false")});";
    }

    private async void OnSelectionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ReportLayoutViewModel.Selected) || !_webReady || _web is null) return;
        try
        {
            var y = await _web.ExecuteScriptAsync("window.scrollY");
            if (double.TryParse(y, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var sy)) _scrollY = sy;
            await _web.ExecuteScriptAsync(SelectedIndexScript(scroll: true));
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { /* the pane closed during the call */ }
    }

    /// <summary>A click on a section in the page: {"block": index} from the script of the page → the outline selects that block.</summary>
    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            if (!doc.RootElement.TryGetProperty("block", out var b) || !b.TryGetInt32(out var i)) return;
            if (i < 0 || i >= _vm.Blocks.Count) return;
            _vm.Selected = _vm.Blocks[i];
            Outline.ScrollIntoView(_vm.Selected);
        }
        catch (JsonException) { /* not a message of ours */ }
    }

    private void Preview_Click(object sender, RoutedEventArgs e)
    {
        if (_preview is not { HasRecord: true }) { StatusText.Text = "There is no record of this kind for the preview. Do a run first."; return; }
        try
        {
            // the page as arranged, without the outline and the click script of the pane
            var page = _preview.Render(_vm.Result(), anchors: false);
            if (page is not null) Shell.Open(page, "the preview");
            StatusText.Text = "The page is open in the browser.";
            if (_webReady) { _redraw.Stop(); _redraw.Start(); } // the pane gets its own copy again, with its anchors
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            StatusText.Text = $"The program could not draw the preview: {ex.Message}";
        }
    }

    private void Add_Click(object sender, RoutedEventArgs e) => AddPopup.IsOpen = !AddPopup.IsOpen;

    private void PaletteChip_Click(object sender, RoutedEventArgs e) => AddPopup.IsOpen = false;

    // ── drag to reorder: a press on a row, a move beyond the threshold, a drop between rows ──

    private void Outline_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(Outline);
        _dragging = RowAt(e.OriginalSource as DependencyObject);
        // a press on a tool button is a click, never a drag
        if (e.OriginalSource is DependencyObject d && FindAncestor<Button>(d) is not null) _dragging = null;
    }

    private void Outline_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragging is null || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(Outline);
        if (Math.Abs(p.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(p.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var row = _dragging;
        _dragging = null;
        _vm.Selected = row;
        DragDrop.DoDragDrop(Outline, new DataObject(typeof(ReportBlockRow), row), DragDropEffects.Move);
        _vm.ClearDropMarks();
    }

    private void Outline_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(typeof(ReportBlockRow))) { e.Effects = DragDropEffects.None; e.Handled = true; return; }
        e.Effects = DragDropEffects.Move;
        var at = DropIndex(e);
        _vm.ClearDropMarks();
        if (at < _vm.Blocks.Count) _vm.Blocks[at].DropBefore = true;
        e.Handled = true;
    }

    private void Outline_DragLeave(object sender, DragEventArgs e) => _vm.ClearDropMarks();

    private void Outline_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(ReportBlockRow)) is not ReportBlockRow row) return;
        var to = DropIndex(e);
        _vm.ClearDropMarks();
        _vm.MoveTo(_vm.Blocks.IndexOf(row), to);
        e.Handled = true;
    }

    /// <summary>The index that a drop at the pointer goes before: the row at the pointer (its upper half) or the next row (its lower half). Below the last row, the end.</summary>
    private int DropIndex(DragEventArgs e)
    {
        var hit = RowAt(Outline.InputHitTest(e.GetPosition(Outline)) as DependencyObject);
        if (hit is null) return _vm.Blocks.Count;
        var i = _vm.Blocks.IndexOf(hit);
        if (Outline.ItemContainerGenerator.ContainerFromItem(hit) is not FrameworkElement item) return i;
        var y = e.GetPosition(item).Y;
        return y < item.ActualHeight / 2 ? i : i + 1;
    }

    private ReportBlockRow? RowAt(DependencyObject? source) =>
        source is null ? null : FindAncestor<ListBoxItem>(source)?.DataContext as ReportBlockRow;

    private static T? FindAncestor<T>(DependencyObject d) where T : DependencyObject
    {
        while (d is not null)
        {
            if (d is T t) return t;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }
}
