using System.Globalization;
using System.Net;
using System.Text;
using Caffeinated.Core;

namespace Caffeinated.Data;

/// <summary>
/// The parts that every report written with options has, for each window: the heading and footer lines of the lab
/// (Settings → Reports), the signature lines, and the line that says that the program made the page from the record
/// at a later time.
/// </summary>
public static class ReportParts
{
    /// <summary>The program adds this to the style block of each report.</summary>
    public const string Css =
        ".lab { margin: 0 0 14px; } .lab-name { font-size: 15px; font-weight: 600; } .lab-sub, .lab-foot { font-size: 12px; color: #5A6470; }" +
        " .lab-foot { margin-top: 24px; border-top: 1px solid #D5DBE2; padding-top: 6px; }" +
        " table.sign td { border: 0; padding: 18px 8px 4px; } table.sign td.line { border-bottom: 1px solid #22282F; min-width: 220px; }" +
        " h2.hd { font-size: 16px; } .logo { margin: 8px 0; }";

    private static string E(string t) => WebUtility.HtmlEncode(t.Trim());

    /// <summary>The name and the subtitle of the lab above the title. Empty if there is none.</summary>
    public static string Heading(ReportHeader? h)
    {
        if (h is null || (h.LabName.Trim().Length == 0 && h.Subtitle.Trim().Length == 0)) return "";
        var sb = new StringBuilder("<div class='lab'>");
        if (h.LabName.Trim().Length > 0) sb.Append($"<div class='lab-name'>{E(h.LabName)}</div>");
        if (h.Subtitle.Trim().Length > 0) sb.Append($"<div class='lab-sub'>{E(h.Subtitle)}</div>");
        return sb.Append("</div>").ToString();
    }

    /// <summary>The footer line at the bottom of the page. Empty if there is none.</summary>
    public static string Footer(ReportHeader? h) =>
        h is null || h.Footer.Trim().Length == 0 ? "" : $"<div class='lab-foot'>{E(h.Footer)}</div>";

    /// <summary>The lines for signatures: tested by, reviewed by (or the given roles). Each line has a date.</summary>
    public static string Signatures(string roles = "Tested by, Reviewed by")
    {
        var names = roles.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (names.Length == 0) names = new[] { "Tested by", "Reviewed by" };
        return "<h2>Signatures</h2><table class='sign'>" +
               string.Concat(names.Select(n => $"<tr><td>{E(n)}</td><td class='line'></td><td>Date</td><td class='line'></td></tr>")) + "</table>";
    }

    /// <summary>The heading line of the page (a "Heading" block), with the placeholders filled.</summary>
    public static string HeadingBlock(string text) => $"<h2 class='hd'>{E(text)}</h2>";

    /// <summary>A paragraph of the text of the lab (a "Paragraph" block), with the placeholders filled and the line breaks kept.</summary>
    public static string Paragraph(string text) =>
        "<p class='txt'>" + string.Join("<br>", text.Replace("\r\n", "\n").Split('\n').Select(E)) + "</p>";

    /// <summary>The logo of the lab (a "Lab logo" block): the image that the program copied adjacent to the page, or nothing if there is none.</summary>
    public static string Logo(string? href, string width) =>
        href is null ? "" : $"<div class='logo'><img src='{E(href)}' alt='logo' style='width:{(int.TryParse(width.Trim(), out var w) && w > 0 ? w : 180)}px;height:auto'/></div>";

    /// <summary>Starts a new page in the printed report (a "Page break" block).</summary>
    public const string PageBreak = "<div class='pb' style='page-break-after:always;break-after:page'></div>";

    /// <summary>The start of the wrapper of a block when the program makes the page for the preview of the layout editor: it holds the index of the block in the layout, for the highlight and the clicks.</summary>
    public static string AnchorOpen(int index) => $"<div class='blk' data-block='{index}'>";
    public const string AnchorClose = "</div>";

    /// <summary>The styles for the preview pane: an outline for the selected block, a hint for the block at the pointer.</summary>
    public const string PreviewCss =
        " .blk { scroll-margin-top: 14px; border-radius: 3px; } .blk:hover { outline: 1px dashed #9AA7B4; outline-offset: 6px; cursor: pointer; }" +
        " .blk.sel { outline: 2px solid #5AA2F5; outline-offset: 6px; }";

    /// <summary>
    /// The script for the preview pane: a click on a block tells the host which block it was (window.chrome.webview,
    /// only there). caffeinatedSelect(index, scroll) puts an outline on a block and scrolls to it. Out of the pane, the
    /// script does nothing.
    /// </summary>
    public const string PreviewScript =
        "<script>" +
        "window.caffeinatedSelect=function(i,scroll){document.querySelectorAll('.blk.sel').forEach(function(e){e.classList.remove('sel')});" +
        "var el=document.querySelector('.blk[data-block=\"'+i+'\"]');if(el){el.classList.add('sel');if(scroll)el.scrollIntoView({block:'start',behavior:'smooth'});}};" +
        "(function(){if(!window.chrome||!window.chrome.webview)return;" +
        "document.querySelectorAll('.blk').forEach(function(el){el.addEventListener('click',function(ev){ev.stopPropagation();" +
        "window.chrome.webview.postMessage({block:parseInt(el.getAttribute('data-block'),10)});});});})();" +
        "</script>";

