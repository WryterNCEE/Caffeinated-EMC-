using System.Globalization;
using System.Net;
using System.Text;
using Caffeinated.Core;

namespace Caffeinated.Data;

/// <summary>
/// The location and the contents of the record of a conducted-emissions run: CaffeinatedData\Results\Conducted\&lt;time&gt; &lt;template&gt;\
/// with conducted.json (the full record), one CSV per line (both traces), finals.csv, report.html and manifest.sha256.
/// This is the same evidence that caffeinated-selftest --verify examines for every record. The audit log gives the name
/// of the folder and its verdict. A rehearsal on the simulated receiver shows this in its folder name and on every page.
/// </summary>
public static class ConductedRecords
{
    public const string FolderName = "Conducted";

    public static string Root(CaffeinatedDataLayout data) => Path.Combine(data.Results, FolderName);

    /// <summary>The CSVs are in UTF-8 with its byte-order mark: Excel then reads µ as it is written. Caffeinated EMC's own readers ignore the mark.</summary>
    private static readonly Encoding CsvEncoding = new UTF8Encoding(true);

    /// <param name="anchorFolder">The lab's anchor folder (RecordSettings): the manifest hash is copied there, the same as for every record.</param>
    public static string Save(CaffeinatedDataLayout data, ConductedRun run, AuditLog? audit = null, string anchorFolder = "") =>
        SaveTo(Root(data), run, audit, anchorFolder);

    /// <summary>The line of the audit log for a conducted close, with the words that every writer of such a line uses.</summary>
    public static string CloseDetail(ConductedRun run) => $"conducted emissions{(run.Simulated ? " REHEARSAL" : "")} · {run.Template.Name}: {run.Verdict} ({run.OutcomeDetail})";

    /// <summary>Writes the record under <paramref name="conductedRoot"/> (Results\Conducted), in the invariant culture for any thread that calls.</summary>
    public static string SaveTo(string conductedRoot, ConductedRun run, AuditLog? audit = null, string anchorFolder = "", string action = "session.closed") => Invariant.Run(() =>
    {
        var dir = NewFolder(conductedRoot, run);
        WriteFiles(dir, run);
        SessionIntegrity.WriteManifest(dir);

        // closed the same as every other record (the id of the record is the name of its folder): Verify, the anchor and the Review tab then handle it as a record
        if (audit is not null) SessionClose.CloseRecord(dir, SessionIntegrity.IdOf(dir), audit, anchorFolder, CloseDetail(run), action);
        return dir;
    });

