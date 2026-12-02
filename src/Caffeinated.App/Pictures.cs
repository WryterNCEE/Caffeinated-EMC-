using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Caffeinated.Core;

namespace Caffeinated.App;

/// <summary>
/// The small drawn pictures of the UX audit of 2026-10-27, step 4: a modulated carrier, the safety-margin band, the
/// numbering of a grid, the mast and turntable, and the chain of corrections. The code of each picture draws it
/// from a small number of bound numbers with the brushes of the theme, the same as the signal-path picture. Each
/// picture has a tooltip that says the same in words.
/// </summary>
public abstract class Picture : FrameworkElement
{
    protected static readonly Typeface Sans = new("Segoe UI");
    protected static readonly Typeface SansBold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    protected Picture()
    {
        ClipToBounds = true;
        SnapsToDevicePixels = true;
        Loaded += (_, _) => ThemeManager.Changed += InvalidateVisual;
        Unloaded += (_, _) => ThemeManager.Changed -= InvalidateVisual;
    }

    /// <summary>The size that the picture takes if its panel gives it no bound.</summary>
    protected abstract Size DefaultSize { get; }

    protected override Size MeasureOverride(Size constraint) => new(
        double.IsInfinity(constraint.Width) ? DefaultSize.Width : constraint.Width,
        double.IsInfinity(constraint.Height) ? DefaultSize.Height : Math.Min(constraint.Height, DefaultSize.Height));

    protected static DependencyProperty Dp<TOwner>(string name, Type type, object? fallback) =>
        DependencyProperty.Register(name, type, typeof(TOwner), new FrameworkPropertyMetadata(fallback, FrameworkPropertyMetadataOptions.AffectsRender));

    protected Brush T(string key, byte r, byte g, byte b)
    {
        if (TryFindResource(key) is Brush brush) return brush;
        var fallback = new SolidColorBrush(Color.FromRgb(r, g, b));
        fallback.Freeze();
        return fallback;
    }

    protected Brush Text_ => T("TextBrush", 0x1D, 0x25, 0x30);
    protected Brush Dim => T("TextDimBrush", 0x5B, 0x68, 0x79);
    protected Brush Faint => T("TextFaintBrush", 0x8C, 0x97, 0xA6);
    protected Brush Line => T("LineBrush", 0xC2, 0xCA, 0xD3);
    protected Brush Accent => T("AccentBrush", 0x1F, 0x6F, 0xB2);
    protected Brush Good => T("GoodBrush", 0x2E, 0x8B, 0x57);
    protected Brush Warn => T("WarnBrush", 0xB9, 0x78, 0x00);
    protected Brush Crit => T("CritBrush", 0xC9, 0x3B, 0x36);
    protected Brush Content => T("ContentBrush", 0xFF, 0xFF, 0xFF);

    protected static Pen P(Brush brush, double thickness, DashStyle? dash = null)
    {
        var pen = new Pen(brush, thickness) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (dash is not null) pen.DashStyle = dash;
        pen.Freeze();
        return pen;
    }

    protected static Brush Tint(Brush source, double opacity)
    {
        var colour = source is SolidColorBrush s ? s.Color : Colors.Gray;
        var brush = new SolidColorBrush(colour) { Opacity = opacity };
        brush.Freeze();
        return brush;
    }

    protected FormattedText Text(string s, double size, Brush brush, Typeface? face = null, double maxWidth = 0)
    {
        var t = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face ?? Sans, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        if (maxWidth > 0) { t.MaxTextWidth = maxWidth; t.MaxLineCount = 1; t.Trimming = TextTrimming.CharacterEllipsis; }
        return t;
    }

    /// <summary>One of the glyphs of the app (Themes/Glyphs.xaml), drawn at a size, with its top-left corner at a point.</summary>
    protected void Glyph(DrawingContext dc, string kind, Point at, double size, Brush brush)
    {
        if (TryFindResource("Glyph." + kind) is not Geometry g) return;
        dc.PushTransform(new TranslateTransform(at.X, at.Y));
        dc.PushTransform(new ScaleTransform(size / 24.0, size / 24.0));
        dc.DrawGeometry(brush, null, g);
        dc.Pop(); dc.Pop();
    }

