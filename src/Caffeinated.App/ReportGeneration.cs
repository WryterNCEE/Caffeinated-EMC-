using System.IO;
using System.Windows;
using Caffeinated.Core;
using Caffeinated.Data;

namespace Caffeinated.App;

/// <summary>
/// Reports written from a record with one of the report templates of the lab (Settings → Reports), the same for
/// each kind of record: at close, the reports that the test template names; after that, each of them from Report…
/// on a record. Each report goes to CaffeinatedData\Reports\&lt;record&gt;\&lt;report template&gt;\ (report.html and
/// charts\) — never into the record: the files and the manifest of the record stay as they were at close. The chart
/// images are the drawings of the windows.
/// </summary>
public static class ReportGeneration
{
    /// <summary>Draws the emissions chart to a PNG (the control of the window). A test replaces it.</summary>
    public static Action<EmissionsRun, IReadOnlyList<EmissionsBand>, EmissionsBand?, string> RenderEmissionsChart { get; set; } = (run, bands, band, path) => EmissionsChartExport.Png(run, bands, band, path);

    /// <summary>Draws the radiated forward-power chart to a PNG (the control of the window). A test replaces it.</summary>
    public static Action<TestSession, string> RenderRadiatedChart { get; set; } = (session, path) => SweepChartExport.Png(session, path);

    /// <summary>Draws one line of a conducted emissions record to a PNG (the control of the window). A test replaces it.</summary>
    public static Action<ConductedRun, string, string> RenderConductedChart { get; set; } = (run, line, path) => ConductedChartExport.Png(run, line, path);

    /// <summary>The folder where the reports of a record for one template go.</summary>
    public static string FolderFor<T>(CaffeinatedDataLayout data, string recordDir, ReportTemplate<T> template) where T : class, new() =>
        Path.Combine(ReportWriter.DefaultFolder(data, recordDir), template.FolderName);

    /// <summary>The kind of record that a folder contains, as its own file shows; null if the folder is not a record.</summary>
    public static string? KindOf(string recordDir) =>
        EmissionsRecords.IsRecord(recordDir) ? "emissions"
        : ConductedRecords.IsRecord(recordDir) ? "conducted"
        : File.Exists(Path.Combine(recordDir, "session.json")) ? "radiated" : null;