    /// <summary>A new folder for the run under <paramref name="conductedRoot"/>: the start stamp and the name of the template, with " 2", " 3"… if the name is already used.</summary>
    public static string NewFolder(string conductedRoot, ConductedRun run)
    {
        var stamp = run.StartedAt.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var name = CaffeinatedDataLayout.SafeFile($"{stamp} {run.Template.Name}{(run.Simulated ? " REHEARSAL" : "")}").Trim();
        var dir = Path.Combine(conductedRoot, name);
        for (var i = 2; Directory.Exists(dir); i++) dir = Path.Combine(conductedRoot, $"{name} {i}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>The files of the record, but not the manifest: conducted.json, a CSV per line, finals.csv, report.html. The journal writes the same files during the run.</summary>
    public static void WriteFiles(string dir, ConductedRun run, bool report = true) => Invariant.Run(() =>
    {
        JsonStore.Save(Path.Combine(dir, RunFileName), run);
        foreach (var line in run.Lines)
            DurableFile.WriteAllText(Path.Combine(dir, ScanFile(line)), ScanCsv(line), CsvEncoding);
        DurableFile.WriteAllText(Path.Combine(dir, "finals.csv"), FinalsCsv(run), CsvEncoding);
        if (report) DurableFile.WriteAllText(Path.Combine(dir, "report.html"), ConductedReport.Html(run));
        return 0;
    });

    /// <summary>The record file in the folder of a conducted record (radiated sessions have session.json, radiated emissions have run.json).</summary>
    public const string RunFileName = "conducted.json";

    /// <summary>Tells if a folder is a conducted-emissions record.</summary>
    public static bool IsRecord(string dir) => File.Exists(Path.Combine(dir, RunFileName));

    /// <summary>Reads back a full record: conducted.json, and the two traces of each line from its CSV (the JSON keeps only their count).</summary>
    public static ConductedRun Load(string dir)
    {
        var run = JsonStore.Load<ConductedRun>(Path.Combine(dir, RunFileName));
        foreach (var line in run.Lines) ReadPoints(Path.Combine(dir, ScanFile(line)), line);
        return run;
    }

    /// <summary>The CSV of the line in a record folder: "scan L1.csv".</summary>
    public static string ScanFile(ConductedLineResult line) => CaffeinatedDataLayout.SafeFile($"scan {line.Line}.csv");

    private static void ReadPoints(string csv, ConductedLineResult into)
    {
        if (!File.Exists(csv)) return;
        foreach (var row in File.ReadLines(csv).Skip(1))
        {
            var f = row.Split(',');
            if (f.Length < 9 || !TryNum(f[0], out var mhz) || !TryNum(f[1], out var peak) || !TryNum(f[2], out var peakLevel) || !TryNum(f[5], out var avg) || !TryNum(f[6], out var avgLevel)) continue;
            into.PeakPoints.Add(new EmissionsPoint(mhz * 1e6, peak, peakLevel, TryNum(f[3], out var ql) && LimitLine.Limits(ql) ? ql : null));
            into.AveragePoints.Add(new EmissionsPoint(mhz * 1e6, avg, avgLevel, TryNum(f[7], out var al) && LimitLine.Limits(al) ? al : null));
        }
    }

    private static bool TryNum(string s, out double v) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);

    private static string F(double v, string format = "F2") => v.ToString(format, CultureInfo.InvariantCulture);

    /// <summary>The CSV of the line: both traces point by point, each with its correction, limit and margin. The peaks that went to final measurement have a mark.</summary>
    public static string ScanCsv(ConductedLineResult line)
    {
        var sb = new StringBuilder("frequency_mhz,peak_dbuv,peak_corrected_db,peak_limit_db,peak_margin_db,average_dbuv,average_corrected_db,average_limit_db,average_margin_db,final\n");
        var peaks = line.Peaks.Select(p => p.Hz).ToHashSet();
        for (var i = 0; i < line.PeakPoints.Count; i++)
        {
            var p = line.PeakPoints[i];
            var a = i < line.AveragePoints.Count ? line.AveragePoints[i] : new EmissionsPoint(p.Hz, double.NaN, double.NaN, null);
            sb.Append(F(p.Hz / 1e6, "F6")).Append(',').Append(F(p.ReadingDbuv)).Append(',').Append(F(p.CorrectedDb)).Append(',')
              .Append(p.LimitDb is { } l ? F(l) : "").Append(',').Append(p.MarginDb is { } m ? F(m) : "").Append(',')
              .Append(double.IsNaN(a.ReadingDbuv) ? "" : F(a.ReadingDbuv)).Append(',').Append(double.IsNaN(a.CorrectedDb) ? "" : F(a.CorrectedDb)).Append(',')
              .Append(a.LimitDb is { } al ? F(al) : "").Append(',').Append(a.MarginDb is { } am ? F(am) : "").Append(',')
              .Append(peaks.Contains(p.Hz) ? "1" : "").Append('\n');
        }
        return sb.ToString();
    }

    public static string FinalsCsv(ConductedRun run)
    {
        var sb = new StringBuilder("line,range,frequency_mhz,detector,dwell_s,reading_dbuv,factors_db,corrected_db,limit,limit_db,margin_db,result,rbw_khz,contributions,notes\n");
        foreach (var f in run.Finals)
            sb.Append(f.Line).Append(',').Append(Csv(f.Range)).Append(',').Append(F(f.Hz / 1e6, "F6")).Append(',')
              .Append(f.Detector).Append(',').Append(F(f.DwellS, "G6")).Append(',').Append(F(f.ReadingDbuv)).Append(',')
              .Append(F(f.FactorsDb)).Append(',').Append(F(f.CorrectedDb)).Append(',').Append(Csv(f.LimitName)).Append(',')
              .Append(f.Limited ? F(f.LimitDb) : "").Append(',').Append(f.Limited ? F(f.MarginDb) : "").Append(',')
              .Append(f.Integrity.Length > 0 ? "void (decides nothing)" : !f.Limited ? "no limit" : f.Pass ? "pass" : "FAIL").Append(',')
              .Append(f.RbwHz > 0 ? F(f.RbwHz / 1e3, "G6") : "").Append(',')
              .Append(Csv(string.Join("; ", f.Contributions.Select(c => $"{c.Key}={F(c.Value)}")))).Append(',')
              .Append(Csv(f.NotesText)).Append('\n');
        return sb.ToString();
    }

    private static string Csv(string s) => s.Contains(',') || s.Contains('"') || s.Contains('\n') ? $"\"{s.Replace("\"", "\"\"")}\"" : s;
}

/// <summary>A report that is written after the run, with the requested blocks, into its own folder — never into the record.</summary>
public static class ConductedReportWriter
{
    public static string DefaultFolder(CaffeinatedDataLayout data, string recordDir) => ReportWriter.DefaultFolder(data, recordDir);

    /// <param name="charts">The PNG charts that are already written under <paramref name="outDir"/>, by line ("L1"), as paths relative to the page.</param>
    public static string Write(string outDir, ConductedRun run, IReadOnlyList<ReportBlock> layout, IReadOnlyDictionary<string, string>? charts = null,
                               IReadOnlyList<SessionNote>? notes = null, ReportHeader? header = null, bool anchors = false)
    {
        Directory.CreateDirectory(outDir);
        var logo = ReportWriter.Shows(layout, "image") ? ReportWriter.CopyLogo(header, outDir) : null;
        var path = Path.Combine(outDir, "report.html");
        File.WriteAllText(path, ConductedReport.Html(run, notes, null, null, charts, header, layout, logo, anchors), new UTF8Encoding(false));
        return path;
    }
}

/// <summary>The run as one self-contained HTML page: the header, the verdict per line, a chart per line (both traces, both limits, the finals), the finals, the tables that the run used.</summary>
public static class ConductedReport
{
    private static string H(string s) => WebUtility.HtmlEncode(s);
    private static string F(double v, string f = "F1") => v.ToString(f, CultureInfo.InvariantCulture);

