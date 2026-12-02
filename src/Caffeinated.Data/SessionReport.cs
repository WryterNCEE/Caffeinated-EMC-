using System.Globalization;
using System.Net;
using System.Text;
using Caffeinated.Core;

namespace Caffeinated.Data;

/// <summary>
/// The P1 HTML session summary: one self-contained report.html for each session folder —
/// no scripts, no external references, printable, mailable — the record that a person can read.
/// </summary>
public static class SessionReport
{
    public static void WriteInto(string sessionDir, TestSession s, SessionSnapshot? snapshot = null,
                                 IReadOnlyList<SessionNote>? notes = null) =>
        DurableFile.WriteAllText(Path.Combine(sessionDir, "report.html"), Html(s, snapshot, notes), Encoding.UTF8);

    /// <summary>The file name of amendment <paramref name="number"/>: report-amendment-01.html, 02, …</summary>
    public static string AmendmentName(int number) => $"report-amendment-{number:00}.html";

    /// <summary>
    /// An amended report (17025 7.5.2): the program keeps the original report.html exactly as issued. Each
    /// amendment is a new, numbered file that says what it amends and contains the notes up to that date.
    /// </summary>
    public static string WriteAmendment(string sessionDir, TestSession s, SessionSnapshot? snapshot, IReadOnlyList<SessionNote> notes, int number)
    {
        var path = Path.Combine(sessionDir, AmendmentName(number));
        DurableFile.WriteAllText(path, Html(s, snapshot, notes, number), Encoding.UTF8);
        return path;
    }

    /// <summary>The report that a reader should open: the newest amendment, or the report issued at close.</summary>
    public static string LatestIn(string sessionDir)
    {
        var amendments = Directory.Exists(sessionDir)
            ? Directory.EnumerateFiles(sessionDir, "report-amendment-*.html").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList()
            : new List<string>();
        return amendments.Count > 0 ? amendments[^1] : Path.Combine(sessionDir, "report.html");
    }

    /// <summary>With a snapshot, the report also says what was run and with which calibration,
    /// hardware and limits — this is what the report clauses of the standards ask for (IEC 61000-4-3:2020 clause 10,
    /// ISO 11452-1 6.5 / ISO 11452-2 9.4) and what an assessor reads first.</summary>
    /// <summary>The method of the cal table, and which of its files the record keeps (R-9).</summary>
    private static string MethodCell(CalTable c, SessionSnapshot snap)
    {
        if (c.Method.Length == 0) return "single point";
        var kept = new List<string>();
        if (snap.CalibrationMethods.Any(m => m.Name.Equals(c.Method, StringComparison.OrdinalIgnoreCase))) kept.Add("method file");
        if (snap.Attachments.Keys.Any(k => k.StartsWith("uniformity-" + CaffeinatedDataLayout.SafeFile(c.Name) + ".", StringComparison.OrdinalIgnoreCase)))
            kept.Add("uniformity report");
        return c.Method + (kept.Count > 0 ? $" ({string.Join(" and ", kept)} in snapshot/)" : "");
    }

    /// <summary>"2 positions: a, meets the criterion · b, meets the criterion", or "not assessed when the run ended".</summary>
    public static string EutResultLine(TestSession s)
    {
        if (s.EutResults.Count == 0) return "not assessed when the run ended";
        var scale = s.ResultScale.StartsWith("ISO", StringComparison.Ordinal) ? EutResultScale.Iso : EutResultScale.Iec;
        var failed = s.EutResults.Count(r => r.MeetsCriterion == false);
        return (failed > 0 ? $"DOES NOT MEET the criterion at {failed} of {s.EutResults.Count} position(s) — " : "") +
               string.Join(" · ", s.EutResults.Select(r =>
                   $"{r.Position}: {(r.Class == EutClass.NotAssessed ? "not assessed" : scale.LabelOf(r.Class))}" +
                   (r.MeetsCriterion switch { true => ", meets", false => ", does NOT meet", _ => "" })));
    }

