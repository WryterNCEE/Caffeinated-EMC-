using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Caffeinated.App;
using Caffeinated.Core;

namespace Caffeinated.App.Tests;

/// <summary>
/// The emissions chart drawn off-screen, the same as the window draws it. At the chamber (2026-10-22) a click on a
/// candidate zoomed the chart around it. With every band on one axis, the limit of the other band then had no point in
/// view. The line drawer indexed an empty list, and the exception occurred again on every render until the window failed.
/// </summary>
public class EmissionsChartControlTests
{
    /// <summary>Runs on an STA thread, which is necessary for WPF controls.</summary>
    private static void OnSta(Action body)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { body(); } catch (Exception ex) { failure = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new Xunit.Sdk.XunitException(failure.ToString());
    }

    /// <summary>A flat trace across the band under a flat limit, 200 points.</summary>
    private static EmissionsScanResult Scan(EmissionsBand band, string pol, double levelDb, double limitDb)
    {
        var scan = new EmissionsScanResult { Band = band.Name, Polarization = pol };
        var step = (band.StopHz - band.StartHz) / 200;
        for (var hz = band.StartHz; hz <= band.StopHz + 1; hz += step) scan.Points.Add(new EmissionsPoint(hz, levelDb - 10, levelDb, limitDb));
        return scan;
    }

