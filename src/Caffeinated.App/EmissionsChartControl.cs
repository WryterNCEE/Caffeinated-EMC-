using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Caffeinated.Core;

namespace Caffeinated.App;

/// <summary>
/// The emissions chart (made by hand, the same as <see cref="SweepChartControl"/>: no third-party chart library). Log
/// frequency is on the horizontal axis and corrected level on the vertical axis: one trace per polarisation, the scan
/// limit, the peaks that the prescan chose (rings) and the final measurements (▲ quasi-peak, ■ average or peak; green
/// if less than the limit, red if more than the limit).
/// If a trace has more points than the chart has pixel columns, the chart keeps the MAXIMUM of every pixel column: an
/// emissions plot that averaged or skipped points can hide the peak that it is there to show. When the pointer is on
/// the chart, the chart shows the levels at the pointer.
///
/// A closer view: the wheel zooms the frequency axis around the pointer (Ctrl+wheel zooms the level axis). A dragged
/// box zooms to that box. Shift+drag or the middle button pans. A right-click resets (or Home, or a double-click when
/// the operator does not choose points). +/− and the arrows operate from the keyboard. A click on a legend entry hides
/// that polarisation. While the run waits for the final
/// points, a click on the trace selects the nearest point (<see cref="PointPicked"/>), and the chart draws the candidates
/// as rings: filled if ticked. <see cref="ShowMargin"/> plots every level relative to the limit and not the level itself.
/// </summary>
public sealed class EmissionsChartControl : Control
{
    public static readonly DependencyProperty ScansProperty =
        DependencyProperty.Register(nameof(Scans), typeof(IEnumerable<EmissionsScanResult>), typeof(EmissionsChartControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnCollectionPropertyChanged));

    public static readonly DependencyProperty FinalsProperty =
        DependencyProperty.Register(nameof(Finals), typeof(IEnumerable<EmissionsFinalResult>), typeof(EmissionsChartControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnCollectionPropertyChanged));
    public static readonly DependencyProperty LimitsProperty =
        DependencyProperty.Register(nameof(Limits), typeof(IEnumerable<ChartLimit>), typeof(EmissionsChartControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnCollectionPropertyChanged));

    /// <summary>The candidates for final measurement while the operator chooses (the rings); null at other times.</summary>
    public static readonly DependencyProperty ChoicesProperty =
        DependencyProperty.Register(nameof(Choices), typeof(IEnumerable<PeakChoiceRow>), typeof(EmissionsChartControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnCollectionPropertyChanged));

    /// <summary>The candidate that the operator looks at: the chart draws it with a halo, and the chart shows it.</summary>
    public static readonly DependencyProperty SelectedChoiceProperty =
        DependencyProperty.Register(nameof(SelectedChoice), typeof(PeakChoiceRow), typeof(EmissionsChartControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnSelectedChoiceChanged));

