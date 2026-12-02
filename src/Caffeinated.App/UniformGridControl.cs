using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Caffeinated.Core;

namespace Caffeinated.App;

/// <summary>
/// The calibration positions as the lab sketches them. The antenna is at the upper left and points
/// at the plane. It is a fishbone log-periodic with an arrowhead at its front, so its direction is
/// never in doubt. Dotted sight lines go from its front to the corners of the plane. The plane has
/// one marker for each position of the method — a 16-point grid, the five points of the minimum UFA,
/// four probes on a line, or one reference point. Click a marker to say where the probe is. A
/// calibrated position is filled, and the selected position has a ring. Hand-drawn the same as the
/// signal-path picture.
/// </summary>
public sealed class UniformGridControl : Control
{
    public static readonly DependencyProperty PositionsProperty =
        DependencyProperty.Register(nameof(Positions), typeof(IReadOnlyList<CalPosition>), typeof(UniformGridControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure));

    public IReadOnlyList<CalPosition>? Positions
    {
        get => (IReadOnlyList<CalPosition>?)GetValue(PositionsProperty);
        set => SetValue(PositionsProperty, value);
    }

    public static readonly DependencyProperty CaptionProperty =
        DependencyProperty.Register(nameof(Caption), typeof(string), typeof(UniformGridControl),
            new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));

    public string Caption
    {
        get => (string)GetValue(CaptionProperty);
        set => SetValue(CaptionProperty, value);
    }

    public static readonly DependencyProperty CellsProperty =
        DependencyProperty.Register(nameof(Cells), typeof(IEnumerable<GridCellViewModel>), typeof(UniformGridControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnCellsChanged));

    public IEnumerable<GridCellViewModel>? Cells
    {
        get => (IEnumerable<GridCellViewModel>?)GetValue(CellsProperty);
        set => SetValue(CellsProperty, value);
    }

    // the cells collection is built again in place (Clear + Add) each time the area changes: follow it
    private static void OnCellsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var self = (UniformGridControl)d;
        if (e.OldValue is INotifyCollectionChanged old) old.CollectionChanged -= self.OnCellsCollectionChanged;
        if (e.NewValue is INotifyCollectionChanged now) now.CollectionChanged += self.OnCellsCollectionChanged;
    }

    private void OnCellsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => InvalidateVisual();

    private static readonly Typeface Sans = new("Segoe UI");
    private static readonly Typeface SansBold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private static Brush T(string key, byte r, byte g, byte b) => ThemeManager.BrushOf(key, Color.FromRgb(r, g, b));
    private static Brush Tinted(Brush source, double opacity)
    {
        var colour = source is SolidColorBrush s ? s.Color : Colors.Gray;
        var brush = new SolidColorBrush(colour) { Opacity = opacity };
        brush.Freeze();
        return brush;
    }
    private static Pen FrozenPen(Brush brush, double thickness, DashStyle? dash = null)
    {
        var pen = new Pen(brush, thickness) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (dash is not null) pen.DashStyle = dash;
        pen.Freeze();
        return pen;
    }

    private const double CapHeight = 300, CaptionH = 32, Pad = 8, AntennaW = 84, MaxMarkerSpacingPx = 54, MinPlaneCm = 30;

    private readonly List<(Rect Area, GridCellViewModel Cell)> _hits = new();
    private int _hoverIndex = -1;

    public UniformGridControl()
    {
        ClipToBounds = true;
        SnapsToDevicePixels = true;
        Loaded += (_, _) => ThemeManager.Changed += InvalidateVisual;
        Unloaded += (_, _) => ThemeManager.Changed -= InvalidateVisual;
    }

    /// <summary>The plane in centimetres: the bounding box of the positions, made wider by half the closest spacing, so that a marker is never on the edge.</summary>
    private static (double MinX, double MinY, double WidthCm, double HeightCm, double SpacingCm) PlaneOf(IReadOnlyList<CalPosition> positions)
    {
        var xs = positions.Select(p => p.XCm).Distinct().OrderBy(x => x).ToList();
        var ys = positions.Select(p => p.YCm).Distinct().OrderBy(y => y).ToList();
        var gaps = xs.Zip(xs.Skip(1), (a, b) => b - a).Concat(ys.Zip(ys.Skip(1), (a, b) => b - a)).Where(g => g > 0).ToList();
        var spacing = gaps.Count > 0 ? gaps.Min() : 50;
        var minX = xs[0] - spacing / 2; var minY = ys[0] - spacing / 2;
        var width = Math.Max(MinPlaneCm, xs[^1] - xs[0] + spacing);
        var height = Math.Max(MinPlaneCm, ys[^1] - ys[0] + spacing);
        return (minX, minY, width, height, spacing);
    }

    /// <summary>Pixels per centimetre for the plane at this width and, if given, height.</summary>
    private static double ScaleFor(IReadOnlyList<CalPosition> positions, double width, double? height)
    {
        var plane = PlaneOf(positions);
        var byWidth = (width - AntennaW - 2 * Pad - 10) / plane.WidthCm;
        var byHeight = height is { } h ? (h - CaptionH - 2 * Pad - 6) / plane.HeightCm : double.MaxValue;
        var bySpacing = MaxMarkerSpacingPx / plane.SpacingCm;
        return Math.Max(0.2, Math.Min(Math.Min(byWidth, byHeight), bySpacing));
    }

    protected override Size MeasureOverride(Size constraint)
    {
        var width = double.IsInfinity(constraint.Width) ? 360 : constraint.Width;
        var positions = Positions;
        if (positions is null || positions.Count == 0) return new Size(width, 60);
        var plane = PlaneOf(positions);
        var scale = ScaleFor(positions, width, null);
        return new Size(width, Math.Min(CapHeight, plane.HeightCm * scale + CaptionH + 2 * Pad + 6));
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        dc.DrawRectangle(T("ChartBackgroundBrush", 0xFF, 0xFF, 0xFF), null, new Rect(0, 0, w, h));
        _hits.Clear();
        var positions = Positions;
        if (positions is null || positions.Count == 0 || w < 160) return;

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        FormattedText Text(string s, double size, Brush brush, Typeface face) =>
            new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, brush, dpi);

        var textBrush = T("TextBrush", 0x22, 0x2B, 0x36);
        var faint = T("TextFaintBrush", 0x8C, 0x97, 0xA6);
        var line = T("LineBrush", 0xC2, 0xCA, 0xD3);
        var lineSoft = T("LineSoftBrush", 0xE3, 0xE8, 0xEE);
        var accent = T("AccentBrush", 0x1F, 0x6F, 0xB2);
        var good = T("GoodBrush", 0x2E, 0x8B, 0x57);
        var content = T("ContentBrush", 0xFF, 0xFF, 0xFF);
        var content2 = T("Content2Brush", 0xF4, 0xF6, 0xF8);

        var (minX, minY, widthCm, heightCm, spacingCm) = PlaneOf(positions);
        var scale = ScaleFor(positions, w, h);
        var planeW = widthCm * scale;
        var planeH = heightCm * scale;
        // the plane is on the right, vertically centred above the caption; the antenna is on the left
        var planeX = Math.Max(AntennaW + Pad, w - Pad - planeW - 4);
        var planeY = Pad + Math.Max(0, (h - CaptionH - 2 * Pad - planeH) / 2);
        var plane = new Rect(planeX, planeY, planeW, planeH);
        Point Marker(CalPosition p) => new(planeX + (p.XCm - minX) * scale, planeY + planeH - (p.YCm - minY) * scale);

        // ── the antenna: a fishbone log-periodic at the top left, aimed at the plane's centre, with an arrowhead ──
        var centre = new Point(plane.X + plane.Width / 2, plane.Y + plane.Height / 2);
        var tip = new Point(Pad + AntennaW - 14, planeY + Math.Min(26, planeH / 2));
        var ux = centre.X - tip.X; var uy = centre.Y - tip.Y; var len = Math.Sqrt(ux * ux + uy * uy);
        ux /= len; uy /= len;
        var nx = -uy; var ny = ux;
        var boomLen = 46.0;
        var tail = new Point(tip.X - ux * boomLen, tip.Y - uy * boomLen);

        var sight = FrozenPen(Tinted(accent, 0.5), 1.0, DashStyles.Dot);
        foreach (var corner in new[] { plane.TopLeft, plane.TopRight, plane.BottomLeft, plane.BottomRight })
            dc.DrawLine(sight, tip, corner);
        dc.DrawLine(FrozenPen(Tinted(accent, 0.35), 1.0, DashStyles.Dash), tip, centre);

        var boomPen = FrozenPen(textBrush, 2.0);
        dc.DrawLine(boomPen, tail, tip);
        var elementPen = FrozenPen(textBrush, 1.6);
        for (var k = 0; k < 4; k++)
        {
            var t = 0.06 + k * 0.27;
            var cx = tail.X + (tip.X - tail.X) * t; var cy = tail.Y + (tip.Y - tail.Y) * t;
            var reach = 15 - k * 3.2;
            dc.DrawLine(elementPen, new Point(cx - nx * reach, cy - ny * reach), new Point(cx + nx * reach, cy + ny * reach));
        }
        var headPen = FrozenPen(accent, 2.0);
        const double headBack = 9.0, headWide = 5.5;
        dc.DrawLine(headPen, tip, new Point(tip.X - ux * headBack + nx * headWide, tip.Y - uy * headBack + ny * headWide));
        dc.DrawLine(headPen, tip, new Point(tip.X - ux * headBack - nx * headWide, tip.Y - uy * headBack - ny * headWide));
        var antennaLabel = Text("antenna", 9.5, faint, Sans);
        dc.DrawText(antennaLabel, new Point(Pad, tail.Y + 22 + 8));

        // ── the plane, with faint lines through the rows and columns of the positions if there are several ──
        dc.DrawRoundedRectangle(Tinted(content2, 0.95), FrozenPen(line, 1.3), plane, 6, 6);
        if (positions.Count > 1)
        {
            var gridPen = FrozenPen(lineSoft, 1.0);
            foreach (var x in positions.Select(p => p.XCm).Distinct())
                dc.DrawLine(gridPen, new Point(planeX + (x - minX) * scale, planeY + 6), new Point(planeX + (x - minX) * scale, planeY + planeH - 6));
            foreach (var y in positions.Select(p => p.YCm).Distinct())
                dc.DrawLine(gridPen, new Point(planeX + 6, planeY + planeH - (y - minY) * scale), new Point(planeX + planeW - 6, planeY + planeH - (y - minY) * scale));
        }

        // ── one marker per position ──
        var cells = Cells?.ToDictionary(c => c.Index) ?? new Dictionary<int, GridCellViewModel>();
        var radius = Math.Clamp(spacingCm * scale * 0.34, 10, 18);
        var labelSize = radius >= 14 ? 9.5 : 8.5;
        foreach (var pos in positions)
        {
            var at = Marker(pos);
            cells.TryGetValue(pos.Index, out var cell);
            var done = cell?.IsDone == true;
            var selected = cell?.IsSelected == true;
            var hovered = cell is not null && _hoverIndex == pos.Index;
            var fill = done ? Tinted(good, 0.30) : content;
            var ring = selected ? FrozenPen(accent, 2.2) : done ? FrozenPen(good, 1.4) : FrozenPen(line, 1.2);
            dc.DrawEllipse(fill, ring, at, radius, radius);
            if (hovered && !selected) dc.DrawEllipse(null, FrozenPen(accent, 1.2), at, radius + 3, radius + 3);
            var label = Text(pos.Label, labelSize, selected ? accent : textBrush, selected ? SansBold : Sans);
            dc.DrawText(label, new Point(at.X - label.Width / 2, at.Y - label.Height / 2));
            if (done)
            {
                var tick = Text("✓", 8, good, SansBold);
                dc.DrawText(tick, new Point(at.X + radius - tick.Width - 1, at.Y - radius - 1));
            }
            if (cell is not null)
                _hits.Add((new Rect(at.X - radius - 2, at.Y - radius - 2, 2 * radius + 4, 2 * radius + 4), cell));
        }

        // ── the method in one line, so that the picture and the rule agree explicitly ──
        var caption = Text(Caption, 9.5, faint, Sans);
        caption.MaxTextWidth = Math.Max(60, w - 12);
        caption.MaxLineCount = 2;
        caption.Trimming = TextTrimming.CharacterEllipsis;
        dc.DrawText(caption, new Point(6, h - CaptionH + 2));
    }

    private int HitAt(Point p) => _hits.FindIndex(x => x.Area.Contains(p));

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var hit = HitAt(e.GetPosition(this));
        var index = hit >= 0 ? _hits[hit].Cell.Index : -1;
        Cursor = hit >= 0 ? Cursors.Hand : Cursors.Arrow;
        ToolTip = hit >= 0 ? _hits[hit].Cell.Detail : null;
        if (index != _hoverIndex) { _hoverIndex = index; InvalidateVisual(); }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverIndex < 0) return;
        _hoverIndex = -1;
        Cursor = Cursors.Arrow;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        var hit = HitAt(e.GetPosition(this));
        if (hit >= 0) _hits[hit].Cell.SelectCommand.Execute(null);
    }
}
