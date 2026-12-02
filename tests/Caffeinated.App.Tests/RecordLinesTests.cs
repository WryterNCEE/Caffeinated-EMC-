using System.IO;
using Caffeinated.App;
using Caffeinated.Core;
using Caffeinated.Data;

namespace Caffeinated.App.Tests;

/// <summary>
/// UX audit 2026-10-27, steps 5 and 6: one record line in every list (kind glyph · EUT or template · date, the
/// verdict as a coloured dot, the ID in the tooltip), the "unbound" of the Explorer as a glyph and not as a word, and
/// the tiles of the front door decreased to a title and one line.
/// </summary>
[Collection(RunSafetyCollection.Name)]
public sealed class RecordLinesTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "caffeinated-app-lines-" + Guid.NewGuid().ToString("n"));
    private readonly string? _savedCaffeinatedData = Environment.GetEnvironmentVariable("CAFFEINATED_DATA");

    public RecordLinesTests() => Environment.SetEnvironmentVariable("CAFFEINATED_DATA", null);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("CAFFEINATED_DATA", _savedCaffeinatedData);
        try { if (Directory.Exists(_temp)) Directory.Delete(_temp, true); } catch (IOException) { }
    }

    private CaffeinatedDataLayout NewData() => CaffeinatedDataLayout.Resolve(Path.Combine(_temp, "app"), Path.Combine(_temp, "Local"), _ => true);

    // ---- the dot ----

    [Fact]
    public void The_dot_classes_an_outcome_as_the_reports_do()
    {
        Assert.Equal(RecordLook.Good, RecordLook.State("completed"));
        Assert.Equal(RecordLook.Good, RecordLook.State("PASS"));
        Assert.Equal(RecordLook.Bad, RecordLook.State("FAIL"));
        Assert.Equal(RecordLook.Bad, RecordLook.State("eut-fail-stopped"));
        Assert.Equal(RecordLook.Bad, RecordLook.State("bus-fault"));
        Assert.Equal(RecordLook.Bad, RecordLook.State("not readable: bad json"));
        Assert.Equal(RecordLook.Warn, RecordLook.State("cancelled"));
        Assert.Equal(RecordLook.Warn, RecordLook.State("INCOMPLETE"));
        Assert.Equal(RecordLook.Warn, RecordLook.State("PRESCAN ONLY"));
        Assert.Equal(RecordLook.Warn, RecordLook.State("refused-by-safety"));
        Assert.Equal(RecordLook.None, RecordLook.State("no limit"));
        Assert.Equal(RecordLook.None, RecordLook.State(""));
    }

    [Fact]
    public void A_row_carries_its_glyph_title_and_the_id_in_the_detail()
    {
        var row = new RecordRow("S-260922-150426", "radiated", "2026-09-22 15:04", "kb", "completed", @"C:\x", null, true) { Title = "Widget Mk II" };
        Assert.Equal("Radiated", row.Glyph);
        Assert.Equal("Widget Mk II · 2026-09-22 15:04", row.Line);
        Assert.Equal("S-260922-150426 · radiated · completed · kb · clips", row.Detail);
        Assert.Equal(RecordLook.Good, row.State);
        Assert.Equal("Records", new RecordRow("x", "record", "", "", "(no session file)", "", null, false).Glyph);
    }

    // ---- the Review tab's rows ----

    [Fact]
    public void Review_names_a_radiated_record_by_its_EUT_and_classes_a_failed_point_as_bad()
    {
        var data = NewData();
        var good = new TestSession { Operator = "kb", Outcome = "completed", StartedAt = DateTimeOffset.Now.AddMinutes(-10), EndedAt = DateTimeOffset.Now.AddMinutes(-5) };
        good.Details.Eut = "Widget Mk II";
        good.Points.Add(new PointResult(100e6, "front", "80M-1G", 0, 0, 0, 0, PointVerdict.Pass));
        var failed = new TestSession { Operator = "kb", Outcome = "completed", StartedAt = DateTimeOffset.Now.AddMinutes(-4), EndedAt = DateTimeOffset.Now };
        failed.Points.Add(new PointResult(100e6, "front", "80M-1G", 0, 0, 0, 0, PointVerdict.Fail));
        var dirGood = Path.Combine(data.Results, "S-260922-150426");
        var dirFailed = Path.Combine(data.Results, "S-260922-160000");
        Directory.CreateDirectory(dirGood); Directory.CreateDirectory(dirFailed);
        JsonStore.Save(Path.Combine(dirGood, "session.json"), good);
        JsonStore.Save(Path.Combine(dirFailed, "session.json"), failed);
        var vm = new MainViewModel(data, AppSettings.Load(data));

        vm.Review.Refresh();

        var g = vm.Review.Records.Single(r => r.Id == "S-260922-150426");
        Assert.Equal("Widget Mk II", g.Title);
        Assert.Equal("radiated", g.Kind);
        Assert.Equal(RecordLook.Good, g.State);
        var f = vm.Review.Records.Single(r => r.Id == "S-260922-160000");
        Assert.Equal("radiated", f.Title); // no EUT named, no purpose
        Assert.Equal("completed · 1 point(s) failed", f.Outcome);
        Assert.Equal(RecordLook.Bad, f.State);
        Assert.Equal(f, vm.Review.Records[0]); // newest first

        vm.Review.SelectedRecord = g;
        Assert.True(vm.Review.NoClips); // the Playback pane says so and does not show a black rectangle
        vm.Review.SelectedRecord = null;
        Assert.False(vm.Review.NoClips);
    }

    [Fact]
    public void Both_windows_name_an_emissions_record_by_its_template_and_keep_the_folder_name_as_the_id()
    {
        var data = NewData();
        var run = new EmissionsRun
        {
            Template = new EmissionsTemplate { Name = "FCC 15 B" }, Operator = "kb", Simulated = true,
            Outcome = "complete", OutcomeDetail = "1 scan", EndedAt = DateTimeOffset.Now
        };
        var dir = EmissionsRecords.Save(data, run, new AuditLog(data));
        var main = new MainViewModel(data, AppSettings.Load(data));

        main.Review.Refresh();
        var row = Assert.Single(main.Review.Records);
        Assert.Equal("FCC 15 B · rehearsal", row.Title);
        Assert.Equal("emissions", row.Kind);
        Assert.Equal("Emissions", row.Glyph);
        Assert.StartsWith(Path.GetFileName(dir) + " · emissions · PRESCAN ONLY", row.Detail);
        Assert.Equal(RecordLook.Warn, row.State);

        var emissions = new EmissionsViewModel(data, main.Settings, main.Audit, main);
        emissions.RefreshRecords();
        var er = Assert.Single(emissions.Records);
        Assert.Equal(Path.GetFileName(dir), er.Id);
        Assert.Equal("FCC 15 B · rehearsal", er.Title);
        Assert.Equal("PRESCAN ONLY", er.Verdict);
        Assert.Equal(RecordLook.Warn, er.State);
        Assert.Equal("kb", er.Operator);
        Assert.Equal(run.StartedAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.CurrentCulture), er.When);
    }

    // ---- the Explorer ----

    [Fact]
    public void An_unbound_setup_in_the_Explorer_is_a_glyph_and_a_tooltip_not_a_word_after_the_name()
    {
        var data = NewData();
        var vm = new MainViewModel(data, AppSettings.Load(data));
        var setup = new HardwareSetup { Name = "61000-4-6_CDN_M3", GeneratorProfileId = "no-such-device" };
        vm.Setups.Add(setup);
        vm.BuildTree();

        var node = vm.Tree.Single(n => n.Name.StartsWith("Hardware Setups")).Children.Single(c => c.Item == setup);
        Assert.Equal("61000-4-6_CDN_M3", node.Name);
        Assert.DoesNotContain("unbound", node.Name);
        Assert.NotNull(node.Warning);
        Assert.Contains("not bound", node.ToolTip);
        Assert.StartsWith("61000-4-6_CDN_M3\n", node.ToolTip);
    }

    // ---- the front door ----

    [Fact]
    public void The_data_folder_tile_shows_where_the_folder_is_not_the_whole_path()
    {
        Assert.Equal(@"…\CaffeinatedData\bench", HomeWindow.ShortPath(@"C:\Users\lab\Desktop\CaffeinatedData\bench"));
        Assert.Equal(@"…\CaffeinatedData\bench", HomeWindow.ShortPath(@"C:\Users\lab\Desktop\CaffeinatedData\bench\"));
        Assert.Equal(@"C:\CaffeinatedData", HomeWindow.ShortPath(@"C:\CaffeinatedData"));
        Assert.Equal(@"…\share\CaffeinatedData", HomeWindow.ShortPath(@"\\server\share\CaffeinatedData"));
    }

    [Fact]
    public void The_front_door_tiles_are_a_title_and_one_short_line()
    {
        var xaml = File.ReadAllText(Path.Combine(Repo(), "src", "Caffeinated.App", "HomeWindow.xaml"));
        var lines = System.Text.RegularExpressions.Regex.Matches(xaml, "Style=\"\\{StaticResource TileText\\}\"[^>]*Text=\"([^\"]*)\"")
            .Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(7, lines.Count);
        foreach (var line in lines) Assert.True(line.Split(' ').Length <= 6, $"'{line}' is more than six words");
        Assert.DoesNotContain("PRELIMINARY.", xaml);           // the pill says it
        Assert.Contains("Text=\"PRELIMINARY\"", xaml);
        Assert.DoesNotContain("EMC test automation —", xaml); // the header is the station and operator now
        Assert.Contains("x:Name=\"StationRun\"", xaml);
    }

    [Fact]
    public void Records_lists_draw_the_shared_line_and_put_the_row_actions_behind_one_menu()
    {
        var main = File.ReadAllText(Path.Combine(Repo(), "src", "Caffeinated.App", "MainWindow.xaml"));
        var emissions = File.ReadAllText(Path.Combine(Repo(), "src", "Caffeinated.App", "EmissionsWindow.xaml"));
        Assert.Contains("ItemTemplate=\"{StaticResource RecordLineTemplate}\"", main);
        Assert.Contains("ContentTemplate=\"{StaticResource RecordLineTemplate}\"", emissions);
        Assert.Contains("local:Glyph.Kind=\"More\"", main);
        Assert.Contains("local:Glyph.Kind=\"More\"", emissions);
        var records = emissions[emissions.IndexOf("<TabItem Header=\" Records \">", StringComparison.Ordinal)..];
        records = records[..records.IndexOf("</TabItem>", StringComparison.Ordinal)];
        Assert.DoesNotContain("<Button Content=\"Report", records); // four buttons in each row became one ⋯
        Assert.Contains("No evidence clips yet.", main);
    }

    private static string Repo([System.Runtime.CompilerServices.CallerFilePath] string here = "")
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(here)!);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Caffeinated.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Caffeinated.sln not found above the test source");
    }
}