    /// <summary>The band that the chart shows, or null for every band of the template on one axis. The range of a band sets the axis before data arrives.</summary>
    public static readonly DependencyProperty BandProperty =
        DependencyProperty.Register(nameof(Band), typeof(EmissionsBand), typeof(EmissionsChartControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The bands of the template: if no single band is chosen, the axis goes from the lowest start to the highest stop, and the chart draws every scan on it when the scan arrives.</summary>
    public static readonly DependencyProperty BandsProperty =
        DependencyProperty.Register(nameof(Bands), typeof(IEnumerable<EmissionsBand>), typeof(EmissionsChartControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnCollectionPropertyChanged));

    /// <summary>Plot each level relative to the limit (level − limit, the limit at 0) and not the level itself.</summary>
    public static readonly DependencyProperty ShowMarginProperty =
        DependencyProperty.Register(nameof(ShowMargin), typeof(bool), typeof(EmissionsChartControl),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The frequency of the cursor, Hz (0 = no cursor): a point of one trace. The operator moves it with the arrow keys while the operator chooses the final points.</summary>
    public static readonly DependencyProperty CursorHzProperty =
        DependencyProperty.Register(nameof(CursorHz), typeof(double), typeof(EmissionsChartControl),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender, OnCursorChanged));

    /// <summary>The trace that the cursor is on: "H" or "V" (Tab changes it to the other trace).</summary>
    public static readonly DependencyProperty CursorPolarizationProperty =
        DependencyProperty.Register(nameof(CursorPolarization), typeof(string), typeof(EmissionsChartControl),
            new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The loupe: a zoomed square that shows the trace around the cursor, while the chart itself does not move (on by default while the operator chooses).</summary>
    public static readonly DependencyProperty ShowLoupeProperty =
        DependencyProperty.Register(nameof(ShowLoupe), typeof(bool), typeof(EmissionsChartControl),
            new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>True while the view is zoomed or panned (a Reset button binds to it).</summary>
    public static readonly DependencyProperty IsZoomedProperty =
        DependencyProperty.Register(nameof(IsZoomed), typeof(bool), typeof(EmissionsChartControl), new PropertyMetadata(false));

    public IEnumerable<EmissionsScanResult>? Scans { get => (IEnumerable<EmissionsScanResult>?)GetValue(ScansProperty); set => SetValue(ScansProperty, value); }
    public IEnumerable<EmissionsFinalResult>? Finals { get => (IEnumerable<EmissionsFinalResult>?)GetValue(FinalsProperty); set => SetValue(FinalsProperty, value); }
    /// <summary>The limit lines of the template per band: the chart draws the limits of the finals dashed, together with the scan limit (which the trace carries).</summary>
    public IEnumerable<ChartLimit>? Limits { get => (IEnumerable<ChartLimit>?)GetValue(LimitsProperty); set => SetValue(LimitsProperty, value); }
    public IEnumerable<PeakChoiceRow>? Choices { get => (IEnumerable<PeakChoiceRow>?)GetValue(ChoicesProperty); set => SetValue(ChoicesProperty, value); }
    public PeakChoiceRow? SelectedChoice { get => (PeakChoiceRow?)GetValue(SelectedChoiceProperty); set => SetValue(SelectedChoiceProperty, value); }
    public EmissionsBand? Band { get => (EmissionsBand?)GetValue(BandProperty); set => SetValue(BandProperty, value); }
    public IEnumerable<EmissionsBand>? Bands { get => (IEnumerable<EmissionsBand>?)GetValue(BandsProperty); set => SetValue(BandsProperty, value); }
    public bool ShowMargin { get => (bool)GetValue(ShowMarginProperty); set => SetValue(ShowMarginProperty, value); }
    public bool IsZoomed { get => (bool)GetValue(IsZoomedProperty); private set => SetValue(IsZoomedProperty, value); }
    public double CursorHz { get => (double)GetValue(CursorHzProperty); set => SetValue(CursorHzProperty, value); }
    public bool ShowLoupe { get => (bool)GetValue(ShowLoupeProperty); set => SetValue(ShowLoupeProperty, value); }

    /// <summary>The number of trace points that the loupe shows on each side of the cursor; the wheel changes it when the pointer is on the loupe.</summary>
    public int LoupePoints { get; set; } = 60;

    // the loupe as the chart last drew it: its frame, its plot area and the frequencies at the edges of the plot (a click in it puts the cursor at a precise position)
    private Rect? _loupe;
    private Rect _loupeInner;
    private double _loupeLo, _loupeHi;
    public string CursorPolarization { get => (string)GetValue(CursorPolarizationProperty); set => SetValue(CursorPolarizationProperty, value); }

    /// <summary>A click on the plot (not a drag): the frequency at the click. While the operator chooses, the window puts the cursor there.</summary>
    public event Action<double>? PointPicked;

    /// <summary>Left / Right (Shift: ten at a time): move the cursor one trace point, while the operator chooses.</summary>
    public event Action<int>? CursorMoveRequested;
    /// <summary>Ctrl+Left / Ctrl+Right: move the cursor to the previous / next candidate.</summary>
    public event Action<int>? CursorJumpRequested;
    /// <summary>Space or Enter: mark (or unmark) the point at the cursor for a final.</summary>
    public event Action? MarkRequested;
    /// <summary>Delete (or Backspace) while the operator chooses: remove from the list the candidate that the operator looks at.</summary>
    public event Action? RemoveRequested;
    /// <summary>Tab, H or V: move the cursor to the trace of the other polarisation.</summary>
    public event Action? PolarizationToggleRequested;

    private static void OnCursorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // the cursor stays in view: if the operator moves it past a zoomed edge, the view follows it
        var chart = (EmissionsChartControl)d;
        if (e.NewValue is double hz && hz > 0 && chart.View.IsZoomed && (hz < chart.View.Lo || hz > chart.View.Hi))
        {
            chart.View.ZoomTo(hz, Math.Max(ChartViewport.MinSpanRatio, chart.View.Hi / chart.View.Lo));
            chart.Changed();
        }
    }

    /// <summary>The operator chooses the final points: the keys control the cursor, not the view.</summary>
    private bool Choosing => Choices is not null && Choices.Any();

    /// <summary>The zoom and pan state; public so that the buttons of the window and the tests can control it.</summary>
    public ChartViewport View { get; } = new();

    private static readonly Typeface Face = new("Segoe UI");
    private static readonly Typeface Mono = new("Consolas");
    private Point? _hover;
    private readonly HashSet<string> _hidden = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(Rect Box, string Pol)> _legend = new();

    // the frame of the plot and the axes as the chart last drew them: the mouse operates in relation to these
    private double _left = 62, _top = 30, _plotW, _plotH;
    private double _yLo, _yHi;

    // a drag in progress: where it started, if it is a pan (Shift / middle button) and if it moved
    private (Point Start, Point Now, bool Pan, bool Moved)? _drag;

    public EmissionsChartControl()
    {
        ClipToBounds = true;
        Focusable = true;
        FocusVisualStyle = null;
        Loaded += (_, _) => ThemeManager.Changed += InvalidateVisual;
        Unloaded += (_, _) => ThemeManager.Changed -= InvalidateVisual;
    }

    private static void OnCollectionPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var chart = (EmissionsChartControl)d;
        if (e.OldValue is INotifyCollectionChanged o) o.CollectionChanged -= chart.OnItemsChanged;
        if (e.NewValue is INotifyCollectionChanged n) n.CollectionChanged += chart.OnItemsChanged;
        chart.InvalidateVisual();
    }

    private static void OnSelectedChoiceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // the chart brings a row chosen in the list into view if the row is off the chart
        var chart = (EmissionsChartControl)d;
        if (e.NewValue is PeakChoiceRow row && (row.Hz < chart.View.Lo || row.Hz > chart.View.Hi))
        {
            chart.View.ZoomTo(row.Hz, Math.Max(ChartViewport.MinSpanRatio, chart.View.Hi / chart.View.Lo));
            chart.Changed();
        }
    }

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) => InvalidateVisual();

    private void Changed() { IsZoomed = View.IsZoomed; InvalidateVisual(); }

    /// <summary>Goes back to the full band, fitted to the data.</summary>
    public void ResetView() { View.Reset(); Changed(); }

    /// <summary>Shows the chart ±5 % around a frequency (a final double-clicked in the list).</summary>
    public void ZoomTo(double hz) { View.ZoomTo(hz, 1.1); Changed(); }

    public void ZoomIn() { View.ZoomAt(View.HzAt(0.5), 0.6); Changed(); }
    public void ZoomOut() { View.ZoomAt(View.HzAt(0.5), 1 / 0.6); Changed(); }

    // ---- the mouse and keyboard ----

