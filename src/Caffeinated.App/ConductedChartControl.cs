using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Caffeinated.Core;

namespace Caffeinated.App;

/// <summary>
/// The drawing of the conducted prescan of one line: the peak trace and the average trace against log frequency, the scan
/// (quasi-peak) limit as a solid line and the average limit as a dashed line, each final as a mark (▲ quasi-peak, □ every
/// other detector; green if below its limit, red if above), and a ring around each peak selected for finals. A trace that
/// has more points than the chart has pixels of width keeps the MAXIMUM of every pixel column, so no peak is hidden. Hover
/// to see the levels at a frequency. All the colours are theme colours.
/// </summary>
public sealed class ConductedChartControl : Picture
{
    public static readonly DependencyProperty ScanProperty = Dp<ConductedChartControl>(nameof(Scan), typeof(ConductedLineResult), null);
    public static readonly DependencyProperty FinalsProperty = Dp<ConductedChartControl>(nameof(Finals), typeof(IReadOnlyList<ConductedFinalResult>), null);
    public static readonly DependencyProperty ShowAverageProperty = Dp<ConductedChartControl>(nameof(ShowAverage), typeof(bool), true);
    public static readonly DependencyProperty TitleProperty = Dp<ConductedChartControl>(nameof(Title), typeof(string), "");

    /// <summary>The prescan of the line that the chart draws (its name is different from the line brush of the base class).</summary>
    public ConductedLineResult? Scan { get => (ConductedLineResult?)GetValue(ScanProperty); set => SetValue(ScanProperty, value); }
    public IReadOnlyList<ConductedFinalResult>? Finals { get => (IReadOnlyList<ConductedFinalResult>?)GetValue(FinalsProperty); set => SetValue(FinalsProperty, value); }
    public bool ShowAverage { get => (bool)GetValue(ShowAverageProperty); set => SetValue(ShowAverageProperty, value); }
    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

    /// <summary>The failure of the last draw, "" if there was none: a test reads it after an off-screen render.</summary>
    public string Fault { get; private set; } = "";

    protected override Size DefaultSize => new(900, 420);

    private const double Left = 54, Right = 14, Top = 30, Bottom = 34;
    private double _lx0, _lx1, _y0 = 0, _y1 = 100;
    private Rect _plot;

    private double X(double hz) => _plot.Left + (Math.Log10(hz) - _lx0) / (_lx1 - _lx0) * _plot.Width;
    private double Y(double db) => _plot.Top + (_y1 - Math.Clamp(db, _y0, _y1)) / (_y1 - _y0) * _plot.Height;

    protected override void OnRender(DrawingContext dc)
    {
        Fault = "";
        try { Draw(dc); }
        catch (Exception ex) { Fault = ex.Message; }
    }

