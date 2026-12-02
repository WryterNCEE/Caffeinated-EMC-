using System.Globalization;
using System.Net;
using System.Text;
using Caffeinated.Core;

namespace Caffeinated.Data;

/// <summary>
/// The location and the contents of the record of an emissions run: CaffeinatedData\Results\Emissions\&lt;time&gt; &lt;template&gt;\ with
/// run.json (the full record), one CSV per scan, finals.csv, report.html and manifest.sha256 (the same evidence that
/// caffeinated-selftest --verify examines for sessions). The audit log gives the name of the folder and its verdict. A
/// rehearsal on the simulated receiver shows this in its folder name and on every page.
/// </summary>
public static class EmissionsRecords
{
    public const string FolderName = "Emissions";

    public static string Root(CaffeinatedDataLayout data) => Path.Combine(data.Results, FolderName);

    /// <summary>The CSVs are in UTF-8 with its byte-order mark: Excel then reads µ and ° as they are written (without the mark, "dBÂµV"). Caffeinated EMC's own readers ignore the mark.</summary>
    private static readonly Encoding CsvEncoding = new UTF8Encoding(true);

    /// <param name="anchorFolder">The lab's anchor folder (RecordSettings): the manifest hash is copied there, the same as for every record.</param>

    public static string Save(CaffeinatedDataLayout data, EmissionsRun run, AuditLog? audit = null, string anchorFolder = "")
    {
        var stamp = run.StartedAt.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var name = CaffeinatedDataLayout.SafeFile($"{stamp} {run.Template.Name}{(run.Simulated ? " REHEARSAL" : "")}").Trim();
        var dir = Path.Combine(Root(data), name);
        for (var i = 2; Directory.Exists(dir); i++) dir = Path.Combine(Root(data), $"{name} {i}");
        Directory.CreateDirectory(dir);

        JsonStore.Save(Path.Combine(dir, RunFileName), run);
        foreach (var scan in run.Scans)
        {
            DurableFile.WriteAllText(Path.Combine(dir, ScanFile(scan)), ScanCsv(scan), CsvEncoding);
            // a moving prescan: the trace of each position beside the trace of the scan (which is their maximum)
            foreach (var p in scan.Positions.Where(p => p.Points.Count > 0))
                DurableFile.WriteAllText(Path.Combine(dir, PositionFile(scan, p)), ScanCsv(p.Points, Array.Empty<double>()), CsvEncoding);
        }
        DurableFile.WriteAllText(Path.Combine(dir, "finals.csv"), FinalsCsv(run), CsvEncoding);
        DurableFile.WriteAllText(Path.Combine(dir, "report.html"), EmissionsReport.Html(run));
        SessionIntegrity.WriteManifest(dir);

        // closed the same as every other record (the id of the record is the name of its folder): Verify, the
        // anchor and the Review tab then handle it as a record
        if (audit is not null)
            SessionClose.CloseRecord(dir, SessionIntegrity.IdOf(dir), audit, anchorFolder,
                $"radiated emissions{(run.Simulated ? " REHEARSAL" : "")} · {run.Template.Name}: {run.Verdict} ({run.OutcomeDetail})");
        return dir;
    }

    /// <summary>The record file in the folder of an emissions record (radiated sessions have session.json).</summary>
    public const string RunFileName = "run.json";

    /// <summary>Tells if a folder is an emissions record.</summary>
    public static bool IsRecord(string dir) => File.Exists(Path.Combine(dir, RunFileName));

    /// <summary>
    /// Reads back a full record: run.json, and the points of each scan from its CSV (run.json keeps only their count).
    /// The CSV has two decimals, so a report made from it agrees with the report issued at close to the accuracy of the drawing.
    /// </summary>
    public static EmissionsRun Load(string dir)
    {
        var run = JsonStore.Load<EmissionsRun>(Path.Combine(dir, RunFileName));
        foreach (var scan in run.Scans)
        {
            ReadPoints(Path.Combine(dir, ScanFile(scan)), scan.Points);
            foreach (var p in scan.Positions) ReadPoints(Path.Combine(dir, PositionFile(scan, p)), p.Points);
        }
        return run;
    }

    /// <summary>The CSV of the scan in a record folder: "scan 30-1000 H.csv".</summary>
    public static string ScanFile(EmissionsScanResult scan) => CaffeinatedDataLayout.SafeFile($"scan {scan.Band} {scan.Polarization}.csv");

    /// <summary>The CSV of one prescan position: "scan 30-1000 H at 2.00 m 90 deg.csv".</summary>
    public static string PositionFile(EmissionsScanResult scan, EmissionsScanPosition p) => CaffeinatedDataLayout.SafeFile($"scan {scan.Band} {scan.Polarization} at {p.FileLabel}.csv");

    private static void ReadPoints(string csv, List<EmissionsPoint> into)
    {
        if (!File.Exists(csv)) return;
        foreach (var line in File.ReadLines(csv).Skip(1))
        {
            var f = line.Split(',');
            if (f.Length < 4 || !TryNum(f[0], out var mhz) || !TryNum(f[1], out var reading) || !TryNum(f[2], out var level)) continue;
            into.Add(new EmissionsPoint(mhz * 1e6, reading, level, TryNum(f[3], out var limit) && LimitLine.Limits(limit) ? limit : null));
        }
    }