    /// <summary>The placeholders that a heading or paragraph block can use, with their values from this record.</summary>
    public static IReadOnlyDictionary<string, string> Placeholders(ConductedRun run)
    {
        var d = run.Details ?? new RunDetails();
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["EUT"] = run.Eut, ["Serial"] = d.EutSerial.Trim(), ["Job"] = d.JobReference.Trim(),
            ["Date"] = run.StartedAt.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["Operator"] = run.Operator, ["Station"] = run.Station, ["Record"] = run.Id, ["Outcome"] = run.Verdict,
            ["Template"] = run.Template.Name, ["Standard"] = run.Template.Standard, ["Lines"] = run.Template.LinesText,
            ["Criterion"] = d.PerformanceCriterion.Trim(), ["Mode"] = d.OperatingMode.Trim(), ["Supply"] = d.Supply.Trim(),
        };
    }

    public static string Html(ConductedRun run, IReadOnlyList<SessionNote>? notes = null, int? amendment = null,
                              ConductedReportOptions? options = null, IReadOnlyDictionary<string, string>? charts = null, ReportHeader? header = null,
                              IReadOnlyList<ReportBlock>? layout = null, string? logo = null, bool anchors = false) =>
        Invariant.Run(() => HtmlCore(run, notes, amendment, options, charts, header, layout, logo, anchors)); // a hashed file of the record: every number is invariant for any thread that renders it

    private static string HtmlCore(ConductedRun run, IReadOnlyList<SessionNote>? notes, int? amendment, ConductedReportOptions? options,
                                   IReadOnlyDictionary<string, string>? charts, ReportHeader? header, IReadOnlyList<ReportBlock>? layout, string? logo, bool anchors)
    {
        var ci = CultureInfo.InvariantCulture;
        var t = run.Template;
        var issued = options is null && layout is null;
        var blocks = layout ?? (options is null ? ReportBlocks.Everything(ReportKind.Conducted) : ReportBlocks.From(options));
        var catalogue = ReportBlocks.For(ReportKind.Conducted);
        var values = Placeholders(run);
        var sb = new StringBuilder();
        var verdictClass = run.Verdict switch { "PASS" => "pass", "FAIL" => "fail", _ => "other" };
        sb.Append("<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">")
          .Append($"<title>{(run.Simulated ? "REHEARSAL — " : "")}{H(t.Name)} — Caffeinated EMC conducted emissions</title><style>")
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
          .Append(run.Simulated ? ".rehearsal-mark{position:fixed;inset:0;display:flex;align-items:center;justify-content:center;pointer-events:none;z-index:9;" +
                                  "font:700 96px system-ui,sans-serif;color:rgba(198,47,47,.12);transform:rotate(-30deg)}" : "")
          .Append("</style></head><body>")
          .Append(run.Simulated ? "<div class=\"rehearsal-mark\" aria-hidden=\"true\">REHEARSAL</div>" : "")
          .Append(ReportParts.Heading(header));
        if (!anchors) sb.Append("<div class=\"noprint\"><button type=\"button\" onclick=\"window.print()\" title=\"Prints this page as the browser lays it out; the button stays off the paper\">Print…</button></div>");

        sb.Append($"<h1>{(run.Simulated ? "REHEARSAL — " : "")}{H(t.Name)}{(amendment is { } an ? $" — amendment {an}" : "")}</h1><div class=\"muted\">{H(t.Standard)} · lines {H(t.LinesText)}</div>");
        if (amendment is { } a)
            sb.Append($"<div class=\"banner\">Amendment {a} of the report issued when the run closed (report.html, kept unchanged in this folder). " +
                      $"It adds the note{(notes?.Count == 1 ? "" : "s")} under <em>Notes and reviews added after the run</em>; nothing measured has changed.</div>");
        if (run.Simulated) sb.Append("<div class=\"banner\">REHEARSAL on the simulated receiver — not a measurement.</div>");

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
                    sb.Append("<div class=\"banner\">Preliminary: Caffeinated EMC's conducted-emissions measurement is not validated; nothing from it is issued under the lab's accreditation. Not for a test report.</div>");
                    break;

                case "verdict":
                    sb.Append($"<p><span class=\"verdict {verdictClass}\">{(run.Simulated ? "REHEARSAL " : "")}{H(run.Verdict)}</span> <span class=\"muted\">{H(run.OutcomeDetail)}</span></p>");
                    if (run.Lines.Count > 1) sb.Append($"<p class=\"muted\">Per line: {H(run.LineVerdicts)}</p>");
                    break;

                case "identity":
                {
                    var d = run.Details;
                    sb.Append("<dl>");
                    sb.Append($"<dt>EUT</dt><dd>{H(run.Eut)}{(d is { EutSerial.Length: > 0 } ? $" <span class=\"muted\">s/n {H(d.EutSerial)}</span>" : "")}</dd>");
                    if (d is not null)
                    {
                        foreach (var (label, value) in new[] { ("Job", d.JobReference), ("Operating mode", d.OperatingMode), ("Supply", d.Supply),
                                                               ("Associated equipment", d.AssociatedEquipment), ("Monitoring", d.Monitoring), ("Placement", d.Placement),
                                                               ("Special conditions", d.SpecialConditions), ("Performance criterion", d.PerformanceCriterion), ("Deviations", d.Deviations) })
                            if (value.Trim().Length > 0) sb.Append($"<dt>{label}</dt><dd>{H(value.Trim())}</dd>");
                    }
                    sb.Append($"<dt>Operator</dt><dd>{H(run.Operator)}{(run.WindowsAccount.Length > 0 ? $" <span class=\"muted\">({H(run.WindowsAccount)})</span>" : "")}</dd>");
                    if (run.Station.Length > 0) sb.Append($"<dt>Station</dt><dd>{H(run.Station)}</dd>");
                    sb.Append($"<dt>Receiver</dt><dd>{H(run.ReceiverIdn)} <span class=\"muted\">{H(run.ReceiverUri)}</span>{(run.ReceiverOptions.Length > 0 ? $"<br><span class=\"muted\">options {H(run.ReceiverOptions)}</span>" : "")}</dd>")
                      .Append($"<dt>Software</dt><dd>Caffeinated EMC {H(run.SoftwareVersion)}</dd>")
                      .Append(run.Notes.Length > 0 ? $"<dt>Notes</dt><dd>{H(run.Notes)}</dd>" : "")
                      .Append("</dl>");
                    break;
                }

                case "times":
                {
                    var duration = run.EndedAt is { } e ? e - run.StartedAt : (TimeSpan?)null;
                    sb.Append($"<dl><dt>Started</dt><dd>{run.StartedAt.ToString("yyyy-MM-dd HH:mm:ss zzz", ci)}</dd><dt>Ended</dt><dd>{run.EndedAt?.ToString("yyyy-MM-dd HH:mm:ss zzz", ci)}" +
                              (duration is { } du ? $" <span class=\"muted\">({(du.TotalHours >= 1 ? $"{(int)du.TotalHours} h {du.Minutes} min" : $"{du.Minutes} min {du.Seconds} s")})</span>" : "") + "</dd>");
                    var ambient = run.AmbientTempC.Length == 0 && run.HumidityPct.Length == 0 ? "<span class=\"bad\">not recorded</span>"
                        : $"{(run.AmbientTempC.Length > 0 ? H(run.AmbientTempC) + " °C" : "<span class=\"bad\">temperature not recorded</span>")} · " +
                          $"{(run.HumidityPct.Length > 0 ? H(run.HumidityPct) + " % RH" : "<span class=\"bad\">humidity not recorded</span>")}";
                    sb.Append($"<dt>Ambient</dt><dd>{ambient}</dd></dl>");
                    break;
                }

                case "methods":
                    sb.Append("<dl>")
                      .Append("<dt>Level</dt><dd>level at the LISN's EUT port (dBµV) = receiver reading (dBµV) + the LISN's factor (dB) + the impulse limiter's and cable's losses (dB), " +
                              "each at the measured frequency; between a table's points linear in dB over log frequency, never extrapolated</dd>")
                      .Append($"<dt>Prescan</dt><dd>{(t.ScanType == ConductedScanType.TimeDomain ? "time domain scan" : "stepped scan")}, the peak and the average detectors over every range in one scan, {(t.InputCoupling == EmissionsInputCoupling.Dc ? "DC" : "AC")} coupled; " +
                              "the peaks nearest the limit per range (or the highest, without one) sent to final measurement</dd>")
                      .Append("<dt>Finals</dt><dd>the receiver's Measure at Marker on the prescan: each final's detector at the peak for its dwell, no second scan; each judged against its own limit line (ANSI C63.4-2014 11.8.3); " +
                              "a peak reading under the quasi-peak and average limits passes without a final (ANSI C63.4-2014 4.2.3 and 4.2.4.1; 47 CFR 15.35(a); CISPR 16-2-1 7.2.1)</dd>")
                      .Append("<dt>Decision</dt><dd>each level is compared with its limit as measured: at or under passes, over fails; a peak-trace stretch over the lowest limit with no final is INCOMPLETE, never a pass; a measurement the receiver reported an overload on decides nothing</dd>")
                      .Append("<dt>Uncertainty</dt><dd>" + Uncertainty(t) + "</dd>")
                      .Append("</dl>");
                    break;

                case "template":
                {
                    sb.Append($"<h2>Lines, ranges and settings</h2><p class=\"muted\">Lines {H(t.LinesText)}, the LISN switched by hand between them. Factors: {H(string.Join("; ", t.Factors))}.</p>");
                    sb.Append("<table><tr><th>Range</th><th>Span</th><th>RBW</th><th>Dwell</th><th class=\"n\">Atten.</th><th>Input</th><th>Scan limit</th><th>Average limit</th><th>Finals</th><th class=\"n\">Max peaks</th></tr>");
                    foreach (var r in t.Ranges)
                    {
                        var finals = r.Finals.Count == 0 ? "—" : string.Join("<br>", r.Finals.Select(f => $"{EmissionsDetectors.Long(f.Detector)} vs {H(f.LimitName)}, {F(f.DwellS, "G3")} s"));
                        sb.Append($"<tr><td>{H(r.Name)}{(r.Enabled ? "" : " <span class=\"muted\">(off)</span>")}</td><td>{H(r.SpanText)}</td><td>{H(ConductedRange.FreqText(r.RbwHz))}</td><td>{F(r.DwellS * 1e3, "G4")} ms</td>" +
                                  $"<td class=\"n\">{F(r.AttenuationDb, "G4")} dB</td><td>RF Input {r.RfInput}</td><td>{H(r.ScanLimitName)}</td><td>{H(r.AverageLimitName)}</td><td>{finals}</td><td class=\"n\">{r.MaxPeaks}</td></tr>");
                    }
                    sb.Append("</table>");
                    break;
                }

                case "scans":
                    if (run.Lines.Count == 0) break;
                    sb.Append("<h2>Scans</h2><table><tr><th>Line</th><th>Taken</th><th class=\"n\">Points</th><th class=\"n\">Finals</th><th>Verdict</th></tr>");
                    foreach (var l in run.Lines)
                        sb.Append($"<tr><td>{H(l.Line)}</td><td>{l.At.ToString("yyyy-MM-dd HH:mm:ss zzz", ci)}</td><td class=\"n\">{l.PointCount.ToString("N0", ci)}</td><td class=\"n\">{run.Finals.Count(f => f.Line == l.Line)}</td><td>{H(run.LineVerdict(l.Line))}</td></tr>");
                    sb.Append("</table>");
                    break;

                case "chart-line":
                    foreach (var l in run.Lines)
                    {
                        sb.Append($"<h2>{H(ConductedLines.Describe(l.Line))} <span class=\"muted\">{(l.Settings.TryGetValue("scan_type", out var st) ? H(st) : "")}, {H(ConductedRange.FreqText(t.EnabledRanges.Min(r => r.StartHz)))}–{H(ConductedRange.FreqText(t.EnabledRanges.Max(r => r.StopHz)))}</span></h2>");
                        if (l.PeakPoints.Count == 0) { sb.Append("<p class=\"muted\">No trace.</p>"); continue; }
                        if (png && charts is not null && charts.TryGetValue(l.Line, out var linePng))
                            sb.Append($"<img src=\"{H(linePng)}\" alt=\"{H(l.Line)}\" style=\"width:100%;height:auto\">");
                        else sb.Append(Chart(l, run.Finals.Where(f => f.Line == l.Line).ToList()));
                        if (l.Integrity.Length > 0) sb.Append($"<p class=\"bad\">{H(l.Integrity)} — no frequency passes on this scan.</p>");
                        if (l.Sensitivity.Length > 0) sb.Append($"<p class=\"bad\">{H(l.Sensitivity)}</p>");
                        if (l.PeaksChosenBy.Length > 0 && l.PeaksChosenBy != "automatic") sb.Append($"<p class=\"muted\">Final points chosen by {H(l.PeaksChosenBy)}.</p>");
                    }
                    break;

                case "finals":
                    sb.Append("<h2>Final measurements</h2>");
                    if (run.Finals.Count == 0) { sb.Append("<p class=\"muted\">None.</p>"); break; }
                    sb.Append("<table><tr><th>Line</th><th class=\"n\">MHz</th><th>Detector</th><th class=\"n\">Reading dBµV</th><th class=\"n\">Factors dB</th><th class=\"n\">Level dBµV</th><th class=\"n\">Limit</th><th class=\"n\">Margin dB</th><th>Limit line</th><th>RBW · dwell</th><th>Notes</th></tr>");
                    foreach (var f in run.Finals.OrderBy(f => run.Template.Lines.FindIndex(l => l.Equals(f.Line, StringComparison.OrdinalIgnoreCase))).ThenBy(f => f.Hz).ThenBy(f => f.Detector))
                    {
                        var factors = f.Contributions.Count > 0
                            ? $"{F(f.FactorsDb, "F2")}<br><span class=\"muted\">{H(string.Join(" ", f.Contributions.Select(c => $"{(c.Value < 0 ? "−" : "+")}{F(Math.Abs(c.Value), "F2")} {Short(c.Key)}")))}</span>"
                            : F(f.FactorsDb, "F2");
                        var how = (f.RbwHz > 0 ? $"{H(ConductedRange.FreqText(f.RbwHz))} · " : "") + $"{F(f.DwellS, "G3")} s";
                        var said = (f.Integrity.Length > 0 ? $"<span class=\"bad\">{H(f.Integrity)} — decides nothing</span>" : "") +
                                   (f.Notes.Count > 0 ? $"<span class=\"muted\">{H(string.Join("; ", f.Notes))}</span>" : "");
                        sb.Append($"<tr><td>{H(f.Line)}</td><td class=\"n\">{F(f.Hz / 1e6, "F4")}</td><td>{H(f.DetectorName)}</td><td class=\"n\">{F(f.ReadingDbuv, "F2")}</td><td class=\"n\">{factors}</td><td class=\"n\">{F(f.CorrectedDb, "F2")}</td><td class=\"n\">{(f.Limited ? F(f.LimitDb, "F2") : "no limit")}</td><td class=\"n{(f.Pass ? "" : " bad")}\">{(f.Limited ? F(f.MarginDb, "F2") : "—")}</td><td>{H(f.LimitName)}</td><td>{how}</td><td>{said}</td></tr>");
                    }
                    sb.Append("</table>");
                    break;

                case "six-highest":
                    sb.Append(SixHighest(run));
                    break;

                case "uncovered":
                {
                    var uncovered = run.Lines.SelectMany(l => l.Uncovered.Select(p => (l, p))).ToList();
                    if (uncovered.Count == 0) break;
                    sb.Append("<h2 class=\"bad\">Prescan emissions over the limit without a final measurement</h2><p>A frequency passes on its peak reading only when that reading is under the limit " +
                              "(ANSI C63.4-2014 4.2.4.1; 47 CFR 15.35(a)): the peak trace stood over the lowest limit there — the quasi-peak line's or the average line's — and no final was measured within the range's peak spacing, so the run is INCOMPLETE. Raise the range's Max peaks and run again.</p>" +
                              "<table><tr><th>Line</th><th class=\"n\">MHz</th><th class=\"n\">Prescan level</th><th class=\"n\">Lowest limit there</th></tr>");
                    foreach (var (l, p) in uncovered)
                        sb.Append($"<tr><td>{H(l.Line)}</td><td class=\"n\">{F(p.Hz / 1e6, "F4")}</td><td class=\"n\">{F(p.CorrectedDb, "F2")}</td><td class=\"n\">{(p.LimitDb is { } lim ? F(lim, "F2") : "—")}</td></tr>");
                    sb.Append("</table>");
                    break;
                }

                case "warnings":
                    if (run.Warnings.Count == 0 && run.FinalsNotMeasured.Count == 0) break;
                    sb.Append("<h2>Warnings</h2><ul>");
                    foreach (var w in run.FinalsNotMeasured) sb.Append($"<li><b>{H(w)}</b></li>");
                    foreach (var w in run.Warnings) sb.Append($"<li>{H(w)}</li>");
                    sb.Append("</ul>");
                    break;

                case "notes":
                    NotesSection();
                    break;

                case "equipment":
                {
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
                        var swept = u.SweptThrough.Count == 0 ? ""
                            : u.SweptThroughOther ? $"<br><span class=\"bad\">swept through: {H(string.Join("; ", u.SweptThrough))}</span>"
                            : " <span class=\"muted\">(as swept)</span>";
                        sb.Append($"<tr><td>{H(u.Path)}</td><td>{H(u.Kind)}</td><td>{H(u.MeasuredOn?.ToString("yyyy-MM-dd", ci) ?? "")}" +
                                  $"{(u.ValidUntil is { } v ? $", valid to {v.ToString("yyyy-MM-dd", ci)}" : ", <span class=\"bad\">no validity stated</span>")}" +
                                  $"{(u.Method.Length > 0 ? $" · {H(u.Method)}" : "")}{(u.CalibrationId.Length > 0 ? $" · {H(u.CalibrationId)}" : "")}{(u.Certificate.Length > 0 ? $" · cert. {H(u.Certificate)}" : "")}</td>" +
                                  $"<td>{H(string.Join("; ", u.Instruments))}{swept}</td></tr>");
                    }
                    foreach (var e in run.Equipment)
                        sb.Append($"<tr><td>—</td><td>{H(e.Role)}</td><td>{(e.CalibrationDue is { } d ? $"calibration due {d.ToString("yyyy-MM-dd", ci)}" : "due date not recorded")}{(e.Certificate.Length > 0 ? $" · cert. {H(e.Certificate)}" : "")}</td>" +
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
                    if (run.Lines.Count == 0) break;
                    sb.Append("<h2>Receiver settings (read back)</h2><table><tr><th>Line</th><th>Settings</th></tr>");
                    foreach (var l in run.Lines)
                        sb.Append($"<tr><td>{H(l.Line)}</td><td class=\"muted\">{H(string.Join(", ", l.Settings.Select(kv => $"{kv.Key} {kv.Value}")))}</td></tr>");
                    sb.Append("</table>");
                    break;

                default:
                    sb.Append(ReportParts.Common(block, kind, values, logo));
                    break;
            }
            if (anchors) sb.Append(ReportParts.AnchorClose);
        }
        if (amendment is not null && !blocks.Any(b => !b.Hidden && b.Kind.Equals("notes", StringComparison.OrdinalIgnoreCase))) NotesSection();
        sb.Append($"<p class=\"muted\">Record {H(run.Id)}{(issued ? ". The CSV files beside this page hold every point of both traces; manifest.sha256 lists every file's hash" : $", reported {DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm", ci)} from the record's folder (the CSV files and manifest.sha256 there hold every point)")}.</p>");
        sb.Append(ReportParts.Footer(header));
        if (anchors) sb.Append(ReportParts.PreviewScript);
        sb.Append("</body></html>");
        return sb.ToString();
    }

    /// <summary>The lab's uncertainty per range as the template states it. It is reported with the results and is not used to decide them (ANSI C63.4-2014 10.2.8.2; CISPR 32 clause 11). CISPR 16-4-2 4.1 decides differently if U_lab is more than U_cispr, and the report says so.</summary>
    private static string Uncertainty(ConductedTemplate t)
    {
        var stated = t.EnabledRanges.Select(r => r.UncertaintyDb is { } u ? $"{H(r.Name)}: ±{F(u, "G3")} dB (k = 2)" : $"{H(r.Name)}: <span class=\"bad\">not stated</span>").ToList();
        return string.Join("; ", stated) + " — reported with the results and not used to decide them (ANSI C63.4-2014 10.2.8.2; CISPR 32 clause 11). " +
               "A test run to CISPR 16-4-2 compares the lab's figure with U<sub>cispr</sub> first (its 4.1): where the lab's is larger, the difference is added to each level before the comparison — not done here";
    }

    private static string Short(string name) => name.Length <= 24 ? name : name[..22].TrimEnd() + "…";

    /// <summary>The six highest emissions relative to the limit for each detector, from any line (ANSI C63.4-2014 10.2.8.3: within 20 dB of the limit, the conductor named, the noise level if there are fewer than six).</summary>
    private static string SixHighest(ConductedRun run)
    {
        if (run.Finals.Count == 0 && run.Lines.Count == 0) return "";
        var sb = new StringBuilder("<h2>Highest emissions relative to the limit</h2>");
        foreach (var group in run.Finals.GroupBy(f => f.Detector))
        {
            var six = group.Where(f => f.Integrity.Length == 0 && f.Limited).OrderBy(f => f.MarginDb).Take(6).ToList();
            var voided = group.Count(f => f.Integrity.Length > 0);
            sb.Append($"<p><b>{H(EmissionsDetectors.Long(group.Key))}</b></p><table><tr><th class=\"n\">MHz</th><th>Line</th><th class=\"n\">Level dBµV</th><th class=\"n\">Limit</th><th class=\"n\">Margin dB</th></tr>");
            foreach (var f in six)
                sb.Append($"<tr><td class=\"n\">{F(f.Hz / 1e6, "F4")}</td><td>{H(f.Line)}</td><td class=\"n\">{F(f.CorrectedDb, "F2")}</td><td class=\"n\">{F(f.LimitDb, "F2")}</td><td class=\"n{(f.Pass ? "" : " bad")}\">{F(f.MarginDb, "F2")}</td></tr>");
            sb.Append("</table>");
            if (voided > 0) sb.Append($"<p class=\"muted\">{voided} {H(EmissionsDetectors.Long(group.Key))} final(s) that decide nothing are left out of this list (the finals table says why).</p>");
        }
        var within = run.Finals.Where(f => f.Integrity.Length == 0).GroupBy(f => f.Detector).Select(g => g.Count(f => f.Limited && f.MarginDb <= 20)).DefaultIfEmpty(0).Max();
        if (within < 6 && run.Lines.Any(l => l.PeakPoints.Count > 0))
        {
            sb.Append($"<p class=\"muted\">{(within == 0 ? "No emission" : $"Only {within} emission(s)")} came within 20 dB of the limit. The receiver noise as each scan saw it (the 10th percentile of the corrected peak trace):</p><ul>");
            foreach (var l in run.Lines.Where(l => l.PeakPoints.Count > 0))
            {
                var noise = l.PeakPoints.Select(p => p.CorrectedDb).OrderBy(v => v).ElementAt(l.PeakPoints.Count / 10);
                sb.Append($"<li>{H(l.Line)}: about {F(noise, "F1")} dBµV</li>");
            }
            sb.Append("</ul>");
        }
        return sb.ToString();
    }

    /// <summary>
    /// An SVG chart of one line, with log frequency on the horizontal axis: the peak trace, the average trace, the
    /// quasi-peak (scan) limit, the dashed average limit, and the finals (triangles for quasi-peak, squares for average).
    /// A trace that has more points than the chart has pixels of width keeps the MAXIMUM of every pixel column, so no
    /// peak is hidden.
    /// </summary>
    public static string Chart(ConductedLineResult line, IReadOnlyList<ConductedFinalResult> finals)
    {
        const int w = 1000, h = 420, left = 56, right = 16, top = 16, bottom = 40;
        if (line.PeakPoints.Count == 0) return "";
        double startHz = line.PeakPoints[0].Hz, stopHz = line.PeakPoints[^1].Hz;
        if (!(stopHz > startHz)) return "";
        double lx0 = Math.Log10(startHz), lx1 = Math.Log10(stopHz);
        var values = line.PeakPoints.Select(p => p.CorrectedDb).Concat(line.AveragePoints.Select(p => p.CorrectedDb))
            .Concat(line.PeakPoints.Where(p => p.LimitDb is { } l && LimitLine.Limits(l)).Select(p => p.LimitDb!.Value))
            .Concat(line.AveragePoints.Where(p => p.LimitDb is { } l && LimitLine.Limits(l)).Select(p => p.LimitDb!.Value))
            .Concat(finals.Select(f => f.CorrectedDb)).Where(double.IsFinite).ToList();
        var y0 = Math.Floor((values.Count > 0 ? values.Min() : 0) / 10) * 10 - 10;
        var y1 = Math.Ceiling((values.Count > 0 ? values.Max() : 100) / 10) * 10 + 10;
        double X(double hz) => left + (Math.Log10(hz) - lx0) / (lx1 - lx0) * (w - left - right);
        double Y(double db) => top + (y1 - Math.Clamp(db, y0, y1)) / (y1 - y0) * (h - top - bottom);
        string P(double v) => v.ToString("F1", CultureInfo.InvariantCulture);

        var sb = new StringBuilder($"<svg viewBox=\"0 0 {w} {h}\" role=\"img\" aria-label=\"{H(line.Line)} conducted emissions\">");
        for (var y = y0; y <= y1 + 1e-9; y += 10)
            sb.Append($"<line x1=\"{left}\" x2=\"{w - right}\" y1=\"{P(Y(y))}\" y2=\"{P(Y(y))}\" stroke=\"var(--line)\"/><text x=\"{left - 6}\" y=\"{P(Y(y) + 4)}\" text-anchor=\"end\" font-size=\"11\" fill=\"var(--muted)\">{y.ToString("F0", CultureInfo.InvariantCulture)}</text>");
        for (var dec = Math.Floor(lx0); dec <= lx1; dec++)
            foreach (var m in new[] { 1.0, 2, 5 })
            {
                var hz = m * Math.Pow(10, dec);
                if (hz < startHz * 0.999 || hz > stopHz * 1.001) continue;
                var tick = hz >= 1e6 ? $"{(hz / 1e6).ToString("G3", CultureInfo.InvariantCulture)} MHz" : $"{(hz / 1e3).ToString("G3", CultureInfo.InvariantCulture)} kHz";
                sb.Append($"<line x1=\"{P(X(hz))}\" x2=\"{P(X(hz))}\" y1=\"{top}\" y2=\"{h - bottom}\" stroke=\"var(--line)\"/><text x=\"{P(X(hz))}\" y=\"{h - bottom + 16}\" text-anchor=\"middle\" font-size=\"11\" fill=\"var(--muted)\">{tick}</text>");
            }
        sb.Append($"<text x=\"{left}\" y=\"{h - 6}\" font-size=\"11\" fill=\"var(--muted)\">dBµV at the LISN (corrected)</text>");
        var qp = line.PeakPoints.Where(p => p.LimitDb is { } l && LimitLine.Limits(l)).Select(p => (p.Hz, p.LimitDb!.Value)).ToList();
        if (qp.Count > 1) sb.Append(Polyline(Thin(qp, X), X, Y, "var(--lim)", 1.8, ""));
        var av = line.AveragePoints.Where(p => p.LimitDb is { } l && LimitLine.Limits(l)).Select(p => (p.Hz, p.LimitDb!.Value)).ToList();
        if (av.Count > 1) sb.Append(Polyline(Thin(av, X), X, Y, "var(--lim)", 1.4, "6 4"));
        sb.Append(Polyline(Thin(line.PeakPoints.Select(p => (p.Hz, p.CorrectedDb)).ToList(), X), X, Y, "var(--h)", 1, ""));
        sb.Append(Polyline(Thin(line.AveragePoints.Select(p => (p.Hz, p.CorrectedDb)).ToList(), X), X, Y, "var(--v)", 1, ""));
        foreach (var f in finals)
        {
            var color = f.Pass ? "var(--pass)" : "var(--fail)";
            sb.Append(f.Detector == EmissionsDetector.QuasiPeak
                ? $"<path d=\"M{P(X(f.Hz))},{P(Y(f.CorrectedDb) - 5)} l5,9 h-10z\" fill=\"{color}\"/>"
                : $"<rect x=\"{P(X(f.Hz) - 4)}\" y=\"{P(Y(f.CorrectedDb) - 4)}\" width=\"8\" height=\"8\" fill=\"none\" stroke=\"{color}\" stroke-width=\"1.6\"/>");
        }
        sb.Append("</svg><div class=\"legend muted\"><span style=\"color:var(--h)\">━ peak</span><span style=\"color:var(--v)\">━ average</span><span style=\"color:var(--lim)\">━ quasi-peak limit</span><span style=\"color:var(--lim)\">┄ average limit</span><span>▲ quasi-peak final</span><span>□ average final</span></div>");
        return sb.ToString();
    }

    private static List<(double Hz, double Db)> Thin(List<(double Hz, double Db)> pts, Func<double, double> x)
    {
        if (pts.Count <= 2000) return pts;
        return pts.GroupBy(p => (int)Math.Round(x(p.Hz))).Select(g => g.MaxBy(p => p.Db)).OrderBy(p => p.Hz).ToList();
    }

    private static string Polyline(List<(double Hz, double Db)> pts, Func<double, double> x, Func<double, double> y, string color, double width, string dash)
    {
        var sb = new StringBuilder($"<polyline fill=\"none\" stroke=\"{color}\" stroke-width=\"{width.ToString(CultureInfo.InvariantCulture)}\"{(dash.Length > 0 ? $" stroke-dasharray=\"{dash}\"" : "")} points=\"");
        foreach (var (hz, db) in pts) sb.Append(x(hz).ToString("F1", CultureInfo.InvariantCulture)).Append(',').Append(y(db).ToString("F1", CultureInfo.InvariantCulture)).Append(' ');
        return sb.Append("\"/>").ToString();
    }
}