    private void Draw(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        if (w < 80 || h < 60) return;
        dc.DrawRectangle(T("ChartBackgroundBrush", 0xFF, 0xFF, 0xFF), null, new Rect(0, 0, w, h));
        var line = Scan;
        _plot = new Rect(Left, Top, Math.Max(10, w - Left - Right), Math.Max(10, h - Top - Bottom));
        if (Title.Length > 0) dc.DrawText(Text(Title, 12, Text_, SansBold, w - 2 * Left), new Point(Left, 8));
        if (line is null || line.PeakPoints.Count < 2)
        {
            dc.DrawText(Text("No scan yet: Run takes the first line's prescan here.", 12, Faint), new Point(Left, Top + 12));
            return;
        }
        var finals = Finals ?? Array.Empty<ConductedFinalResult>();
        double startHz = line.PeakPoints[0].Hz, stopHz = line.PeakPoints[^1].Hz;
        if (!(stopHz > startHz) || !(startHz > 0)) return;
        _lx0 = Math.Log10(startHz); _lx1 = Math.Log10(stopHz);
        var values = line.PeakPoints.Select(p => p.CorrectedDb).Concat(ShowAverage ? line.AveragePoints.Select(p => p.CorrectedDb) : Enumerable.Empty<double>())
            .Concat(line.PeakPoints.Where(p => p.LimitDb is { } l && LimitLine.Limits(l)).Select(p => p.LimitDb!.Value))
            .Concat(line.AveragePoints.Where(p => p.LimitDb is { } l && LimitLine.Limits(l)).Select(p => p.LimitDb!.Value))
            .Concat(finals.Select(f => f.CorrectedDb)).Where(double.IsFinite).ToList();
        _y0 = Math.Floor((values.Count > 0 ? values.Min() : 0) / 10) * 10 - 10;
        _y1 = Math.Ceiling((values.Count > 0 ? values.Max() : 100) / 10) * 10 + 10;
        if (_y1 <= _y0) _y1 = _y0 + 10;

        // the grid: every 10 dB, decades and 1-2-5 in each decade
        var grid = P(T("ChartGridBrush", 0xE3, 0xE8, 0xEE), 1);
        var axis = P(T("ChartAxisBrush", 0xB8, 0xC2, 0xCC), 1);
        for (var y = _y0; y <= _y1 + 1e-9; y += 10)
        {
            dc.DrawLine(grid, new Point(_plot.Left, Y(y)), new Point(_plot.Right, Y(y)));
            var t = Text(y.ToString("F0", CultureInfo.InvariantCulture), 10, Dim);
            dc.DrawText(t, new Point(_plot.Left - 6 - t.Width, Y(y) - t.Height / 2));
        }
        for (var dec = Math.Floor(_lx0); dec <= _lx1; dec++)
            foreach (var m in new[] { 1.0, 2, 5 })
            {
                var hz = m * Math.Pow(10, dec);
                if (hz < startHz * 0.999 || hz > stopHz * 1.001) continue;
                dc.DrawLine(grid, new Point(X(hz), _plot.Top), new Point(X(hz), _plot.Bottom));
                var t = Text(hz >= 1e6 ? $"{hz / 1e6:G3} MHz" : $"{hz / 1e3:G3} kHz", 10, Dim);
                dc.DrawText(t, new Point(X(hz) - t.Width / 2, _plot.Bottom + 4));
            }
        dc.DrawRectangle(null, axis, _plot);
        dc.DrawText(Text("dBµV at the LISN (corrected)", 10, Dim), new Point(_plot.Left, h - 14));

        // the limits: the scan limit is solid, the average limit is dashed
        var lim = Crit;
        var qp = line.PeakPoints.Where(p => p.LimitDb is { } l && LimitLine.Limits(l)).Select(p => (p.Hz, p.LimitDb!.Value)).ToList();
        if (qp.Count > 1) Polyline(dc, Thin(qp), P(lim, 1.8));
        var av = line.AveragePoints.Where(p => p.LimitDb is { } l && LimitLine.Limits(l)).Select(p => (p.Hz, p.LimitDb!.Value)).ToList();
        if (av.Count > 1) Polyline(dc, Thin(av), P(lim, 1.4, DashStyles.Dash));

        // the traces
        if (ShowAverage) Polyline(dc, Thin(line.AveragePoints.Select(p => (p.Hz, p.CorrectedDb)).ToList()), P(Warn, 1));
        Polyline(dc, Thin(line.PeakPoints.Select(p => (p.Hz, p.CorrectedDb)).ToList()), P(Accent, 1));

        // a ring around each peak selected for finals; then each final as a mark
        var ring = P(Dim, 1.2);
        foreach (var p in line.Peaks) dc.DrawEllipse(null, ring, new Point(X(p.Hz), Y(p.CorrectedDb)), 5, 5);
        foreach (var f in finals)
        {
            var brush = f.Pass ? Good : Crit;
            var at = new Point(X(f.Hz), Y(f.CorrectedDb));
            if (f.Detector == EmissionsDetector.QuasiPeak)
            {
                var g = new StreamGeometry();
                using (var c = g.Open()) { c.BeginFigure(new Point(at.X, at.Y - 5), true, true); c.LineTo(new Point(at.X + 5, at.Y + 4), true, false); c.LineTo(new Point(at.X - 5, at.Y + 4), true, false); }
                g.Freeze();
                dc.DrawGeometry(brush, null, g);
            }
            else dc.DrawRectangle(null, P(brush, 1.6), new Rect(at.X - 4, at.Y - 4, 8, 8));
        }

        // the legend
        var lx = _plot.Right - 10;
        void Legend(string label, Brush brush, bool dashed = false)
        {
            var t = Text(label, 10, Dim);
            lx -= t.Width;
            dc.DrawText(t, new Point(lx, _plot.Top + 4));
            lx -= 18;
            dc.DrawLine(P(brush, 1.6, dashed ? DashStyles.Dash : null), new Point(lx, _plot.Top + 4 + t.Height / 2), new Point(lx + 14, _plot.Top + 4 + t.Height / 2));
            lx -= 12;
        }
        Legend("average limit", lim, dashed: true);
        Legend("quasi-peak limit", lim);
        if (ShowAverage) Legend("average", Warn);
        Legend("peak", Accent);

        // the hover readout
        if (_hoverHz is { } hz2 && hz2 >= startHz && hz2 <= stopHz)
        {
            var pk = EmissionsPeaks.Nearest(line.PeakPoints, hz2);
            var avp = EmissionsPeaks.Nearest(line.AveragePoints, hz2);
            if (pk is not null)
            {
                dc.DrawLine(P(Faint, 1, DashStyles.Dot), new Point(X(pk.Hz), _plot.Top), new Point(X(pk.Hz), _plot.Bottom));
                var text = $"{(pk.Hz / 1e6).ToString("F4", CultureInfo.InvariantCulture)} MHz · peak {pk.CorrectedDb.ToString("F1", CultureInfo.InvariantCulture)}" +
                           (pk.LimitDb is { } l ? $" ({(l - pk.CorrectedDb).ToString("F1", CultureInfo.InvariantCulture)} dB under QP)" : "") +
                           (avp is not null ? $" · average {avp.CorrectedDb.ToString("F1", CultureInfo.InvariantCulture)}" + (avp.LimitDb is { } al ? $" ({(al - avp.CorrectedDb).ToString("F1", CultureInfo.InvariantCulture)} dB under AV)" : "") : "");
                var t = Text(text, 10.5, Text_, SansBold);
                var bx = Math.Min(Math.Max(_plot.Left, X(pk.Hz) + 8), _plot.Right - t.Width - 8);
                dc.DrawRoundedRectangle(Content, P(Line, 1), new Rect(bx - 4, _plot.Bottom - t.Height - 10, t.Width + 8, t.Height + 6), 3, 3);
                dc.DrawText(t, new Point(bx, _plot.Bottom - t.Height - 7));
            }
        }
    }

