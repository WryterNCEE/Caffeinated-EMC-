using Caffeinated.Core;
using Caffeinated.Data;

namespace Caffeinated.Tests;

/// <summary>
/// Reports that the lab can configure for all three windows. The parts are: the named report templates of the lab
/// (Settings → Reports), the sections that each builder obeys, the heading and footer lines of the lab, and the
/// writer that puts a report next to the record.
/// </summary>
public sealed class ReportTemplatesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "caffeinated-rpt-" + Guid.NewGuid().ToString("n"));

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch (IOException) { }
    }

    private static TestSession Radiated() => new()
    {
        Id = "S-RPT", Operator = "kramer", Outcome = "completed", StartedAt = DateTimeOffset.UtcNow, EndedAt = DateTimeOffset.UtcNow.AddMinutes(9),
        Details = new RunDetails { JobReference = "J-7", Eut = "Widget", EutSerial = "W-1", PerformanceCriterion = "A", SetupPhotos = { "photos/front.jpg" } },
        PositionSetups = { new PositionSetup("Face 1 / V", "80-1000 MHz", "Vertical", "BILOG", 3) },
        PlanIssues = { "cal table older than 90 days" },
        Points =
        {
            new PointResult(80e6, "Face 1 / V", "80-1000 MHz", -20, 10, 10.2, 0.1, PointVerdict.Pass),
            new PointResult(81e6, "Face 1 / V", "80-1000 MHz", -20, 10, 9.9, 0.1, PointVerdict.Pass),
        },
        Events = { new SessionEvent(DateTimeOffset.UtcNow, "run.started", "the twin") },
    };

    [Fact]
    public void Every_block_of_every_kind_is_catalogued_once_and_a_tick_template_becomes_its_blocks_in_the_issued_order()
    {
        foreach (var kind in new[] { ReportKind.Radiated, ReportKind.Emissions })
        {
            var catalogue = ReportBlocks.For(kind);
            Assert.Equal(catalogue.Count, catalogue.Select(k => k.Kind).Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.All(catalogue, k => Assert.Contains(k.Group, ReportBlocks.GroupOrder));
            // every kind has the common blocks; the sections are the issued layout, each section one time
            foreach (var common in new[] { "heading", "paragraph", "image", "pagebreak", "signatures" }) Assert.NotNull(ReportBlocks.Find(kind, common));
            var everything = ReportBlocks.Everything(kind);
            Assert.Equal(everything.Count, everything.Select(b => b.Kind).Distinct().Count());
            Assert.All(everything, b => Assert.True(ReportBlocks.Find(kind, b.Kind)!.Once));
            Assert.DoesNotContain(everything, b => b.Kind == "signatures");
            Assert.True(ReportBlocks.ResultsLayout(kind).Count < everything.Count);
            // a new block has its settings at their defaults
            var heading = ReportBlocks.Find(kind, "heading")!.New();
            Assert.Equal("{Template}", heading.Get("text"));
        }

        // every tick of a tick template is one block, in the issued order; off = absent; the chart PNG tick = the setting of the chart block
        var radiated = ReportBlocks.From(RadiatedReportOptions.Everything);
        Assert.Equal(ReportBlocks.Everything(ReportKind.Radiated).Select(b => b.Kind), radiated.Select(b => b.Kind));
        var results = ReportBlocks.From(RadiatedReportOptions.Results);
        foreach (var gone in new[] { "hardware-setups", "readiness", "notes", "sweep-points", "event-log" }) Assert.DoesNotContain(results, b => b.Kind == gone);
        Assert.Contains(results, b => b.Kind == "chart" && !b.Is("png"));
        var signed = RadiatedReportOptions.Results; signed.Signatures = true; signed.ChartAsPng = true;
        var blocks = ReportBlocks.From(signed);
        Assert.Equal("signatures", blocks[^1].Kind);
        Assert.True(blocks.First(b => b.Kind == "chart").Is("png"));
        var emissions = ReportBlocks.From(new EmissionsReportOptions { Times = false, ChartsAsPng = true });
        Assert.DoesNotContain(emissions, b => b.Kind is "times" or "scans");
        Assert.All(emissions.Where(b => b.Kind.StartsWith("chart")), b => Assert.True(b.Is("png")));
        Assert.Contains(emissions, b => b.Kind == "verdict");

        // a template: its own blocks, or if it has none, the blocks of the tick template
        var t = new ReportTemplate<RadiatedReportOptions> { Name = "x", Options = RadiatedReportOptions.Results };
        Assert.Equal(results.Select(b => b.Kind), t.EffectiveBlocks().Select(b => b.Kind));
        t.Blocks = new List<ReportBlock> { ReportBlock.Of("finals"), ReportBlock.Of("heading", ("text", "Hello")) };
        Assert.Equal(new[] { "finals", "heading" }, t.EffectiveBlocks().Select(b => b.Kind));
        Assert.Equal(ReportKind.Radiated, t.Kind);
        var copy = t.Copy();
        copy.Blocks[1].Settings["text"] = "changed";
        Assert.Equal("Hello", t.Blocks[1].Get("text"));
        Assert.Equal("Final measurements, Heading", ReportBlocks.Describe(ReportKind.Emissions, t.Blocks));
        t.Blocks[0].Hidden = true;
        Assert.Equal("Heading (1 hidden)", ReportBlocks.Describe(ReportKind.Emissions, t.Blocks));
        Assert.Equal("Widget for J-7 — [unknown]", ReportBlocks.Fill("{EUT} for {job} — {Unknown}", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["EUT"] = "Widget", ["Job"] = "J-7" }).Replace("{Unknown}", "[unknown]"));
    }

    [Fact]
    public void A_layout_prints_its_blocks_in_its_order_with_the_labs_text_and_skips_hidden_ones()
    {
        var session = Radiated();
        var snap = new SessionSnapshot { Template = new TestTemplate { Name = "T", Standard = "IEC 61000-4-3" } };
        var layout = new List<ReportBlock>
        {
            ReportBlock.Of("heading", ("text", "Report for {EUT} ({Job})")),
            ReportBlock.Of("paragraph", ("text", "Tested on {Date} by {Operator}.\nTemplate {Template}.")),
            ReportBlock.Of("sweep-points"),
            ReportBlock.Of("pagebreak"),
            ReportBlock.Of("identity"),
            new ReportBlock { Kind = "event-log", Hidden = true },
            ReportBlock.Of("signatures", ("roles", "Tested by, Checked by, Approved by")),
            ReportBlock.Of("image"),
            ReportBlock.Of("made-up-later"),
        };
        var html = SessionReport.Html(session, snap, layout: layout, logo: "logo.png");
        // the order is that of the layout: points before identity, the heading first
        var heading = html.IndexOf("Report for Widget (J-7)", StringComparison.Ordinal);
        var points = html.IndexOf("<h2>Sweep points</h2>", StringComparison.Ordinal);
        var pageBreak = html.IndexOf("page-break-after", StringComparison.Ordinal);
        var identity = html.IndexOf("Job / test plan", StringComparison.Ordinal);
        Assert.True(heading > 0 && heading < points && points < pageBreak && pageBreak < identity, $"{heading} {points} {pageBreak} {identity}");
        Assert.Contains("Tested on " + session.StartedAt.ToLocalTime().ToString("yyyy-MM-dd") + " by kramer.<br>Template T.", html);
        Assert.DoesNotContain("<h2>Event log</h2>", html);          // hidden
        Assert.DoesNotContain("Readiness at start", html);           // not in the layout
        Assert.Contains("<td>Checked by</td>", html);                 // the roles given
        Assert.Contains("<img src='logo.png'", html);                 // the logo, copied next to the page
        Assert.DoesNotContain("made-up-later", html);                 // an unknown kind prints nothing
        Assert.Contains("Record S-RPT, reported ", html);
        // no logo file: the block prints nothing; a text with no placeholders prints as typed
        Assert.DoesNotContain("<img src='logo", SessionReport.Html(session, snap, layout: layout));
        // the issued report is the Everything layout, as before: the same page up to the footer line
        var issuedHtml = SessionReport.Html(session, snap);
        var everything = SessionReport.Html(session, snap, layout: ReportBlocks.Everything(ReportKind.Radiated));
        Assert.Equal(issuedHtml[..issuedHtml.IndexOf("<p style='color:#8C97A6'>Generated by", StringComparison.Ordinal)],
                     everything[..everything.IndexOf("<p class='note'>Record S-RPT, reported", StringComparison.Ordinal)]);

        // anchors for the pane of the editor: each printed block has a wrapper with its index in the layout (a hidden block keeps its index and prints nothing), and the script is there one time
        var anchored = SessionReport.Html(session, snap, layout: layout, anchors: true);
        Assert.Contains("<div class='blk' data-block='0'>", anchored);
        Assert.Contains("<div class='blk' data-block='4'>", anchored);
        Assert.DoesNotContain("data-block='5'", anchored);
        Assert.Contains("<div class='blk' data-block='6'>", anchored);
        Assert.Equal(1, anchored.Split("window.caffeinatedSelect=").Length - 1);
        Assert.Contains(".blk.sel { outline", anchored);
        Assert.DoesNotContain("data-block=", html);
    }

    [Fact]
    public void The_settings_start_with_a_full_and_a_results_template_of_each_kind_and_round_trip()
    {
        var s = new ReportSettings();
        foreach (var names in new[] { s.Radiated.Select(t => t.Name), s.Emissions.Select(t => t.Name) })
            Assert.Equal(new[] { ReportSettings.FullName, ReportSettings.ResultsName }, names);
        Assert.NotNull(ReportSettings.Find(s.Radiated, "results"));   // the case of the letters is not important
        Assert.Null(ReportSettings.Find(s.Radiated, "Customer"));

        s.Header.LabName = "Example Lab";
        s.Radiated.Add(new ReportTemplate<RadiatedReportOptions> { Name = "Customer: no trail", Description = "for the customer", Options = RadiatedReportOptions.Results });
        s.Radiated[2].Options.Signatures = true;
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "r.json");
        JsonStore.Save(path, s);
        var back = JsonStore.Load<ReportSettings>(path);
        Assert.Equal("Example Lab", back.Header.LabName);
        Assert.Equal(3, back.Radiated.Count);
        Assert.True(back.Radiated[2].Options.Signatures);
        Assert.False(back.Radiated[2].Options.SweepPoints);
        Assert.Equal("Customer_ no trail", back.Radiated[2].FolderName); // the name as a safe folder name
        // a copy is a copy
        var copy = back.Copy();
        copy.Radiated[2].Options.Signatures = false;
        Assert.True(back.Radiated[2].Options.Signatures);
        // a settings file from before the lists existed keeps the defaults
        File.WriteAllText(path, "{ \"Header\": { \"LabName\": \"old\" } }");
        Assert.Equal(2, JsonStore.Load<ReportSettings>(path).Emissions.Count);
    }

    [Fact]
    public void A_radiated_report_takes_its_sections_the_labs_lines_and_signatures_and_says_it_was_drawn_afterwards()
    {
        var session = Radiated();
        var snap = new SessionSnapshot { Template = new TestTemplate { Name = "T", Standard = "IEC 61000-4-3" } };
        var issued = SessionReport.Html(session, snap);
        foreach (var section in new[] { "Test as run", "Band segments", "Hardware setups", "Readiness at start", "Sweep points", "Event log", "Result summary", "<h2>Positions</h2>", "Generated by Caffeinated EMC" })
            Assert.Contains(section, issued);
        Assert.DoesNotContain("Tested by", issued);
        Assert.DoesNotContain("reported ", issued);

        var header = new ReportHeader { LabName = "Example EMC Lab", Subtitle = "A2LA 1234.56", Footer = "Confidential — for the client named above" };
        var o = RadiatedReportOptions.Results;
        o.Signatures = true;
        var results = SessionReport.Html(session, snap, options: o, header: header);
        foreach (var gone in new[] { "Hardware setups", "Readiness at start", "Sweep points", "Event log", "Generated by Caffeinated EMC" })
            Assert.DoesNotContain(gone, results);
        foreach (var kept in new[] { "Test as run", "Band segments", "Result summary", "<h2>Positions</h2>", "Forward power vs frequency", "<svg " })
            Assert.Contains(kept, results);
        Assert.Contains("Example EMC Lab", results);
        Assert.Contains("A2LA 1234.56", results);
        Assert.Contains("Confidential — for the client named above", results);
        Assert.Contains("Tested by", results);
        Assert.Contains("Record S-RPT, reported ", results);
        Assert.True(results.IndexOf("Example EMC Lab", StringComparison.Ordinal) < results.IndexOf("<h1>", StringComparison.Ordinal));

        // the chart is the image from the window when the options ask for it and the image is given; nothing at all when the chart is off
        o.ChartAsPng = true;
        Assert.Contains("<img src='charts/fwd.png'", SessionReport.Html(session, snap, options: o, chartPng: "charts/fwd.png"));
        o.Chart = false;
        Assert.DoesNotContain("Forward power vs frequency", SessionReport.Html(session, snap, options: o, chartPng: "charts/fwd.png"));
        // identity off: no EUT line; times off: no Started line
        var bare = SessionReport.Html(session, snap, options: new RadiatedReportOptions { Identity = false, Times = false });
        Assert.DoesNotContain("Widget", bare);
        Assert.DoesNotContain("Started (UTC)", bare);
        // an amendment always contains the notes, for any setting of the template
        var notes = new[] { new SessionNote(DateTimeOffset.UtcNow, "kramer", "looked again") };
        Assert.Contains("looked again", SessionReport.Html(session, snap, notes, 1, new RadiatedReportOptions { Notes = false }));
        Assert.DoesNotContain("looked again", SessionReport.Html(session, snap, notes, null, new RadiatedReportOptions { Notes = false }));
    }

    [Fact]
    public void The_writer_puts_a_report_and_its_pictures_in_a_folder_of_its_own_and_leaves_the_record_alone()
    {
        var results = Path.Combine(_root, "Results");
        var session = Radiated();
        session.Details!.SetupPhotos.Clear();
        var record = SessionExport.Write(session, results);
        Directory.CreateDirectory(Path.Combine(record, "photos"));
        File.WriteAllBytes(Path.Combine(record, "photos", "front.jpg"), new byte[] { 0xFF, 0xD8 });
        session.Details.SetupPhotos.Add("photos/front.jpg");
        var manifestBefore = File.ReadAllText(Path.Combine(record, SessionIntegrity.ManifestName));

        var data = new CaffeinatedDataLayout(_root);
        var out1 = ReportWriter.DefaultFolder(data, record);
        Assert.Equal(Path.Combine(_root, "Reports", Path.GetFileName(record)), out1);
        var logoFile = Path.Combine(_root, "lab-logo.png");
        File.WriteAllBytes(logoFile, new byte[] { 0x89, 0x50, 0x4E, 0x47 });
        var layout = ReportBlocks.ResultsLayout(ReportKind.Radiated);
        layout.Insert(0, ReportBlock.Of("image"));
        var page = ReportWriter.Radiated(Path.Combine(out1, "Results"), session, null, layout, new ReportHeader { LabName = "Example Lab", LogoFile = logoFile }, null, null, record);
        Assert.True(File.Exists(Path.Combine(out1, "Results", "logo.png")));      // the logo, copied next to the page
        Assert.Contains("<img src='logo.png'", File.ReadAllText(page));
        Assert.Equal(Path.Combine(out1, "Results", "report.html"), page);
        Assert.True(File.Exists(Path.Combine(out1, "Results", "photos", "front.jpg"))); // the picture that the page links, copied next to it
        Assert.Contains("Example Lab", File.ReadAllText(page));
        Assert.Equal(manifestBefore, File.ReadAllText(Path.Combine(record, SessionIntegrity.ManifestName)));
        Assert.Empty(Directory.GetFiles(record, "*", SearchOption.AllDirectories).Where(f => f.Contains("Reports")));
        // photos not in the layout: not copied
        var plain = ReportBlocks.ResultsLayout(ReportKind.Radiated).Where(b => b.Kind != "photos").ToList();
        ReportWriter.Radiated(Path.Combine(out1, "Plain"), session, null, plain, null, null, null, record);
        Assert.False(Directory.Exists(Path.Combine(out1, "Plain", "photos")));
    }
}
