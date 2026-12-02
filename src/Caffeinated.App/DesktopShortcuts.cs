using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Caffeinated.App;

/// <summary>One tool window that a shortcut opens directly: caffeinated.exe with the start switch of that window.</summary>
public sealed record ToolShortcut(string Key, string Name, string Arguments, string Description, Color Tile, string Glyph);

/// <summary>
/// Desktop (and Start menu) shortcuts that open Caffeinated EMC directly in a tool window: radiated immunity, radiated
/// emissions, conducted emissions. Each has an icon of its own, so that a
/// person sees quickly which is which. The program offers them one time on the first start (the front door), and from
/// Settings at any time. The program writes the .lnk files through the Windows Script Host (WScript.Shell), the same
/// as an installer. The program draws the icons here and keeps them for each user in
/// %LOCALAPPDATA%\CaffeinatedEMC\icons, so that a Caffeinated EMC folder that is not writable still gets them.
/// </summary>
public static class DesktopShortcuts
{
    public static readonly ToolShortcut Radiated = new("radiated", "Caffeinated EMC Radiated immunity", "--radiated",
        "Caffeinated EMC — radiated immunity: IEC 61000-4-3, ISO 11452-2, DO-160 §20", Color.FromRgb(0x2F, 0x7F, 0xD0), "waves");
    public static readonly ToolShortcut Emissions = new("emissions", "Caffeinated EMC Radiated emissions", "--emissions",
        "Caffeinated EMC — radiated emissions on the Keysight MXE (preliminary)", Color.FromRgb(0x7B, 0x61, 0xC9), "bars");
    public static readonly ToolShortcut ConductedEmissions = new("conducted-emissions", "Caffeinated EMC Conducted emissions", "--conducted",
        "Caffeinated EMC — conducted emissions through a LISN on the Keysight MXE (preliminary)", Color.FromRgb(0x1F, 0x9E, 0x8F), "plug");

    public static IReadOnlyList<ToolShortcut> All { get; } = new[] { Radiated, Emissions, ConductedEmissions };

    public static string DesktopFolder => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    /// <summary>Start menu → Caffeinated EMC</summary>
    public static string StartMenuFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Caffeinated EMC");

    public static string IconFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CaffeinatedEMC", "icons");

    public static string LinkPath(ToolShortcut tool, string folder) => Path.Combine(folder, tool.Name + ".lnk");

