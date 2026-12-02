using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Caffeinated.Engine;

namespace Caffeinated.App;

/// <summary>A click on a box or a switch symbol of the picture, with the position of the click (control coordinates).</summary>
public sealed class SignalPathPartEventArgs : EventArgs
{
    public SignalPathPartEventArgs(SignalPathPart part, Point position) { Part = part; Position = position; }
    public SignalPathPart Part { get; }
    public Point Position { get; }
}

/// <summary>
/// Draws a <see cref="SignalPathView"/>: generator → switch → amplifier → switch → antenna, the
/// forward and reflected taps down to the power meter, the field probe across the chamber, and
/// the switch unit with the exact bytes that it will get. This is the picture that the Hardware
/// Setup dialog of EMC32 shows, and the immunity team already reads a rack in this way.
///
/// Hand-rendered, the same as <see cref="SweepChartControl"/> (no third-party deps). It only
/// draws: each name, state and byte comes from the view, and the same code that a run uses
/// composes the view. Colour is never the only carrier: an unbound box says "not bound", and a
/// problem is also written below. Thus the picture stays readable in a greyscale printout in a
/// test report.
/// </summary>
public sealed class SignalPathDiagramControl : Control
{
    public static readonly DependencyProperty ViewProperty =
        DependencyProperty.Register(nameof(View), typeof(SignalPathView), typeof(SignalPathDiagramControl),
            new FrameworkPropertyMetadata(null,
                FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure));

    public SignalPathView? View
    {
        get => (SignalPathView?)GetValue(ViewProperty);
        set => SetValue(ViewProperty, value);
    }