    /// <summary>
    /// A block that every kind of report shows in the same way — heading, paragraph, logo, page break, signature lines.
    /// Empty for a kind that this builder does not make (a block from a different kind of template, or a block that is
    /// newer than this build).
    /// </summary>
    public static string Common(ReportBlock block, ReportBlockKind? kind, IReadOnlyDictionary<string, string> values, string? logo)
    {
        string Setting(string key) => kind?.Get(block, key) ?? block.Get(key);
        return block.Kind.ToLowerInvariant() switch
        {
            "heading" => HeadingBlock(ReportBlocks.Fill(Setting("text"), values)),
            "paragraph" => Paragraph(ReportBlocks.Fill(Setting("text"), values)),
            "image" => Logo(logo, Setting("width")),
            "pagebreak" => PageBreak,
            "signatures" => Signatures(Setting("roles")),
            _ => "",
        };
    }

    /// <summary>Says that the program made the page from the record at a later time, with the selected sections — the issued report is the report of the record.</summary>
    public static string Reported(string recordId, string cssClass = "note") =>
        $"<p class='{cssClass}'>Record {E(recordId)}, reported {DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture)} " +
        "from the record's files with the sections chosen. The report issued when the run closed (report.html in the record) holds everything " +
        "and is the record; this page is drawn from it and changes nothing in it.</p>";
}

/// <summary>
/// The reports that the program writes from a record with the selected sections go to a separate folder
/// (CaffeinatedData\Reports\&lt;record&gt;\): the record and its manifest stay as they were at the close. The program
/// copies the pictures that a report links (setup photos) adjacent to the page, so that the
/// folder is complete without the record.
/// </summary>
public static class ReportWriter
{
    /// <summary>The default folder for the reports of a record: CaffeinatedData\Reports\&lt;record folder name&gt;.</summary>
    public static string DefaultFolder(CaffeinatedDataLayout data, string recordDir) =>
        Path.Combine(data.Root, "Reports", Path.GetFileName(recordDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));

    /// <summary>A radiated immunity report. <paramref name="chartPng"/> is the chart image that is already in <paramref name="outDir"/>, with a path relative to the page.</summary>
    /// <returns>The path of the page.</returns>
    public static string Radiated(string outDir, TestSession session, SessionSnapshot? snapshot, IReadOnlyList<ReportBlock> layout,
                                  ReportHeader? header = null, string? chartPng = null, IReadOnlyList<SessionNote>? notes = null, string? recordDir = null, bool anchors = false)
    {
        Directory.CreateDirectory(outDir);
        if (Shows(layout, "photos") && recordDir is not null && session.Details is { SetupPhotos.Count: > 0 } d)
            foreach (var photo in d.SetupPhotos) CopyBeside(recordDir, outDir, photo);
        var logo = Shows(layout, "image") ? CopyLogo(header, outDir) : null;
        var path = Path.Combine(outDir, "report.html");
        File.WriteAllText(path, SessionReport.Html(session, snapshot, notes, null, null, header, chartPng, layout, logo, anchors), new UTF8Encoding(false));
        return path;
    }

    /// <summary>Tells if a layout prints a kind of block (the block is there and is not hidden).</summary>
    public static bool Shows(IReadOnlyList<ReportBlock> layout, string kind) => layout.Any(b => !b.Hidden && b.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase));

    /// <summary>Copies the logo of the lab (Settings → Reports) adjacent to the page as logo.&lt;ext&gt;. Null if there is no logo or if the program cannot read it.</summary>
    public static string? CopyLogo(ReportHeader? header, string outDir)
    {
        var file = header?.LogoFile.Trim() ?? "";
        if (file.Length == 0 || !File.Exists(file)) return null;
        var ext = Path.GetExtension(file).ToLowerInvariant();
        if (ext is not (".png" or ".jpg" or ".jpeg" or ".gif" or ".svg" or ".webp")) return null;
        try
        {
            Directory.CreateDirectory(outDir);
            File.Copy(file, Path.Combine(outDir, "logo" + ext), overwrite: true);
            return "logo" + ext;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Copies a file with a path relative to the record ("photos/front.jpg") into the report folder at the same relative path, if the file is there.</summary>
    private static void CopyBeside(string recordDir, string outDir, string relative)
    {
        var rel = relative.Replace('/', Path.DirectorySeparatorChar);
        if (rel.Length == 0 || Path.IsPathRooted(rel) || rel.Contains("..")) return; // only the files of the record
        var source = Path.Combine(recordDir, rel);
        if (!File.Exists(source)) return;
        var target = Path.Combine(outDir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(source, target, overwrite: true);
    }
}