    protected static string Num(double v, string format = "0.##") => v.ToString(format, CultureInfo.InvariantCulture);
}

// ═══════════════════════════════════════════════════════════════════════════════════════════════════════════════
/// <summary>
/// The test signal during a dwell, as a scope shows it: the carrier below its envelope — AM at the depth and
/// rate, the ISO 11452 pulse at its duty, FM, or CW. A dashed line marks the calibrated level. With AM, the line
/// is on the carrier and the peaks go above it (by the headroom that the cal must have). With peak-conserving AM,
/// the line is on the peaks and the carrier stays below it.
/// </summary>
public sealed class ModulationPictureControl : Picture
{
    public static readonly DependencyProperty KindProperty = Dp<ModulationPictureControl>(nameof(Kind), typeof(string), "AM");
    public static readonly DependencyProperty DepthProperty = Dp<ModulationPictureControl>(nameof(Depth), typeof(double), 80.0);
    public static readonly DependencyProperty RateProperty = Dp<ModulationPictureControl>(nameof(Rate), typeof(double), 1000.0);
    public static readonly DependencyProperty PeakConservingProperty = Dp<ModulationPictureControl>(nameof(PeakConserving), typeof(bool), false);
    public static readonly DependencyProperty PulseOnUsProperty = Dp<ModulationPictureControl>(nameof(PulseOnUs), typeof(double), 577.0);
    public static readonly DependencyProperty PulsePeriodUsProperty = Dp<ModulationPictureControl>(nameof(PulsePeriodUs), typeof(double), 4600.0);
    public static readonly DependencyProperty DeviationHzProperty = Dp<ModulationPictureControl>(nameof(DeviationHz), typeof(double), 5000.0);

