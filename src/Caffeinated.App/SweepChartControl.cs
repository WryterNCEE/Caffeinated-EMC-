using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Caffeinated.Core;

namespace Caffeinated.App;

/// <summary>The quantity that a chart plots on its Y axis (X is always log-frequency).</summary>
public enum ChartMetric
{
    ForwardW,     // measured forward power; an expected overlay is available
    ReflectedW,   // reflected power
    SetLevelDbm,  // the generator level as set
    DeltaDb,      // 10·log10(measured/expected) — deviation from the cal expectation
    FieldVm,      // field strength of the witness probe, V/m — the target level is the reference line
    FieldDeltaDb, // 20·log10(field/target) — the result of the commanded level in the chamber
    GainDb        // chain gain from a gain survey, dB — the shape of the real chain
}

/// <summary>
/// A lightweight sweep chart with no dependencies (design-plan §7.2 — written by hand, no OxyPlot,
/// to keep zero third-party deps for the offline, 17025 and inspectability reasons).
/// Log-frequency X axis; <see cref="Metric"/> selects the Y quantity. Optional
/// dashed reference: the cal expectation (ForwardW) or the 0 dB line (DeltaDb).
/// The verdict gives the colour of each measured point.
/// </summary>
public sealed class SweepChartControl : Control
{
    public static readonly DependencyProperty SamplesProperty =
        DependencyProperty.Register(nameof(Samples), typeof(IEnumerable<SweepSample>), typeof(SweepChartControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnSamplesChanged));

