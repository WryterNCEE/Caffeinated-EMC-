using System.Windows;
using Caffeinated.Core;

namespace Caffeinated.App;

/// <summary>
/// The window shows when a run stops, before its record closes (roadmap R-9). It asks how the EUT
/// operated at each position: the class on the scale of the test (IEC 61000-4-3 clause 9 a–d, or
/// ISO 11452-1 Annex A classes A–E), if that class meets the performance criterion, and why.
/// "Later" closes the record without the result. A note that the operator adds afterwards contains it.
/// </summary>
public partial class EutResultWindow : Window
{
    public sealed record ClassOption(EutClass Class, string Text);

    public sealed class Row
    {
        public string Position { get; init; } = "";
        public string Info { get; init; } = "";
        public IReadOnlyList<ClassOption> Classes { get; init; } = Array.Empty<ClassOption>();
        public ClassOption? Class { get; set; }
        public IReadOnlyList<string> MeetsChoices { get; } = new[] { "—", "Meets", "Does not meet" };
        public string Meets { get; set; } = "—";
        public string Rationale { get; set; } = "";
    }

    private readonly List<Row> _rows;

    private EutResultWindow(TestSession session, EutResultScale scale, string templateName)
    {
        InitializeComponent();
        Heading.Text = $"How did the EUT operate? — {templateName}, {session.Outcome}, {session.Points.Count} points";
        var criterion = session.Details?.PerformanceCriterion.Trim() ?? "";
        Criterion.Text = criterion.Length > 0
            ? $"Performance criterion: {criterion}" + (session.Details!.HasEut ? $"   ·   EUT: {session.Details.Eut}" : "")
            : "Test details… contains no performance criterion.";
        ScaleText.Text = $"Classes ({scale.Name}): " + string.Join("   ", scale.Classes.Select(c => c.Label));
        ScaleText.ToolTip = string.Join("\n", scale.Classes.Select(c => $"{c.Label} — {c.Meaning}"));

        var options = new List<ClassOption> { new(EutClass.NotAssessed, "not assessed") };
        options.AddRange(scale.Classes.Select(c => new ClassOption(c.Class, $"{c.Label} — {c.Meaning}")));
        _rows = session.Points.Select(p => p.Position).Distinct(StringComparer.Ordinal).Select(pos =>
        {
            var points = session.Points.Where(p => p.Position == pos).ToList();
            var monitored = points.Where(p => p.Eut != EutVerdict.NotMonitored).GroupBy(p => p.Eut).Select(g => $"{g.Key} {g.Count()}").ToList();
            var marks = session.Events.Count(e => e.Type == "eut.observation" && e.Detail.EndsWith($", {pos})", StringComparison.Ordinal));
            return new Row
            {
                Position = pos,
                Info = $"{points.Count} points · EUT monitor: {(monitored.Count == 0 ? "not monitored" : string.Join(", ", monitored))} · {marks} event(s) marked",
                Classes = options,
                Class = options[0]
            };
        }).ToList();
        Rows.ItemsSource = _rows;
    }

    private bool _accepted;
    private void Ok_Click(object sender, RoutedEventArgs e) { _accepted = true; Close(); }

    /// <summary>The results that the operator entered, or null for "Later".</summary>
    public static List<EutPositionResult>? Ask(Window owner, TestSession session, EutResultScale scale, string templateName)
    {
        var dialog = new EutResultWindow(session, scale, templateName);
        Dialogs.ShowOwned(dialog, owner);
        if (!dialog._accepted) return null;
        return dialog._rows.Select(r => new EutPositionResult(r.Position, r.Class?.Class ?? EutClass.NotAssessed,
            r.Meets switch { "Meets" => true, "Does not meet" => false, _ => null }, r.Rationale.Trim())).ToList();
    }
}
