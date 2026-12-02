using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Caffeinated.Core;
using Caffeinated.Engine;

namespace Caffeinated.App;

/// <summary>
/// Draws where a radiated sweep is. The bands are on a log
/// frequency line, with the completed points shaded and the current point marked. The positions are a row, with the
/// current position lit and the completed positions ticked. The stage of the point (RF off / verifying CW /
/// dwelling with the signal) shows with the dwell as a bar, and with the word of the EUT monitors. Each mark is also
/// written as text, so that colour is never the only carrier.
/// </summary>
public sealed class SweepPositionControl : Control
{
    public static readonly DependencyProperty LayoutProperty =
        DependencyProperty.Register(nameof(Layout), typeof(SweepLayout), typeof(SweepPositionControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public SweepLayout? Layout { get => (SweepLayout?)GetValue(LayoutProperty); set => SetValue(LayoutProperty, value); }

    public static readonly DependencyProperty PositionProperty =
        DependencyProperty.Register(nameof(Position), typeof(SweepPosition), typeof(SweepPositionControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public SweepPosition? Position { get => (SweepPosition?)GetValue(PositionProperty); set => SetValue(PositionProperty, value); }

    public SweepPositionControl()
    {
        ClipToBounds = true;
        Loaded += (_, _) => ThemeManager.Changed += InvalidateVisual;
        Unloaded += (_, _) => ThemeManager.Changed -= InvalidateVisual;
    }

    private static readonly Typeface Sans = new("Segoe UI");
    private static readonly Typeface SansBold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private Brush T(string key, byte r, byte g, byte b)
    {
        if (TryFindResource(key) is Brush brush) return brush;
        var fallback = new SolidColorBrush(Color.FromRgb(r, g, b));
        fallback.Freeze();
        return fallback;
    }

    private static Pen P(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        return pen;
    }

    private FormattedText Text(string s, double size, Brush brush, Typeface face, double dpi, double maxWidth = 0)
    {
        var t = new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size, brush, dpi);
        if (maxWidth > 0) { t.MaxTextWidth = maxWidth; t.MaxLineCount = 1; t.Trimming = TextTrimming.CharacterEllipsis; }
        return t;
    }

    private static string Mhz(double hz) => hz >= 1e9 ? (hz / 1e9).ToString("0.#", CultureInfo.CurrentCulture) + " GHz"
                                                     : (hz / 1e6).ToString("0.#", CultureInfo.CurrentCulture) + " MHz";

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 60 || h < 40) return;
        var layout = Layout;
        var pos = Position;
        var text = T("TextBrush", 0x1D, 0x25, 0x30);
        var dim = T("TextDimBrush", 0x5B, 0x68, 0x79);
        var faint = T("TextFaintBrush", 0x8C, 0x97, 0xA6);
        var line = T("LineBrush", 0x9A, 0xA4, 0xB2);
        var panel = T("PanelBrush", 0xF5, 0xF7, 0xF9);
        var accent = T("AccentBrush", 0x1F, 0x6F, 0xB2);
        var accentSoft = T("AccentSoftBrush", 0xD6, 0xE6, 0xF5);
        var good = T("GoodBrush", 0x1E, 0x9E, 0x5A);
        var warn = T("WarnBrush", 0xB9, 0x78, 0x00);
        var crit = T("CritBrush", 0xC9, 0x3B, 0x36);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        if (layout is null || layout.Points.Count == 0)
        {
            var none = Text("No sweep is in progress.", 11, faint, Sans, dpi);
            dc.DrawText(none, new Point((w - none.Width) / 2, (h - none.Height) / 2));
            return;
        }

        // ── the frequency line: log scale over the sweep, one block per band, the points done shaded ──
        var left = 8.0;
        var right = w - 8.0;
        var lineY = 22.0;
        var lo = Math.Log10(Math.Max(layout.MinHz, 1));
        var hi = Math.Log10(Math.Max(layout.MaxHz, layout.MinHz * 1.0001));
        double X(double hz) => hi > lo ? left + (Math.Log10(Math.Max(hz, 1)) - lo) / (hi - lo) * (right - left) : left;

        dc.DrawLine(P(line, 1), new Point(left, lineY), new Point(right, lineY));
        foreach (var band in layout.Bands)
        {
            var x1 = X(band.StartHz);
            var x2 = Math.Max(X(band.StopHz), x1 + 6);
            var current = pos?.Point?.Segment == band.Name;
            dc.DrawRoundedRectangle(current ? accentSoft : panel, P(current ? accent : line, 1), new Rect(x1, lineY - 6, x2 - x1, 12), 3, 3);
            var label = Text($"{Mhz(band.StartHz)}–{Mhz(band.StopHz)}", 8.5, current ? text : dim, Sans, dpi, x2 - x1 - 4);
            if (label.Width < x2 - x1 - 4) dc.DrawText(label, new Point(x1 + (x2 - x1 - label.Width) / 2, lineY + 9));
        }
        // the completed points of the current position, as ticks on the line; the current point as a marker
        if (pos?.Point is { } p)
        {
            var doneCount = pos.Stage == PlaybackStage.Done ? pos.Index : pos.Index - 1;
            foreach (var pt in layout.Points.Take(Math.Max(doneCount, 0)).Where(x => x.Position == p.Position))
                dc.DrawLine(P(good, 1.5), new Point(X(pt.FrequencyHz), lineY - 4), new Point(X(pt.FrequencyHz), lineY + 4));
            var mx = X(p.FrequencyHz);
            var marker = new StreamGeometry();
            using (var g = marker.Open())
            {
                g.BeginFigure(new Point(mx, lineY - 8), true, true);
                g.LineTo(new Point(mx - 5, lineY - 16), true, false);
                g.LineTo(new Point(mx + 5, lineY - 16), true, false);
            }
            marker.Freeze();
            dc.DrawGeometry(accent, null, marker);
            var now = Text(Mhz(p.FrequencyHz), 9.5, text, SansBold, dpi);
            var nx = Math.Clamp(mx - now.Width / 2, left, right - now.Width);
            dc.DrawText(now, new Point(nx, 2));
        }

        // ── the positions: a row of chips, the one in hand lit, the ones done ticked ──
        var rowY = 44.0;
        var x = left;
        var chipH = 16.0;
        for (var i = 0; i < layout.Positions.Count; i++)
        {
            var name = layout.Positions[i];
            var state = pos is null ? 0 : i < pos.PositionIndex ? 2 : i == pos.PositionIndex ? 1 : 0;   // 0 to come, 1 current, 2 done
            var label = Text((state == 2 ? "✓ " : "") + name, 9, state == 1 ? text : dim, state == 1 ? SansBold : Sans, dpi, 110);
            var cw = label.Width + 10;
            if (x + cw > right) break;
            dc.DrawRoundedRectangle(state == 1 ? accentSoft : panel, P(state == 1 ? accent : state == 2 ? good : line, 1), new Rect(x, rowY, cw, chipH), 4, 4);
            dc.DrawText(label, new Point(x + 5, rowY + (chipH - label.Height) / 2));
            x += cw + 4;
        }
        if (layout.Positions.Count == 0 || pos is null) return;

        // ── the stage of the point: RF off / CW verify / the dwell as a bar with the signal named ──
        var stageY = rowY + chipH + 8;
        var barW = Math.Min(140.0, right - left - 4);
        var rfOn = pos.Stage is PlaybackStage.Verifying or PlaybackStage.Levelling or PlaybackStage.Dwelling or PlaybackStage.Judging;
        var rfText = Text(rfOn ? "RF ON" : "RF off", 9, rfOn ? warn : dim, SansBold, dpi);
        dc.DrawText(rfText, new Point(left, stageY));
        var stageLabel = pos.Stage switch
        {
            PlaybackStage.Prompt => "waiting for the operator",
            PlaybackStage.Setting => "setting",
            PlaybackStage.Verifying => "verifying CW",
            PlaybackStage.Levelling => "levelling",
            PlaybackStage.Dwelling => "dwell · " + pos.Signal,
            PlaybackStage.Judging => "end reading",
            _ => "recorded"
        };
        var st = Text(stageLabel, 9, text, Sans, dpi, right - left - 50);
        dc.DrawText(st, new Point(left + rfText.Width + 8, stageY));
        var barY = stageY + rfText.Height + 4;
        if (barY + 8 <= h)
        {
            dc.DrawRoundedRectangle(panel, P(line, 1), new Rect(left, barY, barW, 7), 3, 3);
            if (pos.Stage == PlaybackStage.Dwelling && pos.DwellFraction > 0)
                dc.DrawRoundedRectangle(accent, null, new Rect(left, barY, Math.Max(2, barW * Math.Clamp(pos.DwellFraction, 0, 1)), 7), 3, 3);
            else if (pos.Stage is PlaybackStage.Judging or PlaybackStage.Done)
                dc.DrawRoundedRectangle(good, null, new Rect(left, barY, barW, 7), 3, 3);
            var dwellText = Text("dwell", 8.5, faint, Sans, dpi);
            dc.DrawText(dwellText, new Point(left + barW + 6, barY - 3));
            // the word of the EUT, where there is one
            if (pos.Eut != EutVerdict.NotMonitored)
            {
                var brush = pos.Eut switch { EutVerdict.Ok => good, EutVerdict.Fail => crit, EutVerdict.Degraded => warn, _ => dim };
                var eutText = Text($"EUT {pos.Eut}", 9, brush, SansBold, dpi);
                dc.DrawText(eutText, new Point(right - eutText.Width, barY - 4));
            }
        }
    }
}