    public static readonly DependencyProperty MetricProperty =
        DependencyProperty.Register(nameof(Metric), typeof(ChartMetric), typeof(SweepChartControl),
            new FrameworkPropertyMetadata(ChartMetric.ForwardW, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowExpectedProperty =
        DependencyProperty.Register(nameof(ShowExpected), typeof(bool), typeof(SweepChartControl),
            new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public IEnumerable<SweepSample>? Samples
    {
        get => (IEnumerable<SweepSample>?)GetValue(SamplesProperty);
        set => SetValue(SamplesProperty, value);
    }

    public ChartMetric Metric
    {
        get => (ChartMetric)GetValue(MetricProperty);
        set => SetValue(MetricProperty, value);
    }

    public bool ShowExpected
    {
        get => (bool)GetValue(ShowExpectedProperty);
        set => SetValue(ShowExpectedProperty, value);
    }

    private static readonly Typeface Face = new("Consolas");

    // the palette is the palette of the theme, read during the draw, so that a theme change paints the chart again in the new colours
    private Brush AxisBrush => B("ChartAxisBrush", Color.FromRgb(0x8C, 0x97, 0xA6));
    private Pen GridPen => Frozen(new Pen(B("ChartGridBrush", Color.FromRgb(0xE4, 0xE9, 0xEF)), 1));
    private Pen ExpectedPen => Frozen(new Pen(B("ChartAxisBrush", Color.FromRgb(0x8C, 0x97, 0xA6)), 1.2) { DashStyle = DashStyles.Dash });
    private Pen MeasuredPen => Frozen(new Pen(B("ChartLineBrush", Color.FromRgb(0x1F, 0x6F, 0xB2)), 1.6));
    private Brush PassBrush => B("GoodBrush", Color.FromRgb(0x1E, 0x9E, 0x5A));
    private Brush WarnBrush => B("WarnBrush", Color.FromRgb(0xB9, 0x78, 0x00));
    private Brush CritBrush => B("CritBrush", Color.FromRgb(0xC9, 0x3B, 0x36));
    private static Pen Frozen(Pen p) { p.Freeze(); return p; }

    /// <summary>Drawn for paper: the fallback (light) colours, independent of the theme — a PNG for a report.</summary>
    public bool ForPrint { get; set; }

    private Brush B(string key, Color fallback)
    {
        if (!ForPrint) return ThemeManager.BrushOf(key, fallback);
        var b = new SolidColorBrush(fallback); b.Freeze(); return b;
    }

    public SweepChartControl()
    {
        ClipToBounds = true;
        Loaded += (_, _) => ThemeManager.Changed += InvalidateVisual;
        Unloaded += (_, _) => ThemeManager.Changed -= InvalidateVisual;
    }

    private static void OnSamplesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var chart = (SweepChartControl)d;
        if (e.OldValue is INotifyCollectionChanged oldC) oldC.CollectionChanged -= chart.OnCollectionChanged;
        if (e.NewValue is INotifyCollectionChanged newC) newC.CollectionChanged += chart.OnCollectionChanged;
        chart.InvalidateVisual();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => InvalidateVisual();

    private double MeasuredOf(SweepSample s) => Metric switch
    {
        ChartMetric.ForwardW => s.MeasuredW,
        ChartMetric.ReflectedW => s.ReflectedW,
        ChartMetric.SetLevelDbm => s.SetLevelDbm,
        // a point where the probe had no reading is NaN here and is not drawn —
        // never plotted at zero, because zero looks the same as a dead field
        ChartMetric.FieldVm => s.FieldVm ?? double.NaN,
        ChartMetric.FieldDeltaDb => s.FieldVm is > 0 && s.TargetVm > 0 ? 20 * Math.Log10(s.FieldVm.Value / s.TargetVm) : double.NaN,
        ChartMetric.GainDb => s.GainDb ?? double.NaN,
        _ => s.MeasuredW > 0 && s.ExpectedW > 0 ? 10 * Math.Log10(s.MeasuredW / s.ExpectedW) : double.NaN
    };

    /// <summary>The value of the dashed reference series, or NaN if the metric has none.</summary>
    private double ExpectedOf(SweepSample s) => Metric switch
    {
        ChartMetric.ForwardW => s.ExpectedW,
        ChartMetric.DeltaDb => 0,
        ChartMetric.FieldVm => s.TargetVm > 0 ? s.TargetVm : double.NaN,
        ChartMetric.FieldDeltaDb => 0,
        _ => double.NaN
    };

    private string Unit => Metric switch
    {
        ChartMetric.ForwardW or ChartMetric.ReflectedW => "W",
        ChartMetric.SetLevelDbm => "dBm",
        ChartMetric.FieldVm => "V/m",
        _ => "dB"
    };

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        dc.DrawRectangle(B("ChartBackgroundBrush", Colors.White), null, new Rect(0, 0, w, h));
        if (w < 60 || h < 40) return;

        const double left = 58, right = 12, top = 10, bottom = 26;
        var plotW = w - left - right;
        var plotH = h - top - bottom;
        if (plotW <= 0 || plotH <= 0) return;

        var samples = ((Samples as IReadOnlyList<SweepSample>) ?? Samples?.ToList())
            ?.Where(s => !double.IsNaN(MeasuredOf(s))).ToList();

        // Frequency (X, log) domain — practical defaults before the first data comes
        double fMin = 80e6, fMax = 1e9, yMin = 0, yMax = 10;
        if (samples is { Count: > 0 })
        {
            fMin = samples.Min(s => s.FrequencyHz);
            fMax = samples.Max(s => s.FrequencyHz);
            if (fMax <= fMin) fMax = fMin * 1.1;

            var values = samples.Select(MeasuredOf).ToList();
            if (ShowExpected) values.AddRange(samples.Select(ExpectedOf).Where(v => !double.IsNaN(v)));
            yMin = values.Min(); yMax = values.Max();
            var floorsAtZero = Metric is ChartMetric.ForwardW or ChartMetric.ReflectedW or ChartMetric.FieldVm;
            if (floorsAtZero) yMin = 0; // the axis minimum for power and field is zero
            var pad = Math.Max((yMax - yMin) * 0.12, 0.5);
            yMax += pad;
            if (!floorsAtZero) yMin -= pad;
        }

        double X(double hz) => left + (Math.Log10(hz) - Math.Log10(fMin)) / (Math.Log10(fMax) - Math.Log10(fMin)) * plotW;
        double Y(double v) => top + plotH - (v - yMin) / (yMax - yMin) * plotH;

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        FormattedText Label(string s) => new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, 9.5, AxisBrush, dpi);

        // Y gridlines + labels — fewer divisions on short charts so that labels never overlap
        var span = yMax - yMin;
        var yFmt = span >= 20 ? "F0" : span >= 2 ? "F1" : "F2";
        var divisions = plotH >= 160 ? 4 : plotH >= 70 ? 2 : 1;
        for (var i = 0; i <= divisions; i++)
        {
            var val = yMin + span * i / divisions;
            var y = Y(val);
            dc.DrawLine(GridPen, new Point(left, y), new Point(left + plotW, y));
            var t = Label($"{val.ToString(yFmt, CultureInfo.InvariantCulture)} {Unit}");
            dc.DrawText(t, new Point(left - t.Width - 6, y - t.Height / 2));
        }

        // X gridlines + labels (1/2/5 ticks across the log axis)
        foreach (var hz in DecadeTicks(fMin, fMax))
        {
            var x = X(hz);
            dc.DrawLine(GridPen, new Point(x, top), new Point(x, top + plotH));
            var t = Label(FreqLabel(hz));
            dc.DrawText(t, new Point(x - t.Width / 2, top + plotH + 5));
        }

        if (samples is not { Count: > 0 })
        {
            var hint = Label("Do a test to plot this metric against frequency");
            dc.DrawText(hint, new Point(left + (plotW - hint.Width) / 2, top + plotH / 2));
            return;
        }

        // dashed reference (cal expectation / 0 dB), if the metric has one
        if (ShowExpected && !double.IsNaN(ExpectedOf(samples[0])))
            dc.DrawGeometry(null, ExpectedPen, Polyline(samples, ExpectedOf, X, Y));

        // measured line + points with the colour of the verdict, with emphasis on the latest point
        dc.DrawGeometry(null, MeasuredPen, Polyline(samples, MeasuredOf, X, Y));
        for (var i = 0; i < samples.Count; i++)
        {
            var s = samples[i];
            var brush = s.Verdict switch
            {
                PointVerdict.Pass => PassBrush,
                PointVerdict.Degraded => WarnBrush,
                _ => CritBrush
            };
            var last = i == samples.Count - 1;
            dc.DrawEllipse(brush, null, new Point(X(s.FrequencyHz), Y(MeasuredOf(s))), last ? 4 : 2.2, last ? 4 : 2.2);
        }
    }

    private static StreamGeometry Polyline(
        IReadOnlyList<SweepSample> samples, Func<SweepSample, double> value,
        Func<double, double> x, Func<double, double> y)
    {
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(new Point(x(samples[0].FrequencyHz), y(value(samples[0]))), false, false);
            for (var i = 1; i < samples.Count; i++)
                g.LineTo(new Point(x(samples[i].FrequencyHz), y(value(samples[i]))), true, false);
        }
        geo.Freeze();
        return geo;
    }

    private static IEnumerable<double> DecadeTicks(double fMin, double fMax)
    {
        var start = Math.Pow(10, Math.Floor(Math.Log10(fMin)));
        for (var d = start; d <= fMax * 1.0000001; d *= 10)
            foreach (var m in new[] { 1.0, 2.0, 5.0 })
            {
                var hz = d * m;
                if (hz >= fMin && hz <= fMax) yield return hz;
            }
    }

    private static string FreqLabel(double hz) =>
        hz >= 1e9 ? $"{hz / 1e9:0.#} GHz" : hz >= 1e6 ? $"{hz / 1e6:0.#} MHz" : $"{hz / 1e3:0.#} kHz";
}