    public string? Kind { get => (string?)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public double Depth { get => (double)GetValue(DepthProperty); set => SetValue(DepthProperty, value); }
    public double Rate { get => (double)GetValue(RateProperty); set => SetValue(RateProperty, value); }
    public bool PeakConserving { get => (bool)GetValue(PeakConservingProperty); set => SetValue(PeakConservingProperty, value); }
    public double PulseOnUs { get => (double)GetValue(PulseOnUsProperty); set => SetValue(PulseOnUsProperty, value); }
    public double PulsePeriodUs { get => (double)GetValue(PulsePeriodUsProperty); set => SetValue(PulsePeriodUsProperty, value); }
    public double DeviationHz { get => (double)GetValue(DeviationHzProperty); set => SetValue(DeviationHzProperty, value); }

    protected override Size DefaultSize => new(200, 44);

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        if (w < 60 || h < 24) return;
        dc.DrawRoundedRectangle(Tint(Content, 0.5), P(Line, 1), new Rect(0.5, 0.5, w - 1, h - 1), 4, 4);
        var kind = (Kind ?? "CW").Trim().ToUpperInvariant();
        var isPulse = kind is "PM" or "PULSE";
        var isFm = kind == "FM";
        var isAm = kind == "AM";
        const double labelW = 58;
        var left = 6.0; var right = w - labelW; var mid = h / 2; var span = right - left;
        var carrier = P(Dim, 0.9);
        var envelope = P(Accent, 1.4);
        var calLine = P(Accent, 1.0, DashStyles.Dash);
        var cycles = 22.0; // the carrier cycles across the picture: a dense sine that the reader sees as "RF"
        string label; var amp = h * 0.42;

        if (isAm)
        {
            var m = Math.Clamp(Depth, 0, 100) / 100.0;
            // peak-conserving: the peaks are on the cal line; if not, the carrier is on the cal line and the peaks go above it
            var carrierAmp = PeakConserving ? amp / (1 + m) : amp / (1 + m) * 1.0;
            var calY = PeakConserving ? mid - amp : mid - carrierAmp;
            if (!PeakConserving) carrierAmp = amp / (1 + m); // the peaks go to the edge: this is what the amplifier must supply
            var env = new StreamGeometry(); var envLow = new StreamGeometry(); var sig = new StreamGeometry();
            using (var e = env.Open()) using (var l = envLow.Open()) using (var s = sig.Open())
            {
                for (var i = 0; i <= 200; i++)
                {
                    var t = i / 200.0; var x = left + t * span;
                    var a = carrierAmp * (1 + m * Math.Sin(2 * Math.PI * 2 * t - Math.PI / 2));
                    var y = mid - a * Math.Sin(2 * Math.PI * cycles * t);
                    if (i == 0) { e.BeginFigure(new Point(x, mid - a), false, false); l.BeginFigure(new Point(x, mid + a), false, false); s.BeginFigure(new Point(x, y), false, false); }
                    else { e.LineTo(new Point(x, mid - a), true, true); l.LineTo(new Point(x, mid + a), true, true); s.LineTo(new Point(x, y), true, true); }
                }
            }
            dc.DrawGeometry(null, carrier, sig);
            dc.DrawGeometry(null, envelope, env);
            dc.DrawGeometry(null, envelope, envLow);
            dc.DrawLine(calLine, new Point(left, calY), new Point(right, calY));
            var headroomDb = 20 * Math.Log10(1 + m);
            label = PeakConserving ? $"peak = cal\n−{Num(headroomDb, "0.0")} dB carrier" : $"AM {Num(Depth)} %\n+{Num(headroomDb, "0.0")} dB peak";
        }
        else if (isPulse)
        {
            var period = PulsePeriodUs > 0 ? PulsePeriodUs : 1;
            var duty = Math.Clamp(PulseOnUs / period, 0.02, 0.98);
            var sig = new StreamGeometry();
            using (var s = sig.Open())
            {
                for (var i = 0; i <= 300; i++)
                {
                    var t = i / 300.0; var x = left + t * span;
                    var on = (t * 2) % 1.0 < duty;
                    var y = mid - (on ? amp : 0) * Math.Sin(2 * Math.PI * cycles * 1.4 * t);
                    if (i == 0) s.BeginFigure(new Point(x, y), false, false); else s.LineTo(new Point(x, y), true, true);
                }
            }
            dc.DrawGeometry(null, carrier, sig);
            for (var k = 0; k < 2; k++)
            {
                var x0 = left + (k / 2.0) * span; var x1 = x0 + duty * span / 2;
                var box = new Rect(x0, mid - amp, x1 - x0, 2 * amp);
                dc.DrawRectangle(Tint(Accent, 0.10), envelope, box);
            }
            dc.DrawLine(calLine, new Point(left, mid - amp), new Point(right, mid - amp));
            var rate = period > 0 ? 1e6 / period : 0;
            label = $"pulse {Num(duty * 100, "0.#")} %\n{Num(rate, "0.#")} Hz";
        }
        else if (isFm)
        {
            var sig = new StreamGeometry();
            using (var s = sig.Open())
            {
                var phase = 0.0;
                for (var i = 0; i <= 300; i++)
                {
                    var t = i / 300.0; var x = left + t * span;
                    phase += 2 * Math.PI * cycles / 300.0 * (1 + 0.6 * Math.Sin(2 * Math.PI * 2 * t));
                    var y = mid - amp * Math.Sin(phase);
                    if (i == 0) s.BeginFigure(new Point(x, y), false, false); else s.LineTo(new Point(x, y), true, true);
                }
            }
            dc.DrawGeometry(null, carrier, sig);
            dc.DrawLine(calLine, new Point(left, mid - amp), new Point(right, mid - amp));
            label = $"FM ±{Num(DeviationHz / 1e3, "0.#")} kHz\n{Num(Rate, "0.#")} Hz";
        }
        else
        {
            var sig = new StreamGeometry();
            using (var s = sig.Open())
            {
                for (var i = 0; i <= 300; i++)
                {
                    var t = i / 300.0; var x = left + t * span;
                    var y = mid - amp * Math.Sin(2 * Math.PI * cycles * t);
                    if (i == 0) s.BeginFigure(new Point(x, y), false, false); else s.LineTo(new Point(x, y), true, true);
                }
            }
            dc.DrawGeometry(null, carrier, sig);
            dc.DrawLine(calLine, new Point(left, mid - amp), new Point(right, mid - amp));
            label = "CW\nno modulation";
        }
        var caption = Text(label, 8.5, Dim);
        caption.MaxTextWidth = labelW - 6;
        dc.DrawText(caption, new Point(right + 4, mid - caption.Height / 2));
    }
}