    private static bool TryNum(string s, out double v) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);

    private static string F(double v, string format = "F2") => v.ToString(format, CultureInfo.InvariantCulture);

    /// <summary>
    /// The CSV of the scan. A continuous prescan adds the position where each point was first seen at its highest
    /// (first_seen_mast_m, first_seen_turntable_deg: the positioner as read at that time, inside the range of the
    /// template). The columns are appended, so a reader of the first six is unchanged.
    /// </summary>
    public static string ScanCsv(EmissionsScanResult scan)
    {
        var csv = ScanCsv(scan.Points, scan.Peaks.Select(p => p.Hz));
        if (scan.FirstSeen is not { } seen || seen.Length != scan.Points.Count) return csv;
        var lines = csv.TrimEnd('\n').Split('\n');
        var sb = new StringBuilder(lines[0]).Append(",first_seen_mast_m,first_seen_turntable_deg\n");
        for (var k = 1; k < lines.Length; k++)
        {
            var s = seen[k - 1] >= 0 && seen[k - 1] < scan.Samples.Count ? scan.Samples[seen[k - 1]] : null;
            sb.Append(lines[k]).Append(',').Append(s?.MastM is { } m ? F(m) : "").Append(',').Append(s?.TurntableDeg is { } d ? F(d, "F1") : "").Append('\n');
        }
        return sb.ToString();
    }

    public static string ScanCsv(IReadOnlyList<EmissionsPoint> points, IEnumerable<double> peaksHz)
    {
        var sb = new StringBuilder("frequency_mhz,reading_dbuv,corrected_db,limit_db,margin_db,peak\n");
        var peaks = peaksHz.ToHashSet();
        foreach (var p in points)
            sb.Append(F(p.Hz / 1e6, "F6")).Append(',').Append(F(p.ReadingDbuv)).Append(',').Append(F(p.CorrectedDb)).Append(',')
              .Append(p.LimitDb is { } l ? F(l) : "").Append(',').Append(p.MarginDb is { } m ? F(m) : "").Append(',')
              .Append(peaks.Contains(p.Hz) ? "1" : "").Append('\n');
        return sb.ToString();
    }

    public static string FinalsCsv(EmissionsRun run)
    {
        var sb = new StringBuilder("band,polarization,frequency_mhz,detector,dwell_s,reading_dbuv,factors_db,corrected_db,limit,limit_db,margin_db,result,prescan_mhz,rbw_khz,contributions,position,notes,prescan_position,mast_m,turntable_deg\n");
        foreach (var f in run.Finals)
            sb.Append(Csv(f.Band)).Append(',').Append(f.Polarization).Append(',').Append(F(f.Hz / 1e6, "F6")).Append(',')
              .Append(f.Detector).Append(',').Append(F(f.DwellS, "G6")).Append(',').Append(F(f.ReadingDbuv)).Append(',')
              .Append(F(f.FactorsDb)).Append(',').Append(F(f.CorrectedDb)).Append(',').Append(Csv(f.LimitName)).Append(',')
              .Append(f.Limited ? F(f.LimitDb) : "").Append(',').Append(f.Limited ? F(f.MarginDb) : "").Append(',').Append(!f.Limited ? "no limit" : f.Pass ? "pass" : f.Integrity.Length > 0 ? "void (decides nothing)" : "FAIL").Append(',')
              .Append(f.ScanHz > 0 ? F(f.ScanHz / 1e6, "F6") : "").Append(',').Append(f.RbwHz > 0 ? F(f.RbwHz / 1e3, "G6") : "").Append(',')
              .Append(Csv(string.Join("; ", f.Contributions.Select(c => $"{c.Key}={F(c.Value)}")))).Append(',')
              .Append(Csv(f.Position)).Append(',').Append(Csv(string.Join("; ", f.Integrity.Length > 0 ? f.Notes.Prepend(f.Integrity) : f.Notes))).Append(',')
              .Append(Csv(f.PrescanPosition)).Append(',').Append(f.MastM is { } mm ? F(mm) : "").Append(',').Append(f.TurntableDeg is { } td ? F(td, "F1") : "").Append('\n');
        return sb.ToString();
    }

    private static string Csv(string s) => s.Contains(',') || s.Contains('"') || s.Contains('\n') ? $"\"{s.Replace("\"", "\"\"")}\"" : s;
}

/// <summary>
/// A report that is written after the run, with the requested sections, into its own folder — never into the record.
/// The files and the manifest of the record stay as they were closed. The page names the record that it was made from.
/// </summary>
public static class EmissionsReportWriter
{
    /// <summary>The default folder for the reports of a record:CaffeinatedData\Reports\&lt;record folder name&gt;.</summary>
    public static string DefaultFolder(CaffeinatedDataLayout data, string recordDir) => ReportWriter.DefaultFolder(data, recordDir);

    /// <param name="charts">The PNG charts that are already written under <paramref name="outDir"/>, by band name ("*" for every band), as paths relative to the page.</param>
    /// <returns>The path of the page.</returns>
    public static string Write(string outDir, EmissionsRun run, IReadOnlyList<ReportBlock> layout, IReadOnlyDictionary<string, string>? charts = null,
                               IReadOnlyList<SessionNote>? notes = null, ReportHeader? header = null, bool anchors = false)
    {
        Directory.CreateDirectory(outDir);
        var logo = ReportWriter.Shows(layout, "image") ? ReportWriter.CopyLogo(header, outDir) : null;
        var path = Path.Combine(outDir, "report.html");
        File.WriteAllText(path, EmissionsReport.Html(run, notes, null, null, charts, header, layout, logo, anchors), new UTF8Encoding(false));
        return path;
    }
}

/// <summary>The run as one self-contained HTML page: the header, the verdict, a log-frequency chart per band, the finals, the tables that the run used.</summary>
public static class EmissionsReport
{
    private static string H(string s) => WebUtility.HtmlEncode(s);
    private static string F(double v, string f = "F1") => v.ToString(f, CultureInfo.InvariantCulture);