    private double? _hoverHz;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (Scan is null || _plot.Width <= 0) return;
        var p = e.GetPosition(this);
        _hoverHz = _plot.Contains(p) ? Math.Pow(10, _lx0 + (p.X - _plot.Left) / _plot.Width * (_lx1 - _lx0)) : null;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); _hoverHz = null; InvalidateVisual(); }

    /// <summary>The maximum of each pixel column (and its frequency), so that no peak is lost because of the width of the chart.</summary>
    private List<(double Hz, double Db)> Thin(List<(double Hz, double Db)> pts)
    {
        if (pts.Count <= 2 * _plot.Width) return pts;
        return pts.GroupBy(p => (int)Math.Round(X(p.Hz))).Select(g => g.MaxBy(p => p.Db)).OrderBy(p => p.Hz).ToList();
    }

    private void Polyline(DrawingContext dc, List<(double Hz, double Db)> pts, Pen pen)
    {
        if (pts.Count < 2) return;
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(X(pts[0].Hz), Y(pts[0].Db)), false, false);
            for (var i = 1; i < pts.Count; i++) c.LineTo(new Point(X(pts[i].Hz), Y(pts[i].Db)), true, false);
        }
        g.Freeze();
        dc.DrawGeometry(null, pen, g);
    }
}

/// <summary>The conducted chart drawn to a PNG file, for a report that asks for the drawing of the window itself.</summary>
public static class ConductedChartExport
{
    public static void Png(ConductedRun run, string line, string path, int width = 1400, int height = 560)
    {
        var l = run.Lines.FirstOrDefault(x => x.Line.Equals(line, StringComparison.OrdinalIgnoreCase));
        var chart = new ConductedChartControl
        {
            Scan = l,
            Finals = run.Finals.Where(f => f.Line.Equals(line, StringComparison.OrdinalIgnoreCase)).ToList(),
            Title = $"{run.Template.Name} — {ConductedLines.Describe(line)}",
            Width = width, Height = height,
        };
        chart.Measure(new Size(width, height));
        chart.Arrange(new Rect(0, 0, width, height));
        chart.UpdateLayout();
        const double scale = 2;
        var bitmap = new RenderTargetBitmap((int)(width * scale), (int)(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(chart);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file = File.Create(path);
        encoder.Save(file);
    }
}
