using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace Caffeinated.App;

/// <summary>
/// One of the icons of the app (Themes/Glyphs.xaml). The inherited Foreground draws it, so that it follows the
/// theme and the button that contains it. <c>&lt;local:Icon Kind="Play"/&gt;</c>; <see cref="Size"/> is the box in
/// device units (14 by default, an icon of text height). An unknown Kind draws nothing, and not a box.
/// </summary>
public class Icon : FrameworkElement
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind), typeof(string), typeof(Icon), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(
        nameof(Size), typeof(double), typeof(Icon), new FrameworkPropertyMetadata(14.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The brush: the icon inherits it from the button or panel unless the code sets it here (a green check, a red cross).</summary>
    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(
        typeof(Icon), new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    public string? Kind { get => (string?)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public double Size { get => (double)GetValue(SizeProperty); set => SetValue(SizeProperty, value); }
    public Brush? Foreground { get => (Brush?)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    public Icon()
    {
        VerticalAlignment = VerticalAlignment.Center;
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
    }

    protected override System.Windows.Size MeasureOverride(System.Windows.Size availableSize) => new(Size, Size);

    protected override void OnRender(DrawingContext dc)
    {
        if (string.IsNullOrEmpty(Kind) || Foreground is null) return;
        if (TryFindResource("Glyph." + Kind) is not Geometry g) return;
        var s = Size / 24.0;
        dc.PushTransform(new ScaleTransform(s, s));
        dc.DrawGeometry(Foreground, null, g);
        dc.Pop();
    }
}

/// <summary>
/// An ⓘ adjacent to a label or heading: its tooltip is the explanation that was on the screen as a grey paragraph
/// before (the audit of 2026-10-27). <c>&lt;local:Hint Text="…"/&gt;</c>; the text can have a binding. The ⓘ is
/// faint until the pointer is on it.
/// </summary>
public sealed class Hint : Icon
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(Hint), new FrameworkPropertyMetadata(null, (d, e) => ((Hint)d).ToolTip = e.NewValue is string { Length: > 0 } t ? t : null));

    public string? Text { get => (string?)GetValue(TextProperty); set => SetValue(TextProperty, value); }

    public Hint()
    {
        Kind = "Info";
        Size = 12;
        IsHitTestVisible = true;
        Cursor = System.Windows.Input.Cursors.Help;
        Margin = new Thickness(6, 0, 0, 0);
        SetResourceReference(ForegroundProperty, "TextFaintBrush");
        ToolTipService.SetInitialShowDelay(this, 150);
        ToolTipService.SetShowDuration(this, 60000);
        MouseEnter += (_, _) => SetResourceReference(ForegroundProperty, "AccentBrush");
        MouseLeave += (_, _) => SetResourceReference(ForegroundProperty, "TextFaintBrush");
    }
}

/// <summary>
/// <c>local:Glyph.Kind="Play"</c> on a Button puts an <see cref="Icon"/> before its content (the base button
/// template obeys it); <c>local:Glyph.Trail="ChevronDown"</c> puts one after the content. The Content stays plain
/// text. Thus AutomationProperties.Name and the access keys do not change.
/// </summary>
public static class Glyph
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.RegisterAttached(
        "Kind", typeof(string), typeof(Glyph), new FrameworkPropertyMetadata(null));
    public static readonly DependencyProperty TrailProperty = DependencyProperty.RegisterAttached(
        "Trail", typeof(string), typeof(Glyph), new FrameworkPropertyMetadata(null));

    public static string? GetKind(DependencyObject d) => (string?)d.GetValue(KindProperty);
    public static void SetKind(DependencyObject d, string? value) => d.SetValue(KindProperty, value);
    public static string? GetTrail(DependencyObject d) => (string?)d.GetValue(TrailProperty);
    public static void SetTrail(DependencyObject d, string? value) => d.SetValue(TrailProperty, value);
}