    /// <summary>Does the layout of the chart and renders it, the same as the window does: OnRender runs here.</summary>
    private static void Draw(EmissionsChartControl chart)
    {
        chart.InvalidateVisual();
        chart.Measure(new Size(800, 400));
        chart.Arrange(new Rect(0, 0, 800, 400));
        var bitmap = new RenderTargetBitmap(800, 400, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(chart);
    }

    [Fact]
    public void A_zoom_onto_one_band_draws_with_the_other_bands_limit_out_of_view()
    {
        OnSta(() =>
        {
            var bands = new[] { new EmissionsBand { Name = "30-1000", StartHz = 30e6, StopHz = 1e9 }, new EmissionsBand { Name = "1-8 GHz", StartHz = 1e9, StopHz = 8e9 } };
            // the limits of the finals beside the scan limit: the peak line of each band, and one that is set to off for a part of it
            var limits = new[]
            {
                new ChartLimit(bands[0].Name, "PK", "peak", false, new[] { (30e6, 60.0), (1e9, 60.0) }),
                new ChartLimit(bands[1].Name, "PK", "peak", false, new[] { (1e9, 74.0), (2e9, 74.0), (2e9, 999.0), (3e9, 999.0), (3e9, 74.0), (8e9, 74.0) }),
            };
            var chart = new EmissionsChartControl { Bands = bands, Scans = new[] { Scan(bands[0], "H", 30, 40), Scan(bands[1], "H", 44, 54) }, Limits = limits, Width = 800, Height = 400 };
            Draw(chart);
            Assert.Equal("", chart.Fault);

            chart.ZoomTo(5e9); // a candidate selected in the second band: the limit of the first band has no point in view
            Draw(chart);
            Assert.True(chart.IsZoomed);
            Assert.Equal("", chart.Fault); // drawn: no empty line, no exception (and no hidden exception)

            chart.ZoomTo(100e6); // and in the opposite direction
            Draw(chart);
            Assert.Equal("", chart.Fault);
        });
    }

    [Fact]
    public void A_fault_in_the_drawing_is_said_on_the_chart_and_the_control_lives_on()
    {
        OnSta(() =>
        {
            var band = new EmissionsBand { Name = "30-1000", StartHz = 30e6, StopHz = 1e9 };
            var chart = new EmissionsChartControl { Bands = new EmissionsBand[] { null! }, Scans = new[] { Scan(band, "H", 30, 40) }, Width = 800, Height = 400 };
            Draw(chart); // a band is missing: the drawing has a fault, but the control does not
            Assert.Contains("Object reference", chart.Fault);
            Draw(chart); // and again, without a second record of it
            Assert.Contains("Object reference", chart.Fault);

            chart.Bands = new[] { band }; // corrected: drawn again
            Draw(chart);
            Assert.Equal("", chart.Fault);
        });
    }

    [Fact]
    public void Limit_lines_draw_in_their_own_colours_with_their_labels_and_a_colour_that_is_none_falls_back()
    {
        // the lab's list of 2026-10-23, item 2: a colour for each limit line (Settings), and the label is its description or file name
        OnSta(() =>
        {
            var band = new EmissionsBand { Name = "30-1000", StartHz = 30e6, StopHz = 1e9 };
            var limits = new[]
            {
                new ChartLimit(band.Name, "QP", "FCC 15 B 3 m QP", true, new[] { (30e6, 40.0), (1e9, 40.0) }) { Colour = "Violet" },
                new ChartLimit(band.Name, "AV", "FCC15B-3m-AV", false, new[] { (30e6, 30.0), (1e9, 30.0) }) { Colour = "#2AB3A6" },
                new ChartLimit(band.Name, "PK", "peak", false, new[] { (30e6, 60.0), (1e9, 60.0) }) { Colour = "no such colour" },
            };
            var chart = new EmissionsChartControl { Bands = new[] { band }, Scans = new[] { Scan(band, "H", 30, 40), Scan(band, "V", 32, 40) }, Limits = limits, Width = 800, Height = 400 };
            Draw(chart);
            Assert.Equal("", chart.Fault);
            chart.ZoomTo(500e6); // the labels are at the right end that is in view
            Draw(chart);
            Assert.Equal("", chart.Fault);
            chart.ShowMargin = true; // the margin view draws the one 0 line and no labels
            Draw(chart);
            Assert.Equal("", chart.Fault);
        });
    }

    [Fact]
    public void Limit_styles_parse_colours_and_pick_the_label_and_the_palette()
    {
        Assert.Equal(System.Windows.Media.Color.FromRgb(0x11, 0x22, 0x33), EmissionsLimitStyles.TryParse("#112233"));
        Assert.Equal(System.Windows.Media.Color.FromRgb(0xA6, 0x6B, 0xEA), EmissionsLimitStyles.TryParse("violet")); // the name that the picker uses, in any case
        Assert.Equal(System.Windows.Media.Color.FromRgb(0xD6, 0x45, 0x41), EmissionsLimitStyles.TryParse("Red")); // the Red of the picker is the red of Caffeinated EMC, not the pure red of WPF
        Assert.NotNull(EmissionsLimitStyles.TryParse("DarkOrange")); // a WPF colour name also works
        Assert.Null(EmissionsLimitStyles.TryParse(""));
        Assert.Null(EmissionsLimitStyles.TryParse("no such colour"));
        Assert.Null(EmissionsLimitStyles.TryParse("#12"));

        Assert.Equal("Violet", EmissionsLimitStyles.ColourFor("Violet", 0));
        Assert.Equal(EmissionsLimitStyles.Palette[0], EmissionsLimitStyles.ColourFor("", 0));
        Assert.Equal(EmissionsLimitStyles.Palette[1], EmissionsLimitStyles.ColourFor(null, 1));
        Assert.Equal(EmissionsLimitStyles.Palette[0], EmissionsLimitStyles.ColourFor("nonsense", EmissionsLimitStyles.Palette.Count)); // it wraps, and a text that is not a colour is the same as none

        Assert.Equal("FCC 15 B 3 m", EmissionsLimitStyles.LabelFor("Class B", @"D:\TDK\FCC15B-3m.lim", " FCC 15 B 3 m "));
        Assert.Equal("FCC15B-3m", EmissionsLimitStyles.LabelFor("Class B", @"D:\TDK\FCC15B-3m.lim", ""));
        Assert.Equal("Class B", EmissionsLimitStyles.LabelFor("Class B", null, null));
        Assert.Equal("Class B", EmissionsLimitStyles.LabelFor("Class B", "", "   "));
    }
}