    /// <summary>The placeholders that a heading or paragraph block can use, with their values from this record.</summary>
    public static IReadOnlyDictionary<string, string> Placeholders(EmissionsRun run)
    {
        var d = run.Details ?? new RunDetails();
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["EUT"] = run.Eut, ["Serial"] = d.EutSerial.Trim(), ["Job"] = d.JobReference.Trim(),
            ["Date"] = run.StartedAt.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["Operator"] = run.Operator, ["Station"] = run.Station, ["Record"] = run.Id, ["Outcome"] = run.Verdict,
            ["Template"] = run.Template.Name, ["Standard"] = run.Template.Standard, ["Distance"] = run.Template.MeasurementDistance,
            ["Criterion"] = d.PerformanceCriterion.Trim(), ["Mode"] = d.OperatingMode.Trim(), ["Supply"] = d.Supply.Trim(),
        };
    }

    /// <param name="notes">The notes and reviews that were added after the run (notes.log), on an amendment.</param>
    /// <param name="amendment">The number of the amendment; null = the report issued at close.</param>
    /// <param name="options">The requested sections, as a tick template kept them; null = all sections (the report issued at close).</param>
    /// <param name="charts">The chart images that the window rendered, by band name ("*" for the chart over every band): a path relative to the page. They are used if a chart block asks for a PNG.</param>
    /// <param name="header">The lab's heading and footer lines (Settings → Reports); null = none.</param>
    /// <param name="layout">The blocks to print, in order (those of a report template). It has priority over <paramref name="options"/>.</param>
    /// <param name="logo">The lab's logo beside the page, relative to it, for a "Lab logo" block; null = the block prints nothing.</param>
    /// <param name="anchors">For the preview of the layout editor: each block is wrapped with its index, a click script and the selection style.</param>
    public static string Html(EmissionsRun run, IReadOnlyList<SessionNote>? notes = null, int? amendment = null,
                              EmissionsReportOptions? options = null, IReadOnlyDictionary<string, string>? charts = null, ReportHeader? header = null,
                              IReadOnlyList<ReportBlock>? layout = null, string? logo = null, bool anchors = false)
    {
        var t = run.Template;
        var issued = options is null && layout is null;
        var blocks = layout ?? (options is null ? ReportBlocks.Everything(ReportKind.Emissions) : ReportBlocks.From(options));
        var catalogue = ReportBlocks.For(ReportKind.Emissions);
        var values = Placeholders(run);
        var sb = new StringBuilder();
        var verdictClass = run.Verdict switch { "PASS" => "pass", "FAIL" => "fail", _ => "other" };
        sb.Append("<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">")
          .Append($"<title>{(run.Simulated ? "REHEARSAL — " : "")}{H(t.Name)} — Caffeinated EMC emissions</title><style>")
          .Append(":root{--fg:#1d2733;--muted:#5d6b7a;--line:#d8dee6;--bg:#fff;--h:#1f6fd1;--v:#d9822b;--lim:#c62f2f;--pass:#1d7a3e;--fail:#c62f2f}")
          .Append("@media (prefers-color-scheme:dark){:root{--fg:#e3e8ee;--muted:#9aa7b4;--line:#33404d;--bg:#141a21;--h:#5aa2f5;--v:#f0a256;--lim:#ef5a5a;--pass:#4cc27a;--fail:#ef5a5a}}")
          .Append("body{font:14px/1.45 system-ui,Segoe UI,sans-serif;color:var(--fg);background:var(--bg);margin:0;padding:24px 16px;max-width:1100px;margin-inline:auto}")
          .Append("h1{font-size:22px;margin:0 0 4px}h2{font-size:17px;margin:28px 0 8px}.muted{color:var(--muted)}")
          .Append(".banner{border:2px solid var(--fail);color:var(--fail);padding:8px 12px;border-radius:6px;margin:12px 0;font-weight:600}")
          .Append(".verdict{display:inline-block;padding:4px 12px;border-radius:6px;font-weight:700;color:#fff}.pass{background:var(--pass)}.fail{background:var(--fail)}.other{background:#6b7785}")
          .Append("table{border-collapse:collapse;width:100%;margin:6px 0;font-variant-numeric:tabular-nums}th,td{border-bottom:1px solid var(--line);padding:4px 8px;text-align:left}th{color:var(--muted);font-weight:600}")
          .Append("td.n{text-align:right}.bad{color:var(--fail);font-weight:600}svg{width:100%;height:auto;display:block}.legend span{margin-right:16px}")
          .Append("dl{display:grid;grid-template-columns:max-content 1fr;gap:2px 16px;margin:8px 0}dt{color:var(--muted)}dd{margin:0}")
          .Append("table.sign td{border:0;padding:18px 8px 4px}table.sign td.line{border-bottom:1px solid var(--fg);min-width:220px}")
          .Append(".noprint{float:right;margin:0 0 8px 12px}.noprint button{font:inherit;padding:4px 10px}@media print{.noprint{display:none}}")
          .Append(ReportParts.Css.Replace("#5A6470", "var(--muted)").Replace("#D5DBE2", "var(--line)").Replace("#22282F", "var(--fg)"))
          .Append(anchors ? ReportParts.PreviewCss : "")
          // a rehearsal has a mark on every page that a printer makes, not only on the first page (the records review of 2026-10-26)
          .Append(run.Simulated ? ".rehearsal-mark{position:fixed;inset:0;display:flex;align-items:center;justify-content:center;pointer-events:none;z-index:9;" +
                                  "font:700 96px system-ui,sans-serif;color:rgba(198,47,47,.12);transform:rotate(-30deg)}" : "")
          .Append("</style></head><body>")
          .Append(run.Simulated ? "<div class=\"rehearsal-mark\" aria-hidden=\"true\">REHEARSAL</div>" : "")
          .Append(ReportParts.Heading(header));
        // the page's own Print button (the lab's list of 2026-10-23, item 10): the button itself is not on the paper, and not in the preview of the layout editor
        if (!anchors) sb.Append("<div class=\"noprint\"><button type=\"button\" onclick=\"window.print()\" title=\"Prints this page as the browser lays it out; the button stays off the paper\">Print…</button></div>");

        sb.Append($"<h1>{(run.Simulated ? "REHEARSAL — " : "")}{H(t.Name)}{(amendment is { } an ? $" — amendment {an}" : "")}</h1><div class=\"muted\">{H(t.Standard)}{(t.MeasurementDistance.Length > 0 ? " · " + H(t.MeasurementDistance) : "")}</div>");
        if (amendment is { } a)
            sb.Append($"<div class=\"banner\">Amendment {a} of the report issued when the run closed (report.html, kept unchanged in this folder). " +
                      $"It adds the note{(notes?.Count == 1 ? "" : "s")} under <em>Notes and reviews added after the run</em>; nothing measured has changed.</div>");
        if (run.Simulated) sb.Append("<div class=\"banner\">REHEARSAL on the simulated receiver — not a measurement.</div>");

        // the notes that were added after the run (17025 7.5.2: amendments, the original data not changed)
        void NotesSection()
        {
            if (notes is not { Count: > 0 }) return;
            sb.Append("<h2>Notes and reviews added after the run</h2><table><tr><th>UTC</th><th>By</th><th>Kind</th><th>Text</th></tr>");
            foreach (var n in notes)
                sb.Append($"<tr><td>{n.At.ToUniversalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}</td><td>{H(n.Who)}</td><td>{(n.IsReview ? "review" : "note")}</td><td>{H(n.Text)}</td></tr>");
            sb.Append("</table><p class=\"muted\">Appended to notes.log; nothing recorded during the run was changed. Each addition is in the audit log.</p>");
        }

        for (var index = 0; index < blocks.Count; index++)
        {
            var block = blocks[index];
            if (block.Hidden) continue;
            var kind = catalogue.FirstOrDefault(k => k.Kind.Equals(block.Kind, StringComparison.OrdinalIgnoreCase));
            var png = kind is not null && kind.Is(block, "png");
            if (anchors) sb.Append(ReportParts.AnchorOpen(index).Replace("'", "\""));
            switch (block.Kind.ToLowerInvariant())
            {
                case "banners":
                    sb.Append("<div class=\"banner\">Preliminary: Caffeinated EMC radiated emissions are not validated or on the lab's scope of accreditation yet. Not for a test report.</div>");
                    break;

                case "verdict":
                    sb.Append($"<p><span class=\"verdict {verdictClass}\">{(run.Simulated ? "REHEARSAL " : "")}{H(run.Verdict)}</span> <span class=\"muted\">{H(run.OutcomeDetail)}</span></p>");
                    break;

                case "identity":
                {
                    var d = run.Details;
                    sb.Append("<dl>");
                    sb.Append($"<dt>EUT</dt><dd>{H(run.Eut)}{(d is { EutSerial.Length: > 0 } ? $" <span class=\"muted\">s/n {H(d.EutSerial)}</span>" : "")}</dd>");
                    if (d is not null)
                    {
                        foreach (var (label, value) in new[] { ("Job", d.JobReference), ("Operating mode", d.OperatingMode), ("Supply", d.Supply), ("Chamber", d.Chamber),
                                                               ("Associated equipment", d.AssociatedEquipment), ("Monitoring", d.Monitoring), ("Placement", d.Placement),
                                                               ("Special conditions", d.SpecialConditions), ("Performance criterion", d.PerformanceCriterion), ("Deviations", d.Deviations) })
                            if (value.Trim().Length > 0) sb.Append($"<dt>{label}</dt><dd>{H(value.Trim())}</dd>");
                    }
                    sb.Append($"<dt>Operator</dt><dd>{H(run.Operator)}{(run.WindowsAccount.Length > 0 ? $" <span class=\"muted\">({H(run.WindowsAccount)})</span>" : "")}</dd>");
                    if (run.Station.Length > 0) sb.Append($"<dt>Station</dt><dd>{H(run.Station)}</dd>");
                    sb.Append($"<dt>Receiver</dt><dd>{H(run.ReceiverIdn)} <span class=\"muted\">{H(run.ReceiverUri)}</span></dd>")
                      .Append($"<dt>Software</dt><dd>Caffeinated EMC {H(run.SoftwareVersion)}</dd>")
                      .Append(run.Positioner.Length > 0 ? $"<dt>Positioner</dt><dd>{H(run.Positioner)}</dd>" : "")
                      .Append(run.Notes.Length > 0 ? $"<dt>Notes</dt><dd>{H(run.Notes)}</dd>" : "")
                      .Append("</dl>");
                    break;
                }

                case "times":
                {
                    var duration = run.EndedAt is { } e ? e - run.StartedAt : (TimeSpan?)null;
                    sb.Append($"<dl><dt>Started</dt><dd>{run.StartedAt:yyyy-MM-dd HH:mm:ss zzz}</dd><dt>Ended</dt><dd>{run.EndedAt:yyyy-MM-dd HH:mm:ss zzz}" +
                              (duration is { } du ? $" <span class=\"muted\">({(du.TotalHours >= 1 ? $"{(int)du.TotalHours} h {du.Minutes} min" : $"{du.Minutes} min {du.Seconds} s")})</span>" : "") + "</dd>");
                    // the conditions (ISO/IEC 17025 7.8.3.1 b; ANSI C63.4 10.2.9): always a row, and a blank value is shown in red
                    var ambient = run.AmbientTempC.Length == 0 && run.HumidityPct.Length == 0 ? "<span class=\"bad\">not recorded</span>"
                        : $"{(run.AmbientTempC.Length > 0 ? H(run.AmbientTempC) + " °C" : "<span class=\"bad\">temperature not recorded</span>")} · " +
                          $"{(run.HumidityPct.Length > 0 ? H(run.HumidityPct) + " % RH" : "<span class=\"bad\">humidity not recorded</span>")}";
                    sb.Append($"<dt>Ambient</dt><dd>{ambient}</dd></dl>");
                    break;
                }

                case "methods":
                    sb.Append("<dl>")
                      .Append($"<dt>Distance</dt><dd>{(t.MeasurementDistance.Length > 0 ? $"measured at {H(t.MeasurementDistance)}, against limits for that distance; no distance conversion" : "not stated in the template")}</dd>")
                      .Append("<dt>Level</dt><dd>level (dBµV/m) = receiver reading (dBµV) + antenna factor (dB/m) + cable and path losses (dB) − preamplifier gains (dB), " +
                              "each at the measured frequency; between a table's points linear in dB over log frequency, never extrapolated</dd>")
                      .Append("<dt>Uncertainty</dt><dd>" + Uncertainty(t) + "</dd>")
                      .Append(Maximising(t))
                      .Append("</dl>");
                    break;

                case "template":
                {
                    // the bands of the template as they were scanned
                    if (t.Bands.Count == 0) break;
                    sb.Append("<h2>Bands and settings</h2><table><tr><th>Band</th><th>Range</th><th>RBW</th><th>Step</th><th>Scan</th><th class=\"n\">Atten.</th><th>Scan limit</th><th>Finals</th><th class=\"n\">Max peaks</th></tr>");
                    foreach (var b in t.Bands)
                    {
                        var scan = b.ScanType switch
                        {
                            EmissionsScanType.Swept => $"swept, ≥ {F(b.EffectiveSweepTimeS, "G3")} s",
                            EmissionsScanType.Analyzer => $"analyzer, {b.SweepCount} sweeps of ≥ {F(b.EffectiveSweepTimeS, "G3")} s in max hold" + (b.VbwHz > 0 ? $", VBW {F(b.VbwHz / 1e3, "G6")} kHz" : ""),
                            _ => $"stepped, {F(b.DwellS * 1e3, "G4")} ms dwell"
                        };
                        var finals = b.Finals.Count == 0 ? "—" : string.Join("<br>", b.Finals.Select(f => $"{f.Detector} vs {H(f.LimitName)}, {F(f.DwellS, "G3")} s"));
                        sb.Append($"<tr><td>{H(b.Name)}</td><td>{F(b.StartHz / 1e6, "G6")}–{F(b.StopHz / 1e6, "G6")} MHz</td><td>{F(b.RbwHz / 1e3, "G6")} kHz</td><td>{F(b.StepHz / 1e3, "G6")} kHz</td>" +
                                  $"<td>{scan}</td><td class=\"n\">{F(b.AttenuationDb, "G4")} dB</td><td>{H(b.ScanLimitName)}</td><td>{finals}</td><td class=\"n\">{b.MaxPeaks}</td></tr>");
                    }
                    sb.Append("</table>");
                    if (t.MovesPositioner)
                        sb.Append($"<p class=\"muted\">Prescan positions: {H(t.DescribePrescanPositions())}, {(t.PrescanIsContinuous ? "on the move with the receiver in max hold" : "stopping at each")}.</p>");
                    break;
                }

                case "scans":
                    // the times of the scans
                    if (run.Scans.Count == 0) break;
                    sb.Append("<h2>Scans</h2><table><tr><th>Band</th><th>Pol</th><th>Taken</th><th class=\"n\">Points</th><th class=\"n\">Peaks</th></tr>");
                    foreach (var sc in run.Scans)
                        sb.Append($"<tr><td>{H(sc.Band)}</td><td>{H(sc.Polarization)}</td><td>{sc.At:yyyy-MM-dd HH:mm:ss}</td><td class=\"n\">{sc.PointCount:N0}</td><td class=\"n\">{sc.Peaks.Count}</td></tr>");
                    sb.Append("</table>");
                    break;

                case "chart-all":
                    // one chart over every band, the same as the window shows it
                    if (t.Bands.Count <= 1 || !run.Scans.Any(sc => sc.Points.Count > 0)) break;
                    sb.Append($"<h2>All bands <span class=\"muted\">{F(t.Bands.Min(b => b.StartHz) / 1e6, "G6")}–{F(t.Bands.Max(b => b.StopHz) / 1e6, "G6")} MHz</span></h2>");
                    if (png && charts is not null && charts.TryGetValue("*", out var all))
                        sb.Append($"<img src=\"{H(all)}\" alt=\"all bands\" style=\"width:100%;height:auto\">");
                    else sb.Append(ChartSpan(t.Bands.Min(b => b.StartHz), t.Bands.Max(b => b.StopHz), run.Scans.Where(sc => sc.Points.Count > 0).ToList(), run.Finals, "all bands",
                                             t.Bands.Count > 1 ? t.Bands.Select(b => (b.Name, b.StartHz)).ToList() : null));
                    break;

                case "chart-band":
                    foreach (var band in t.Bands)
                    {
                        var scans = run.Scans.Where(s => s.Band == band.Name).ToList();
                        var how = band.ScanType switch
                        {
                            EmissionsScanType.Swept => $"swept, {F(band.EffectiveSweepTimeS, "G4")} s per sweep at least",
                            EmissionsScanType.Analyzer => $"analyzer, {band.SweepCount} sweep(s) of {F(band.EffectiveSweepTimeS, "G4")} s at least in max hold" + (band.VbwHz > 0 ? $", VBW {F(band.VbwHz / 1e3, "G6")} kHz" : ""),
                            _ => $"stepped, dwell {F(band.DwellS * 1e3, "G4")} ms per step"
                        };
                        sb.Append($"<h2>{H(band.Name)} <span class=\"muted\">{F(band.StartHz / 1e6, "G6")}–{F(band.StopHz / 1e6, "G6")} MHz · RBW {F(band.RbwHz / 1e3, "G6")} kHz · step {F(band.StepHz / 1e3, "G6")} kHz · {how} · att {F(band.AttenuationDb, "G4")} dB</span></h2>");
                        if (scans.Count == 0) { sb.Append("<p class=\"muted\">Not scanned.</p>"); continue; }
                        if (png && charts is not null && charts.TryGetValue(band.Name, out var bandPng))
                            sb.Append($"<img src=\"{H(bandPng)}\" alt=\"{H(band.Name)}\" style=\"width:100%;height:auto\">");
                        else sb.Append(Chart(band, scans, run.Finals.Where(f => f.Band == band.Name).ToList()));
                        foreach (var s in scans.Where(s => s.Integrity.Length > 0))
                            sb.Append($"<p class=\"bad\">{H(s.Polarization)} scan: {H(s.Integrity)} — no frequency passes on this scan.</p>");
                        foreach (var s in scans.Where(s => s.PeaksChosenBy.Length > 0 && s.PeaksChosenBy != "automatic"))
                            sb.Append($"<p class=\"muted\">{H(s.Polarization)} final points chosen by {H(s.PeaksChosenBy)}.</p>");
                        // a moving prescan: the positions where the run put the mast and turntable. For a prescan on the move: the position where each final point was first seen at its highest
                        foreach (var s in scans.Where(s => s.Motion.Length > 0))
                            sb.Append($"<p class=\"muted\">{H(s.Polarization)}: the prescan taken on the move, {H(s.Motion)}; the trace drawn is what the max hold held at the end.</p>");
                    }
                    break;

                case "positions":
                {
                    // a moving prescan: the positions that the run moved to, each with the highest point that was read there
                    var with = run.Scans.Where(s => s.Positions.Count > 0).ToList();
                    if (with.Count == 0) break;
                    sb.Append("<h2>Prescan positions</h2>");
                    foreach (var s in with)
                    {
                        sb.Append(s.Positions.All(p => p.Sampled)
                            ? $"<p class=\"muted\">{H(s.Band)} · {H(s.Polarization)}: where the final points were first seen at their highest, sampled while the positioner moved " +
                              (s.Positions.Any(p => p.PointCount > 0)
                                  ? "(the max-hold trace as it stood then is in each sample's CSV in the record's folder).</p>"   // a record from before 2026-10-23
                                  : "(the scan's CSV in the record's folder gives every point's first-seen mast and turntable).</p>")
                            : $"<p class=\"muted\">{H(s.Band)} · {H(s.Polarization)}: the prescan at {s.Positions.Count} position(s) the run moved to; the trace drawn is the highest level at each frequency over them. " +
                              "Each position's own trace is in its CSV beside this page.</p>");
                        sb.Append("<table><tr><th>Position</th><th>Read back</th><th class=\"n\">Highest level</th><th class=\"n\">at MHz</th><th>Receiver</th></tr>");
                        foreach (var p in s.Positions)
                            sb.Append($"<tr><td>{H(p.Describe())}</td><td class=\"muted\">{H(p.DescribeRead())}</td><td class=\"n\">{F(p.MaxCorrectedDb, "F2")}</td><td class=\"n\">{F(p.MaxHz / 1e6, "F3")}</td>" +
                                      $"<td class=\"{(p.Integrity.Length > 0 ? "bad" : "muted")}\">{H(p.Integrity.Length > 0 ? p.Integrity : "—")}</td></tr>");
                        sb.Append("</table>");
                    }
                    break;
                }

                case "finals":
                    sb.Append("<h2>Final measurements</h2>");
                    if (run.Finals.Count == 0) { sb.Append("<p class=\"muted\">None.</p>"); break; }
                    sb.Append("<table><tr><th>Band</th><th>Pol</th><th>MHz</th><th>Detector</th><th class=\"n\">Reading dBµV</th><th class=\"n\">Factors dB</th><th class=\"n\">Level</th><th class=\"n\">Limit</th><th class=\"n\">Margin dB</th><th>Limit line</th><th>RBW · dwell</th><th class=\"n\">Mast · turntable</th><th>Position</th></tr>");
                    foreach (var f in run.Finals.OrderBy(f => f.Hz).ThenBy(f => f.Polarization))
                    {
                        var hz = f.ScanHz > 0 && Math.Abs(f.ScanHz - f.Hz) > 1 ? $"{F(f.Hz / 1e6, "F3")}<br><span class=\"muted\">prescan {F(f.ScanHz / 1e6, "F3")}</span>" : F(f.Hz / 1e6, "F3");
                        var factors = f.Contributions.Count > 0
                            ? $"{F(f.FactorsDb, "F2")}<br><span class=\"muted\">{H(string.Join(" ", f.Contributions.Select(c => $"{(c.Value < 0 ? "−" : "+")}{F(Math.Abs(c.Value), "F2")} {Short(c.Key)}")))}</span>"
                            : F(f.FactorsDb, "F2");
                        var how = (f.RbwHz > 0 ? $"{F(f.RbwHz / 1e3, "G6")} kHz · " : "") + $"{F(f.DwellS, "G3")} s";
                        var said = (f.Integrity.Length > 0 ? $"<br><span class=\"bad\">{H(f.Integrity)} — decides nothing</span>" : "") +
                                   (f.Notes.Count > 0 ? $"<br><span class=\"muted\">{H(string.Join("; ", f.Notes))}</span>" : "");
                        sb.Append($"<tr><td>{H(f.Band)}</td><td>{H(f.Polarization)}</td><td class=\"n\">{hz}</td><td>{f.Detector}</td><td class=\"n\">{F(f.ReadingDbuv, "F2")}</td><td class=\"n\">{factors}</td><td class=\"n\">{F(f.CorrectedDb, "F2")}</td><td class=\"n\">{(f.Limited ? F(f.LimitDb, "F2") : "no limit")}</td><td class=\"n{(f.Pass ? "" : " bad")}\">{(f.Limited ? F(f.MarginDb, "F2") : "—")}</td><td>{H(f.LimitName)}</td><td>{how}</td><td class=\"n\">{H(new EmissionsPrescanPosition(f.MastM, f.TurntableDeg).Short())}</td><td>{H(f.Position)}{said}</td></tr>");
                    }
                    sb.Append("</table>");
                    break;

                case "six-highest":
                    // ANSI C63.4 10.2.8.4 and CISPR 32 clause 9: the six highest emissions relative to the limit, for each detector
                    sb.Append(SixHighest(run));
                    break;

                case "uncovered":
                {
                    var uncovered = run.Scans.SelectMany(s => s.Uncovered.Select(p => (s, p))).ToList();
                    if (uncovered.Count == 0) break;
                    sb.Append("<h2 class=\"bad\">Prescan emissions over the limit without a final measurement</h2><p>A frequency passes on its peak reading only when that reading is under the limit " +
                              "(CISPR 32 C.3–C.5, ANSI C63.4 8.3.2): these were not measured, so the run is INCOMPLETE. Raise the band's MaxPeaks and run again.</p>" +
                              "<table><tr><th>Band</th><th>Pol</th><th class=\"n\">MHz</th><th class=\"n\">Prescan level</th><th class=\"n\">Scan limit</th></tr>");
                    foreach (var (s, p) in uncovered)
                        sb.Append($"<tr><td>{H(s.Band)}</td><td>{H(s.Polarization)}</td><td class=\"n\">{F(p.Hz / 1e6, "F3")}</td><td class=\"n\">{F(p.CorrectedDb, "F2")}</td><td class=\"n\">{(p.LimitDb is { } l ? F(l, "F2") : "—")}</td></tr>");
                    sb.Append("</table>");
                    break;
                }

                case "warnings":
                    if (run.Warnings.Count == 0 && run.FinalsNotMeasured.Count == 0) break;
                    sb.Append("<h2>Warnings</h2><ul>");
                    // first, a selected final that could not be measured: it is the reason why the run cannot PASS
                    foreach (var w in run.FinalsNotMeasured) sb.Append($"<li><b>{H(w)}</b></li>");
                    foreach (var w in run.Warnings) sb.Append($"<li>{H(w)}</li>");
                    sb.Append("</ul>");
                    break;

                case "notes":
                    NotesSection();
                    break;

                case "equipment":
                {
                    // ISO/IEC 17025 6.4.13 and 7.8.2.1: the equipment, by identity, with its calibration — the paths through which each table was measured
                    // always printed: a record without any calibration identity says so in red, and the section does not silently go
                    // missing (the records review of 2026-10-26: an antenna from an \Old\ folder, and no statement about its validity)
                    sb.Append("<h2>Equipment and calibrations</h2>");
                    if (!(run.Tables.Any(u => u.Path.Length > 0) || run.Equipment.Count > 0))
                    {
                        var named = run.Tables.Where(u => u.Kind != "LimitLine").Select(u => u.Name).ToList();
                        sb.Append($"<p class=\"bad\">No calibration identity or validity recorded for any of the {named.Count} table(s) used" +
                                  (named.Count > 0 ? $" ({H(string.Join("; ", named))})" : "") +
                                  " — they were named as tables, not as signal paths in the equipment register; nor is the receiver's calibration recorded. " +
                                  "Check each against its calibration certificate before this record supports a report.</p>");
                        if (run.EquipmentRegister.Length > 0) sb.Append($"<p class=\"muted\">Equipment register: {H(run.EquipmentRegister)}.</p>");
                        break;
                    }
                    sb.Append("<table><tr><th>Signal path</th><th>Kind</th><th>Calibration</th><th>Equipment</th></tr>");
                    foreach (var u in run.Tables.Where(u => u.Path.Length > 0))
                    {
                        // the chain through which the sweep was made, if the calibration gave it: the same (as swept), or not the same — then the record says so
                        var swept = u.SweptThrough.Count == 0 ? ""
                            : u.SweptThroughOther ? $"<br><span class=\"bad\">swept through: {H(string.Join("; ", u.SweptThrough))}</span>"
                            : " <span class=\"muted\">(as swept)</span>";
                        sb.Append($"<tr><td>{H(u.Path)}</td><td>{H(u.Kind)}</td><td>{H(u.MeasuredOn?.ToString("yyyy-MM-dd") ?? "")}" +
                                  $"{(u.ValidUntil is { } v ? $", valid to {v:yyyy-MM-dd}" : ", <span class=\"bad\">no validity stated</span>")}" +
                                  $"{(u.Method.Length > 0 ? $" · {H(u.Method)}" : "")}{(u.CalibrationId.Length > 0 ? $" · {H(u.CalibrationId)}" : "")}{(u.Certificate.Length > 0 ? $" · cert. {H(u.Certificate)}" : "")}</td>" +
                                  $"<td>{H(string.Join("; ", u.Instruments))}{swept}</td></tr>");
                    }
                    foreach (var e in run.Equipment)
                        sb.Append($"<tr><td>—</td><td>{H(e.Role)}</td><td>{(e.CalibrationDue is { } d ? $"calibration due {d:yyyy-MM-dd}" : "due date not recorded")}{(e.Certificate.Length > 0 ? $" · cert. {H(e.Certificate)}" : "")}</td>" +
                                  $"<td>{H(e.Name)}{(e.Model.Length > 0 || e.Serial.Length > 0 ? $" <span class=\"muted\">{H(e.Model)}{(e.Serial.Length > 0 ? $" s/n {H(e.Serial)}" : "")}</span>" : "")}</td></tr>");
                    sb.Append("</table>");
                    var direct = run.Tables.Where(u => u.Path.Length == 0 && u.Kind != "LimitLine").ToList();
                    if (direct.Count > 0)
                        sb.Append($"<p class=\"muted\">Named as tables, not signal paths (equipment and calibration not checked): {H(string.Join("; ", direct.Select(d => d.Name)))}.</p>");
                    if (run.EquipmentRegister.Length > 0) sb.Append($"<p class=\"muted\">Equipment register: {H(run.EquipmentRegister)}.</p>");
                    break;
                }

                case "tables":
                    sb.Append("<h2>Tables used</h2><table><tr><th>Name</th><th>Kind</th><th>Signal path</th><th>Source file</th><th>SHA-256 (source)</th></tr>");
                    foreach (var u in run.Tables)
                        sb.Append($"<tr><td>{H(u.Name)}</td><td>{H(u.Kind)}</td><td>{H(u.Path)}</td><td>{H(u.SourceFile)}</td><td class=\"muted\">{H(u.SourceSha256.Length > 16 ? u.SourceSha256[..16] + "…" : u.SourceSha256)}</td></tr>");
                    sb.Append("</table>");
                    break;

                case "readback":
                    if (run.Scans.Count == 0) break;
                    sb.Append("<h2>Receiver settings (read back)</h2><table><tr><th>Band</th><th>Pol</th><th>Settings</th></tr>");
                    foreach (var s in run.Scans)
                        sb.Append($"<tr><td>{H(s.Band)}</td><td>{H(s.Polarization)}</td><td class=\"muted\">{H(string.Join(", ", s.Settings.Select(kv => $"{kv.Key} {kv.Value}")))}</td></tr>");
                    sb.Append("</table>");
                    break;

                default:
                    // as the common part writes it: attributes in single quotes are HTML that is as valid as attributes in double quotes (a quote that was changed at one end only broke every such block)
                    sb.Append(ReportParts.Common(block, kind, values, logo));
                    break;
            }
            if (anchors) sb.Append(ReportParts.AnchorClose);
        }
        // an amendment is made for its notes: they print even if the layout has no notes block
        if (amendment is not null && !blocks.Any(b => !b.Hidden && b.Kind.Equals("notes", StringComparison.OrdinalIgnoreCase))) NotesSection();
        sb.Append($"<p class=\"muted\">Record {H(run.Id)}{(issued ? ". The CSV files beside this page hold every point; manifest.sha256 lists every file's hash" : $", reported {DateTimeOffset.Now:yyyy-MM-dd HH:mm} from the record's folder (the CSV files and manifest.sha256 there hold every point)")}.</p>");
        sb.Append(ReportParts.Footer(header));
        if (anchors) sb.Append(ReportParts.PreviewScript);
        sb.Append("</body></html>");
        return sb.ToString();
    }

    /// <summary>How the finals were measured: at the best position of the prescan if the run moved the positioner. It also tells if the operator maximised each final.</summary>
    private static string Maximising(EmissionsTemplate t)
    {
        if (t.MovesPositioner)
            return "<dt>Positions</dt><dd>" +
                   (t.PrescanIsContinuous
                       ? $"the prescan taken with the receiver in max hold while the run moved the mast and turntable itself, continuously through {H(t.DescribePrescanPositions())}, as TDK's prescan is; " +
                         "each final started where the prescan first saw its emission at its highest (sampled on the move)"
                       : $"the prescan taken by the run moving the mast and turntable itself, at {H(t.DescribePrescanPositions())}, the highest level at each frequency kept; " +
                         "each final started at the position of its prescan maximum") +
                   (t.AutoMaximiseFinals ? $", then maximised automatically ({H(EmissionsPlan.DescribeAutoMaximise(t))} swept, measured at the highest reading)" : "") +
                   (t.MaximiseEachFinal ? ", then maximised by the operator at a prompt with the receiver live on the emission (Position column)</dd>"
                    : t.AutoMaximiseFinals ? " (Position column)</dd>"
                    : " <span class=\"bad\">and measured there — NOT maximised beyond the prescan's positions</span></dd>");
        if (t.AutoMaximiseFinals)
            return $"<dt>Maximising</dt><dd>each final maximised automatically by the run — the {H(EmissionsPlan.DescribeAutoMaximise(t))} swept with the receiver live on the emission, measured at the highest reading" +
                   (t.MaximiseEachFinal ? ", then by the operator at a prompt" : "") + " (Position column)</dd>";
        return t.MaximiseEachFinal
            ? "<dt>Maximising</dt><dd>each final maximised by the operator at a prompt, the receiver live on the emission (Position column)</dd>"
            : "<dt>Maximising</dt><dd class=\"bad\">finals NOT maximised: at the position set for each polarisation</dd>";
    }

    /// <summary>The lab's uncertainty per band as the template states it. It is reported and never used to decide (ANSI C63.4 10.2.8.2; CISPR 32 clause 11).</summary>
    private static string Uncertainty(EmissionsTemplate t)
    {
        var stated = t.Bands.Select(b => b.UncertaintyDb is { } u ? $"{H(b.Name)}: ±{F(u, "G3")} dB (k = 2)" : $"{H(b.Name)}: <span class=\"bad\">not stated</span>").ToList();
        return string.Join("; ", stated) + " — reported with the results and not used to decide them (ANSI C63.4 10.2.8.2; CISPR 32 clause 11)";
    }

    /// <summary>The name of a table as the finals table shows it: its first words. The other words are in the Tables used list.</summary>
    private static string Short(string name) => name.Length <= 24 ? name : name[..22].TrimEnd() + "…";

    /// <summary>
    /// The six highest emissions relative to the limit for each detector, for any polarisation (ANSI C63.4
    /// 10.2.8.4, CISPR 32 clause 9). If fewer than six come within 20 dB of the limit, the noise level of the receiver
    /// in each scan is given as an alternative to the missing emissions (C63.4 10.2.8.4).
    /// </summary>
    private static string SixHighest(EmissionsRun run)
    {
        if (run.Finals.Count == 0 && run.Scans.Count == 0) return "";
        var sb = new StringBuilder("<h2>Highest emissions relative to the limit</h2>");
        foreach (var group in run.Finals.GroupBy(f => f.Detector))
        {
            // a final that decides nothing (receiver noise, an overload, an alignment) is not an emission of the EUT: it is not included, and it is counted
            var six = group.Where(f => f.Integrity.Length == 0 && f.Limited).OrderBy(f => f.MarginDb).Take(6).ToList();
            var voided = group.Count(f => f.Integrity.Length > 0);
            sb.Append($"<p><b>{group.Key}</b></p><table><tr><th class=\"n\">MHz</th><th>Pol</th><th class=\"n\">Level</th><th class=\"n\">Limit</th><th class=\"n\">Margin dB</th><th>Band</th></tr>");
            foreach (var f in six)
                sb.Append($"<tr><td class=\"n\">{F(f.Hz / 1e6, "F3")}</td><td>{H(f.Polarization)}</td><td class=\"n\">{F(f.CorrectedDb, "F2")}</td><td class=\"n\">{F(f.LimitDb, "F2")}</td><td class=\"n{(f.Pass ? "" : " bad")}\">{F(f.MarginDb, "F2")}</td><td>{H(f.Band)}</td></tr>");
            sb.Append("</table>");
            if (voided > 0) sb.Append($"<p class=\"muted\">{voided} {group.Key} final(s) that decide nothing are left out of this list (the finals table says why).</p>");
        }
        var within = run.Finals.Where(f => f.Integrity.Length == 0).GroupBy(f => f.Detector).Select(g => g.Count(f => f.Limited && f.MarginDb <= 20)).DefaultIfEmpty(0).Max();
        if (within < 6 && run.Scans.Any(s => s.Points.Count > 0))
        {
            sb.Append($"<p class=\"muted\">{(within == 0 ? "No emission" : $"Only {within} emission(s)")} came within 20 dB of the limit. The receiver noise as each scan saw it " +
                      "(the 10th percentile of the corrected trace):</p><ul>");
            foreach (var s in run.Scans.Where(s => s.Points.Count > 0))
            {
                var noise = s.Points.Select(p => p.CorrectedDb).OrderBy(v => v).ElementAt(s.Points.Count / 10);
                sb.Append($"<li>{H(s.Band)} {H(s.Polarization)}: about {F(noise, "F1")} dB(µV/m)</li>");
            }
            sb.Append("</ul>");
        }
        return sb.ToString();
    }

    /// <summary>
    /// An SVG chart, with log frequency on the horizontal axis. A trace that has more points than the chart has pixels
    /// of width keeps the MAXIMUM of every pixel column. An emissions plot that averaged or skipped points could hide
    /// the peak that it is there to show.
    /// </summary>
    public static string Chart(EmissionsBand band, IReadOnlyList<EmissionsScanResult> scans, IReadOnlyList<EmissionsFinalResult> finals) =>
        ChartSpan(band.StartHz, band.StopHz, scans, finals, band.Name, null);

    /// <summary>The chart over any span: one band, or all bands end to end, with the start of each band marked and named.</summary>
    public static string ChartSpan(double startHz, double stopHz, IReadOnlyList<EmissionsScanResult> scans, IReadOnlyList<EmissionsFinalResult> finals, string label,
                                   IReadOnlyList<(string Name, double StartHz)>? edges)
    {
        const int w = 1000, h = 420, left = 56, right = 16, top = 16, bottom = 40;
        double lx0 = Math.Log10(startHz), lx1 = Math.Log10(stopHz);
        var values = scans.SelectMany(s => s.Points.Select(p => p.CorrectedDb))
            .Concat(scans.SelectMany(s => s.Points.Where(p => p.LimitDb is < LimitLine.NoLimitDb).Select(p => p.LimitDb!.Value)))
            .Concat(finals.Select(f => f.CorrectedDb)).Concat(finals.Select(f => f.LimitDb).Where(LimitLine.Limits)).ToList();
        var y0 = Math.Floor((values.Count > 0 ? values.Min() : 0) / 10) * 10 - 10;
        var y1 = Math.Ceiling((values.Count > 0 ? values.Max() : 100) / 10) * 10 + 10;
        double X(double hz) => left + (Math.Log10(hz) - lx0) / (lx1 - lx0) * (w - left - right);
        double Y(double db) => top + (y1 - Math.Clamp(db, y0, y1)) / (y1 - y0) * (h - top - bottom);
        string P(double v) => v.ToString("F1", CultureInfo.InvariantCulture);

        var sb = new StringBuilder($"<svg viewBox=\"0 0 {w} {h}\" role=\"img\" aria-label=\"{H(label)} emissions\">");
        // grid: every 10 dB, decades and 1-2-5 in each decade
        for (var y = y0; y <= y1 + 1e-9; y += 10)
            sb.Append($"<line x1=\"{left}\" x2=\"{w - right}\" y1=\"{P(Y(y))}\" y2=\"{P(Y(y))}\" stroke=\"var(--line)\"/><text x=\"{left - 6}\" y=\"{P(Y(y) + 4)}\" text-anchor=\"end\" font-size=\"11\" fill=\"var(--muted)\">{y:F0}</text>");
        for (var dec = Math.Floor(lx0); dec <= lx1; dec++)
            foreach (var m in new[] { 1.0, 2, 5 })
            {
                var hz = m * Math.Pow(10, dec);
                if (hz < startHz * 0.999 || hz > stopHz * 1.001) continue;
                var tick = hz >= 1e9 ? $"{hz / 1e9:G3} GHz" : hz >= 1e6 ? $"{hz / 1e6:G3} MHz" : $"{hz / 1e3:G3} kHz";
                sb.Append($"<line x1=\"{P(X(hz))}\" x2=\"{P(X(hz))}\" y1=\"{top}\" y2=\"{h - bottom}\" stroke=\"var(--line)\"/><text x=\"{P(X(hz))}\" y=\"{h - bottom + 16}\" text-anchor=\"middle\" font-size=\"11\" fill=\"var(--muted)\">{tick}</text>");
            }
        sb.Append($"<text x=\"{left}\" y=\"{h - 6}\" font-size=\"11\" fill=\"var(--muted)\">dBµV/m (corrected) — peak scan</text>");
        // several bands on one axis: a dashed line and the name where each band starts
        if (edges is not null)
            foreach (var (name, edgeHz) in edges.Where(e => e.StartHz > startHz * 1.001 && e.StartHz < stopHz * 0.999))
                sb.Append($"<line x1=\"{P(X(edgeHz))}\" x2=\"{P(X(edgeHz))}\" y1=\"{top}\" y2=\"{h - bottom}\" stroke=\"var(--muted)\" stroke-dasharray=\"4 3\"/>" +
                          $"<text x=\"{P(X(edgeHz) + 4)}\" y=\"{top + 12}\" font-size=\"11\" fill=\"var(--muted)\">{H(name)}</text>");

        // the limit (every polarisation shares it; each band has its own)
        foreach (var first in scans.GroupBy(sc => sc.Band).Select(g => g.First()))
        {
            var limit = first.Points.Where(p => p.LimitDb is { } l && LimitLine.Limits(l)).Select(p => (p.Hz, p.LimitDb!.Value)).ToList();
            if (limit.Count > 1) sb.Append(Polyline(Thin(limit, X), X, Y, "var(--lim)", 1.8));
        }
        foreach (var s in scans)
        {
            var color = s.Polarization.Equals("V", StringComparison.OrdinalIgnoreCase) ? "var(--v)" : "var(--h)";
            sb.Append(Polyline(Thin(s.Points.Select(p => (p.Hz, p.CorrectedDb)).ToList(), X), X, Y, color, 1));
        }
        foreach (var f in finals)
        {
            var color = f.Pass ? "var(--pass)" : "var(--fail)";
            var shape = f.Detector == EmissionsDetector.QuasiPeak
                ? $"<path d=\"M{P(X(f.Hz))},{P(Y(f.CorrectedDb) - 5)} l5,9 h-10z\" fill=\"{color}\"/>"
                : $"<rect x=\"{P(X(f.Hz) - 4)}\" y=\"{P(Y(f.CorrectedDb) - 4)}\" width=\"8\" height=\"8\" fill=\"none\" stroke=\"{color}\" stroke-width=\"1.6\"/>";
            sb.Append(shape);
        }
        sb.Append("</svg><div class=\"legend muted\"><span style=\"color:var(--h)\">━ H</span><span style=\"color:var(--v)\">━ V</span><span style=\"color:var(--lim)\">━ limit</span><span>▲ quasi-peak</span><span>□ average / peak final</span></div>");
        return sb.ToString();
    }

    /// <summary>The maximum of each pixel column (and its frequency), so no peak is lost because of the width of the chart.</summary>
    private static List<(double Hz, double Db)> Thin(List<(double Hz, double Db)> pts, Func<double, double> x)
    {
        if (pts.Count <= 2000) return pts;
        return pts.GroupBy(p => (int)Math.Round(x(p.Hz))).Select(g => g.MaxBy(p => p.Db)).ToList();
    }

    private static string Polyline(List<(double Hz, double Db)> pts, Func<double, double> x, Func<double, double> y, string color, double width)
    {
        var sb = new StringBuilder($"<polyline fill=\"none\" stroke=\"{color}\" stroke-width=\"{width.ToString(CultureInfo.InvariantCulture)}\" points=\"");
        foreach (var (hz, db) in pts) sb.Append(x(hz).ToString("F1", CultureInfo.InvariantCulture)).Append(',').Append(y(db).ToString("F1", CultureInfo.InvariantCulture)).Append(' ');
        return sb.Append("\"/>").ToString();
    }
}