    /// <summary>True (the default): boxes and switches are click targets and raise <see cref="PartClicked"/>.</summary>
    public static readonly DependencyProperty IsInteractiveProperty =
        DependencyProperty.Register(nameof(IsInteractive), typeof(bool), typeof(SignalPathDiagramControl),
            new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public bool IsInteractive
    {
        get => (bool)GetValue(IsInteractiveProperty);
        set => SetValue(IsInteractiveProperty, value);
    }

    /// <summary>A box or a switch symbol was clicked. The window decides what to offer; this control only draws.</summary>
    public event EventHandler<SignalPathPartEventArgs>? PartClicked;

    // click targets, recorded during the draw; the target at the pointer gets an outline and the hand cursor
    private readonly List<(Rect Area, SignalPathPart Part, string Detail)> _hits = new();
    private SignalPathPart? _hover;

    private int HitAt(Point p) => _hits.FindIndex(h => h.Area.Contains(p));

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!IsInteractive || View is null) return;
        var index = HitAt(e.GetPosition(this));
        var part = index >= 0 ? _hits[index].Part : (SignalPathPart?)null;
        Cursor = part is null ? Cursors.Arrow : Cursors.Hand;
        if (part != _hover) { _hover = part; ToolTip = index >= 0 && _hits[index].Detail.Length > 0 ? _hits[index].Detail : null; InvalidateVisual(); }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover is null) return;
        _hover = null;
        ToolTip = null;
        Cursor = Cursors.Arrow;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!IsInteractive || View is null) return;
        var p = e.GetPosition(this);
        var index = HitAt(p);
        if (index >= 0) PartClicked?.Invoke(this, new SignalPathPartEventArgs(_hits[index].Part, p));
    }

    private static readonly Typeface Sans = new("Segoe UI");
    private static readonly Typeface SansBold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface Mono = new("Consolas");

    // each colour is a theme token, resolved during the draw; a theme change paints the control again
    private static Brush T(string key, byte r, byte g, byte b) => ThemeManager.BrushOf(key, Color.FromRgb(r, g, b));
    private Brush TextBrush => T("TextBrush", 0x22, 0x2B, 0x36);
    private Brush FaintBrush => T("TextDimBrush", 0x6B, 0x77, 0x85);
    private Brush CritBrush => T("CritBrush", 0xC9, 0x3B, 0x36);
    private Pen WirePen => FrozenPen(T("WireBrush", 0x4A, 0x55, 0x63), 1.6);
    private Pen IdleWirePen => FrozenPen(T("WireIdleBrush", 0xB4, 0xBD, 0xC8), 1.4);
    private Pen FieldPen => FrozenPen(T("WireBrush", 0x4A, 0x55, 0x63), 1.4, DashStyles.Dot);
    private Pen IdleFieldPen => FrozenPen(T("WireIdleBrush", 0xB4, 0xBD, 0xC8), 1.2, DashStyles.Dot);

    private sealed record Look(Brush Fill, Pen Border, Brush Text, string Word);

    private Dictionary<PathNodeState, Look> Looks => new()
    {
        [PathNodeState.Bound] = new(T("AccentSoftBrush", 0xEE, 0xF5, 0xFB), FrozenPen(T("AccentBrush", 0x1F, 0x6F, 0xB2), 1.5), TextBrush, "physical"),
        [PathNodeState.Virtual] = new(T("VirtualSoftBrush", 0xF3, 0xF1, 0xFA), FrozenPen(T("VirtualBrush", 0x6F, 0x62, 0xB0), 1.5, DashStyles.Dash), TextBrush, "virtual"),
        [PathNodeState.Unbound] = new(T("WarnSoftBrush", 0xFF, 0xF8, 0xE8), FrozenPen(T("WarnBrush", 0xB9, 0x78, 0x00), 1.5, DashStyles.Dash), TextBrush, "not bound"),
        [PathNodeState.Passive] = new(T("ContentBrush", 0xFF, 0xFF, 0xFF), FrozenPen(T("TextFaintBrush", 0x8C, 0x97, 0xA6), 1.3), TextBrush, "passive"),
        [PathNodeState.NotUsed] = new(T("ContentBrush", 0xFF, 0xFF, 0xFF), FrozenPen(T("LineBrush", 0xC2, 0xCA, 0xD3), 1.2, DashStyles.Dash), FaintBrush, "not used"),
        [PathNodeState.Problem] = new(T("CritSoftBrush", 0xFD, 0xF0, 0xEF), FrozenPen(CritBrush, 2.0), TextBrush, "problem")
    };

    // a box has a caption, a name and a maximum of TWO lines of detail: at a real window width, the
    // limit of the amplifier wraps and does not lose its watt figure, which is the value printed on the amp
    private const double Margin_ = 14, BoxH = 72, TopY = 22, ElbowY = TopY + BoxH + 16, TapSwitchY = ElbowY + 22,
        MeterY = TapSwitchY + 22, UnitY = MeterY + BoxH + 16, UnitH = 50, LineH = 15;

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static Pen FrozenPen(Brush brush, double thickness, DashStyle? dash = null)
    {
        var pen = new Pen(brush, thickness) { LineJoin = PenLineJoin.Round };
        if (dash is not null) pen.DashStyle = dash;
        pen.Freeze();
        return pen;
    }

    public SignalPathDiagramControl()
    {
        ClipToBounds = true;
        SnapsToDevicePixels = true;
        Loaded += (_, _) => ThemeManager.Changed += InvalidateVisual;
        Unloaded += (_, _) => ThemeManager.Changed -= InvalidateVisual;
    }

    private int ExtraLines => View is null ? 0 : View.Problems.Count + (View.Unplaced.Count > 0 ? 1 : 0);

    protected override Size MeasureOverride(Size constraint)
    {
        var width = double.IsInfinity(constraint.Width) ? 760 : constraint.Width;
        return new Size(width, UnitY + UnitH + 10 + ExtraLines * LineH + 20);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        dc.DrawRectangle(T("ChartBackgroundBrush", 0xFF, 0xFF, 0xFF), null, new Rect(0, 0, w, ActualHeight));
        var view = View;
        var Looks = this.Looks;
        _hits.Clear();
        if (w < 320) return;

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        FormattedText Text(string s, double size, Brush brush, Typeface face, double maxWidth, int lines = 1)
        {
            var t = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, brush, dpi)
            {
                MaxLineCount = lines,
                Trimming = TextTrimming.CharacterEllipsis
            };
            t.MaxTextWidth = Math.Max(20, maxWidth);
            return t;
        }

        if (view is null)
        {
            var hint = Text("No hardware setup is selected. Select one on the left, or click ＋ New to start one.", 12, FaintBrush, Sans, w - 40);
            dc.DrawText(hint, new Point((w - hint.Width) / 2, 60));
            return;
        }

        // four boxes across, two switched links and the air gap between them. The links are the
        // wide part: a path name ("SMLnew-150W1000M3") must fit BETWEEN two boxes, never over one
        var usable = w - 2 * Margin_;
        var bw = usable / 6.8;
        var lw = bw * 1.1;
        var gap = bw * 0.6;
        var genX = Margin_;
        var ampX = genX + bw + lw;
        var antX = ampX + bw + lw;
        var probeX = antX + bw + gap;
        var midY = TopY + BoxH / 2;

        void Box(PathNode node, double x, double y, double width, SignalPathPart part)
        {
            var look = Looks[node.State];
            _hits.Add((new Rect(x, y, width, BoxH), part, node.Detail));
            dc.DrawRoundedRectangle(look.Fill, look.Border, new Rect(x, y, width, BoxH), 5, 5);
            var caption = node.State is PathNodeState.Bound or PathNodeState.Passive ? node.Caption : $"{node.Caption} · {look.Word}";
            dc.DrawText(Text(caption, 9, node.State == PathNodeState.Problem ? CritBrush : FaintBrush, Sans, width - 14), new Point(x + 7, y + 4));
            dc.DrawText(Text(node.Name, 12, look.Text, SansBold, width - 14), new Point(x + 7, y + 17));
            // what a bound part is (the limits of the amplifier, the role of the probe) and what is incorrect stay in
            // the box; what to do about an unbound or unused part ("click to choose one") is the tooltip of the box
            if (node.Detail.Length > 0 && node.State is PathNodeState.Bound or PathNodeState.Passive or PathNodeState.Problem)
                dc.DrawText(Text(node.Detail, 10, node.State == PathNodeState.Problem ? CritBrush : FaintBrush, Sans, width - 14, lines: 2), new Point(x + 7, y + 36));
        }

        // a switch symbol: the two contacts and the blade between them, closed
        void SwitchSymbol(PathSwitch sw, Point c)
        {
            var look = Looks[sw.State];
            dc.DrawEllipse(look.Fill, look.Border, c, 10, 10);
            dc.DrawEllipse(look.Border.Brush, null, new Point(c.X - 5, c.Y + 3), 1.8, 1.8);
            dc.DrawEllipse(look.Border.Brush, null, new Point(c.X + 5, c.Y - 3), 1.8, 1.8);
            dc.DrawLine(look.Border, new Point(c.X - 5, c.Y + 3), new Point(c.X + 5, c.Y - 3));
        }

        void HorizontalLink(PathSwitch? sw, double x1, double x2, SignalPathPart part)
        {
            var routed = sw is not null;
            _hits.Add((new Rect(x1, midY - 30, x2 - x1, 60), part, ""));
            dc.DrawLine(routed || !view.IsRouted ? WirePen : IdleWirePen, new Point(x1, midY), new Point(x2, midY));
            if (sw is null) return;
            var c = new Point((x1 + x2) / 2, midY);
            SwitchSymbol(sw, c);
            var span = x2 - x1 - 6;
            var name = Text(sw.PathName, 10, sw.State == PathNodeState.Problem ? CritBrush : TextBrush, SansBold, span);
            dc.DrawText(name, new Point(c.X - name.Width / 2, midY - 12 - name.Height));
            var below = sw.Note.Length > 0 ? sw.Note : sw.Relays;
            var relays = Text(below, 9.5, sw.Note.Length > 0 ? CritBrush : FaintBrush, Mono, span);
            dc.DrawText(relays, new Point(c.X - relays.Width / 2, midY + 12));
        }

        // ── top row: the RF line ──
        HorizontalLink(view.SourceToAmplifier, genX + bw, ampX, SignalPathPart.SourceToAmplifier);
        HorizontalLink(view.AmplifierToAntenna, ampX + bw, antX, SignalPathPart.AmplifierToAntenna);
        var witnessed = view.Probe.State is not PathNodeState.NotUsed;
        dc.DrawLine(witnessed ? FieldPen : IdleFieldPen, new Point(antX + bw, midY), new Point(probeX, midY));
        // the full text must fit in the gap: "radiated field" where there is room, "field" where there is not
        var air = Text("radiated field", 9.5, FaintBrush, Sans, 200);
        if (air.Width > gap - 4) air = Text("field", 9.5, FaintBrush, Sans, Math.Max(gap - 4, 10));
        dc.DrawText(air, new Point(antX + bw + (gap - air.Width) / 2, midY - 6 - air.Height));

        Box(view.Generator, genX, TopY, bw, SignalPathPart.Generator);
        Box(view.Amplifier, ampX, TopY, bw, SignalPathPart.Amplifier);
        Box(view.Antenna, antX, TopY, bw, SignalPathPart.Antenna);
        Box(view.Probe, probeX, TopY, bw, SignalPathPart.Probe);

        // ── the coupler taps, down to the meter ──
        var ampCx = ampX + bw / 2;
        var fwdBoxX = ampCx - bw - 8;
        var reflBoxX = ampCx + 8;

        void Tap(PathSwitch? sw, PathNode meter, double fromX, double boxX, bool textOnLeft, string label, SignalPathPart part)
        {
            var live = meter.State is not PathNodeState.NotUsed;
            var pen = live ? WirePen : IdleWirePen;
            var toX = boxX + bw / 2;
            dc.DrawLine(pen, new Point(fromX, TopY + BoxH), new Point(fromX, ElbowY));
            dc.DrawLine(pen, new Point(fromX, ElbowY), new Point(toX, ElbowY));
            dc.DrawLine(pen, new Point(toX, ElbowY), new Point(toX, MeterY));

            var room = textOnLeft ? toX - 16 - Margin_ : w - Margin_ - (toX + 16);
            var first = Text(sw?.PathName ?? label, 10, sw?.State == PathNodeState.Problem ? CritBrush : sw is null ? FaintBrush : TextBrush,
                sw is null ? Sans : SansBold, room);
            var secondText = sw is null ? "" : sw.Note.Length > 0 ? sw.Note : sw.Relays;
            var second = Text(secondText, 9.5, sw?.Note.Length > 0 ? CritBrush : FaintBrush, Mono, room);
            double X(FormattedText t) => textOnLeft ? toX - 16 - t.Width : toX + 16;
            // the click target is the symbol and its two lines of text together
            var textW = Math.Max(first.Width, secondText.Length > 0 ? second.Width : 0);
            _hits.Add((textOnLeft ? new Rect(toX - 16 - textW - 4, TapSwitchY - 18, textW + 36, 36)
                                  : new Rect(toX - 16, TapSwitchY - 18, textW + 36, 36), part, ""));
            // two lines are one on each side of the centre of the symbol; one line only is centred on it
            var firstY = secondText.Length > 0 ? TapSwitchY - first.Height : TapSwitchY - first.Height / 2;
            dc.DrawText(first, new Point(X(first), firstY));
            if (secondText.Length > 0) dc.DrawText(second, new Point(X(second), TapSwitchY + 1));
            if (sw is not null) SwitchSymbol(sw, new Point(toX, TapSwitchY));
        }

        Tap(view.ForwardTap, view.ForwardMeter, ampCx - 14, fwdBoxX, textOnLeft: true, "forward coupler port", SignalPathPart.ForwardTap);
        Tap(view.ReflectedTap, view.ReflectedMeter, ampCx + 14, reflBoxX, textOnLeft: false, "reflected coupler port", SignalPathPart.ReflectedTap);
        Box(view.ForwardMeter, fwdBoxX, MeterY, bw, SignalPathPart.ForwardMeter);
        Box(view.ReflectedMeter, reflBoxX, MeterY, bw, SignalPathPart.ReflectedMeter);

        // ── the switch unit, and exactly what it will be sent ──
        var unitLook = Looks[view.SwitchUnit.State];
        _hits.Add((new Rect(Margin_, UnitY, usable, UnitH), SignalPathPart.SwitchUnit, view.SwitchUnit.Detail));
        dc.DrawRoundedRectangle(unitLook.Fill, unitLook.Border, new Rect(Margin_, UnitY, usable, UnitH), 5, 5);
        var leftW = Math.Min(usable * 0.42, 330);
        var unitCaption = view.SwitchUnit.State is PathNodeState.Bound ? view.SwitchUnit.Caption : $"{view.SwitchUnit.Caption} · {unitLook.Word}";
        dc.DrawText(Text(unitCaption, 9, view.SwitchUnit.State == PathNodeState.Problem ? CritBrush : FaintBrush, Sans, leftW), new Point(Margin_ + 7, UnitY + 4));
        dc.DrawText(Text(view.SwitchUnit.Name, 12, unitLook.Text, SansBold, leftW), new Point(Margin_ + 7, UnitY + 16));
        if (view.SwitchUnit.State is PathNodeState.Bound or PathNodeState.Passive or PathNodeState.Problem)
        dc.DrawText(Text(view.SwitchUnit.Detail, 10, view.SwitchUnit.State == PathNodeState.Problem ? CritBrush : FaintBrush, Sans,
            view.Commands.Length > 0 ? leftW : usable - 14), new Point(Margin_ + 7, UnitY + 33));
        if (view.Commands.Length > 0)
        {
            var rightX = Margin_ + leftW + 18;
            var rightW = usable - leftW - 26;
            dc.DrawText(Text("SENT AT RUN START, RF OFF", 9, FaintBrush, Sans, rightW), new Point(rightX, UnitY + 4));
            // two lines at a narrow window: each byte stays readable, none is trimmed to "…"
            dc.DrawText(Text(view.Commands, 11, TextBrush, Mono, rightW, lines: 2), new Point(rightX, UnitY + 16));
        }

        // ── anything the picture could not place, and everything a run would refuse over ──
        var y = UnitY + UnitH + 8;
        if (view.Unplaced.Count > 0)
        {
            var listed = string.Join("   ", view.Unplaced.Select(p => p.Relays.Length > 0 ? $"{p.PathName} ({p.Relays})" : $"{p.PathName} ({p.Note})"));
            dc.DrawText(Text("Also set by this route: " + listed, 10.5,
                view.Unplaced.Any(p => p.State == PathNodeState.Problem) ? CritBrush : FaintBrush, Sans, usable), new Point(Margin_, y));
            y += LineH;
        }
        foreach (var problem in view.Problems)
        {
            dc.DrawText(Text("✕ " + problem, 10.5, CritBrush, Sans, usable), new Point(Margin_, y));
            y += LineH;
        }

        // ── legend: the word beside each swatch, so the states read without colour ──
        var lx = Margin_;
        foreach (var state in new[] { PathNodeState.Bound, PathNodeState.Virtual, PathNodeState.Passive, PathNodeState.Unbound, PathNodeState.NotUsed, PathNodeState.Problem })
        {
            var look = Looks[state];
            dc.DrawRoundedRectangle(look.Fill, look.Border, new Rect(lx, y + 4, 14, 9), 2, 2);
            var word = Text(look.Word, 9.5, FaintBrush, Sans, 80);
            dc.DrawText(word, new Point(lx + 19, y + 2));
            lx += 19 + word.Width + 14;
        }

        // ── the picture is the editor: say so, and outline whatever the pointer is over ──
        if (!IsInteractive) { _hits.Clear(); return; }
        var affordance = Text("click a box or a switch to change it", 9.5, FaintBrush, Sans, 240);
        if (lx + affordance.Width < w - Margin_) dc.DrawText(affordance, new Point(w - Margin_ - affordance.Width, y + 2));
        if (_hover is { } hovered)
        {
            var index = _hits.FindIndex(h => h.Part == hovered);
            if (index >= 0)
            {
                var outline = _hits[index].Area;
                outline.Inflate(3, 3);
                dc.DrawRoundedRectangle(null, FrozenPen(T("AccentBrush", 0x1F, 0x6F, 0xB2), 1.5), outline, 7, 7);
            }
        }
    }
}
