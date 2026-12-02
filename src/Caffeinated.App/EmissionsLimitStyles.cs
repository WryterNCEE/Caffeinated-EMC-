using System.Globalization;
using System.IO;
using System.Windows.Data;
using System.Windows.Media;

namespace Caffeinated.App;

/// <summary>
/// How the emissions chart draws a limit line: its colour and the label written at its end and in the legend
/// (the lab's list of 2026-10-23, item 2: "change limit line colors (per limit in settings) + descriptions or file
/// name"). Settings → Emissions keeps a style per limit line (<see cref="EmiLimitStyle"/>). A line without a style gets
/// the own palette of Caffeinated EMC, in the order in which the template names its lines, and its file name as the label.
/// </summary>
public static class EmissionsLimitStyles
{
    /// <summary>The colours that a line gets if Settings gives it none, in the order in which the distinct lines of the template occur: red for the first (usually the scan limit of every band), then violet, teal… No colour is the blue of the H trace or the amber of the V trace.</summary>
    public static readonly IReadOnlyList<string> Palette = new[] { "#D64541", "#A66BEA", "#2AB3A6", "#E05297", "#9BBF3B", "#B07D4F" };

    /// <summary>The names that the Settings picker offers, each with its colour; a typed WPF colour name or #RRGGBB also works.</summary>
    public static readonly IReadOnlyList<(string Name, string Hex)> NamedColours = new[]
    {
        ("Red", "#D64541"), ("Orange", "#E8762D"), ("Violet", "#A66BEA"), ("Teal", "#2AB3A6"), ("Magenta", "#E05297"),
        ("Green", "#3FA34D"), ("Olive", "#9BBF3B"), ("Brown", "#B07D4F"), ("Blue", "#3B82F6"), ("Gray", "#8C97A6"), ("Black", "#202020"), ("White", "#F4F4F4"),
    };

    public static IReadOnlyList<string> NamedColourNames { get; } = NamedColours.Select(c => c.Name).ToList();

    /// <summary>The colour that a text names: one of <see cref="NamedColours"/>, a WPF colour name, or #RRGGBB / #AARRGGBB; null if it names none (this includes empty text).</summary>
    public static Color? TryParse(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0) return null;
        foreach (var (name, hex) in NamedColours)
            if (name.Equals(t, StringComparison.OrdinalIgnoreCase)) t = hex;
        try { return ColorConverter.ConvertFromString(t) is Color c ? c : null; }
        catch (FormatException) { return null; }
        catch (NotSupportedException) { return null; }
    }

    /// <summary>The colour of the style if it names one. If not, the palette colour for the position of the line among the lines of the template.</summary>
    public static string ColourFor(string? styleColour, int index) =>
        TryParse(styleColour) is not null ? styleColour!.Trim() : Palette[Math.Max(index, 0) % Palette.Count];

    /// <summary>The label at the end of the line: the label of the style if given; if not, the file name of the line (without its extension); if not, its name.</summary>
    public static string LabelFor(string name, string? sourceFile, string? styleLabel)
    {
        if (!string.IsNullOrWhiteSpace(styleLabel)) return styleLabel.Trim();
        if (!string.IsNullOrWhiteSpace(sourceFile))
        {
            string file;
            try { file = Path.GetFileNameWithoutExtension(sourceFile.Trim()); } catch (ArgumentException) { file = ""; }
            if (file.Length > 0) return file;
        }
        return name;
    }
}

/// <summary>A colour as typed in Settings → a brush for the swatch adjacent to it; text that names no colour draws transparent.</summary>
public sealed class ColourTextToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (EmissionsLimitStyles.TryParse(value as string) is not { } c) return Brushes.Transparent;
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>The row of one limit line on the Settings → Emissions tab: its name and file as CaffeinatedData has them, the colour and label as typed.</summary>
public sealed class EmiLimitStyleRow : ObservableObject
{
    public EmiLimitStyleRow(string name, string file, string colour, string label)
    {
        Name = name;
        File = file;
        _colour = colour;
        _label = label;
    }

    public string Name { get; }
    /// <summary>The source file from which the line was imported ("" if the line does not say).</summary>
    public string File { get; }
    /// <summary>The text that the chart writes if no label is typed: the file name or, if there is none, the name.</summary>
    public string Fallback => EmissionsLimitStyles.LabelFor(Name, File, null);

    private string _colour;
    public string Colour { get => _colour; set => Set(ref _colour, value ?? ""); }

    private string _label;
    public string Label { get => _label; set => Set(ref _label, value ?? ""); }

    /// <summary>The row has content to keep: a colour or a label.</summary>
    public bool IsSet => Colour.Trim().Length > 0 || Label.Trim().Length > 0;

    public EmiLimitStyle ToSetting() => new() { Name = Name, Colour = Colour.Trim(), Label = Label.Trim() };
}