// ═══════════════════════════════════════════════════════════════════════════════════════════════════════════════
/// <summary>
/// The safety margins as a band around the expectation: the trip line above it, the halt line below it, and the
/// degraded band shaded around it. The rule (tight by default, loosened only by a person) is easier to see than to
/// read.
/// </summary>
public sealed class MarginBandControl : Picture
{
    public static readonly DependencyProperty TripDbProperty = Dp<MarginBandControl>(nameof(TripDb), typeof(double), 3.0);
    public static readonly DependencyProperty HaltDbProperty = Dp<MarginBandControl>(nameof(HaltDb), typeof(double), 6.0);
    public static readonly DependencyProperty ToleranceDbProperty = Dp<MarginBandControl>(nameof(ToleranceDb), typeof(double), 1.0);

    public double TripDb { get => (double)GetValue(TripDbProperty); set => SetValue(TripDbProperty, value); }
    public double HaltDb { get => (double)GetValue(HaltDbProperty); set => SetValue(HaltDbProperty, value); }
    public double ToleranceDb { get => (double)GetValue(ToleranceDbProperty); set => SetValue(ToleranceDbProperty, value); }

    protected override Size DefaultSize => new(420, 64);

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        if (w < 120 || h < 36) return;
        var trip = double.IsFinite(TripDb) && TripDb > 0 ? TripDb : 3;
        var halt = double.IsFinite(HaltDb) && HaltDb > 0 ? HaltDb : 6;
        var tol = double.IsFinite(ToleranceDb) && ToleranceDb >= 0 ? ToleranceDb : 1;
        var top = trip + Math.Max(1, trip * 0.3); var bottom = halt + Math.Max(1, halt * 0.3);
        const double pad = 8; const double labelW = 175;
        var x0 = pad; var x1 = w - labelW;
        double Y(double db) => pad + (top - db) / (top + bottom) * (h - 2 * pad);

        // the band of the sweep: the expected forward power, ± the tolerance
        dc.DrawRectangle(Tint(Accent, 0.14), null, new Rect(x0, Y(tol), x1 - x0, Math.Max(2, Y(-tol) - Y(tol))));
        dc.DrawLine(P(Accent, 1.6), new Point(x0, Y(0)), new Point(x1, Y(0)));
        dc.DrawLine(P(Crit, 1.4, DashStyles.Dash), new Point(x0, Y(trip)), new Point(x1, Y(trip)));
        dc.DrawLine(P(Crit, 1.4, DashStyles.Dash), new Point(x0, Y(-halt)), new Point(x1, Y(-halt)));
        // above the trip and below the halt: the run does not go there
        dc.DrawRectangle(Tint(Crit, 0.07), null, new Rect(x0, pad, x1 - x0, Math.Max(0, Y(trip) - pad)));
        dc.DrawRectangle(Tint(Crit, 0.07), null, new Rect(x0, Y(-halt), x1 - x0, Math.Max(0, h - pad - Y(-halt))));