    private bool InPlot(Point p) => p.X >= _left && p.X <= _left + _plotW && p.Y >= _top && p.Y <= _top + _plotH;
    private double HzOf(Point p) => View.HzAt((p.X - _left) / _plotW);
    private double DbOf(Point p) => _yHi - (p.Y - _top) / _plotH * (_yHi - _yLo);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        _hover = p;
        if (_drag is { } d)
        {
            var moved = d.Moved || (p - d.Start).Length > 4;
            if (d.Pan && moved)
            {
                // the trace follows the pointer: the frequency at the pointer stays at the pointer
                View.Pan(-(p.X - d.Now.X) / _plotW);
                if (View.YLo is not null || Math.Abs(p.Y - d.Now.Y) > 0) View.PanY((p.Y - d.Now.Y) / _plotH, _yLo, _yHi);
                IsZoomed = View.IsZoomed;
            }
            _drag = (d.Start, p, d.Pan, moved);
        }
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e) { _hover = null; InvalidateVisual(); }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        Focus();
        var p = e.GetPosition(this);
        // the right button resets. A double-click also resets, but not while the operator chooses: then a click selects a
        // point, and a double-click would first select and then reset (the chart ignores its second click)
        if (e.ChangedButton == MouseButton.Right) { ResetView(); e.Handled = true; return; }
        if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2)
        {
            if (Choices is null || !Choices.Any()) ResetView();
            e.Handled = true;
            return;
        }
        if (e.ChangedButton is not (MouseButton.Left or MouseButton.Middle)) return;
        if (!InPlot(p)) { if (e.ChangedButton == MouseButton.Left) ClickLegend(p); return; }
        _drag = (p, p, e.ChangedButton == MouseButton.Middle || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift), false);
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (_drag is not { } d) return;
        _drag = null;
        ReleaseMouseCapture();
        var p = e.GetPosition(this);
        if (!d.Moved)
        {
            if (e.ChangedButton == MouseButton.Left && _loupe is { } lp && lp.Contains(p))
                PointPicked?.Invoke(_loupeLo + Math.Clamp((p.X - _loupeInner.X) / _loupeInner.Width, 0, 1) * (_loupeHi - _loupeLo));
            else if (e.ChangedButton == MouseButton.Left && InPlot(p)) PointPicked?.Invoke(HzOf(p));
        }
        else if (!d.Pan)
        {
            // the box: frequencies always, levels only if the box has sufficient height to show that the operator wants them
            var tall = Math.Abs(p.Y - d.Start.Y) > 12;
            View.ZoomBox(HzOf(d.Start), HzOf(p), tall ? DbOf(d.Start) : null, tall ? DbOf(p) : null);
        }
        Changed();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        var p = e.GetPosition(this);
        if (!InPlot(p)) return;
        // when the pointer is on the loupe, the wheel makes the loupe narrower or wider, not the chart
        if (_loupe is { } lp && lp.Contains(p))
        {
            LoupePoints = Math.Clamp((int)Math.Round(LoupePoints * (e.Delta > 0 ? 1 / 1.5 : 1.5)), 10, 600);
            InvalidateVisual();
            e.Handled = true;
            return;
        }
        var factor = e.Delta > 0 ? 0.75 : 1 / 0.75;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) View.ZoomY(DbOf(p), factor, _yLo, _yHi);
        else View.ZoomAt(HzOf(p), factor);
        Changed();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Choosing)
        {
            var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
            var step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
            switch (e.Key)
            {
                case Key.Left: if (ctrl) CursorJumpRequested?.Invoke(-1); else CursorMoveRequested?.Invoke(-step); e.Handled = true; return;
                case Key.Right: if (ctrl) CursorJumpRequested?.Invoke(1); else CursorMoveRequested?.Invoke(step); e.Handled = true; return;
                case Key.Space: case Key.Enter: MarkRequested?.Invoke(); e.Handled = true; return;
                case Key.Delete: case Key.Back: RemoveRequested?.Invoke(); e.Handled = true; return;
                case Key.Tab: case Key.H: case Key.V: PolarizationToggleRequested?.Invoke(); e.Handled = true; return;
                case Key.Z: if (CursorHz > 0) ZoomTo(CursorHz); e.Handled = true; return;
            }
        }
        switch (e.Key)
        {
            case Key.Home: case Key.Escape: ResetView(); break;
            case Key.Add: case Key.OemPlus: ZoomIn(); break;
            case Key.Subtract: case Key.OemMinus: ZoomOut(); break;
            case Key.Left: View.Pan(-0.1); Changed(); break;
            case Key.Right: View.Pan(0.1); Changed(); break;
            case Key.Up: View.PanY(0.1, _yLo, _yHi); Changed(); break;
            case Key.Down: View.PanY(-0.1, _yLo, _yHi); Changed(); break;
            default: return;
        }
        e.Handled = true;
    }

    private void ClickLegend(Point p)
    {
        foreach (var (box, pol) in _legend)
            if (box.Contains(p))
            {
                if (!_hidden.Remove(pol)) _hidden.Add(pol);
                InvalidateVisual();
                return;
            }
    }

    // ---- drawing ----

    /// <summary>Draws for paper: the fallback (light) colours with all themes. This is for a PNG for a report.</summary>
    public bool ForPrint { get; set; }

    private Brush B(string key, Color fallback)
    {
        if (!ForPrint) return ThemeManager.BrushOf(key, fallback);
        var b = new SolidColorBrush(fallback); b.Freeze(); return b;
    }
    private static Pen P(Brush b, double w, DashStyle? dash = null) { var p = new Pen(b, w); if (dash is not null) p.DashStyle = dash; p.Freeze(); return p; }

    public Brush PolarizationBrush(string pol) => pol.Equals("V", StringComparison.OrdinalIgnoreCase)
        ? B("WarnBrush", Color.FromRgb(0xE0, 0xA0, 0x30))
        : B("ChartLineBrush", Color.FromRgb(0x5F, 0xA8, 0xF0));

    private readonly Dictionary<string, Brush> _limitBrushes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The own colour of a limit line (Settings → Emissions, or the palette that the window gave it); <paramref name="fallback"/> if it names none.</summary>
    private Brush LimitBrush(ChartLimit? limit, Brush fallback)
    {
        if (limit is null || limit.Colour.Length == 0) return fallback;
        if (_limitBrushes.TryGetValue(limit.Colour, out var known)) return known;
        if (EmissionsLimitStyles.TryParse(limit.Colour) is not { } c) return fallback;
        var brush = new SolidColorBrush(c);
        brush.Freeze();
        _limitBrushes[limit.Colour] = brush;
        return brush;
    }

    /// <summary>The text of a legend entry, kept short: a long file name is cut and gets an ellipsis.</summary>
    private static string Short(string label) => label.Length <= 28 ? label : label[..26].TrimEnd() + "…";

    private int _pushes;
    private void Push(DrawingContext dc, Geometry clip) { dc.PushClip(clip); _pushes++; }
    private void Pop(DrawingContext dc) { dc.Pop(); _pushes--; }

    private string _loggedFault = "";
    /// <summary>The cause that stopped the last drawing, "" if the chart was drawn: the chart shows a fault and records it, and the window continues.</summary>
    public string Fault { get; private set; } = "";

    /// <summary>
    /// Draws the chart, and survives a fault in the drawing: one fault crashed the window at the chamber (2026-10-22: a
    /// zoom onto one band left the limit of another band with no point in view, and an empty line threw on every render
    /// after that). The chart shows a fault and records it in caffeinated-crash.log one time; the window and the run
    /// continue.
    /// </summary>
    protected override void OnRender(DrawingContext dc)
    {
        _pushes = 0;
        // the area of the loupe is the loupe drawn this time, or none. An area that stayed from an earlier drawing (the
        // choice was complete, the cursor was gone) took clicks and the wheel there and sent them to frequencies that
        // the chart did not show at that time
        _loupe = null;
        try
        {
            Draw(dc);
            Fault = "";
        }
        catch (Exception ex)
        {
            while (_pushes > 0) Pop(dc);
            Fault = ex.Message;
            if (ex.Message != _loggedFault)
            {
                _loggedFault = ex.Message;
                App.LogFault("the emissions chart could not be drawn (said on the chart; the window and the run go on)", ex);
            }
            var text = new FormattedText($"The chart could not be drawn: {ex.Message} — recorded in caffeinated-crash.log; the run goes on.", CultureInfo.InvariantCulture,
                                         FlowDirection.LeftToRight, Face, 11, B("CritBrush", Color.FromRgb(0xC9, 0x3B, 0x36)), VisualTreeHelper.GetDpi(this).PixelsPerDip)
                       { MaxTextWidth = Math.Max(100, ActualWidth - 24) };
            dc.DrawText(text, new Point(12, 12));
        }
    }

    private void Draw(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        dc.DrawRectangle(B("ChartBackgroundBrush", Colors.White), null, new Rect(0, 0, w, h));
        if (w < 120 || h < 80) return;

        const double left = 62, right = 16, top = 30, bottom = 30;
        var plotW = w - left - right;
        var plotH = h - top - bottom;
        (_left, _top, _plotW, _plotH) = (left, top, plotW, plotH);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var axis = B("ChartAxisBrush", Color.FromRgb(0x8C, 0x97, 0xA6));
        FormattedText Text(string s, double size = 10.5, Brush? brush = null, Typeface? face = null) =>
            new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face ?? Face, size, brush ?? axis, dpi);

        var band = Band;
        var scans = (Scans ?? Enumerable.Empty<EmissionsScanResult>()).Where(s => band is null || s.Band == band.Name).ToList();
        var finals = (Finals ?? Enumerable.Empty<EmissionsFinalResult>()).Where(f => band is null || f.Band == band.Name).ToList();
        var margin = ShowMargin && scans.Any(s => s.Points.Any(p => p.LimitDb is < LimitLine.NoLimitDb));
        // in margin view a final where the line sets no limit has no margin to plot
        if (margin) finals = finals.Where(f => f.Limited).ToList();
        // the limit lines of the finals (peak, average…) for the bands with a scan: dashed, together with the scan limit, which the trace carries
        var allLimits = (Limits ?? Enumerable.Empty<ChartLimit>()).ToList();
        var extra = allLimits.Where(l => !l.IsScanLimit && (band is null || l.Band == band.Name) && scans.Any(s => s.Band == l.Band)).ToList();

        // the full axis: the range of the band; if there is no band, every band of the template end to end (1–3.6 and
        // 3.6–8 GHz are one 1–8 GHz chart that fills as the scans arrive); if there are no bands, the range of the
        // data. The view is the part of the axis that the zoom kept
        var all = scans.SelectMany(s => s.Points).ToList();
        var bands = (Bands ?? Enumerable.Empty<EmissionsBand>()).Where(b => b.StopHz > b.StartHz && b.StartHz > 0).ToList();
        double fMin = band?.StartHz ?? (bands.Count > 0 ? bands.Min(b => b.StartHz) : all.Count > 0 ? all.Min(p => p.Hz) : 30e6);
        double fMax = band?.StopHz ?? (bands.Count > 0 ? bands.Max(b => b.StopHz) : all.Count > 0 ? all.Max(p => p.Hz) : 1e9);
        if (!(fMax > fMin)) fMax = fMin * 10;
        View.SetFull(fMin, fMax);
        IsZoomed = View.IsZoomed;

        // the levels: the data in view, so that a zoom fits the data that it shows (a chosen level range has priority)
        double Level(EmissionsPoint p) => margin ? p.CorrectedDb - (p.LimitDb ?? p.CorrectedDb) : p.CorrectedDb;
        double FinalLevel(EmissionsFinalResult f) => margin ? f.CorrectedDb - f.LimitDb : f.CorrectedDb;
        var inView = all.Where(p => p.Hz >= View.Lo && p.Hz <= View.Hi).ToList();
        var levels = inView.Select(Level)
            .Concat(margin ? Array.Empty<double>() : inView.Where(p => p.LimitDb is < LimitLine.NoLimitDb).Select(p => p.LimitDb!.Value))
            .Concat(finals.Where(f => f.Hz >= View.Lo && f.Hz <= View.Hi).Select(FinalLevel))
            .Concat(margin ? new[] { 0.0 } : finals.Select(f => f.LimitDb).Where(LimitLine.Limits))
            .Concat(margin ? Array.Empty<double>() : extra.SelectMany(l => l.Points).Where(p => p.Hz >= View.Lo && p.Hz <= View.Hi && LimitLine.Limits(p.Db)).Select(p => p.Db)).ToList();
        var autoLo = levels.Count > 0 ? Math.Floor(levels.Min() / 10) * 10 - 10 : (margin ? -60 : 0);
        var autoHi = levels.Count > 0 ? Math.Ceiling(levels.Max() / 10) * 10 + 10 : (margin ? 20 : 80);
        if (View.YLo is { } ylo && View.YHi is { } yhi) (_yLo, _yHi) = (ylo, yhi); else (_yLo, _yHi) = (autoLo, autoHi);
        var (yMin, yMax) = (_yLo, _yHi);
        double X(double hz) => left + View.FractionOf(hz) * plotW;
        double Y(double db) => top + (yMax - Math.Clamp(db, yMin, yMax)) / (yMax - yMin) * plotH;

        // grid
        var grid = P(B("ChartGridBrush", Color.FromRgb(0xE4, 0xE9, 0xEF)), 1);
        var step = (yMax - yMin) > 120 ? 20 : (yMax - yMin) > 30 ? 10 : (yMax - yMin) > 8 ? 5 : 1;
        for (var y = Math.Ceiling(yMin / step) * step; y <= yMax + 1e-9; y += step)
        {
            dc.DrawLine(grid, new Point(left, Y(y)), new Point(left + plotW, Y(y)));
            var t = Text(y.ToString("F0", CultureInfo.InvariantCulture));
            dc.DrawText(t, new Point(left - t.Width - 6, Y(y) - t.Height / 2));
        }
        foreach (var hz in Ticks(View.Lo, View.Hi))
        {
            dc.DrawLine(grid, new Point(X(hz), top), new Point(X(hz), top + plotH));
            var t = Text(FreqLabel(hz, precise: View.Hi / View.Lo < 1.5));
            dc.DrawText(t, new Point(X(hz) - t.Width / 2, top + plotH + 6));
        }
        dc.DrawText(Text(margin ? "dB vs limit" : "dBµV/m"), new Point(6, top - 20));
        Push(dc, new RectangleGeometry(new Rect(left, top, plotW, plotH)));

        // the band edges, when several bands share the axis: a faint line where one band stops and the next band starts
        if (band is null && bands.Count > 1)
        {
            var edge = P(B("ChartAxisBrush", Color.FromRgb(0x8C, 0x97, 0xA6)), 1, DashStyles.Dash);
            foreach (var b in bands.OrderBy(b => b.StartHz))
            {
                foreach (var hz in new[] { b.StartHz, b.StopHz })
                    if (hz > fMin && hz < fMax && hz >= View.Lo && hz <= View.Hi) dc.DrawLine(edge, new Point(X(hz), top), new Point(X(hz), top + plotH));
                var t = Text(b.Name, 10, B("ChartAxisBrush", Color.FromRgb(0x8C, 0x97, 0xA6)));
                var x0 = Math.Max(X(b.StartHz), left) + 4;
                if (X(b.StopHz) - x0 > t.Width + 8) dc.DrawText(t, new Point(x0, top + 4));
            }
        }

        if (scans.Count == 0)
        {
            var hint = Text(band is null && bands.Count == 0 ? "Choose a template; a run draws its scans here as they finish." : "Nothing scanned yet: the scans appear here as they come in.", 12);
            dc.DrawText(hint, new Point(left + (plotW - hint.Width) / 2, top + plotH / 2 - hint.Height / 2));
            Pop(dc);
            return;
        }

        // the limit (every polarisation shares it, each band has its own): drawn in file order so that its steps stay vertical, in its
        // own colour, with its label above its right end in view; at 0 in the margin view
        var crit = B("CritBrush", Color.FromRgb(0xC9, 0x3B, 0x36));
        if (margin) dc.DrawLine(P(crit, 1.8), new Point(left, Y(0)), new Point(left + plotW, Y(0)));
        else
            foreach (var first in scans.GroupBy(s => s.Band).Select(g => g.First()))
            {
                var limitPts = first.Points.Where(p => p.LimitDb is < LimitLine.NoLimitDb).Select(p => (Hz: p.Hz, Db: p.LimitDb!.Value)).ToList();
                // a zoom onto the range of another band leaves no part of the limit of this band in view (every band on one axis): there is nothing to draw
                var lim = Thin(Clip(limitPts), X, takeMax: false);
                var scanLimit = allLimits.FirstOrDefault(l => l.IsScanLimit && l.Band == first.Band);
                var brush = LimitBrush(scanLimit, crit);
                if (lim.Count > 1) dc.DrawGeometry(null, P(brush, 1.8), Line(lim, X, Y));
                if (scanLimit is not null && limitPts.LastOrDefault(p => p.Hz >= View.Lo && p.Hz <= View.Hi) is { Hz: > 0 } end)
                {
                    var t = Text(scanLimit.Label, 9.5, brush);
                    dc.DrawText(t, new Point(Math.Min(X(end.Hz), left + plotW) - t.Width - 3, Y(end.Db) - t.Height - 1));
                }
            }
        if (!margin)
            foreach (var l in extra)
            {
                // drawn in runs between the points where the line is set to off (500 dB and more), with a label below its right end in view
                var brush = LimitBrush(l, crit);
                var runs = new List<List<(double Hz, double Db)>>();
                var cur = new List<(double Hz, double Db)>();
                foreach (var p in l.Points)
                {
                    if (LimitLine.Limits(p.Db)) cur.Add(p);
                    else if (cur.Count > 0) { runs.Add(cur); cur = new(); }
                }
                if (cur.Count > 0) runs.Add(cur);
                foreach (var run in runs)
                {
                    var pts = Thin(Clip(run), X, takeMax: false);
                    if (pts.Count > 1) dc.DrawGeometry(null, P(brush, 1.2, DashStyles.Dash), Line(pts, X, Y));
                }
                if (l.Points.LastOrDefault(p => LimitLine.Limits(p.Db) && p.Hz >= View.Lo && p.Hz <= View.Hi) is { Hz: > 0 } end)
                {
                    var t = Text(l.Label, 9.5, brush);
                    dc.DrawText(t, new Point(Math.Min(X(end.Hz), left + plotW) - t.Width - 3, Y(end.Db) + 2));
                }
            }

        // the traces
        foreach (var s in scans.Where(s => !_hidden.Contains(s.Polarization)))
        {
            var pts = Clip(s.Points.Select(p => (p.Hz, Level(p))).ToList());
            if (pts.Count > 1) dc.DrawGeometry(null, P(PolarizationBrush(s.Polarization), 1.1), Line(Thin(pts, X, takeMax: true), X, Y));
        }

        // the peaks that the prescan chose (the points of the finals after the measurement), or the candidates while the operator chooses
        var choices = Choices?.ToList();
        if (choices is { Count: > 0 })
        {
            var selected = SelectedChoice;
            var faint = B("ChartAxisBrush", Color.FromRgb(0x8C, 0x97, 0xA6));
            foreach (var c in choices)
            {
                var s = scans.FirstOrDefault(x => x.Points.Contains(c.Point)) ?? scans[^1];
                if (_hidden.Contains(s.Polarization)) continue;
                var centre = new Point(X(c.Hz), Y(Level(c.Point)));
                var brush = PolarizationBrush(s.Polarization);
                if (ReferenceEquals(c, selected)) dc.DrawEllipse(null, P(brush, 1, DashStyles.Dot), centre, 11, 11);
                if (c.Source == "measured") dc.DrawEllipse(faint, null, centre, 3.5, 3.5);
                else if (c.Ticked) dc.DrawEllipse(brush, P(brush, 1.4), centre, 5.5, 5.5);
                else dc.DrawEllipse(null, P(faint, 1.4, DashStyles.Dash), centre, 5.5, 5.5);
            }
        }
        else
            foreach (var s in scans.Where(s => !_hidden.Contains(s.Polarization)))
                foreach (var p in s.Peaks)
                    dc.DrawEllipse(null, P(PolarizationBrush(s.Polarization), 1.4), new Point(X(p.Hz), Y(Level(p))), 5, 5);

        // the finals
        var good = B("GoodBrush", Color.FromRgb(0x1E, 0x9E, 0x5A));
        foreach (var f in finals.Where(f => !_hidden.Contains(f.Polarization)))
        {
            var c = new Point(X(f.Hz), Y(FinalLevel(f)));
            var fill = f.Pass ? good : crit;
            if (f.Detector == EmissionsDetector.QuasiPeak)
            {
                var tri = new StreamGeometry();
                using (var g = tri.Open())
                {
                    g.BeginFigure(new Point(c.X, c.Y - 6), true, true);
                    g.LineTo(new Point(c.X + 5.5, c.Y + 4), true, false);
                    g.LineTo(new Point(c.X - 5.5, c.Y + 4), true, false);
                }
                tri.Freeze();
                dc.DrawGeometry(fill, null, tri);
            }
            else dc.DrawRectangle(fill, null, new Rect(c.X - 4, c.Y - 4, 8, 8));
        }

        // the cursor: a vertical line through the plot in the colour of its trace, a diamond on the point, the readout in the corner
        if (CursorHz > 0 && scans.FirstOrDefault(s => s.Polarization.Equals(CursorPolarization, StringComparison.OrdinalIgnoreCase)
                                                      && s.Points.Count > 0 && CursorHz >= s.Points[0].Hz - 1 && CursorHz <= s.Points[^1].Hz + 1) is { } cs
            && !_hidden.Contains(cs.Polarization) && EmissionsPeaks.Nearest(cs.Points, CursorHz) is { } cp && CursorHz >= View.Lo && CursorHz <= View.Hi)
        {
            var brush = PolarizationBrush(cs.Polarization);
            var cx = X(cp.Hz);
            var cy = Y(Level(cp));
            dc.DrawLine(P(brush, 1, DashStyles.Dash), new Point(cx, top), new Point(cx, top + plotH));
            var diamond = new StreamGeometry();
            using (var g = diamond.Open())
            {
                g.BeginFigure(new Point(cx, cy - 7), true, true);
                g.LineTo(new Point(cx + 7, cy), true, false);
                g.LineTo(new Point(cx, cy + 7), true, false);
                g.LineTo(new Point(cx - 7, cy), true, false);
            }
            diamond.Freeze();
            dc.DrawGeometry(B("ChartBackgroundBrush", Colors.White), P(brush, 2), diamond);
            var marked = choices is { Count: > 0 } && choices.Any(c => c.Ticked && c.Hz == cp.Hz && ReferenceEquals(c.Scan, cs));
            var readout = Text($"▸ {FreqLabel(cp.Hz, precise: true)}   {cs.Polarization}   {(margin ? $"{Level(cp):+0.0;-0.0} dB vs limit" : $"{cp.CorrectedDb:F1} dBµV/m")}" +
                               (cp.MarginDb is { } mg && !margin ? $"   margin {mg:F1} dB" : "") + (marked ? "   ● marked" : "   ○ not marked"), 11, B("TextBrush", Colors.Black), Mono);
            // bottom right, away from the zoom note (bottom left) and the hover readout (top left)
            var rbox = new Rect(left + plotW - readout.Width - 18, top + plotH - readout.Height - 12, readout.Width + 12, readout.Height + 6);
            dc.DrawRectangle(B("ContentBrush", Colors.White), P(brush, 1), rbox);
            dc.DrawText(readout, new Point(rbox.X + 6, rbox.Y + 3));

            // the loupe: the trace ±LoupePoints around the cursor in its own square, drawn on top of the side of the chart
            // where the cursor is not. Thus the full band stays in view below it and the point is never lost
            _loupe = null;
            if (ShowLoupe && choices is { Count: > 0 })
            {
                var ci = cs.Points.IndexOf(cp);
                var iLo = Math.Max(0, ci - LoupePoints);
                var iHi = Math.Min(cs.Points.Count - 1, ci + LoupePoints);
                var (fLo, fHi) = (cs.Points[iLo].Hz, cs.Points[iHi].Hz);
                var inWindow = scans.Where(s => !_hidden.Contains(s.Polarization))
                    .Select(s => (Scan: s, Pts: s.Points.Where(p => p.Hz >= fLo && p.Hz <= fHi).ToList())).Where(x => x.Pts.Count > 1).ToList();
                if (fHi > fLo && inWindow.Count > 0 && plotW > 300 && plotH > 120)
                {
                    var lw = Math.Min(400, plotW * 0.46);
                    var lh = Math.Min(220, plotH * 0.64);
                    var loupeX = cx > left + plotW * 0.55 ? left + 10 : left + plotW - lw - 10;
                    var ly = top + 8;
                    var inner = new Rect(loupeX + 8, ly + 18, lw - 16, lh - 34);
                    var loupeLevels = inWindow.SelectMany(x => x.Pts.Select(Level))
                        .Concat(margin ? new[] { 0.0 } : inWindow.SelectMany(x => x.Pts.Where(p => p.LimitDb is < LimitLine.NoLimitDb).Select(p => p.LimitDb!.Value))).ToList();
                    var lyLo = Math.Floor((loupeLevels.Min() - 3) / 5) * 5;
                    var lyHi = Math.Ceiling((loupeLevels.Max() + 3) / 5) * 5;
                    if (lyHi - lyLo < 10) lyHi = lyLo + 10;
                    double LX(double hz) => inner.X + (hz - fLo) / (fHi - fLo) * inner.Width;
                    double LY(double db) => inner.Y + (lyHi - Math.Clamp(db, lyLo, lyHi)) / (lyHi - lyLo) * inner.Height;
                    var paper = new SolidColorBrush(((SolidColorBrush)B("ContentBrush", Colors.White)).Color) { Opacity = 0.96 };
                    paper.Freeze();
                    dc.DrawRectangle(paper, P(brush, 1.5), new Rect(loupeX, ly, lw, lh));
                    var gstep = lyHi - lyLo > 40 ? 20 : 10;
                    for (var y = lyLo; y <= lyHi + 1e-9; y += gstep)
                    {
                        dc.DrawLine(grid, new Point(inner.X, LY(y)), new Point(inner.Right, LY(y)));
                        var t = Text(y.ToString("F0", CultureInfo.InvariantCulture), 9);
                        dc.DrawText(t, new Point(inner.X + 2, LY(y) - t.Height));
                    }
                    Push(dc, new RectangleGeometry(inner));
                    if (margin) dc.DrawLine(P(crit, 1.4), new Point(inner.X, LY(0)), new Point(inner.Right, LY(0)));
                    else
                        foreach (var first in inWindow.GroupBy(x => x.Scan.Band).Select(g => g.First()))
                        {
                            var lim = first.Pts.Where(p => p.LimitDb is < LimitLine.NoLimitDb).Select(p => (p.Hz, p.LimitDb!.Value)).ToList();
                            if (lim.Count > 1) dc.DrawGeometry(null, P(LimitBrush(allLimits.FirstOrDefault(l => l.IsScanLimit && l.Band == first.Scan.Band), crit), 1.4), Line(lim, LX, LY));
                        }
                    foreach (var x in inWindow)
                        dc.DrawGeometry(null, P(PolarizationBrush(x.Scan.Polarization), ReferenceEquals(x.Scan, cs) ? 1.6 : 1.0), Line(x.Pts.Select(p => (p.Hz, Level(p))).ToList(), LX, LY));
                    foreach (var c in choices.Where(c => c.Hz >= fLo && c.Hz <= fHi && c.Scan is { } sc && !_hidden.Contains(sc.Polarization)))
                    {
                        var cb = PolarizationBrush(c.Scan!.Polarization);
                        var centre = new Point(LX(c.Hz), LY(Level(c.Point)));
                        if (c.Ticked) dc.DrawEllipse(cb, P(cb, 1.4), centre, 5, 5);
                        else dc.DrawEllipse(null, P(cb, 1.4, c.Source == "measured" ? null : DashStyles.Dash), centre, 5, 5);
                    }
                    var lcx = LX(cp.Hz);
                    var lcy = LY(Level(cp));
                    dc.DrawLine(P(brush, 1, DashStyles.Dash), new Point(lcx, inner.Y), new Point(lcx, inner.Bottom));
                    var small = new StreamGeometry();
                    using (var g = small.Open())
                    {
                        g.BeginFigure(new Point(lcx, lcy - 6), true, true);
                        g.LineTo(new Point(lcx + 6, lcy), true, false);
                        g.LineTo(new Point(lcx, lcy + 6), true, false);
                        g.LineTo(new Point(lcx - 6, lcy), true, false);
                    }
                    small.Freeze();
                    dc.DrawGeometry(B("ChartBackgroundBrush", Colors.White), P(brush, 2), small);
                    Pop(dc);
                    var title = Text($"loupe · ±{LoupePoints} points · wheel widens, click places", 9.5);
                    dc.DrawText(title, new Point(loupeX + 8, ly + 3));
                    var tl = Text(FreqLabel(fLo, precise: true), 9.5);
                    var th = Text(FreqLabel(fHi, precise: true), 9.5);
                    dc.DrawText(tl, new Point(inner.X, inner.Bottom + 2));
                    dc.DrawText(th, new Point(inner.Right - th.Width, inner.Bottom + 2));
                    (_loupe, _loupeInner, _loupeLo, _loupeHi) = (new Rect(loupeX, ly, lw, lh), inner, fLo, fHi);
                    // the window that the loupe shows, marked on the band below it: a faint band and a bracket on the axis
                    var wx0 = Math.Max(X(fLo), left);
                    var wx1 = Math.Min(X(fHi), left + plotW);
                    if (wx1 > wx0)
                    {
                        var wash = new SolidColorBrush(((SolidColorBrush)brush).Color) { Opacity = 0.10 };
                        wash.Freeze();
                        dc.DrawRectangle(wash, null, new Rect(wx0, top, wx1 - wx0, plotH));
                        dc.DrawLine(P(brush, 2), new Point(wx0, top + plotH - 1), new Point(wx1, top + plotH - 1));
                    }
                }
            }
        }

        // the zoom box during the drag
        if (_drag is { Moved: true, Pan: false } d)
        {
            var box = new Rect(d.Start, d.Now);
            if (Math.Abs(d.Now.Y - d.Start.Y) <= 12) box = new Rect(Math.Min(d.Start.X, d.Now.X), top, Math.Abs(d.Now.X - d.Start.X), plotH);
            var fillBox = new SolidColorBrush(Color.FromArgb(0x30, 0x5F, 0xA8, 0xF0)); fillBox.Freeze();
            dc.DrawRectangle(fillBox, P(B("ChartLineBrush", Color.FromRgb(0x5F, 0xA8, 0xF0)), 1, DashStyles.Dash), box);
        }
        Pop(dc);

        // legend: the polarisations (a click on one hides or shows it), then each limit line in view by its label and colour
        // (the lines of the finals dashed), or one "limit" entry if the window gave the chart no lines of its own
        _legend.Clear();
        var lx = left + plotW;
        var entries = scans.Select(s => s.Polarization).Distinct().Select(p => (Label: $"{p} pol.", Brush: PolarizationBrush(p), Pol: p, Dashed: false)).ToList();
        var shownLimits = allLimits.Where(l => scans.Any(s => s.Band == l.Band) && (l.IsScanLimit ? band is null || l.Band == band.Name : extra.Contains(l))).ToList();
        if (shownLimits.Count == 0) entries.Add(("limit", crit, "", false));
        else
            foreach (var l in shownLimits.GroupBy(l => (l.Label, l.Colour, l.IsScanLimit)).Select(g => g.First()))
                entries.Add((Short(l.Label), LimitBrush(l, crit), "", !l.IsScanLimit));
        foreach (var (label, brush, pol, dashed) in Enumerable.Reverse(entries))
        {
            var hidden = pol.Length > 0 && _hidden.Contains(pol);
            var t = Text(label, 11, hidden ? axis : null);
            lx -= t.Width + 30;
            dc.DrawLine(P(hidden ? axis : brush, 2.4, hidden ? DashStyles.Dot : dashed ? DashStyles.Dash : null), new Point(lx, top - 13), new Point(lx + 18, top - 13));
            dc.DrawText(t, new Point(lx + 22, top - 13 - t.Height / 2));
            if (pol.Length > 0) _legend.Add((new Rect(lx - 4, top - 24, t.Width + 30, 22), pol));
        }
        if (IsZoomed)
        {
            var t = Text($"{FreqLabel(View.Lo, precise: true)} – {FreqLabel(View.Hi, precise: true)} · right-click or Home resets", 10.5);
            dc.DrawText(t, new Point(left + 6, top + plotH - t.Height - 4));
        }

        // the hover readout
        if (_hover is { } m && InPlot(m) && _drag is null or { Moved: false } && !(_loupe is { } lr && lr.Contains(m)))
        {
            var hz = HzOf(m);
            dc.DrawLine(P(axis, 1, DashStyles.Dot), new Point(m.X, top), new Point(m.X, top + plotH));
            var parts = new List<string> { FreqLabel(hz, precise: true) };
            // the scans of the band that contains this frequency (every band on one axis: only the band at the pointer answers)
            var here = scans.Where(s => s.Points.Count > 0 && hz >= s.Points[0].Hz - 1 && hz <= s.Points[^1].Hz + 1).ToList();
            if (here.Count == 0) here = scans;
            foreach (var s in here.Where(s => !_hidden.Contains(s.Polarization)))
                if (EmissionsPeaks.Nearest(s.Points, hz) is { } p)
                    parts.Add(margin ? $"{s.Polarization} {Level(p):+0.0;-0.0} dB" : $"{s.Polarization} {p.CorrectedDb:F1}");
            if (!margin && EmissionsPeaks.Nearest(here[0].Points, hz)?.LimitDb is { } lim and < LimitLine.NoLimitDb) parts.Add($"limit {lim:F1}");
            if (choices is { Count: > 0 } && choices.MinBy(c => Math.Abs(X(c.Hz) - m.X)) is { } near && Math.Abs(X(near.Hz) - m.X) <= 8)
                parts.Add(near.Source == "measured" ? "measured" : near.Ticked ? "click: drop" : "click: measure");
            else if (choices is { Count: > 0 }) parts.Add("click: add");
            var t = Text(string.Join("   ", parts), 11, B("TextBrush", Colors.Black), Mono);
            var bx = Math.Min(m.X + 10, left + plotW - t.Width - 10);
            var box = new Rect(bx - 6, top + 6, t.Width + 12, t.Height + 6);
            dc.DrawRectangle(B("ContentBrush", Colors.White), P(B("LineBrush", Colors.Gray), 1), box);
            dc.DrawText(t, new Point(bx, top + 9));
        }
    }

    /// <summary>The points in view, with one point past each edge so that the trace goes off the chart and does not stop before the edge.</summary>
    private List<(double Hz, double Db)> Clip(List<(double Hz, double Db)> pts)
    {
        if (!View.IsZoomed) return pts;
        var first = pts.FindIndex(p => p.Hz >= View.Lo);
        var last = pts.FindLastIndex(p => p.Hz <= View.Hi);
        if (first < 0 || last < 0) return new();
        first = Math.Max(0, first - 1);
        last = Math.Min(pts.Count - 1, last + 1);
        return pts.GetRange(first, last - first + 1);
    }

    /// <summary>One point per pixel column: the maximum for a trace (no peak is lost), and file order for a limit (the steps stay).</summary>
    private static List<(double Hz, double Db)> Thin(List<(double Hz, double Db)> pts, Func<double, double> x, bool takeMax)
    {
        if (pts.Count <= 3000) return pts;
        if (!takeMax)
        {
            // a limit: keep every point where the level changes, and the ends
            var kept = new List<(double, double)> { pts[0] };
            for (var i = 1; i < pts.Count - 1; i++)
                if (pts[i].Db != pts[i - 1].Db || pts[i].Db != pts[i + 1].Db) kept.Add(pts[i]);
            kept.Add(pts[^1]);
            return kept;
        }
        return pts.GroupBy(p => (int)Math.Round(x(p.Hz))).Select(g => g.MaxBy(p => p.Db)).ToList();
    }

    private static StreamGeometry Line(List<(double Hz, double Db)> pts, Func<double, double> x, Func<double, double> y)
    {
        var geo = new StreamGeometry();
        if (pts.Count > 0) // an empty line is an empty geometry, never an exception (one exception crashed the window at the chamber, 2026-10-22)
            using (var g = geo.Open())
            {
                g.BeginFigure(new Point(x(pts[0].Hz), y(pts[0].Db)), false, false);
                for (var i = 1; i < pts.Count; i++) g.LineTo(new Point(x(pts[i].Hz), y(pts[i].Db)), true, false);
            }
        geo.Freeze();
        return geo;
    }

    /// <summary>1-2-5 ticks for a wide range; finer ticks (1-2-5 of a smaller decade, then every division) as the view becomes narrower.</summary>
    private static IEnumerable<double> Ticks(double fMin, double fMax)
    {
        var ratio = fMax / fMin;
        if (ratio >= 3)
        {
            for (var d = Math.Pow(10, Math.Floor(Math.Log10(fMin))); d <= fMax * 1.0000001; d *= 10)
                foreach (var m in new[] { 1.0, 2.0, 5.0 })
                    if (d * m >= fMin * 0.9999999 && d * m <= fMax * 1.0000001) yield return d * m;
            yield break;
        }
        // a narrow view: approximately 6–10 ticks with equal spacing at a round step
        var raw = (fMax - fMin) / 8;
        var mag = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var stepHz = new[] { 1.0, 2.0, 2.5, 5.0, 10.0 }.Select(m => m * mag).First(s => s >= raw);
        for (var f = Math.Ceiling(fMin / stepHz) * stepHz; f <= fMax * 1.0000001; f += stepHz) yield return f;
    }

    private static string FreqLabel(double hz, bool precise = false) =>
        hz >= 1e9 ? (hz / 1e9).ToString(precise ? "0.0000" : "0.#", CultureInfo.InvariantCulture) + " GHz"
        : hz >= 1e6 ? (hz / 1e6).ToString(precise ? "0.000" : "0.#", CultureInfo.InvariantCulture) + " MHz"
        : (hz / 1e3).ToString(precise ? "0.0" : "0.#", CultureInfo.InvariantCulture) + " kHz";
}
