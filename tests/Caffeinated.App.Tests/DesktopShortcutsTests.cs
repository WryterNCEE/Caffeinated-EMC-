using System.IO;
using Caffeinated.App;

namespace Caffeinated.App.Tests;

/// <summary>The tool-window shortcuts: real .lnk files that open caffeinated.exe with the correct switch, each with its own icon.</summary>
public sealed class DesktopShortcutsTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "caffeinated-app-lnk-" + Guid.NewGuid().ToString("n"));

    public void Dispose()
    {
        try { if (Directory.Exists(_temp)) Directory.Delete(_temp, true); } catch (IOException) { }
    }

    /// <summary>WPF draws the icons: an STA thread is necessary for that, and the threads of xunit are not STA threads.</summary>
    private static T OnSta<T>(Func<T> work)
    {
        T result = default!;
        Exception? failure = null;
        var thread = new Thread(() => { try { result = work(); } catch (Exception ex) { failure = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new Exception(failure.Message, failure);
        return result;
    }

    [Fact]
    public void There_is_one_shortcut_per_tool_window_each_with_its_start_switch()
    {
        Assert.Equal(new[] { "--radiated", "--emissions", "--conducted" }, DesktopShortcuts.All.Select(t => t.Arguments));
        Assert.Equal(3, DesktopShortcuts.All.Select(t => t.Name).Distinct().Count());
        Assert.Contains("Conducted emissions", DesktopShortcuts.ConductedEmissions.Name);
    }

    [Fact]
    public void A_shortcut_opens_caffeinated_exe_with_its_tools_switch()
    {
        var exe = Path.Combine(_temp, "app", "caffeinated.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        File.WriteAllText(exe, ""); // a substitute: the shortcut only refers to it

        var made = OnSta(() => DesktopShortcuts.All.Select(t => DesktopShortcuts.Create(t, Path.Combine(_temp, "desk"), exe, Path.Combine(_temp, "icons"))).ToList());

        Assert.Equal(3, made.Count);
        foreach (var (tool, path) in DesktopShortcuts.All.Zip(made))
        {
            Assert.Equal(tool.Name + ".lnk", Path.GetFileName(path));
            var read = DesktopShortcuts.Read(path);
            Assert.NotNull(read);
            Assert.Equal(exe, read!.Value.Target, ignoreCase: true);
            Assert.Equal(tool.Arguments, read.Value.Arguments);
        }
    }

    [Fact]
    public void Making_a_shortcut_again_replaces_it()
    {
        var exe = Path.Combine(_temp, "caffeinated.exe");
        Directory.CreateDirectory(_temp);
        File.WriteAllText(exe, "");
        var first = OnSta(() => DesktopShortcuts.Create(DesktopShortcuts.Emissions, _temp, exe, Path.Combine(_temp, "icons")));
        var second = OnSta(() => DesktopShortcuts.Create(DesktopShortcuts.Emissions, _temp, exe, Path.Combine(_temp, "icons")));

        Assert.Equal(first, second);
        Assert.Single(Directory.GetFiles(_temp, "*.lnk"));
    }

    [Fact]
    public void Each_icon_is_a_valid_ico_with_four_sizes_and_differs_from_the_others()
    {
        var icons = OnSta(() => DesktopShortcuts.All.Select(t => DesktopShortcuts.WriteIcon(t, _temp)).ToList());

        var bytes = icons.Select(File.ReadAllBytes).ToList();
        foreach (var b in bytes)
        {
            Assert.Equal(0, BitConverter.ToInt16(b, 0));   // reserved
            Assert.Equal(1, BitConverter.ToInt16(b, 2));   // type: icon
            Assert.Equal(DesktopShortcuts.IconSizes.Length, BitConverter.ToInt16(b, 4));
            var firstOffset = BitConverter.ToInt32(b, 6 + 12);
            Assert.Equal(0x89, b[firstOffset]);            // a PNG frame
            Assert.Equal((byte)'P', b[firstOffset + 1]);
        }
        Assert.Equal(3, bytes.Select(Convert.ToBase64String).Distinct().Count());
    }
}