        void Label(string s, double y, Brush brush, bool bold = false)
        {
            var t = Text(s, 9, brush, bold ? SansBold : Sans);
            dc.DrawText(t, new Point(x1 + 8, Math.Clamp(y - t.Height / 2, 0, h - t.Height)));
        }
        Label($"trip: +{Num(trip)} dB over → RF off", Y(trip), Crit);
        Label("expectation (cal forward power)", Y(0), Accent, true);
        Label($"halt: −{Num(halt)} dB under → stop", Y(-halt), Crit);
        var tolText = Text($"± {Num(tol)} dB fine · beyond: degraded", 8.5, Dim);
        dc.DrawText(tolText, new Point(x0 + 6, Math.Min(Y(-tol) + 2, h - tolText.Height - 1)));
    }
}

// ═══════════════════════════════════════════════════════════════════════════════════════════════════════════════
/// <summary>A numbering as a combo item: the value and the words (Settings; the Calibrate tab has its own item with the same shape).</summary>
public sealed record NumberingChoice(GridNumbering Value, string Label);

/// <summary>A 4 × 4 grid with P01 lit and an arrow in the direction of the numbers along its row: a picture of the numbering.</summary>
public sealed class GridNumberingControl : Picture
{
    public static readonly DependencyProperty NumberingProperty = Dp<GridNumberingControl>(nameof(Numbering), typeof(GridNumbering), GridNumbering.BottomLeft);
    public GridNumbering Numbering { get => (GridNumbering)GetValue(NumberingProperty); set => SetValue(NumberingProperty, value); }

    protected override Size DefaultSize => new(34, 34);

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        if (w < 16 || h < 16) return;
        var size = Math.Min(w, h); var ox = (w - size) / 2; var oy = (h - size) / 2;
        var cell = size / 4; var r = Math.Max(1.5, cell * 0.22);
        var top = Numbering is GridNumbering.TopLeft or GridNumbering.TopRight;
        var leftStart = Numbering is GridNumbering.TopLeft or GridNumbering.BottomLeft;
        dc.DrawRoundedRectangle(Tint(Content, 0.5), P(Line, 1), new Rect(ox + 0.5, oy + 0.5, size - 1, size - 1), 3, 3);
        for (var row = 0; row < 4; row++)
            for (var col = 0; col < 4; col++)
            {
                var c = new Point(ox + cell * (col + 0.5), oy + cell * (row + 0.5));
                var first = (top ? row == 0 : row == 3) && (leftStart ? col == 0 : col == 3);
                dc.DrawEllipse(first ? Accent : Tint(Dim, 0.6), null, c, first ? r * 1.6 : r, first ? r * 1.6 : r);
            }
        // the arrow along the row of P01, in the direction of the numbers
        var y = oy + cell * ((top ? 0 : 3) + 0.5);
        var xa = ox + cell * (leftStart ? 1.1 : 2.9); var xb = ox + cell * (leftStart ? 3.4 : 0.6);
        var dir = leftStart ? 1 : -1;
        var pen = P(Accent, 1.4);
        dc.DrawLine(pen, new Point(xa, y), new Point(xb, y));
        dc.DrawLine(pen, new Point(xb, y), new Point(xb - dir * cell * 0.3, y - cell * 0.25));
        dc.DrawLine(pen, new Point(xb, y), new Point(xb - dir * cell * 0.3, y + cell * 0.25));
    }
}

// ═══════════════════════════════════════════════════════════════════════════════════════════════════════════════
/// <summary>The data that a positioner picture must know: the heights and angles that a template goes to, and the permitted ranges.</summary>
public sealed record PositionerFacts(IReadOnlyList<double> HeightsM, IReadOnlyList<double> AnglesDeg, double MastMinM, double MastMaxM, double? TurntableMinDeg, double? TurntableMaxDeg)
{
    public static readonly PositionerFacts Default = new(Array.Empty<double>(), Array.Empty<double>(), EmissionsPositionerLimits.MastFloorM, EmissionsPositionerLimits.MastCeilingM, null, null);
}

