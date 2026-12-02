using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Caffeinated.App;
using Caffeinated.Core;

namespace Caffeinated.App.Tests;

/// <summary>
/// The lab's list of 2026-10-23, item 10: "prescan plot/report printing". Print… on the Chart tab arranges the chart as
/// a page — the title line, then the drawing in print colours — for the standard print dialog. Here it is drawn off-screen.
/// </summary>
public class EmissionsChartPrintTests
{
    private static void OnSta(Action body)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { body(); } catch (Exception ex) { failure = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new Xunit.Sdk.XunitException(failure.ToString());
    }

    private static EmissionsScanResult Scan(EmissionsBand band, string pol, double levelDb, double limitDb)
    {
        var scan = new EmissionsScanResult { Band = band.Name, Polarization = pol };
        var step = (band.StopHz - band.StartHz) / 200;
        for (var hz = band.StartHz; hz <= band.StopHz + 1; hz += step) scan.Points.Add(new EmissionsPoint(hz, levelDb - 10, levelDb, limitDb));
        return scan;
    }

    private static IEnumerable<T> Walk<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var deeper in Walk<T>(child)) yield return deeper;
        }
    }

    [Fact]
    public void The_printed_page_is_the_title_line_over_the_chart_in_print_colours_at_the_size_asked()
    {
        OnSta(() =>
        {
            var band = new EmissionsBand { Name = "30-1000", StartHz = 30e6, StopHz = 1e9 };
            var scans = new[] { Scan(band, "H", 35, 40), Scan(band, "V", 33, 40) };
            var finals = new[] { new EmissionsFinalResult("30-1000", "H", 100e6, EmissionsDetector.QuasiPeak, 1, 25, 10, 35, "Class B", 40) };
            var limits = new[] { new ChartLimit("30-1000", "Class B", "Class B", true, new[] { (30e6, 40.0), (1e9, 40.0) }) };

            var page = EmissionsChartPrint.Page("Lab 3 m — radiated emissions", "box · PASS · 2026-10-23 09:00 · Ethan", scans, finals, limits, new[] { band }, null, false, 1000, 700);

            Assert.Equal((1000.0, 700.0), (page.ActualWidth, page.ActualHeight));
            var texts = Walk<TextBlock>(page).Select(t => t.Text).ToList();
            Assert.Contains("Lab 3 m — radiated emissions", texts);
            Assert.Contains("box · PASS · 2026-10-23 09:00 · Ethan", texts);
            var chart = Assert.Single(Walk<EmissionsChartControl>(page));
            Assert.True(chart.ForPrint);
            Assert.Same(scans, chart.Scans);
            Assert.Same(finals, chart.Finals);
            Assert.True(chart.ActualHeight > 600, $"the chart fills the page under the title ({chart.ActualHeight})");
            // it renders the same as a printer draws it: white paper, and no exception
            var bitmap = new RenderTargetBitmap(1000, 700, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(page);
            var px = new byte[4];
            bitmap.CopyPixels(new Int32Rect(2, 2, 1, 1), px, 4, 0);
            Assert.Equal((255, 255, 255), (px[0], px[1], px[2]));

            // no subtitle: only the title
            var bare = EmissionsChartPrint.Page("t", "", scans, finals, null, new[] { band }, band, true, 400, 300);
            Assert.Single(Walk<TextBlock>(bare).Where(t => t.Text is "t"));
            Assert.True(Assert.Single(Walk<EmissionsChartControl>(bare)).ShowMargin);
        });
    }
}
