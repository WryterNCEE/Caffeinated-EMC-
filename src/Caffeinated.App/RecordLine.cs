using System.Windows;
using System.Windows.Controls;

namespace Caffeinated.App;

/// <summary>
/// One appearance for a record in each list that shows one (UX audit 2026-10-27 §6, §14, §15.4): a kind glyph, the
/// EUT or template name, the date, and the verdict as a coloured dot that has its word in the tooltip. The ID of
/// the record stays in the tooltip and the detail pane: it is the folder name, and an operator does not scan a
/// list by it.
/// The <c>RecordLineTemplate</c> in App.xaml draws any row that has <c>Glyph</c>, <c>Title</c>, <c>When</c>,
/// <c>Verdict</c>, <c>State</c> and <c>Detail</c>.
/// </summary>
public static class RecordLook
{
    public const string Good = "good", Bad = "bad", Warn = "warn", None = "none";

    /// <summary>The glyph of the Explorer for a record of this kind.</summary>
    public static string Glyph(string kind) => kind switch
    {
        "radiated" => "Radiated",
        "emissions" => "Emissions",
        "conducted" => "Conducted",
        _ => "Records"
    };

    /// <summary>
    /// The colour of the dot for an outcome or verdict, as the reports class them. A run that completed (and, for an
    /// emissions run, passed) is good. A failed EUT, a failed emission, a fault or an unreadable record is bad.
    /// All that stopped early or could not judge — cancelled, aborted, refused, INCOMPLETE, "not judged" — is
    /// a warning. "no limit" and an empty outcome are no verdict.
    /// </summary>
    public static string State(string outcome)
    {
        var o = (outcome ?? "").Trim();
        if (o.Length == 0 || o.Equals("no limit", StringComparison.OrdinalIgnoreCase)) return None;
        var lower = o.ToLowerInvariant();
        if (lower is "completed" or "complete" or "pass" or "passed") return Good;
        if (lower is "fail" or "failed" or "error" or "bus-fault"
            or "eut-fail-stopped" or "stopped-on-eut-fail" or "halted-dead-path"
            || lower.StartsWith("not readable") || lower.StartsWith("fail") || lower.Contains("failed")) return Bad;
        return Warn;
    }
}

/// <summary>
/// The "⋯" button of a row or a pane: its context menu opens on a left click, below the button. Thus the actions of
/// the row are one glyph and not four buttons (UX audit §14, §15.3). The DataContext of the menu is that of the
/// button: the row.
/// </summary>
public static class MoreMenu
{
    public static void Open(object sender)
    {
        if (sender is not FrameworkElement b || b.ContextMenu is null) return;
        b.ContextMenu.PlacementTarget = b;
        b.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        b.ContextMenu.IsOpen = true;
    }
}