/// <summary>
/// The mast as a vertical bar with its permitted range, the heights that a template goes to as ticks, and the
/// antenna at its position. The turntable as a dial with its range, the angles as ticks, and a needle in the
/// direction of the turntable. <see cref="Axis"/> draws one or both. A NaN position draws no marker.
/// </summary>
public sealed class PositionerPictureControl : Picture
{
    public static readonly DependencyProperty FactsProperty = Dp<PositionerPictureControl>(nameof(Facts), typeof(PositionerFacts), null);
    public static readonly DependencyProperty MastMProperty = Dp<PositionerPictureControl>(nameof(MastM), typeof(double), double.NaN);
    public static readonly DependencyProperty TurntableDegProperty = Dp<PositionerPictureControl>(nameof(TurntableDeg), typeof(double), double.NaN);
    public static readonly DependencyProperty AxisProperty = Dp<PositionerPictureControl>(nameof(Axis), typeof(string), "Both");

    public PositionerFacts? Facts { get => (PositionerFacts?)GetValue(FactsProperty); set => SetValue(FactsProperty, value); }
    public double MastM { get => (double)GetValue(MastMProperty); set => SetValue(MastMProperty, value); }
    public double TurntableDeg { get => (double)GetValue(TurntableDegProperty); set => SetValue(TurntableDegProperty, value); }
    /// <summary>"Mast", "Turntable" or "Both".</summary>
    public string Axis { get => (string)GetValue(AxisProperty); set => SetValue(AxisProperty, value); }

