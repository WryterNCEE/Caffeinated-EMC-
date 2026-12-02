using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Caffeinated.Core;

namespace Caffeinated.App;

/// <summary>
/// The forward-power chart of the radiated window as a PNG file: <see cref="SweepChartControl"/> rendered off-screen
/// in its print colours (white paper, independent of the theme), at two times the requested size for sharpness. For
/// a report.
/// </summary>
public static class SweepChartExport
{
    public static void Png(TestSession session, string path) => Png(session, path, 1400, 460);

    public static void Png(TestSession session, string path, int width, int height)
    {
        var chart = new SweepChartControl
        {
            ForPrint = true,
            Metric = ChartMetric.ForwardW,
            ShowExpected = true,
            Samples = session.Points.Select(p => new SweepSample(p.FrequencyHz, p.ExpectedForwardW, p.MeasuredForwardW, p.ReflectedW, p.SetLevelDbm, p.Verdict)
                { FieldVm = p.FieldVm }).ToList(),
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
}
