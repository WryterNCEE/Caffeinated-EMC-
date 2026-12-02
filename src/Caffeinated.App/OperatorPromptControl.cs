using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Caffeinated.App;

/// <summary>
/// Draws what the program asks the operator to set between positions of a radiated sweep: the antenna with its
/// polarisation (vertical or horizontal, from the "/ V" or "/ H" of the position), the band that it will radiate,
/// and the EUT with the name of the position on the face that points to the antenna. The control invents no
/// geometry: it names the face as the template names it. The procedure of the lab says which side of the EUT that
/// is. Each mark is also written as text.
/// </summary>
public sealed class OperatorPromptControl : Control
{
    public static readonly DependencyProperty PositionProperty =
        DependencyProperty.Register(nameof(Position), typeof(string), typeof(OperatorPromptControl),
            new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));
    public string Position { get => (string)GetValue(PositionProperty); set => SetValue(PositionProperty, value); }

    public static readonly DependencyProperty BandProperty =
        DependencyProperty.Register(nameof(Band), typeof(string), typeof(OperatorPromptControl),
            new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));
    /// <summary>"80–230 MHz · seg-80-230M".</summary>
    public string Band { get => (string)GetValue(BandProperty); set => SetValue(BandProperty, value); }

    public OperatorPromptControl()
    {
        ClipToBounds = true;
        Loaded += (_, _) => ThemeManager.Changed += InvalidateVisual;
        Unloaded += (_, _) => ThemeManager.Changed -= InvalidateVisual;
    }

    /// <summary>The polarisation of the position as the plan reads it: the part after the last "/" is H for horizontal, and all other values are vertical.</summary>
    public static bool IsHorizontal(string position) => position.Split('/').Last().Trim().Equals("H", StringComparison.OrdinalIgnoreCase);

    /// <summary>The face as the template names it, without the polarisation: "Face 2 / V" → "Face 2".</summary>
    public static string FaceOf(string position)
    {
        var slash = position.LastIndexOf('/');
        var face = slash > 0 ? position[..slash].Trim() : position.Trim();
        return face.Length > 0 ? face : position.Trim();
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

    private static Pen P(Brush brush, double thickness, DashStyle? dash = null)
    {
        var pen = new Pen(brush, thickness) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (dash is not null) pen.DashStyle = dash;
        pen.Freeze();
        return pen;
    }

    private FormattedText Text(string s, double size, Brush brush, Typeface face, double dpi, double maxWidth = 0)
    {
        var t = new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size, brush, dpi);
        if (maxWidth > 0) { t.MaxTextWidth = maxWidth; t.MaxLineCount = 1; t.Trimming = TextTrimming.CharacterEllipsis; }
        return t;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 120 || h < 60) return;
        var text = T("TextBrush", 0x1D, 0x25, 0x30);
        var dim = T("TextDimBrush", 0x5B, 0x68, 0x79);
        var faint = T("TextFaintBrush", 0x8C, 0x97, 0xA6);
        var line = T("LineBrush", 0x9A, 0xA4, 0xB2);
        var panel = T("PanelBrush", 0xF5, 0xF7, 0xF9);
        var accent = T("AccentBrush", 0x1F, 0x6F, 0xB2);
        var accentSoft = T("AccentSoftBrush", 0xD6, 0xE6, 0xF5);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var position = Position ?? "";
        if (position.Length == 0)
        {
            var none = Text("This prompt has no position name.", 11, faint, Sans, dpi);
            dc.DrawText(none, new Point((w - none.Width) / 2, (h - none.Height) / 2));
            return;
        }
        var horizontal = IsHorizontal(position);
        var face = FaceOf(position);
        var midY = h * 0.5;

        // ── the antenna: a mast with its element vertical or horizontal ──
        var antX = 36.0;
        dc.DrawLine(P(line, 2), new Point(antX, midY + 26), new Point(antX, midY + 6));          // mast
        dc.DrawLine(P(line, 2), new Point(antX - 10, midY + 26), new Point(antX + 10, midY + 26)); // base
        if (horizontal) dc.DrawLine(P(accent, 3), new Point(antX - 22, midY + 2), new Point(antX + 22, midY + 2));
        else dc.DrawLine(P(accent, 3), new Point(antX, midY - 24), new Point(antX, midY + 6));
        var polText = Text(horizontal ? "antenna · HORIZONTAL" : "antenna · VERTICAL", 9.5, text, SansBold, dpi, 120);
        dc.DrawText(polText, new Point(Math.Max(2, antX - polText.Width / 2), midY + 32));

        // ── the radiated path: a dashed arrow with the band on it ──
        var eutX = w - 118;
        var fromX = antX + 30;
        var toX = eutX - 10;
        dc.DrawLine(P(faint, 1.2, DashStyles.Dash), new Point(fromX, midY), new Point(toX, midY));
        var head = new StreamGeometry();
        using (var g = head.Open())
        {
            g.BeginFigure(new Point(toX, midY), true, true);
            g.LineTo(new Point(toX - 8, midY - 5), true, false);
            g.LineTo(new Point(toX - 8, midY + 5), true, false);
        }
        head.Freeze();
        dc.DrawGeometry(faint, null, head);
        if (Band is { Length: > 0 } band)
        {
            var bandText = Text(band, 9.5, dim, Sans, dpi, toX - fromX - 8);
            dc.DrawText(bandText, new Point(fromX + (toX - fromX - bandText.Width) / 2, midY - 8 - bandText.Height));
        }
        var rfText = Text("RF off until you confirm", 9, faint, Sans, dpi, toX - fromX - 8);
        dc.DrawText(rfText, new Point(fromX + (toX - fromX - rfText.Width) / 2, midY + 6));

        // ── the EUT: a box, the named face toward the antenna ──
        var boxW = 78.0;
        var boxH = 58.0;
        var depth = 16.0;
        var top = midY - boxH / 2;
        var front = new Rect(eutX, top, boxW, boxH);
        // the top and the side of the box, drawn first so that the front is on them
        var topFace = new StreamGeometry();
        using (var g = topFace.Open())
        {
            g.BeginFigure(new Point(eutX, top), true, true);
            g.LineTo(new Point(eutX + depth, top - depth), true, false);
            g.LineTo(new Point(eutX + boxW + depth, top - depth), true, false);
            g.LineTo(new Point(eutX + boxW, top), true, false);
        }
        topFace.Freeze();
        var sideFace = new StreamGeometry();
        using (var g = sideFace.Open())
        {
            g.BeginFigure(new Point(eutX + boxW, top), true, true);
            g.LineTo(new Point(eutX + boxW + depth, top - depth), true, false);
            g.LineTo(new Point(eutX + boxW + depth, top + boxH - depth), true, false);
            g.LineTo(new Point(eutX + boxW, top + boxH), true, false);
        }
        sideFace.Freeze();
        dc.DrawGeometry(panel, P(line, 1), topFace);
        dc.DrawGeometry(panel, P(line, 1), sideFace);
        dc.DrawRectangle(accentSoft, P(accent, 1.5), front);
        var faceText = Text(face, 10.5, text, SansBold, dpi, boxW - 8);
        dc.DrawText(faceText, new Point(eutX + (boxW - faceText.Width) / 2, top + (boxH - faceText.Height) / 2));
        var eutText = Text("EUT", 9, dim, Sans, dpi);
        dc.DrawText(eutText, new Point(eutX + depth + (boxW - eutText.Width) / 2, top - depth - eutText.Height - 2));
        var toward = Text("this face toward the antenna", 8.5, faint, Sans, dpi, boxW + depth + 30);
        dc.DrawText(toward, new Point(Math.Min(eutX + (boxW - toward.Width) / 2, w - toward.Width - 2), top + boxH + 6));
    }
}