    /// <summary>The placeholders that a heading or paragraph block can use, filled from this record.</summary>
    public static IReadOnlyDictionary<string, string> Placeholders(TestSession s, SessionSnapshot? snap)
    {
        var d = s.Details ?? new RunDetails();
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["EUT"] = d.Eut.Trim(), ["Serial"] = d.EutSerial.Trim(), ["Job"] = d.JobReference.Trim(),
            ["Date"] = s.StartedAt.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["Operator"] = s.Operator, ["Station"] = s.StationId, ["Record"] = s.Id, ["Outcome"] = s.Outcome,
            ["Template"] = snap?.Template.Name ?? s.TemplateId, ["Standard"] = snap?.Template.Standard ?? "",
            ["Criterion"] = d.PerformanceCriterion.Trim(), ["Mode"] = d.OperatingMode.Trim(), ["Supply"] = d.Supply.Trim(),
        };
    }

    /// <param name="options">The selected sections, as a tick template kept them; null = everything (the report issued at close, and an amendment).</param>
    /// <param name="header">The heading and footer lines of the lab (Settings → Reports); null = none.</param>
    /// <param name="chartPng">The chart as an image that the window made, with a path relative to the page: used if the chart block asks for a PNG.</param>
    /// <param name="layout">The blocks to print, in sequence (the blocks of a report template). They have priority over <paramref name="options"/>.</param>
    /// <param name="logo">The logo of the lab adjacent to the page, with a path relative to the page, for a "Lab logo" block; null = the block prints nothing.</param>
    /// <param name="anchors">For the preview of the layout editor: each block in a wrapper with its index, a click script and the selection style.</param>
    public static string Html(TestSession s, SessionSnapshot? snap = null, IReadOnlyList<SessionNote>? notes = null, int? amendment = null,
                              RadiatedReportOptions? options = null, ReportHeader? header = null, string? chartPng = null,
                              IReadOnlyList<ReportBlock>? layout = null, string? logo = null, bool anchors = false) =>
        Invariant.Run(() => HtmlHere(s, snap, notes, amendment, options, header, chartPng, layout, logo, anchors)); // one report, independent of the region settings of the PC (R-4)

    private static string HtmlHere(TestSession s, SessionSnapshot? snap, IReadOnlyList<SessionNote>? notes, int? amendment,
                                   RadiatedReportOptions? options, ReportHeader? header, string? chartPng, IReadOnlyList<ReportBlock>? layout, string? logo, bool anchors)
    {
        var inv = CultureInfo.InvariantCulture;
        string E(string t) => WebUtility.HtmlEncode(t);
        var issued = options is null && layout is null; // the page of the record itself, or an amendment of it
        var blocks = layout ?? (options is null ? ReportBlocks.Everything(ReportKind.Radiated) : ReportBlocks.From(options));
        var catalogue = ReportBlocks.For(ReportKind.Radiated);
        var values = Placeholders(s, snap);

        var counts = s.Points.GroupBy(p => p.Verdict).ToDictionary(g => g.Key, g => g.Count());
        int N(PointVerdict v) => counts.GetValueOrDefault(v);
        var outcomeClass = s.Outcome == "completed" && N(PointVerdict.Fail) == 0 ? "good" : "bad";

        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html><html><head><meta charset='utf-8'>");
        sb.AppendLine($"<title>Caffeinated EMC session {E(s.Id)}</title>");
        sb.AppendLine("""
            <style>
              body { font-family: 'Segoe UI', sans-serif; font-size: 13px; color: #22282F;
                     max-width: 960px; margin: 24px auto; padding: 0 16px; }
              h1 { font-size: 18px; border-bottom: 2px solid #1F6FB2; padding-bottom: 6px; }
              h2 { font-size: 14px; margin-top: 22px; color: #3A434E; }
              table { border-collapse: collapse; width: 100%; }
              th, td { border: 1px solid #D5DBE2; padding: 3px 8px; text-align: left;
                       font-variant-numeric: tabular-nums; }
              th { background: #EEF1F5; font-weight: 600; }
              .meta td:first-child { width: 190px; color: #5A6470; }
              .good { color: #1E9E5A; font-weight: 600; } .bad { color: #C93B36; font-weight: 600; }
              .warn { color: #B97800; font-weight: 600; }
              .Pass { color: #1E9E5A; } .Degraded { color: #B97800; }
              .Fail, .Inconclusive { color: #C93B36; }
              .mono { font-family: Consolas, monospace; font-size: 12px; }
              svg { border: 1px solid #D5DBE2; background: #fff; }
              .banner { background: #FFF3CD; border: 1px solid #E0B84A; color: #6B4E00;
                        padding: 8px 12px; margin: 10px 0; font-weight: 600; }
              .note { color: #5A6470; font-size: 12px; }
            """);
        sb.AppendLine(ReportParts.Css);
        if (anchors) sb.AppendLine(ReportParts.PreviewCss);
        sb.AppendLine("</style></head><body>");
        sb.AppendLine(ReportParts.Heading(header));

        sb.AppendLine($"<h1>Caffeinated EMC — Test Session {E(s.Id)}{(amendment is { } an ? $" — amendment {an}" : "")}</h1>");
        if (amendment is { } a)
            sb.AppendLine($"<div class='banner'>Amendment {a} of the report issued when the run closed (report.html, kept unchanged in this " +
                          $"folder). It adds the note{(notes?.Count == 1 ? "" : "s")} under <em>Notes added after the run</em>; nothing measured has changed.</div>");
        // which build: a pre-release or dirty-tree build says so before all other content (the "banners" block, first in the issued layout)
        var release = SoftwareIdentity.ReleaseNote(s.SoftwareVersion);
        if (s.IsPreCheck)
            sb.AppendLine("<div class='banner'>PRE-TEST CHECK of the test system (IEC 61000-4-3 8.3): the field at a point of the uniform " +
                          "field area, CW at the test level, at the first frequency of each band. No EUT was tested.</div>");

        // ── what every block draws on ─────────────────────────────────────
        void Meta(string k, string v, string cls = "") =>
            sb.AppendLine($"<tr><td>{E(k)}</td><td class='{cls}'>{E(v)}</td></tr>");
        // what was tested, for whom, compared with what (R-9) — the report says "not recorded", and never shows a blank
        var details = s.Details ?? new RunDetails();
        string Or(string v) => v.Trim().Length > 0 ? v.Trim() : "not recorded";
        var reviews = notes?.Where(n => n.IsReview).ToList() ?? new List<SessionNote>();
        // the test signal for each band, as the runner applied it (a template can modulate for each band —
        // ISO 11452-2 uses AM to 800 MHz and pulse above that)
        var signals = s.Points.Where(p => p.Modulation.Length > 0)
            .GroupBy(p => p.Segment).Select(g => $"{g.Key}: {g.First().Modulation}").ToList();

        // ── notes added after the run (17025 7.5.2: amendments, the original data untouched) ──
        void NotesSection()
        {
            if (notes is not { Count: > 0 }) return;
            sb.AppendLine("<h2>Notes and reviews added after the run</h2><table><tr><th>UTC</th><th>By</th><th>Kind</th><th>Text</th></tr>");
            foreach (var n in notes)
                sb.AppendLine($"<tr><td>{n.At.ToUniversalTime().ToString("yyyy-MM-dd HH:mm", inv)}</td><td>{E(n.Who)}</td>" +
                              $"<td>{E(n.IsReview ? "review" : "note")}</td><td>{E(n.Text)}</td></tr>");
            sb.AppendLine("</table><p class='note'>Appended to notes.log; nothing recorded during the run was changed. Each addition is in the audit log.</p>");
        }

        // ── the blocks, in the layout's order ─────────────────────────────
        for (var index = 0; index < blocks.Count; index++)
        {
            var block = blocks[index];
            if (block.Hidden) continue;
            var kind = catalogue.FirstOrDefault(k => k.Kind.Equals(block.Kind, StringComparison.OrdinalIgnoreCase));
            if (anchors) sb.AppendLine(ReportParts.AnchorOpen(index));
            switch (block.Kind.ToLowerInvariant())
            {
                case "banners":
                    if (release.Length > 0) sb.AppendLine($"<div class='banner'>⚠ {E(release)}</div>");
                    if (s.Simulated) sb.AppendLine("<div class='banner'>REHEARSAL on the simulated bench — no instrument was real; this is not a test result and must not be reported as one</div>");
                    break;

                case "identity":
                    sb.AppendLine("<table class='meta'>");
                    Meta("Outcome", s.Outcome, outcomeClass);
                    Meta("Template", snap is not null ? $"{snap.Template.Name} · {snap.Template.Standard} · id {s.TemplateId}" : s.TemplateId);
                    // on the scope of accreditation or not, and why — it is never necessary for a reader to assume it
                    if (s.ScopeStatement.Length > 0)
                        Meta("Accreditation", s.ScopeStatement, s.ScopeStatement.StartsWith("NOT", StringComparison.Ordinal) ? "warn" : "");
                    Meta("Job / test plan", Or(details.JobReference));
                    Meta("EUT", details.HasEut ? details.Eut.Trim() + (details.EutSerial.Trim().Length > 0 ? $", s/n {details.EutSerial.Trim()}" : "") : "not recorded",
                         details.HasEut ? "" : "warn");
                    if (details.AssociatedEquipment.Trim().Length > 0) Meta("Associated equipment", details.AssociatedEquipment.Trim());
                    if (details.OperatingMode.Trim().Length > 0) Meta("Operating mode", details.OperatingMode.Trim());
                    if (details.Monitoring.Trim().Length > 0) Meta("EUT monitoring", details.Monitoring.Trim());
                    if (details.Supply.Trim().Length > 0) Meta("EUT supply", details.Supply.Trim());
                    if (details.Placement.Trim().Length > 0) Meta("EUT placement", details.Placement.Trim());
                    if (details.SpecialConditions.Trim().Length > 0) Meta("Special conditions", details.SpecialConditions.Trim());
                    if (details.PerformanceLevel.Trim().Length > 0) Meta("Performance level (requestor)", details.PerformanceLevel.Trim());
                    Meta("Performance criterion", Or(details.PerformanceCriterion));
                    Meta("EUT result", EutResultLine(s), s.EutResults.Any(r => r.MeetsCriterion == false) ? "Fail" : "");
                    Meta("Reviewed", reviews.Count == 0 ? "not yet reviewed"
                        : string.Join(" · ", reviews.Select(r => $"by {r.Who} on {r.At.ToUniversalTime().ToString("yyyy-MM-dd", inv)}" +
                                                                (r.Text != "reviewed" ? $": {r.Text}" : ""))));
                    Meta("Station", s.StationId + (details.Chamber.Trim().Length > 0 ? $" · {details.Chamber.Trim()}" : ""));
                    Meta("Operator", s.WindowsAccount.Length > 0 && s.WindowsAccount != s.Operator
                        ? $"{s.Operator} (Windows account {s.WindowsAccount})" : s.Operator);
                    sb.AppendLine("</table>");
                    break;

                case "times":
                    sb.AppendLine("<table class='meta'>");
                    Meta("Started (UTC)", s.StartedAt.ToString("yyyy-MM-dd HH:mm:ss", inv));
                    Meta("Ended (UTC)", s.EndedAt?.ToString("yyyy-MM-dd HH:mm:ss", inv) ?? "—");
                    Meta("Software", s.SoftwareVersion);
                    Meta("Ambient / RH", $"{(s.AmbientTempC is "" ? "—" : s.AmbientTempC + " °C")} / " +
                                         $"{(s.HumidityPct is "" ? "—" : s.HumidityPct + " %")}");
                    sb.AppendLine("</table>");
                    break;

                case "test-as-run":
                {
                    // ── what was run, from the snapshot taken at run start (17025 7.5: enough to repeat) ──
                    if (snap is null)
                    {
                        if (signals.Count > 0) { sb.AppendLine("<table class='meta'>"); Meta("Test signal", string.Join(" · ", signals)); sb.AppendLine("</table>"); }
                        break;
                    }
                    var t = snap.Template;
                    sb.AppendLine("<h2>Test as run</h2><table class='meta'>");
                    if (t.Source.Length > 0) Meta("Source of the test", t.Source);
                    Meta("Test level", $"{t.TargetValue.ToString("G4", inv)} {(t.LeveledKind == LeveledKind.FieldStrength ? "V/m" : t.LeveledKind.ToString())}" +
                                       (t.Segments.Any(g => g.TargetValue is not null) ? " (per band below)" : ""));
                    Meta("Dwell", $"{t.DwellSeconds.ToString("G4", inv)} s per frequency");
                    // the substitution method as the run used it (S-1): forward power as the reference, or the replay that the template selected
                    var computed = snap.CalTables.Where(c => c.ForwardPowerIsNominal).Select(c => c.Name).ToList();
                    Meta("Level setting", t.Levelling == PlaybackLevelling.GeneratorLevel
                        ? "calibrated generator level replayed, forward power checked (the template's choice)"
                        : "generator levelled on forward power to the calibration's recorded value (substitution)" +
                          (computed.Count > 0 ? $"; replayed instead where the cal table's forward power was computed ({string.Join(", ", computed)})" : ""));
                    Meta("Modulation", t.Modulation.Describe() + (t.Segments.Any(g => g.Modulation is not null) ? " (per band below)" : ""));
                    if (signals.Count > 0) Meta("Test signal", string.Join(" · ", signals));
                    Meta("Positions", string.Join(" · ", t.Positions));
                    Meta("Safety margins", t.Margins.Describe());
                    Meta("Threshold search", t.ThresholdSearchEnabled
                        ? $"on EUT failure: {t.ThresholdStepDb.ToString("G3", inv)} dB steps down to −{t.ThresholdFloorDb.ToString("G3", inv)} dB" : "off");
                    Meta("EUT monitors", t.MonitorChannels.Count == 0 ? "none"
                        : string.Join(" · ", t.MonitorChannels.Select(m => $"{m.Name} ({m.Type}, {m.Policy})")));
                    Meta("Cal interpolation", t.AllowCalInterpolation ? "allowed" : "off — every frequency is a calibrated point");
                    sb.AppendLine("</table>");
                    break;
                }

                case "deviations":
                {
                    if (snap is null) break;
                    var t = snap.Template;
                    // ── deviations: what the lab states, and what Caffeinated EMC can see itself (IEC 61000-4-3 clause 10, S-12) ──
                    var seen = new List<string>();
                    if (t.Margins.IsLoosened) seen.Add($"safety margins loosened from the defaults ({t.Margins.Describe()})");
                    if (t.Levelling == PlaybackLevelling.GeneratorLevel)
                        seen.Add("the calibrated generator level was replayed rather than levelled on forward power (the template's choice)");
                    foreach (var c in snap.CalTables.Where(c => c.SaturationOverride.Trim().Length > 0))
                        seen.Add($"cal table '{c.Name}' is used despite saturation-check failures, with the reason recorded: {c.SaturationOverride.Trim()}");
                    var boundHashes = snap.Setups.Select(x => x.ContentHash()).ToHashSet();
                    foreach (var c in snap.CalTables.Where(c => c.SetupHash.Length > 0 && !boundHashes.Contains(c.SetupHash)))
                        seen.Add($"cal table '{c.Name}' was recorded on a different hardware setup than the one used");
                    foreach (var c in snap.CalTables.Where(c => c.RelaxedUniformityHz.Count > 0))
                        seen.Add($"cal table '{c.Name}' meets the uniformity only within the relaxed window at {c.RelaxedUniformityHz.Count} frequenc{(c.RelaxedUniformityHz.Count == 1 ? "y" : "ies")} (listed below)");
                    // the plan refuses these from 2026-11-02. A record from before that date, or a record of a run on a table saved before the field existed, says so here
                    foreach (var c in snap.CalTables.Where(c => c.NonUniformHz.Count > 0))
                    {
                        var hit = s.Points.Select(p => p.FrequencyHz).Distinct().Count(f => c.NonUniformHz.Any(n => Math.Abs(n - f) <= f * CalTable.SamePointTolerance));
                        if (hit > 0)
                            seen.Add($"cal table '{c.Name}' did NOT meet the uniformity criterion (IEC 61000-4-3 6.3.1) at {hit} of the frequencies tested: " +
                                     E(string.Join(", ", c.NonUniformHz.Where(n => s.Points.Any(p => Math.Abs(n - p.FrequencyHz) <= p.FrequencyHz * CalTable.SamePointTolerance)).Select(f => (f / 1e6).ToString("0.###", inv)))) + " MHz — the result there is not a 61000-4-3 result");
                    }
                    sb.AppendLine("<h2>Deviations</h2>");
                    sb.AppendLine($"<p>Stated for this test: {E(details.Deviations.Trim().Length > 0 ? details.Deviations.Trim() : "none stated")}.</p>");
                    sb.AppendLine(seen.Count == 0 ? "<p class='note'>Caffeinated EMC noted none in how the test was set up and run.</p>"
                        : "<p class='note'>Caffeinated EMC noted:</p><ul>" + string.Concat(seen.Select(x => $"<li>{E(x)}</li>")) + "</ul>");
                    break;
                }

                case "band-segments":
                {
                    if (snap is null) break;
                    var t = snap.Template;
                    // the frequencies and steps used, as the standards ask the report to state them
                    // (ISO 11452-1 4.6, CISPR 35 4.2.2.1): a range and its step, or the spot list
                    sb.AppendLine("<h2>Band segments</h2><table><tr><th>Segment</th><th>Frequencies</th><th>Level</th>" +
                                  "<th>Signal</th><th>Hardware setup</th><th>Cal table</th><th>H cal table</th></tr>");
                    foreach (var g in t.Segments)
                    {
                        var setupName = snap.Setups.FirstOrDefault(x => x.Id == g.HardwareSetupId || x.Name == g.HardwareSetupId)?.Name ?? g.HardwareSetupId;
                        sb.AppendLine($"<tr><td>{E(g.Name)}</td><td>{E(g.DescribeFrequencies())}</td>" +
                                      $"<td>{(g.TargetValue is { } lv ? lv.ToString("G4", inv) : "template's")}</td>" +
                                      $"<td>{E(t.ModulationFor(g).Describe())}</td><td>{E(setupName)}</td><td>{E(g.CalTableName)}</td>" +
                                      $"<td>{E(g.CalTableNameH.Length > 0 ? g.CalTableNameH : "—")}</td></tr>");
                    }
                    sb.AppendLine("</table>");
                    break;
                }

                case "cal-tables":
                {
                    if (snap is null || snap.CalTables.Count == 0) break;
                    static string Validity(CalTable c) => c.ValidityDays is { } vd
                        ? vd == 0 ? "no limit set by the method" : $"{vd} d — until {c.PerformedAt.AddDays(vd):yyyy-MM-dd}"
                        : "not recorded";
                    sb.AppendLine("<h2>Calibration tables used</h2><table><tr><th>Name</th><th>Performed</th><th>Valid</th><th>Level</th><th>Probe</th>" +
                                  "<th>Method</th><th>Points</th><th>Forward power</th><th>Bound to this hardware</th></tr>");
                    var hashes = snap.Setups.GroupBy(x => x.ContentHash()).ToDictionary(x => x.Key, x => x.First().Name);
                    foreach (var c in snap.CalTables)
                        sb.AppendLine($"<tr><td>{E(c.Name)}</td><td>{c.PerformedAt.ToString("yyyy-MM-dd", inv)}</td><td>{E(Validity(c))}</td>" +
                                      $"<td>{(c.TargetDescription.Length > 0 ? E(c.TargetDescription) : c.CalLevel is { } cl ? cl.ToString("G4", inv) : "—")}</td><td>{E(c.ProbeSerial)}</td>" +
                                      $"<td>{E(MethodCell(c, snap))}</td><td>{c.Points.Count}</td>" +
                                      $"<td>{(c.ForwardPowerIsNominal ? "nominal (computed)" : "measured")}</td>" +
                                      $"<td class='{(hashes.ContainsKey(c.SetupHash) ? "good" : "bad")}'>" +
                                      $"{(hashes.TryGetValue(c.SetupHash, out var boundTo) ? E(boundTo) : "NO — recorded on a different setup")}</td></tr>");
                    sb.AppendLine("</table>");
                    // IEC 61000-4-3 6.3.1: where the relaxed uniformity window was used, the report says so (S-5)
                    foreach (var c in snap.CalTables.Where(c => c.RelaxedUniformityHz.Count > 0))
                    {
                        var used = s.Points.Select(p => p.FrequencyHz)
                            .Count(f => c.RelaxedUniformityHz.Any(r => Math.Abs(r - f) <= f * CalTable.SamePointTolerance));
                        sb.AppendLine($"<p class='note'>{E(c.Name)}: the uniformity was met only within the relaxed 0..+" +
                                      $"{(c.RelaxedUniformityWindowDb ?? 10).ToString("0.#", inv)} dB window at {c.RelaxedUniformityHz.Count} " +
                                      $"frequenc{(c.RelaxedUniformityHz.Count == 1 ? "y" : "ies")}: " +
                                      E(string.Join(", ", c.RelaxedUniformityHz.Select(f => (f / 1e6).ToString("0.###", inv)))) + " MHz" +
                                      $" (IEC 61000-4-3 6.3.1 allows it for up to 3 % of the frequencies up to 1 GHz). " +
                                      $"{used} point(s) of this run {(used == 1 ? "was" : "were")} at one of them.</p>");
                    }
                    break;
                }

                case "hardware-setups":
                {
                    sb.AppendLine("<table class='meta'>");
                    Meta("Hardware setup hash", s.SetupHash);
                    Meta("Instruments", string.Join(" · ", s.InstrumentManifest));
                    sb.AppendLine("</table>");
                    if (snap is null) break;
                    sb.AppendLine("<h2>Hardware setups</h2><table><tr><th>Setup</th><th>Station</th><th>Signal path</th><th>Generator</th>" +
                                  "<th>Power meter</th><th>Fwd / refl channel</th><th>Meter corrections</th><th>Switch paths</th><th>Harmonics</th></tr>");
                    string Prof(string? id) => snap.Profiles.FirstOrDefault(p => p.Id == id) is { } p
                        ? $"{p.Name} ({p.Model}, s/n {p.SerialNumber})" : id is { Length: > 0 } ? id : "—";
                    static string Corr(string name, double db) => name.Length > 0 ? name : db != 0 ? $"{db:G4} dB" : "none";
                    foreach (var h in snap.Setups)
                        sb.AppendLine($"<tr><td>{E(h.Name)}</td><td>{E(h.StationId)}</td>" +
                                      $"<td>{E(string.Join(" → ", h.Elements.Select(e => $"{e.Name} [{e.Role}]")))}</td>" +
                                      $"<td>{E(Prof(h.GeneratorProfileId))}</td><td>{E(Prof(h.PowerMeterProfileId))}</td>" +
                                      $"<td>{h.ForwardChannel} / {(h.ReflectedChannel == 0 ? "not monitored" : h.ReflectedChannel.ToString(inv))}</td>" +
                                      $"<td>{E(Corr(h.ForwardCorrectionName, h.ForwardCorrectionDb))} / {E(Corr(h.ReflectedCorrectionName, h.ReflectedCorrectionDb))}</td>" +
                                      $"<td>{E(h.SwitchPaths.Count == 0 ? "—" : string.Join(", ", h.SwitchPaths))}</td>" +
                                      $"<td class='{(h.Harmonics?.Passed == false ? "warn" : "")}'>{E(h.DescribeHarmonics())}</td></tr>");
                    sb.AppendLine("</table>");
                    break;
                }

                case "instruments":
                {
                    if (snap is null || snap.Profiles.Count == 0) break;
                    sb.AppendLine("<h2>Instruments and limits as configured</h2><table><tr><th>Profile</th><th>Class</th><th>Model</th>" +
                                  "<th>Serial</th><th>Mode</th><th>Calibration</th><th>Limits</th></tr>");
                    static string Mhz(double? hz) => hz is { } v ? (v / 1e6).ToString("G6", CultureInfo.InvariantCulture) : "?";
                    foreach (var p in snap.Profiles)
                    {
                        var lim = new List<string>();
                        if (p.Limits.MaxDriveDbm is { } d) lim.Add($"drive ≤ {d.ToString("G4", inv)} dBm");
                        if (p.Limits.MaxForwardPowerW is { } f) lim.Add($"forward ≤ {f.ToString("G4", inv)} W");
                        if (p.Limits.MaxReflectedPowerW is { } r) lim.Add($"reflected ≤ {r.ToString("G4", inv)} W");
                        if (p.Limits.MinFrequencyHz is not null || p.Limits.MaxFrequencyHz is not null)
                            lim.Add($"band {Mhz(p.Limits.MinFrequencyHz)}–{Mhz(p.Limits.MaxFrequencyHz)} MHz");
                        var overdue = p.CalibrationDue is { } due && due < DateOnly.FromDateTime(s.StartedAt.UtcDateTime);
                        sb.AppendLine($"<tr><td>{E(p.Name)}</td><td>{p.Class}</td><td>{E(p.Model)}</td><td>{E(p.SerialNumber)}</td>" +
                                      $"<td>{p.Mode}</td><td class='{(overdue ? "warn" : "")}'>{E(p.DescribeCalibration() + (overdue ? " — PAST DUE at the run" : ""))}</td>" +
                                      $"<td>{E(lim.Count == 0 ? "none set" : string.Join(" · ", lim))}</td></tr>");
                    }
                    sb.AppendLine("</table>");
                    break;
                }

                case "uncertainty":
                {
                    if (snap is null) break;
                    var t = snap.Template;
                    // ── measurement uncertainty (17025 7.6): the budget bound to the path, the run's own tolerance in it ──
                    var tolDb = t.Margins.ForwardToleranceDb;
                    // the method by which this run set its level decides which lines of Table J.2 apply (note a): the lines of the power meter, or the drift lines
                    var levelled = t.Levelling == PlaybackLevelling.ForwardPower && !snap.CalTables.Any(c => c.ForwardPowerIsNominal);
                    var inputs = $"Software-controlled inputs: forward power held to ±{tolDb.ToString("0.0#", inv)} dB of the calibration " +
                                 $"expectation (the template's margin); calibration interpolation {(t.AllowCalInterpolation ? "allowed" : "off — every frequency a calibrated point")}; " +
                                 "the level was set closed-loop on the field probe at calibration and, in the test, " +
                                 (levelled ? "the generator was levelled on the power meter to the calibration's forward power." : "the calibrated generator level was replayed.");
                    if (snap.UncertaintyBudgets.Count == 0)
                        sb.AppendLine($"<h2>Measurement uncertainty</h2><p class='note'>No uncertainty budget is bound to the hardware setup(s) of this run. {E(inputs)}</p>");
                    foreach (var b in snap.UncertaintyBudgets)
                    {
                        sb.AppendLine($"<h2>Measurement uncertainty — {E(b.Name)}</h2>");
                        sb.AppendLine($"<p class='note'>{E(b.Quantity)} · {E(b.Standard)}{(b.Description.Length > 0 ? " · " + E(b.Description) : "")}</p>");
                        // a budget that does not obey its own rules gives no figure: an incorrect U on a record is worse than no U (A-8)
                        if (b.Problems() is { Count: > 0 } wrong)
                        {
                            sb.AppendLine($"<p class='warn'>This budget breaks its rules, so no uncertainty is stated from it: {E(string.Join(" ", wrong))} " +
                                          $"The plan warned about it before the run.</p><p class='note'>{E(inputs)}</p>");
                            continue;
                        }
                        void Lines(IEnumerable<UncertaintyContribution> lines)
                        {
                            foreach (var c in lines)
                                sb.AppendLine($"<tr><td>{E(c.Name)}{(c.Auto.Length > 0 ? " — from the template's margin at run time" : "")}</td><td>{E(c.Source)}</td>" +
                                              $"<td>{c.EffectiveValueDb(tolDb).ToString("0.00", inv)}</td><td>{c.Distribution}</td><td>{c.Divisor.ToString("0.000", inv)}</td>" +
                                              $"<td>{c.Sensitivity.ToString("0.##", inv)}</td><td>{c.StandardDb(tolDb).ToString("0.000", inv)}</td></tr>");
                        }
                        const string head = "<table><tr><th>Contribution</th><th>Source</th><th>± dB</th><th>Distribution</th><th>Divisor</th><th>Sensitivity</th><th>u (dB)</th></tr>";
                        if (b.CalExpandedDb() is { } calU)
                        {
                            // Annex J: the level-setting process (Table J.1) gives CAL; the test process (Table J.2) uses it as a line
                            sb.AppendLine("<h3>Level setting process (IEC 61000-4-3 Annex J, Table J.1 shape)</h3>" + head);
                            Lines(b.LevelSettingLines);
                            sb.AppendLine($"<tr><th colspan='6'>Expanded uncertainty of level setting U_CAL, k = {b.CoverageFactor.ToString("0.#", inv)}</th>" +
                                          $"<th>±{calU.ToString("0.00", inv)} dB</th></tr></table>");
                            sb.AppendLine("<h3>Test process (Table J.2 shape)</h3>" + head);
                            sb.AppendLine($"<tr><td>CAL — the level setting process</td><td>U_CAL above</td><td>{calU.ToString("0.00", inv)}</td><td>NormalK2</td>" +
                                          $"<td>{b.CoverageFactor.ToString("0.000", inv)}</td><td>1</td><td>{(calU / b.CoverageFactor).ToString("0.000", inv)}</td></tr>");
                        }
                        else sb.AppendLine(head);
                        Lines(b.TestLines(levelled));
                        var notCounted = b.Contributions.Where(c => c.Stage == UncertaintyStage.Test && !c.AppliesTo(levelled)).ToList();
                        var uc = b.CombinedDb(tolDb, levelled);
                        var u = b.ExpandedDb(tolDb, levelled);
                        sb.AppendLine($"<tr><th colspan='6'>Combined standard uncertainty u_c (root-sum-square)</th><th>{uc.ToString("0.000", inv)} dB</th></tr>");
                        sb.AppendLine($"<tr><th colspan='6'>Expanded uncertainty U = k · u_c, k = {b.CoverageFactor.ToString("0.#", inv)}</th>" +
                                      $"<th>±{u.ToString("0.00", inv)} dB ({E(UncertaintyBudget.AsPercent(u))})</th></tr></table>");
                        if (notCounted.Count > 0)
                            sb.AppendLine($"<p class='note'>Not counted for this run: {E(string.Join("; ", notCounted.Select(c => $"{c.Name} ({c.ConditionText})")))}.</p>");
                        sb.AppendLine($"<p class='note'>{E(inputs)}</p>");
                    }
                    break;
                }

                case "readiness":
                    // ── the readiness issues in force at start: what the operator accepted ──
                    sb.AppendLine("<h2>Readiness at start</h2>");
                    if (s.PlanIssues.Count == 0)
                        sb.AppendLine("<p class='note'>No warnings or notes were open when the run started.</p>");
                    else
                    {
                        sb.AppendLine("<ul>");
                        foreach (var issue in s.PlanIssues) sb.AppendLine($"<li>{E(issue)}</li>");
                        sb.AppendLine("</ul>");
                    }
                    break;

                case "notes":
                    NotesSection();
                    break;

                case "photos":
                    // ── the setup as photographed (IEC 61000-4-3 clause 10: pictures of the cabling and equipment position) ──
                    if (details.SetupPhotos.Count > 0)
                    {
                        sb.AppendLine("<h2>Setup photos</h2><div>");
                        foreach (var photo in details.SetupPhotos)
                            sb.AppendLine($"<figure style='display:inline-block;margin:0 12px 12px 0'><img src='{E(photo)}' style='max-width:420px;max-height:320px'/>" +
                                          $"<figcaption class='note'>{E(photo)}</figcaption></figure>");
                        sb.AppendLine("</div>");
                    }
                    break;

                case "positions":
                    // ── positions: antenna, distance, polarisation (IEC 61000-4-3 clause 10) ──
                    if (s.PositionSetups.Count > 0)
                    {
                        sb.AppendLine("<h2>Positions</h2><table><tr><th>Position</th><th>Band</th><th>Polarisation</th><th>Antenna</th><th>Distance</th></tr>");
                        foreach (var ps in s.PositionSetups)
                            sb.AppendLine($"<tr><td>{E(ps.Position)}</td><td>{E(ps.Band)}</td><td>{E(ps.Polarisation)}</td>" +
                                          $"<td>{E(ps.Antenna.Length > 0 ? ps.Antenna : "not named in the setup")}</td>" +
                                          $"<td>{E(ps.DistanceM is { } m ? m.ToString("0.##", inv) + " m" : "not recorded")}</td></tr>");
                        sb.AppendLine("</table>");
                    }
                    break;

                case "eut-result":
                {
                    // ── the EUT per position, against the criterion (R-9) ──
                    var positions = s.Points.Select(p => p.Position).Distinct(StringComparer.Ordinal)
                        .Concat(s.EutResults.Select(r => r.Position)).Distinct(StringComparer.Ordinal).ToList();
                    if (positions.Count == 0) break;
                    var scale = s.ResultScale.Length > 0 ? s.ResultScale : "not stated";
                    sb.AppendLine($"<h2>EUT result against the criterion</h2><p class='note'>Criterion: {E(Or(details.PerformanceCriterion))}. " +
                                  $"Classification: {E(scale)}.</p>");
                    sb.AppendLine("<table><tr><th>Position</th><th>Class</th><th>Meets the criterion</th><th>Rationale</th><th>EUT monitor</th><th>EUT events</th></tr>");
                    var resultScale = s.ResultScale.StartsWith("ISO", StringComparison.Ordinal) ? EutResultScale.Iso : EutResultScale.Iec;
                    foreach (var pos in positions)
                    {
                        var r = s.EutResults.FirstOrDefault(x => x.Position == pos);
                        var monitor = s.Points.Where(p => p.Position == pos && p.Eut != EutVerdict.NotMonitored)
                            .GroupBy(p => p.Eut).Select(g => $"{g.Key} {g.Count()}").ToList();
                        var marks = s.Events.Count(e => e.Type == "eut.observation" && e.Detail.EndsWith($", {pos})", StringComparison.Ordinal));
                        var meets = r?.MeetsCriterion switch { true => "yes", false => "NO", _ => "—" };
                        sb.AppendLine($"<tr><td>{E(pos)}</td><td>{E(r is null ? "not assessed" : resultScale.Describe(r.Class))}</td>" +
                                      $"<td class='{(r?.MeetsCriterion == false ? "Fail" : r?.MeetsCriterion == true ? "Pass" : "")}'>{meets}</td>" +
                                      $"<td>{E(r?.Rationale ?? "")}</td><td>{E(monitor.Count == 0 ? "not monitored" : string.Join(", ", monitor))}</td><td>{marks}</td></tr>");
                    }
                    sb.AppendLine("</table>");
                    if (s.EutResults.Count == 0)
                        sb.AppendLine("<p class='note'>No classification was entered when the run ended; one added later appears as a note.</p>");
                    break;
                }

                case "summary":
                {
                    // ── verdict summary ──────────────────────────────────────────────
                    sb.AppendLine("<h2>Result summary</h2><table><tr>" +
                        "<th>Points</th><th>Pass</th><th>Degraded</th><th>Fail</th><th>Inconclusive</th><th>EUT events</th></tr>");
                    var eutMarks = s.Events.Count(e => e.Type == "eut.observation");
                    sb.AppendLine($"<tr><td>{s.Points.Count}</td><td class='Pass'>{N(PointVerdict.Pass)}</td>" +
                        $"<td class='Degraded'>{N(PointVerdict.Degraded)}</td><td class='Fail'>{N(PointVerdict.Fail)}</td>" +
                        $"<td class='Inconclusive'>{N(PointVerdict.Inconclusive)}</td><td>{eutMarks}</td></tr></table>");
                    break;
                }

                case "thresholds":
                    // ── susceptibility thresholds (present only when the search ran) ──
                    if (s.Thresholds.Count > 0)
                    {
                        sb.AppendLine("<h2>Susceptibility thresholds</h2><table class='mono'><tr>" +
                            "<th>MHz</th><th>Position</th><th>Recovery level dBm</th><th>Below target dB</th><th>≈ Level</th></tr>");
                        foreach (var t in s.Thresholds)
                            sb.AppendLine($"<tr><td>{t.FrequencyHz / 1e6:F3}</td><td>{E(t.Position)}</td>" +
                                $"<td>{t.RecoveryLevelDbm:F2}</td><td class='warn'>−{t.SeverityDb:F1}</td><td>{t.EstimatedValue:F2}</td></tr>");
                        sb.AppendLine("</table>");
                    }
                    break;

                case "chart":
                    // ── chart ────────────────────────────────────────────────────────
                    if (s.Points.Count > 1)
                    {
                        sb.AppendLine("<h2>Forward power vs frequency (dashed = cal expectation)</h2>");
                        // the drawing of the window if it was asked for and given; if not, the drawing of the page
                        sb.AppendLine(kind is not null && kind.Is(block, "png") && chartPng is not null ? $"<img src='{E(chartPng)}' style='max-width:100%'/>" : ChartSvg(s.Points));
                    }
                    break;

                case "sweep-points":
                {
                    // ── points ───────────────────────────────────────────────────────
                    var monitored = s.Points.Any(p => p.Eut != EutVerdict.NotMonitored);
                    // the field-probe witness column shows only if a probe was in the run; a point where the
                    // probe had no reading shows a dash — never 0.00
                    var witnessed = s.Points.Any(p => p.FieldVm is not null);
                    sb.AppendLine("<h2>Sweep points</h2><table class='mono'><tr>" +
                        "<th>MHz</th><th>Position</th><th>Segment</th><th>Set dBm</th>" +
                        "<th>Expected W</th><th>Measured W</th><th>Refl W</th>" +
                        (witnessed ? "<th>Field V/m</th>" : "") + "<th>Verdict</th>" +
                        (monitored ? "<th>EUT</th>" : "") + "</tr>");
                    foreach (var p in s.Points)
                        sb.AppendLine($"<tr><td>{p.FrequencyHz / 1e6:F3}</td><td>{E(p.Position)}</td><td>{E(p.Segment)}</td>" +
                            $"<td>{p.SetLevelDbm:F2}</td><td>{p.ExpectedForwardW:F2}</td><td>{p.MeasuredForwardW:F2}</td>" +
                            $"<td>{p.ReflectedW:F2}</td>" +
                            (witnessed ? $"<td>{(p.FieldVm is { } vm ? vm.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) : "—")}</td>" : "") +
                            $"<td class='{p.Verdict}'>{p.Verdict}</td>" +
                            (monitored ? $"<td class='{(p.Eut == EutVerdict.Ok ? "Pass" : p.Eut == EutVerdict.Degraded ? "Degraded" : p.Eut == EutVerdict.NotMonitored ? "" : "Fail")}'>{p.Eut}</td>" : "") +
                            "</tr>");
                    sb.AppendLine("</table>");
                    break;
                }

                case "event-log":
                    // ── events ───────────────────────────────────────────────────────
                    sb.AppendLine("<h2>Event log</h2><table class='mono'><tr><th>UTC</th><th>Type</th><th>Detail</th></tr>");
                    foreach (var e in s.Events)
                        sb.AppendLine($"<tr><td>{e.At:HH:mm:ss.fff}</td><td>{E(e.Type)}</td><td>{E(e.Detail)}</td></tr>");
                    sb.AppendLine("</table>");
                    break;

                default:
                    sb.AppendLine(ReportParts.Common(block, kind, values, logo));
                    break;
            }
            if (anchors) sb.AppendLine(ReportParts.AnchorClose);
        }

        // the purpose of an amendment is its notes: they print even if the layout has no notes block
        if (amendment is not null && !blocks.Any(b => !b.Hidden && b.Kind.Equals("notes", StringComparison.OrdinalIgnoreCase))) NotesSection();
        if (issued)
            sb.AppendLine($"<p style='color:#8C97A6'>Generated by Caffeinated EMC {E(s.SoftwareVersion)} — session data in this folder: " +
                          "session.json · points.csv · events.log" +
                          (snap is not null ? " · snapshot/ (template, setups, cal tables, device profiles, corrections, gain references, uncertainty budgets, " +
                                              "calibration methods and uniformity reports as used)" : "") +
                          " · manifest.sha256 (every file's SHA-256, written last — check with " +
                          "<span class='mono'>caffeinated-selftest --verify &lt;folder&gt;</span>)</p>");
        else sb.AppendLine(ReportParts.Reported(s.Id)); // made from the record at a later time: the page says so, and says that the issued report contains everything
        sb.AppendLine(ReportParts.Footer(header));
        if (anchors) sb.AppendLine(ReportParts.PreviewScript);
        sb.AppendLine("</body></html>");
        return sb.ToString();
    }

    /// <summary>Inline SVG: log-frequency X, forward watts Y; verdict-coloured points.</summary>
    private static string ChartSvg(IReadOnlyList<PointResult> points)
    {
        const int w = 900, h = 260, left = 55, right = 15, top = 12, bottom = 26;
        var inv = CultureInfo.InvariantCulture;
        double fMin = points.Min(p => p.FrequencyHz), fMax = points.Max(p => p.FrequencyHz);
        if (fMax <= fMin) fMax = fMin * 1.1;
        var yMax = Math.Max(points.Max(p => Math.Max(p.ExpectedForwardW, p.MeasuredForwardW)), 1) * 1.15;

        double X(double hz) => left + (Math.Log10(hz) - Math.Log10(fMin)) / (Math.Log10(fMax) - Math.Log10(fMin)) * (w - left - right);
        double Y(double v) => top + (h - top - bottom) - v / yMax * (h - top - bottom);
        string F(double d) => d.ToString("F1", inv);

        var sb = new StringBuilder();
        sb.AppendLine($"<svg width='{w}' height='{h}' viewBox='0 0 {w} {h}' xmlns='http://www.w3.org/2000/svg'>");
        for (var i = 0; i <= 4; i++)
        {
            var val = yMax * i / 4;
            sb.AppendLine($"<line x1='{left}' y1='{F(Y(val))}' x2='{w - right}' y2='{F(Y(val))}' stroke='#E4E9EF'/>");
            sb.AppendLine($"<text x='{left - 6}' y='{F(Y(val) + 4)}' text-anchor='end' font-size='10' fill='#8C97A6'>{val:F0} W</text>");
        }
        foreach (var hz in new[] { fMin, Math.Sqrt(fMin * fMax), fMax })
            sb.AppendLine($"<text x='{F(X(hz))}' y='{h - 8}' text-anchor='middle' font-size='10' fill='#8C97A6'>{hz / 1e6:F1} MHz</text>");

        string Path(Func<PointResult, double> v) => string.Join(" ",
            points.Select((p, i) => $"{(i == 0 ? "M" : "L")}{F(X(p.FrequencyHz))},{F(Y(v(p)))}"));
        sb.AppendLine($"<path d='{Path(p => p.ExpectedForwardW)}' fill='none' stroke='#8C97A6' stroke-dasharray='5,4' stroke-width='1.2'/>");
        sb.AppendLine($"<path d='{Path(p => p.MeasuredForwardW)}' fill='none' stroke='#1F6FB2' stroke-width='1.6'/>");
        foreach (var p in points)
        {
            var color = p.Verdict switch
            {
                PointVerdict.Pass => "#1E9E5A",
                PointVerdict.Degraded => "#B97800",
                _ => "#C93B36"
            };
            sb.AppendLine($"<circle cx='{F(X(p.FrequencyHz))}' cy='{F(Y(p.MeasuredForwardW))}' r='2.4' fill='{color}'/>");
        }
        sb.AppendLine("</svg>");
        return sb.ToString();
    }
}
