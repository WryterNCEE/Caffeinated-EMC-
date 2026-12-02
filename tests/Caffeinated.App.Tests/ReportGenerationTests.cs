using System.IO;
using Caffeinated.App;
using Caffeinated.Core;
using Caffeinated.Data;

namespace Caffeinated.App.Tests;

/// <summary>
/// Reports from the lab's report templates, for all three windows: the test template gives the names of those that are
/// written beside the record at close. Report… on a record in Review writes any of them after that. Settings → Reports
/// edits the list.
/// </summary>
[Collection(RunSafetyCollection.Name)]
public sealed class ReportGenerationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "caffeinated-app-rpt-" + Guid.NewGuid().ToString("n"));
    private readonly string? _savedCaffeinatedData = Environment.GetEnvironmentVariable("CAFFEINATED_DATA");
    private readonly CaffeinatedDataLayout _data;

    public ReportGenerationTests()
    {
        Environment.SetEnvironmentVariable("CAFFEINATED_DATA", null);
        _data = new CaffeinatedDataLayout(_root);
        SampleData.Seed(_data, new AuditLog(_data));
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("CAFFEINATED_DATA", _savedCaffeinatedData);
        Dialogs.Handler = null;
        Caffeinated.Drivers.TransportTrace.Current?.Dispose();
        Caffeinated.Drivers.TransportTrace.Current = null;
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch (IOException) { }
    }

    private static async Task Until(Func<bool> done, int seconds = 60)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!done())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("the run did not finish");
            await Task.Delay(50);
        }
    }

    [Fact]
    public async Task A_radiated_run_writes_the_report_templates_its_test_template_names_beside_the_record()
    {
        var settings = new AppSettings();
        settings.Reports.Header.LabName = "Example EMC Lab";
        settings.Reports.Radiated.Add(new ReportTemplate<RadiatedReportOptions> { Name = "Customer", Options = RadiatedReportOptions.Results });
        settings.Reports.Radiated[^1].Options.Signatures = true;
        var vm = new MainViewModel(_data, settings);
        var template = vm.Run.SelectedTemplate!;
        template.ReportTemplates.AddRange(new[] { "Customer", "Results", "Gone" }); // "Gone": that report template does not exist now
        Dialogs.Handler = (_, _, buttons) => buttons is System.Windows.MessageBoxButton.YesNo or System.Windows.MessageBoxButton.YesNoCancel
            ? System.Windows.MessageBoxResult.Yes : System.Windows.MessageBoxResult.OK;

        vm.Run.RunCommand.Execute(null);
        await Until(() => !vm.Run.IsRunning);
        Assert.Equal("completed", vm.Run.Outcome);

        var record = vm.Run.Events.First(e => e.Type == "session.saved").Detail;
        var reports = ReportWriter.DefaultFolder(_data, record);
        var customer = Path.Combine(reports, "Customer", "report.html");
        Assert.True(File.Exists(customer), customer);
        Assert.True(File.Exists(Path.Combine(reports, "Results", "report.html")));
        Assert.False(Directory.Exists(Path.Combine(reports, "Gone")));
        var html = File.ReadAllText(customer);
        Assert.Contains("Example EMC Lab", html);
        Assert.Contains("Tested by", html);
        Assert.DoesNotContain("Sweep points", html);
        Assert.Contains("reported ", html);
        // the record itself is as closed and still verifies; the events of the run say what was written and what was not
        Assert.True(SessionIntegrity.Verify(record, vm.Audit).Ok);
        Assert.Empty(Directory.GetDirectories(record).Where(d => Path.GetFileName(d) == "Reports"));
        Assert.Contains(vm.Run.Events, e => e.Type == "report" && e.Detail.StartsWith("report 'Customer' written"));
        Assert.Contains(vm.Run.Events, e => e.Type == "report" && e.Detail.StartsWith("report 'Gone' NOT written") && e.Detail.Contains("no radiated report template named 'Gone'"));
        Assert.Contains("Sweep points", File.ReadAllText(Path.Combine(record, "report.html"))); // the issued report contains everything

        // Report… in Review: the dialog selects a template, changes a tick, and keeps it as that of the template; the page is written
        ReportChoice<RadiatedReportOptions>? asked = null;
        var before = ReportGeneration.AskRadiated;
        try
        {
            string? previewed = null, previewedHtml = null;
            ReportGeneration.AskRadiated = (_, name, folder, reports, preview) =>
            {
                Assert.Equal(Path.GetFileName(record), name);
                Assert.Equal(ReportWriter.DefaultFolder(_data, record), folder);
                var t = ReportSettings.Find(reports.Radiated, "Customer")!.Copy();
                // the layout editor: the chart is removed, a heading is put at the start — and a preview from the current record
                t.Blocks = t.EffectiveBlocks().Where(b => b.Kind != "chart").ToList();
                t.Blocks.Insert(0, ReportBlock.Of("heading", ("text", "Report for {EUT}")));
                // the previewer draws from the current record, once read: the copy of the pane with anchors, the copy of the browser without
                Assert.Equal(record, preview.RecordDir);
                var paneCopy = preview.Render(t.Blocks, anchors: true)!;
                var pane = File.ReadAllText(paneCopy);
                Assert.Contains("<div class='blk' data-block='0'>", pane);
                Assert.Contains("window.caffeinatedSelect", pane);
                Assert.Contains("chrome.webview.postMessage", pane);
                previewed = preview.Render(t.Blocks, anchors: false);
                Assert.Equal(paneCopy, previewed); // the same page, drawn again
                previewedHtml = File.ReadAllText(previewed!);
                Assert.DoesNotContain("data-block=", previewedHtml);
                return asked = new ReportChoice<RadiatedReportOptions>(t, PngsOnly: false, SaveToTemplate: true);
            };
            var page = ReportGeneration.AskAndWrite(null, _data, settings, record, m => throw new Xunit.Sdk.XunitException(m), open: false);
            Assert.Equal(customer, page);
            var written = File.ReadAllText(customer);
            Assert.DoesNotContain("Forward power vs frequency", written);
            Assert.Contains("<h2 class='hd'>Report for", written);
            Assert.Contains("caffeinated-report-preview", previewed);
            Assert.DoesNotContain("Forward power vs frequency", previewedHtml);
            Assert.False(Directory.Exists(Path.GetDirectoryName(previewed))); // the folder of the previewer went away with the dialog
            var kept = ReportSettings.Find(AppSettings.Load(_data).Reports.Radiated, "Customer")!; // kept, saved, as blocks
            Assert.Equal("heading", kept.Blocks[0].Kind);
            Assert.DoesNotContain(kept.Blocks, b => b.Kind == "chart");
            // cancelled: nothing
            ReportGeneration.AskRadiated = (_, _, _, _, _) => null;
            Assert.Null(ReportGeneration.AskAndWrite(null, _data, settings, record, m => throw new Xunit.Sdk.XunitException(m), open: false));
        }
        finally { ReportGeneration.AskRadiated = before; }
        Assert.NotNull(asked);
    }

    [Fact]
    public void The_settings_editor_keeps_the_list_of_report_templates_and_the_picks_follow_it()
    {
        var editor = new ReportTemplatesEditorViewModel<RadiatedReportOptions>(new ReportSettings().Radiated);
        Assert.Equal(new[] { "Full report", "Results" }, editor.Templates.Select(t => t.Name));
        Assert.Same(editor.Templates[0], editor.Selected);
        Assert.StartsWith("Build banner, Identity, Times, Test as run", editor.Selected!.LayoutSummary);
        Assert.DoesNotContain("Sweep points", editor.Templates[1].LayoutSummary);

        // Edit layout… opens the layout window on the blocks of the template and takes its result; the other template is not changed
        editor.EditLayout = (kind, name, blocks) =>
        {
            Assert.Equal(ReportKind.Radiated, kind);
            Assert.Equal("Full report", name);
            var edited = blocks.Where(b => b.Kind != "sweep-points").ToList();
            edited.Insert(0, ReportBlock.Of("heading", ("text", "Test report")));
            return edited;
        };
        editor.EditLayoutCommand.Execute(null);
        Assert.StartsWith("Heading, Build banner", editor.Selected.LayoutSummary);
        Assert.DoesNotContain(editor.Templates[0].Template.Blocks, b => b.Kind == "sweep-points");
        Assert.Empty(editor.Templates[1].Template.Blocks); // still the tick template, until saved
        editor.Selected = editor.Templates[1];
        editor.EverythingCommand.Execute(null);
        Assert.Equal(ReportBlocks.Everything(ReportKind.Radiated).Count, editor.Templates[1].Template.Blocks.Count);
        editor.Selected = editor.Templates[0];

        // add, duplicate, rename, remove; the editor says what the problems are
        editor.AddCommand.Execute(null);
        Assert.Equal("New report", editor.Selected!.Name);
        editor.Selected.Name = "Results";
        Assert.Contains("Two report templates have the name 'Results'", editor.Problem());
        editor.Selected.Name = "Customer";
        editor.DuplicateCommand.Execute(null);
        Assert.Equal("Customer copy", editor.Selected!.Name);
        editor.Selected.Name = " ";
        Assert.Contains("must have a name", editor.Problem());
        editor.RemoveCommand.Execute(null);
        Assert.Equal("", editor.Problem());
        var result = editor.Result();
        Assert.Equal(new[] { "Full report", "Results", "Customer" }, result.Select(t => t.Name));
        Assert.All(result, t => Assert.NotEmpty(t.Blocks)); // saved as blocks, every one
        // the last one cannot be removed
        while (editor.Templates.Count > 1) { editor.Selected = editor.Templates[^1]; editor.RemoveCommand.Execute(null); }
        Assert.False(editor.RemoveCommand.CanExecute(null));

        // the picks of a test template: offered from Settings, the list of the template written as ticks change, an old name flagged
        var chosen = new List<string> { "Results", "Old name" };
        var picks = new ReportPicksViewModel(chosen, new[] { ("Full report", "everything"), ("Results", "for a reader") });
        Assert.Equal(new[] { "Full report", "Results", "Old name" }, picks.Rows.Select(r => r.Name));
        Assert.False(picks.Rows[2].IsKnown);
        Assert.Contains("not in Settings", picks.Rows[2].Label);
        Assert.True(picks.Rows[1].IsOn);
        picks.Rows[0].IsOn = true;
        picks.Rows[2].IsOn = false;
        Assert.Equal(new[] { "Full report", "Results" }, chosen);
        Assert.Equal("Full report, Results", picks.Summary);

        // a previewer with no record of its kind draws nothing and says so
        using (var none = new ReportPreviewer(_data, new ReportSettings(), ReportKind.Conducted))
        {
            Assert.False(none.HasRecord);
            Assert.Null(none.Render(ReportBlocks.Everything(ReportKind.Conducted), anchors: true));
        }

        // the model of the layout editor: move, add after the selection (a section one time, text as many times as wanted), hide, remove, settings
        var lv = new ReportLayoutViewModel(ReportKind.Emissions, ReportBlocks.ResultsLayout(ReportKind.Emissions));
        Assert.Equal("banners", lv.Blocks[0].Block.Kind);
        Assert.Same(lv.Blocks[0], lv.Selected);
        lv.Selected = lv.Blocks.First(b => b.Block.Kind == "finals");
        lv.Insert("heading");
        Assert.Equal("heading", lv.Selected!.Block.Kind);
        Assert.Equal(lv.Blocks.IndexOf(lv.Blocks.First(b => b.Block.Kind == "finals")) + 1, lv.Blocks.IndexOf(lv.Selected));
        Assert.True(lv.Palette.SelectMany(g => g.Items).First(i => i.Kind.Kind == "heading").CanAdd);     // text: as many times as wanted
        Assert.False(lv.Palette.SelectMany(g => g.Items).First(i => i.Kind.Kind == "finals").CanAdd);     // a section: one time
        Assert.True(lv.Palette.SelectMany(g => g.Items).First(i => i.Kind.Kind == "tables").CanAdd);      // not in the Results layout
        lv.Settings.First(s => s.Label == "Text").Text = "Report for {EUT}";
        Assert.Equal("Report for {EUT}", lv.Selected.Block.Get("text"));
        Assert.Contains("\u201cReport for {EUT}\u201d", lv.Selected.Summary);
        lv.MoveUpCommand.Execute(null);
        Assert.Equal("heading", lv.Blocks[lv.Blocks.IndexOf(lv.Blocks.First(b => b.Block.Kind == "finals")) - 1].Block.Kind);
        lv.MoveTo(lv.Blocks.IndexOf(lv.Selected), 0);                                   // a drag to the top
        Assert.Equal("heading", lv.Blocks[0].Block.Kind);
        lv.Selected = lv.Blocks.First(b => b.Block.Kind == "chart-all");
        lv.Settings.First(s => s.IsCheck).IsOn = true;
        Assert.True(lv.Selected.Block.Is("png"));
        lv.ToggleHiddenCommand.Execute(null);
        Assert.True(lv.Selected.Hidden);
        Assert.Contains("1 hidden", lv.CountText);
        lv.RemoveCommand.Execute(lv.Blocks.First(b => b.Block.Kind == "six-highest"));
        Assert.DoesNotContain(lv.Blocks, b => b.Block.Kind == "six-highest");
        var saved = lv.Result();
        Assert.Equal("heading", saved[0].Kind);
        Assert.True(saved.First(b => b.Kind == "chart-all").Hidden);
        Assert.True(saved.First(b => b.Kind == "chart-all").Is("png"));
        lv.ResultsCommand.Execute(null);
        Assert.DoesNotContain(lv.Blocks, b => b.Block.Kind == "heading");

        // the template editors offer the lab's templates of their kind and put the ticks into the saved template
        var main = new MainViewModel(_data, new AppSettings());
        var radiated = new TemplateEditViewModel(new TestTemplate { Name = "T" }, main);
        Assert.Equal(new[] { "Full report", "Results" }, radiated.ReportPicks.Rows.Select(r => r.Name));
        radiated.ReportPicks.Rows[1].IsOn = true;
        Assert.Equal(new[] { "Results" }, radiated.Model.ReportTemplates);

        var emissions = new EmissionsTemplateEditorViewModel(new EmissionsTemplate { Name = "E", ReportTemplates = { "Results" } },
            new Dictionary<string, EmissionsFactor>(), new Dictionary<string, LimitLine>(), null, null, main.Settings.Reports.Emissions.Select(r => (r.Name, r.Description)));
        Assert.True(emissions.ReportPicks.Rows.Single(r => r.Name == "Results").IsOn);
        emissions.ReportPicks.Rows.Single(r => r.Name == "Full report").IsOn = true;
        var errors = new List<string>();
        Assert.Equal(new[] { "Full report", "Results" }, emissions.Build(errors)?.ReportTemplates);
    }
}