    protected override Size DefaultSize => new(Axis == "Both" ? 220 : 110, 110);

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        if (w < 30 || h < 40) return;
        var facts = Facts ?? PositionerFacts.Default;
        var both = Axis == "Both";
        if (Axis != "Turntable") Mast(dc, facts, new Rect(0, 0, both ? Math.Min(w * 0.4, 90) : w, h));
        if (Axis != "Mast") Dial(dc, facts, both ? new Rect(Math.Min(w * 0.4, 90) + 8, 0, w - Math.Min(w * 0.4, 90) - 8, h) : new Rect(0, 0, w, h));
    }

    private void Mast(DrawingContext dc, PositionerFacts f, Rect area)
    {
        var floor = 0.0; var ceiling = Math.Max(4.0, Math.Max(f.MastMaxM, f.HeightsM.DefaultIfEmpty(0).Max()));
        var pad = 10.0; var x = area.X + Math.Min(26, area.Width * 0.3); var barW = 6.0;
        double Y(double m) => area.Bottom - pad - (m - floor) / (ceiling - floor) * (area.Height - 2 * pad);
        // the ground, the tower, and the permitted range on the tower
        dc.DrawLine(P(Dim, 1.4), new Point(x - 12, Y(0)), new Point(x + 14, Y(0)));
        dc.DrawRectangle(Tint(Dim, 0.25), null, new Rect(x - barW / 2, Y(ceiling), barW, Y(0) - Y(ceiling)));
        dc.DrawRectangle(Tint(Accent, 0.35), null, new Rect(x - barW / 2, Y(f.MastMaxM), barW, Math.Max(0, Y(f.MastMinM) - Y(f.MastMaxM))));
        var labelRoom = area.Width - (x - area.X) - 10 > 26;
        foreach (var m in new[] { f.MastMinM, f.MastMaxM }.Distinct())
        {
            dc.DrawLine(P(Accent, 1), new Point(x - 8, Y(m)), new Point(x + 8, Y(m)));
        }
        foreach (var m in f.HeightsM)
        {
            dc.DrawLine(P(Text_, 1.2), new Point(x + 5, Y(m)), new Point(x + 11, Y(m)));
            if (labelRoom) { var t = Text(Num(m) + " m", 8, Dim); dc.DrawText(t, new Point(x + 13, Y(m) - t.Height / 2)); }
        }
        if (double.IsFinite(MastM))
        {
            var y = Math.Clamp(Y(MastM), area.Y + 2, area.Bottom - 2);
            // the antenna: a boom across the tower with an arrowhead that points to the EUT (right)
            dc.DrawLine(P(Accent, 2.2), new Point(x - 14, y), new Point(x + 16, y));
            dc.DrawLine(P(Accent, 2.0), new Point(x + 16, y), new Point(x + 10, y - 4));
            dc.DrawLine(P(Accent, 2.0), new Point(x + 16, y), new Point(x + 10, y + 4));
            dc.DrawEllipse(Accent, null, new Point(x, y), 3.2, 3.2);
            if (labelRoom) { var t = Text(Num(MastM, "0.00") + " m", 8.5, Accent, SansBold); dc.DrawText(t, new Point(x + 13, Math.Clamp(y - 14, area.Y, area.Bottom - t.Height))); }
        }
        else { var t = Text("mast", 8, Faint); dc.DrawText(t, new Point(x - t.Width / 2, area.Y + 1)); }
    }

    private void Dial(DrawingContext dc, PositionerFacts f, Rect area)
    {
        var r = Math.Min(area.Width, area.Height) / 2 - 12;
        if (r < 8) return;
        var c = new Point(area.X + area.Width / 2, area.Y + area.Height / 2 + 2);
        Point At(double deg, double radius) { var a = (deg - 90) * Math.PI / 180; return new Point(c.X + radius * Math.Cos(a), c.Y + radius * Math.Sin(a)); }
        dc.DrawEllipse(Tint(Content, 0.5), P(Line, 1.2), c, r, r);
        // the permitted range as an arc, clockwise from min to max
        if (f.TurntableMinDeg is { } lo && f.TurntableMaxDeg is { } hi && hi > lo)
        {
            var sweep = Math.Min(359.99, hi - lo);
            var arc = new StreamGeometry();
            using (var s = arc.Open())
            {
                s.BeginFigure(At(lo, r - 1), false, false);
                s.ArcTo(At(lo + sweep, r - 1), new Size(r - 1, r - 1), 0, sweep > 180, SweepDirection.Clockwise, true, true);
            }
            dc.DrawGeometry(null, P(Accent, 3.5), arc);
        }
        else dc.DrawEllipse(null, P(Tint(Accent, 0.5), 3.5), c, r - 1, r - 1);
        foreach (var deg in new[] { 0.0, 90, 180, 270 })
            dc.DrawLine(P(Dim, 1), At(deg, r - 5), At(deg, r + 1));
        var labelled = new List<double>();
        foreach (var deg in f.AnglesDeg)
        {
            dc.DrawEllipse(Text_, null, At(deg, r - 6), 2.2, 2.2);
            // a label only where it does not overlap the label of a different angle (0° and 359° are at the same position)
            var clear = labelled.All(l => Math.Abs(((deg - l) % 360 + 540) % 360 - 180) >= 10);
            if (r > 34 && clear) { labelled.Add(deg); var t = Text(Num(deg) + "°", 7.5, Dim); var p = At(deg, r + 9); dc.DrawText(t, new Point(p.X - t.Width / 2, p.Y - t.Height / 2)); }
        }
        if (double.IsFinite(TurntableDeg))
        {
            dc.DrawLine(P(Accent, 2.2), c, At(TurntableDeg, r - 8));
            dc.DrawEllipse(Accent, null, c, 3, 3);
            var t = Text(Num(TurntableDeg, "0.0") + "°", 8.5, Accent, SansBold);
            dc.DrawText(t, new Point(c.X - t.Width / 2, c.Y + r * 0.35));
        }
        else { dc.DrawEllipse(Dim, null, c, 2.5, 2.5); var t = Text("turntable", 8, Faint); dc.DrawText(t, new Point(c.X - t.Width / 2, c.Y + r * 0.35)); }
    }
}

// ═══════════════════════════════════════════════════════════════════════════════════════════════════════════════
/// <summary>One box of the correction chain: the role, the table or path, a short fact, and if CaffeinatedData has it.</summary>
public sealed record CorrectionNode(string Role, string Name, string Detail, bool Ok, string Tip);

/// <summary>The chain for one or more bands (the caption names them).</summary>
public sealed record CorrectionChain(string Caption, IReadOnlyList<CorrectionNode> Nodes);