    /// <summary>If a layout prints a chart block of this kind as the PNG of the window.</summary>
    private static bool WantsPng(IReadOnlyList<ReportBlock> layout, string kind) =>
        layout.Any(b => !b.Hidden && b.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase) && b.Is("png"));

    /// <summary>A radiated immunity report from a record folder. Returns the path of the page.</summary>
    public static string Radiated(CaffeinatedDataLayout data, string recordDir, ReportTemplate<RadiatedReportOptions> template, ReportHeader header,
                                  Action<TestSession, string>? render = null) =>
        Radiated(data, recordDir, FolderFor(data, recordDir, template), template.EffectiveBlocks(), header, render);

    /// <summary>A radiated immunity report from a record folder with a layout, to a folder. Returns the path of the page.</summary>
    public static string Radiated(CaffeinatedDataLayout data, string recordDir, string folder, IReadOnlyList<ReportBlock> layout, ReportHeader header,
                                  Action<TestSession, string>? render = null)
    {
        var session = JsonStore.Load<TestSession>(Path.Combine(recordDir, "session.json"));
        var snapshot = SessionSnapshotFiles.Load(Path.Combine(recordDir, "snapshot"));
        return RadiatedFrom(session, snapshot, recordDir, folder, layout, header, render, Notes(recordDir));
    }

    /// <summary>The same from a record that is already read (the previewer draws many times from one read).</summary>
    public static string RadiatedFrom(TestSession session, SessionSnapshot? snapshot, string recordDir, string folder, IReadOnlyList<ReportBlock> layout, ReportHeader header,
                                      Action<TestSession, string>? render, IReadOnlyList<SessionNote>? notes, bool anchors = false)
    {
        string? chart = null;
        if (WantsPng(layout, "chart") && session.Points.Count > 1)
        {
            (render ?? RenderRadiatedChart)(session, Path.Combine(folder, "charts", "forward-power.png"));
            chart = "charts/forward-power.png";
        }
        return ReportWriter.Radiated(folder, session, snapshot, layout, header, chart, notes, recordDir, anchors);
    }

    /// <summary>An emissions report from a record folder. The window draws the charts if a chart block asks for them. PNGs only writes only the images. Returns the path of the page, or the charts folder.</summary>
    public static string Emissions(CaffeinatedDataLayout data, string recordDir, ReportTemplate<EmissionsReportOptions> template, ReportHeader header, bool pngsOnly = false,
                                   Action<EmissionsRun, IReadOnlyList<EmissionsBand>, EmissionsBand?, string>? render = null) =>
        Emissions(recordDir, FolderFor(data, recordDir, template), template.EffectiveBlocks(), header, pngsOnly, render);

    /// <summary>An emissions report from a record folder with a layout, to a folder.</summary>
    public static string Emissions(string recordDir, string folder, IReadOnlyList<ReportBlock> layout, ReportHeader header, bool pngsOnly = false,
                                   Action<EmissionsRun, IReadOnlyList<EmissionsBand>, EmissionsBand?, string>? render = null) =>
        EmissionsFrom(EmissionsRecords.Load(recordDir), folder, layout, header, pngsOnly, render, Notes(recordDir));

    /// <summary>The same from a record that is already read.</summary>
    public static string EmissionsFrom(EmissionsRun run, string folder, IReadOnlyList<ReportBlock> layout, ReportHeader header, bool pngsOnly,
                                       Action<EmissionsRun, IReadOnlyList<EmissionsBand>, EmissionsBand?, string>? render, IReadOnlyList<SessionNote>? notes, bool anchors = false)
    {
        render ??= RenderEmissionsChart;
        var charts = new Dictionary<string, string>();
        var allPng = pngsOnly || WantsPng(layout, "chart-all");
        var bandPng = pngsOnly || WantsPng(layout, "chart-band");
        if (allPng || bandPng)
        {
            var bands = run.Template.Bands;
            if (bands.Count > 1 && allPng)
            {
                render(run, bands, null, Path.Combine(folder, "charts", "all bands.png"));
                charts["*"] = "charts/all bands.png";
            }
            if (bandPng)
                foreach (var b in bands.Where(b => run.Scans.Any(s => s.Band == b.Name && s.Points.Count > 0)))
                {
                    var file = CaffeinatedDataLayout.SafeFile($"{b.Name}.png");
                    render(run, bands, b, Path.Combine(folder, "charts", file));
                    charts[b.Name] = "charts/" + file;
                }
        }
        if (pngsOnly) { Directory.CreateDirectory(Path.Combine(folder, "charts")); return Path.Combine(folder, "charts"); }
        return EmissionsReportWriter.Write(folder, run, layout, charts, notes, header, anchors);
    }

    /// <summary>A conducted emissions report from a record folder. The window draws the chart of each line if the chart block asks for it. PNGs only writes only the images. Returns the path of the page, or the charts folder.</summary>
    public static string Conducted(CaffeinatedDataLayout data, string recordDir, ReportTemplate<ConductedReportOptions> template, ReportHeader header, bool pngsOnly = false,
                                   Action<ConductedRun, string, string>? render = null) =>
        Conducted(recordDir, FolderFor(data, recordDir, template), template.EffectiveBlocks(), header, pngsOnly, render);

    /// <summary>A conducted emissions report from a record folder with a layout, to a folder.</summary>
    public static string Conducted(string recordDir, string folder, IReadOnlyList<ReportBlock> layout, ReportHeader header, bool pngsOnly = false,
                                   Action<ConductedRun, string, string>? render = null) =>
        ConductedFrom(ConductedRecords.Load(recordDir), folder, layout, header, pngsOnly, render, Notes(recordDir));

    /// <summary>The same from a record that is already read.</summary>
    public static string ConductedFrom(ConductedRun run, string folder, IReadOnlyList<ReportBlock> layout, ReportHeader header, bool pngsOnly,
                                       Action<ConductedRun, string, string>? render, IReadOnlyList<SessionNote>? notes, bool anchors = false)
    {
        render ??= RenderConductedChart;
        var charts = new Dictionary<string, string>();
        if (pngsOnly || WantsPng(layout, "chart-line"))
            foreach (var line in run.Lines.Where(l => l.PeakPoints.Count > 1))
            {
                var file = CaffeinatedDataLayout.SafeFile($"{line.Line}.png");
                render(run, line.Line, Path.Combine(folder, "charts", file));
                charts[line.Line] = "charts/" + file;
            }
        if (pngsOnly) { Directory.CreateDirectory(Path.Combine(folder, "charts")); return Path.Combine(folder, "charts"); }
        return ConductedReportWriter.Write(folder, run, layout, charts, notes, header, anchors);
    }

    /// <summary>The newest record of a kind under Results (for a preview if no record is given); null if there is none.</summary>
    public static string? NewestRecord(CaffeinatedDataLayout data, ReportKind kind)
    {
        var dirs = kind == ReportKind.Emissions
            ? (Directory.Exists(EmissionsRecords.Root(data)) ? Directory.EnumerateDirectories(EmissionsRecords.Root(data)).Where(EmissionsRecords.IsRecord) : Enumerable.Empty<string>())
            : kind == ReportKind.Conducted
            ? (Directory.Exists(ConductedRecords.Root(data)) ? Directory.EnumerateDirectories(ConductedRecords.Root(data)).Where(ConductedRecords.IsRecord) : Enumerable.Empty<string>())
            : SessionIntegrity.RecordFoldersIn(data.Results).Where(d => KindOf(d) == "radiated");
        return dirs.OrderByDescending(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase).FirstOrDefault();
    }

    /// <summary>
    /// A layout drawn one time from a record into a temporary folder: the given record, or the newest of that kind.
    /// Returns the path of the page; null if there is no record to draw from. The editor keeps a <see cref="ReportPreviewer"/> as an alternative.
    /// </summary>
    public static string? Preview(CaffeinatedDataLayout data, ReportSettings settings, ReportKind kind, IReadOnlyList<ReportBlock> layout, string? recordDir = null,
                                  Action<EmissionsRun, IReadOnlyList<EmissionsBand>, EmissionsBand?, string>? renderEmissions = null) =>
        new ReportPreviewer(data, settings, kind, recordDir, renderEmissions).Render(layout, false);

    /// <summary>A new folder below caffeinated-report-preview of the temp folder. The function deletes the previews of yesterday (temporary pages, never records).</summary>
    public static string NewPreviewFolder()
    {
        var root = Path.Combine(Path.GetTempPath(), "caffeinated-report-preview");
        if (Directory.Exists(root))
            foreach (var old in Directory.EnumerateDirectories(root).Where(d => Directory.GetLastWriteTimeUtc(d) < DateTime.UtcNow.AddDays(-1)))
                try { Directory.Delete(old, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* still open somewhere: the folder is deleted the next time */ }
        return Path.Combine(root, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("n")[..6]);
    }

    /// <summary>The notes and reviews added to a record, or null if it has none (or the program cannot read them).</summary>
    public static IReadOnlyList<SessionNote>? NotesOf(string recordDir) => Notes(recordDir);

    /// <summary>For each kind of record. Returns the path of the page, or throws if the template is not of the kind of the record.</summary>
    public static string Write(CaffeinatedDataLayout data, string recordDir, string templateName, ReportSettings settings,
                               Action<EmissionsRun, IReadOnlyList<EmissionsBand>, EmissionsBand?, string>? renderEmissions = null,
                               Action<ConductedRun, string, string>? renderConducted = null)
    {
        var kind = KindOf(recordDir) ?? throw new InvalidDataException($"not a record: {recordDir}");
        return kind switch
        {
            "emissions" => Emissions(data, recordDir, ReportSettings.Find(settings.Emissions, templateName) ?? throw Missing(templateName, kind), settings.Header, false, renderEmissions),
            "conducted" => Conducted(data, recordDir, ReportSettings.Find(settings.Conducted, templateName) ?? throw Missing(templateName, kind), settings.Header, false, renderConducted),
            _ => Radiated(data, recordDir, ReportSettings.Find(settings.Radiated, templateName) ?? throw Missing(templateName, kind), settings.Header),
        };
    }

    private static InvalidDataException Missing(string name, string kind) =>
        new($"Settings → Reports has no {kind} report template named '{name}'");

    /// <summary>
    /// At close: the report templates that the test template names, each written adjacent to the record. If Settings
    /// does not have a name, or a report cannot be written, the function tells <paramref name="log"/> and continues
    /// with the other reports. Never throws: the record is already closed and logged, and a report is a convenience
    /// drawn from the record.
    /// </summary>
    /// <returns>The pages written.</returns>
    public static IReadOnlyList<string> AtClose(CaffeinatedDataLayout data, string recordDir, IEnumerable<string> templateNames, ReportSettings settings, Action<string> log,
                                                Action<EmissionsRun, IReadOnlyList<EmissionsBand>, EmissionsBand?, string>? renderEmissions = null,
                                                Action<ConductedRun, string, string>? renderConducted = null)
    {
        var written = new List<string>();
        foreach (var name in templateNames.Where(n => n.Trim().Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var path = Write(data, recordDir, name.Trim(), settings, renderEmissions, renderConducted);
                written.Add(path);
                log($"report '{name.Trim()}' written: {path}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
            {
                log($"report '{name.Trim()}' NOT written: {ex.Message}");
            }
        }
        return written;
    }

    private static IReadOnlyList<SessionNote>? Notes(string recordDir)
    {
        try { var notes = SessionAmendments.ReadNotes(recordDir); return notes.Count > 0 ? notes : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; } // no notes: the report lists none
    }

    // ── Report… on a record: the dialog, then the writing, the same from any window ──

    /// <summary>The report template that was selected last in the dialog, for each kind, so that the next Report… starts there.</summary>
    private static readonly Dictionary<string, string> LastPicked = new(StringComparer.Ordinal);

    /// <summary>The dialog for a kind of record, with the previewer that the layout editor uses to draw from the given record. The tests replace it. Null = cancelled.</summary>
    public static Func<Window?, string, string, ReportSettings, ReportPreviewer, ReportChoice<RadiatedReportOptions>?> AskRadiated { get; set; } =
        (owner, name, folder, settings, preview) => ReportWindow.Ask(owner, name, folder, settings.Radiated, LastPicked.GetValueOrDefault("radiated"), preview);
    public static Func<Window?, string, string, ReportSettings, ReportPreviewer, ReportChoice<EmissionsReportOptions>?> AskEmissions { get; set; } =
        (owner, name, folder, settings, preview) => ReportWindow.Ask(owner, name, folder, settings.Emissions, LastPicked.GetValueOrDefault("emissions"), preview);
    public static Func<Window?, string, string, ReportSettings, ReportPreviewer, ReportChoice<ConductedReportOptions>?> AskConducted { get; set; } =
        (owner, name, folder, settings, preview) => ReportWindow.Ask(owner, name, folder, settings.Conducted, LastPicked.GetValueOrDefault("conducted"), preview);

    /// <summary>
    /// Report… on a record: asks which report template and which sections, writes the report, keeps the ticks as
    /// those of the template if asked (the settings are saved), and opens the page. Returns the written page (or the
    /// charts folder), or null if the report was cancelled or refused. <paramref name="tell"/> gets the description
    /// of the failure.
    /// </summary>
    public static string? AskAndWrite(Window? owner, CaffeinatedDataLayout data, AppSettings settings, string recordDir, Action<string> tell, bool open = true)
    {
        if (KindOf(recordDir) is not { } kind) { tell($"This folder is not a record: {recordDir}"); return null; }
        var name = Path.GetFileName(recordDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var folderBase = ReportWriter.DefaultFolder(data, recordDir);
        var reports = settings.Reports;
        var previewKind = kind switch { "emissions" => ReportKind.Emissions, "conducted" => ReportKind.Conducted, _ => ReportKind.Radiated };
        using var previewer = new ReportPreviewer(data, reports, previewKind, recordDir);
        try
        {
            string written;
            switch (kind)
            {
                case "emissions":
                {
                    if (AskEmissions(owner, name, folderBase, reports, previewer) is not { } c) return null;
                    LastPicked["emissions"] = c.Template.Name;
                    Keep(settings, data, reports.Emissions, c.Template, c.SaveToTemplate);
                    written = Emissions(data, recordDir, c.Template, reports.Header, c.PngsOnly);
                    break;
                }
                case "conducted":
                {
                    if (AskConducted(owner, name, folderBase, reports, previewer) is not { } c) return null;
                    LastPicked["conducted"] = c.Template.Name;
                    Keep(settings, data, reports.Conducted, c.Template, c.SaveToTemplate);
                    written = Conducted(data, recordDir, c.Template, reports.Header, c.PngsOnly);
                    break;
                }
                default:
                {
                    if (AskRadiated(owner, name, folderBase, reports, previewer) is not { } c) return null;
                    LastPicked["radiated"] = c.Template.Name;
                    Keep(settings, data, reports.Radiated, c.Template, c.SaveToTemplate);
                    written = Radiated(data, recordDir, c.Template, reports.Header);
                    break;
                }
            }
            if (open) Shell.Open(written, "the report");
            return written;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            tell($"The program could not write the report:\n\n{ex.Message}");
            return null;
        }
    }

    /// <summary>"Keep this layout as the template's": the copy of the dialog replaces the copy in Settings, and the settings are saved.</summary>
    private static void Keep<T>(AppSettings settings, CaffeinatedDataLayout data, List<ReportTemplate<T>> list, ReportTemplate<T> edited, bool keep) where T : class, new()
    {
        if (!keep) return;
        var i = list.FindIndex(t => t.Name.Equals(edited.Name, StringComparison.OrdinalIgnoreCase));
        if (i >= 0) list[i] = edited.Copy(); else list.Add(edited.Copy());
        settings.TrySave(data);
    }
}
