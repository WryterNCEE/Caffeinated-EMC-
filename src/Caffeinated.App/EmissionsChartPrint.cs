using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Caffeinated.Core;

namespace Caffeinated.App;

/// <summary>
/// The chart on paper (the lab's list of 2026-10-23, item 10): the own drawing of the window in its print colours below a
/// title line, laid out to the page of the printer through the standard print dialog. The program prints what the Chart
/// tab shows (the chosen band, vs limit as set) from the live run or the open record. A PDF printer makes a file.
/// </summary>
public static class EmissionsChartPrint
{
    /// <summary>
    /// The page: the title and subtitle above the chart, laid out at <paramref name="width"/> × <paramref name="height"/>
    /// (device-independent pixels, 96 to the inch). The program builds it new each time: the chart of the window keeps
    /// its zoom and theme.
    /// </summary>
    public static FrameworkElement Page(string title, string subtitle, IEnumerable<EmissionsScanResult> scans, IEnumerable<EmissionsFinalResult> finals,
                                        IEnumerable<ChartLimit>? limits, IEnumerable<EmissionsBand> bands, EmissionsBand? band, bool showMargin,
                                        double width, double height)
    {
        var chart = new EmissionsChartControl
        {
            ForPrint = true, Scans = scans, Finals = finals, Limits = limits, Bands = bands, Band = band, ShowMargin = showMargin,
        };
        var head = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        head.Children.Add(new TextBlock
        {
            Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Brushes.Black, TextTrimming = TextTrimming.CharacterEllipsis,
        });
        if (subtitle.Length > 0)
            head.Children.Add(new TextBlock { Text = subtitle, FontSize = 11, Foreground = Brushes.DimGray, TextWrapping = TextWrapping.Wrap });
        var page = new DockPanel { Width = width, Height = height, Background = Brushes.White, LastChildFill = true };
        DockPanel.SetDock(head, Dock.Top);
        page.Children.Add(head);
        page.Children.Add(chart);
        page.Measure(new Size(width, height));
        page.Arrange(new Rect(0, 0, width, height));
        page.UpdateLayout();
        return page;
    }

    /// <summary>
    /// Asks which printer (the standard dialog, with landscape proposed) and prints the page at the printable area minus
    /// half an inch of margin. False if the operator cancelled the dialog. A printer that refuses throws, as every print
    /// operation does.
    /// </summary>
    public static bool Print(string title, string subtitle, IEnumerable<EmissionsScanResult> scans, IEnumerable<EmissionsFinalResult> finals,
                             IEnumerable<ChartLimit>? limits, IEnumerable<EmissionsBand> bands, EmissionsBand? band, bool showMargin)
    {
        var dialog = new PrintDialog();
        try { dialog.PrintTicket.PageOrientation = System.Printing.PageOrientation.Landscape; }
        catch (Exception) { /* no default printer, or one without a ticket: the dialog still asks */ }
        if (dialog.ShowDialog() != true) return false;
        const double margin = 48; // half an inch
        var width = Math.Max(200, dialog.PrintableAreaWidth - 2 * margin);
        var height = Math.Max(150, dialog.PrintableAreaHeight - 2 * margin);
        var sheet = new Border
        {
            Padding = new Thickness(margin), Background = Brushes.White, Width = dialog.PrintableAreaWidth, Height = dialog.PrintableAreaHeight,
            Child = Page(title, subtitle, scans, finals, limits, bands, band, showMargin, width, height),
        };
        sheet.Measure(new Size(dialog.PrintableAreaWidth, dialog.PrintableAreaHeight));
        sheet.Arrange(new Rect(0, 0, dialog.PrintableAreaWidth, dialog.PrintableAreaHeight));
        sheet.UpdateLayout();
        dialog.PrintVisual(sheet, title);
        return true;
    }
}