/// <summary>
/// level = reading + antenna factor + cable losses − preamp gains, as a row of boxes antenna → cable → preamp →
/// receiver in the style of the signal-path picture. Each box shows its table with a ✓ if CaffeinatedData has it,
/// and a ✕ if not. Hover on a box to see the full name and the known data of its table.
/// </summary>
public sealed class CorrectionChainControl : Picture
{
    public static readonly DependencyProperty NodesProperty = Dp<CorrectionChainControl>(nameof(Nodes), typeof(IReadOnlyList<CorrectionNode>), null);
    public static readonly DependencyProperty CaptionProperty = Dp<CorrectionChainControl>(nameof(Caption), typeof(string), "");
    public IReadOnlyList<CorrectionNode>? Nodes { get => (IReadOnlyList<CorrectionNode>?)GetValue(NodesProperty); set => SetValue(NodesProperty, value); }
    public string Caption { get => (string)GetValue(CaptionProperty); set => SetValue(CaptionProperty, value); }

    private readonly List<(Rect Area, string Tip)> _hits = new();
    protected override Size DefaultSize => new(360, 78);

    protected override void OnRender(DrawingContext dc)
    {
        _hits.Clear();
        var w = ActualWidth; var h = ActualHeight;
        var nodes = Nodes;
        if (nodes is null || nodes.Count == 0 || w < 100 || h < 40) return;
        var captionH = Caption.Length > 0 ? 15.0 : 0.0;
        var boxH = Math.Min(50, h - captionH - 4);
        const double gap = 14; const double pad = 2;
        // a long chain in a narrow pane: the boxes become very narrow and do not get a negative width (a negative Rect throws in render)
        var boxW = Math.Max(8, (w - 2 * pad - gap * (nodes.Count - 1)) / nodes.Count);
        var y = captionH + 2;
        if (captionH > 0) dc.DrawText(Text(Caption, 9, Dim, SansBold, w - 4), new Point(pad, 0));
        var wire = P(T("WireBrush", 0x4A, 0x55, 0x63), 1.4);
        for (var i = 0; i < nodes.Count; i++)
        {
            var n = nodes[i];
            var x = pad + i * (boxW + gap);
            var box = new Rect(x, y, boxW, boxH);
            var border = n.Ok ? P(Accent, 1.3) : P(Crit, 1.5, DashStyles.Dash);
            var fill = n.Ok ? T("AccentSoftBrush", 0xEE, 0xF5, 0xFB) : T("CritSoftBrush", 0xFD, 0xF0, 0xEF);
            if (n.Role == "RECEIVER") { border = P(Faint, 1.2); fill = Content; }
            dc.DrawRoundedRectangle(fill, border, box, 5, 5);
            if (i < nodes.Count - 1) dc.DrawLine(wire, new Point(box.Right, y + boxH / 2), new Point(box.Right + gap, y + boxH / 2));
            dc.DrawText(Text(n.Role, 8, n.Ok || n.Role == "RECEIVER" ? Faint : Crit, Sans, boxW - 24), new Point(x + 6, y + 3));
            if (n.Role != "RECEIVER") Glyph(dc, n.Ok ? "Check" : "Cross", new Point(box.Right - 16, y + 3), 11, n.Ok ? Good : Crit);
            dc.DrawText(Text(n.Name, 10, Text_, SansBold, boxW - 12), new Point(x + 6, y + 15));
            if (n.Detail.Length > 0 && boxH >= 44) dc.DrawText(Text(n.Detail, 8.5, n.Ok ? Dim : Crit, Sans, boxW - 12), new Point(x + 6, y + 30));
            _hits.Add((box, n.Tip.Length > 0 ? n.Tip : n.Name));
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);
        var hit = _hits.FindIndex(x => x.Area.Contains(p));
        var tip = hit >= 0 ? _hits[hit].Tip : null;
        if (!Equals(ToolTip, tip)) ToolTip = tip;
    }

    protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); ToolTip = null; }
}
