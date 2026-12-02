using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Caffeinated.Core;

namespace Caffeinated.App;

/// <summary>
/// The emissions chart as a PNG file: the own drawing of the window (<see cref="EmissionsChartControl"/>), rendered
/// off-screen in its print colours (white paper, with all themes) at two times the requested size to make it sharp.
/// One band, or every band of the template on one axis. It is for a report, and for a paste into the lab's own test report.
/// </summary>
public static class EmissionsChartExport
{
    /// <param name="band">The band to draw; null draws every band of <paramref name="bands"/> on one axis.</param>
    public static void Png(EmissionsRun run, IReadOnlyList<EmissionsBand> bands, EmissionsBand? band, string path, int width = 1400, int height = 560)
    {
        var chart = new EmissionsChartControl
        {
            ForPrint = true,
            Scans = run.Scans,
            Finals = run.Finals,
            Bands = bands,
            Band = band,
            Width = width,
            Height = height,
        };
        chart.Measure(new Size(width, height));
        chart.Arrange(new Rect(0, 0, width, height));
        chart.UpdateLayout();
        const double scale = 2;
        var bitmap = new RenderTargetBitmap((int)(width * scale), (int)(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(chart);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file = File.Create(path);
        encoder.Save(file);
    }

    /// <summary>Puts the chart on the clipboard as an image, for a direct paste into a document.</summary>
    public static void Copy(EmissionsRun run, IReadOnlyList<EmissionsBand> bands, EmissionsBand? band, int width = 1400, int height = 560)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"caffeinated-chart-{Guid.NewGuid():n}.png");
        Png(run, bands, band, temp, width, height);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.UriSource = new Uri(temp);
        image.EndInit();
        image.Freeze();
        Clipboard.SetImage(image);
        try { File.Delete(temp); } catch (IOException) { /* a temp file that stays does no harm */ }
    }
}
