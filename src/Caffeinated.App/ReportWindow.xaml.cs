using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using Caffeinated.Core;

namespace Caffeinated.App;

/// <summary>What a report made from a record will contain: the selected report template (its name decides the folder; its blocks as changed here), and if only the chart images are wanted.</summary>
public sealed record ReportChoice<T>(ReportTemplate<T> Template, bool PngsOnly, bool SaveToTemplate) where T : class, new();

/// <summary>
/// Report… on a record: select one of the report templates of the lab (Settings → Reports), change its layout for
/// this one report if you want, and write the report to CaffeinatedData\Reports\&lt;record&gt;\&lt;report template&gt;\.
/// The same dialog for each kind of record.
/// </summary>
public partial class ReportWindow : Window
{
    /// <summary>The state of the dialog, bound to the boxes.</summary>
    public sealed class State<T> : ObservableObject where T : class, new()
    {
        private readonly string _folderBase;

        public State(string recordName, string folderBase, IEnumerable<ReportTemplate<T>> templates, string? startWith)
        {
            RecordName = recordName;
            _folderBase = folderBase;
            foreach (var t in templates) Templates.Add(new ReportTemplateRow<T>(t.Copy())); // edited here, written back only on "keep as the template's"
            if (Templates.Count == 0) Templates.Add(new ReportTemplateRow<T>(new ReportTemplate<T> { Name = ReportSettings.FullName }));
            SelectedTemplate = Templates.FirstOrDefault(t => startWith is not null && t.Name.Equals(startWith, StringComparison.OrdinalIgnoreCase)) ?? Templates[0];
        }

        public ReportKind Kind => ReportBlocks.KindOf<T>();
        public string KindName => Kind switch { ReportKind.Radiated => "radiated immunity", ReportKind.Emissions => "radiated emissions", _ => "conducted emissions" };
        public string RecordName { get; }
        public string Intro => $"A {KindName} report with the blocks of a report template, in the sequence of the template. The program writes it to its own folder. The record and its manifest stay as they were at close. " +
                               "The report that the program wrote when the run closed contains everything and is still in the folder of the record.";
        public ObservableCollection<ReportTemplateRow<T>> Templates { get; } = new();
        public Visibility ChartsVisibility => Kind is ReportKind.Emissions or ReportKind.Conducted ? Visibility.Visible : Visibility.Collapsed;

        private ReportTemplateRow<T>? _selected;
        public ReportTemplateRow<T>? SelectedTemplate
        {
            get => _selected;
            set
            {
                if (value is null || !Set(ref _selected, value)) return;
                Raise(nameof(Folder)); Raise(nameof(SaveLabel)); Raise(nameof(LayoutSummary));
            }
        }

        public string Folder => Path.Combine(_folderBase, SelectedTemplate?.Template.FolderName ?? "report");
        public string SaveLabel => $"Keep this layout as the '{SelectedTemplate?.Label}' report template";
        public string LayoutSummary => SelectedTemplate?.LayoutSummary ?? "";

        /// <summary>Replaces the layout of the selected template (with the result of the editor, or a preset).</summary>
        public void SetLayout(List<ReportBlock> blocks)
        {
            if (SelectedTemplate is null) return;
            SelectedTemplate.Template.Blocks = blocks;
            SelectedTemplate.LayoutChanged();
            Raise(nameof(LayoutSummary));
        }

        private bool _save;
        public bool SaveToTemplate { get => _save; set => Set(ref _save, value); }
    }

    private object? _result;
    private readonly Func<bool, object> _choose;
    private readonly Action _everything, _results, _changeLayout;

    private ReportWindow(object state, Func<bool, object> choose, Action everything, Action results, Action changeLayout)
    {
        InitializeComponent();
        DataContext = state;
        _choose = choose;
        _everything = everything;
        _results = results;
        _changeLayout = changeLayout;
    }

    /// <summary>Asks; null if cancelled.</summary>
    /// <param name="folderBase">CaffeinatedData\Reports\&lt;record&gt;: the folder of the report template goes below it.</param>
    /// <param name="startWith">The report template to start on, by name (the template that was used last); null = the first.</param>
    /// <param name="preview">For the layout editor: draws layouts from the given record; null = no preview.</param>
    public static ReportChoice<T>? Ask<T>(Window? owner, string recordName, string folderBase, IEnumerable<ReportTemplate<T>> templates, string? startWith = null,
                                          ReportPreviewer? preview = null) where T : class, new()
    {
        var state = new State<T>(recordName, folderBase, templates, startWith);
        ReportWindow? w = null;
        w = new ReportWindow(state,
            pngsOnly => new ReportChoice<T>(state.SelectedTemplate!.Template, pngsOnly, state.SaveToTemplate),
            () => state.SetLayout(ReportBlocks.Everything(state.Kind)),
            () => state.SetLayout(ReportBlocks.ResultsLayout(state.Kind)),
            () =>
            {
                if (state.SelectedTemplate is null) return;
                if (ReportLayoutWindow.Ask(w, state.Kind, state.SelectedTemplate.Label, state.SelectedTemplate.Template.EffectiveBlocks(), preview) is { } edited)
                    state.SetLayout(edited);
            }) { Owner = owner };
        return w.ShowDialog() == true ? (ReportChoice<T>?)w._result : null;
    }

    private void Everything_Click(object sender, RoutedEventArgs e) => _everything();
    private void Results_Click(object sender, RoutedEventArgs e) => _results();
    private void ChangeLayout_Click(object sender, RoutedEventArgs e) => _changeLayout();

    private void Write_Click(object sender, RoutedEventArgs e) { _result = _choose(false); DialogResult = true; }
    private void PngsOnly_Click(object sender, RoutedEventArgs e) { _result = _choose(true); DialogResult = true; }
}