    /// <summary>
    /// Writes the shortcut and returns its path. The method replaces a shortcut that has the same name: that shortcut belongs
    /// to Caffeinated EMC. The method draws the icon first, into <paramref name="iconFolder"/>; the method must run on an STA
    /// thread (WPF draws the icon).
    /// </summary>
    public static string Create(ToolShortcut tool, string folder, string exePath, string iconFolder)
    {
        Directory.CreateDirectory(folder);
        var icon = WriteIcon(tool, iconFolder);
        var path = LinkPath(tool, folder);
        var shellType = Type.GetTypeFromProgID("WScript.Shell")
                        ?? throw new InvalidOperationException("the Windows Script Host (WScript.Shell) is not available on this PC");
        dynamic shell = Activator.CreateInstance(shellType)!;
        try
        {
            dynamic link = shell.CreateShortcut(path);
            link.TargetPath = exePath;
            link.Arguments = tool.Arguments;
            link.WorkingDirectory = Path.GetDirectoryName(exePath) ?? "";
            link.Description = tool.Description;
            link.IconLocation = icon + ",0";
            link.Save();
        }
        finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); }
        return path;
    }

    /// <summary>What a shortcut on disk points to (target, arguments), or null if there is no shortcut or if the method cannot read it.</summary>
    public static (string Target, string Arguments)? Read(string linkPath)
    {
        if (!File.Exists(linkPath)) return null;
        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType is null) return null;
        dynamic shell = Activator.CreateInstance(shellType)!;
        try
        {
            dynamic link = shell.CreateShortcut(linkPath);
            return ((string)link.TargetPath, (string)link.Arguments);
        }
        catch { return null; }
        finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); }
    }

    // ── the icons: a rounded tile in the tool's colour with a white glyph, at 256/48/32/16 px in one .ico ──

    public static readonly int[] IconSizes = { 256, 48, 32, 16 };

    public static string WriteIcon(ToolShortcut tool, string iconFolder)
    {
        Directory.CreateDirectory(iconFolder);
        var path = Path.Combine(iconFolder, $"caffeinated-{tool.Key}.ico");
        var frames = IconSizes.Select(size => Png(Render(tool, size))).ToList();
        using var file = File.Create(path);
        using var w = new BinaryWriter(file);
        // ICONDIR, then one ICONDIRENTRY for each frame, then the PNG data (PNG frames: Windows Vista and later)
        w.Write((short)0); w.Write((short)1); w.Write((short)frames.Count);
        var offset = 6 + 16 * frames.Count;
        for (var i = 0; i < frames.Count; i++)
        {
            var size = IconSizes[i];
            w.Write((byte)(size >= 256 ? 0 : size)); w.Write((byte)(size >= 256 ? 0 : size));
            w.Write((byte)0); w.Write((byte)0);
            w.Write((short)1); w.Write((short)32);
            w.Write(frames[i].Length); w.Write(offset);
            offset += frames[i].Length;
        }
        foreach (var f in frames) w.Write(f);
        return path;
    }

    private static byte[] Png(BitmapSource bitmap)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    /// <summary>The tile, drawn on a 256 grid and scaled: the small sizes get a thicker glyph so that it stays visible at 16 px.</summary>
    public static BitmapSource Render(ToolShortcut tool, int size)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(size / 256.0, size / 256.0));
            var tile = new SolidColorBrush(tool.Tile);
            var dark = new SolidColorBrush(Color.FromRgb((byte)(tool.Tile.R * 0.72), (byte)(tool.Tile.G * 0.72), (byte)(tool.Tile.B * 0.72)));
            dc.DrawRoundedRectangle(new LinearGradientBrush(tool.Tile, dark.Color, 90), null, new Rect(8, 8, 240, 240), 44, 44);
            var white = Brushes.White;
            var stroke = size <= 32 ? 30.0 : 20.0;
            var pen = new Pen(white, stroke) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            switch (tool.Glyph)
            {
                case "waves": // an antenna that radiates: a mast, a dot, and arcs that spread to the right
                    dc.DrawLine(pen, new Point(78, 196), new Point(78, 112));
                    dc.DrawEllipse(white, null, new Point(78, 96), stroke * 0.95, stroke * 0.95);
                    foreach (var r in size <= 32 ? new[] { 62.0, 112 } : new[] { 48.0, 84, 120 })
                        dc.DrawGeometry(null, pen, Arc(new Point(78, 96), r, -50, 50));
                    break;
                case "bars": // emissions: a spectrum of bars that increase in height
                {
                    var bars = size <= 32 ? new[] { (58.0, 150.0), (128.0, 96.0), (198.0, 44.0) } : new[] { (52.0, 156.0), (104.0, 120.0), (156.0, 80.0), (208.0, 44.0) };
                    var width = size <= 32 ? 44.0 : 34.0;
                    foreach (var (x, top) in bars)
                        dc.DrawRoundedRectangle(white, null, new Rect(x - width / 2, top, width, 206 - top), 6, 6);
                    break;
                }
                case "plug": // conducted emissions: a mains plug, the port that the LISN measures
                    dc.DrawRoundedRectangle(white, null, new Rect(88, 20, 24, 70), 8, 8);
                    dc.DrawRoundedRectangle(white, null, new Rect(144, 20, 24, 70), 8, 8);
                    dc.DrawGeometry(white, null, Geometry.Parse("M 56,86 L 200,86 L 200,140 A 72,72 0 0 1 56,140 Z"));
                    dc.DrawRoundedRectangle(white, null, new Rect(116, 210, 24, 28), 6, 6);
                    break;
            }
            dc.Pop();
        }
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private static Geometry Arc(Point centre, double radius, double fromDeg, double toDeg)
    {
        Point At(double deg) => new(centre.X + radius * Math.Cos(deg * Math.PI / 180), centre.Y + radius * Math.Sin(deg * Math.PI / 180));
        var figure = new PathFigure { StartPoint = At(fromDeg), IsClosed = false };
        figure.Segments.Add(new ArcSegment(At(toDeg), new Size(radius, radius), 0, toDeg - fromDeg > 180, SweepDirection.Clockwise, true));
        var g = new PathGeometry(new[] { figure });
        g.Freeze();
        return g;
    }
}
