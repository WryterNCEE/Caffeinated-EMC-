using System.Collections.ObjectModel;
using System.Windows.Input;
using Caffeinated.Core;

namespace Caffeinated.App;

/// <summary>One block of a report layout as the outline shows it: its title, group and a one-line summary of its settings.</summary>
public sealed class ReportBlockRow : ObservableObject
{
    public ReportBlockRow(ReportBlock block, ReportBlockKind? kind)
    {
        Block = block;
        Kind = kind;
    }

    public ReportBlock Block { get; }
    public ReportBlockKind? Kind { get; }
    public string Title => Kind?.Title ?? Block.Kind;
    public string Group => Kind?.Group ?? "";
    public string Hint => Kind?.Hint ?? "This build does not know this block. The program keeps it, and a build that knows it prints it.";
    public bool IsKnown => Kind is not null;

    /// <summary>The settings of the block, in one line: the texts that it has and the settings that are on. The hint if it has none.</summary>
    public string Summary
    {
        get
        {
            if (Hidden) return "hidden: the block stays in the template, but the page does not include it";
            if (Kind is null) return Hint;
            var parts = new List<string>();
            foreach (var s in Kind.Settings)
            {
                var v = Kind.Get(Block, s.Key);
                if (s.Type == ReportSettingType.Check) { if (v.Trim().Equals("true", StringComparison.OrdinalIgnoreCase)) parts.Add(s.Label.ToLowerInvariant()); }
                else if (v.Trim().Length > 0) parts.Add("“" + (v.Length > 60 ? v[..58].TrimEnd() + "…" : v) + "”");
            }
            return parts.Count > 0 ? string.Join(" · ", parts) : Hint;
        }
    }

    public bool Hidden
    {
        get => Block.Hidden;
        set { if (Block.Hidden == value) return; Block.Hidden = value; Raise(); Raise(nameof(Summary)); Raise(nameof(HideTitle)); }
    }
    public string HideTitle => Hidden ? "Show in the page" : "Hide from the page (kept in the template)";

    private bool _selected;
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }

    /// <summary>The position where a dragged block will go: above this row.</summary>
    private bool _dropBefore;
    public bool DropBefore { get => _dropBefore; set => Set(ref _dropBefore, value); }

    public void Refresh() => Raise(nameof(Summary));
}

/// <summary>A setting of the selected block, as a tick or a text box.</summary>
public sealed class ReportSettingRow : ObservableObject
{
    private readonly ReportBlock _block;
    private readonly ReportBlockSetting _setting;
    private readonly ReportBlockKind _kind;
    private readonly Action _changed;

    public ReportSettingRow(ReportBlock block, ReportBlockKind kind, ReportBlockSetting setting, Action changed)
    {
        _block = block; _kind = kind; _setting = setting; _changed = changed;
    }

    public string Label => _setting.Label;
    public string Hint => _setting.Hint;
    public bool HasHint => _setting.Hint.Length > 0;
    public bool IsCheck => _setting.Type == ReportSettingType.Check;
    public bool IsText => _setting.Type == ReportSettingType.Text;
    public bool IsMultiline => _setting.Type == ReportSettingType.Multiline;

    public bool IsOn
    {
        get => _kind.Is(_block, _setting.Key);
        set { _block.Settings[_setting.Key] = value ? "true" : "false"; Raise(); _changed(); }
    }

    public string Text
    {
        get => _kind.Get(_block, _setting.Key);
        set { _block.Settings[_setting.Key] = value ?? ""; Raise(); _changed(); }
    }
}

/// <summary>A block kind on the palette: it is added after the selection. A kind that the layout contains only one time shows grey if it is there.</summary>
public sealed class ReportPaletteItem : ObservableObject
{
    public ReportPaletteItem(ReportBlockKind kind, ICommand add) { Kind = kind; Add = add; }
    public ReportBlockKind Kind { get; }
    public string Title => Kind.Title;
    public string Hint => Kind.Hint.Length > 0 ? Kind.Hint : Kind.Title;
    public ICommand Add { get; }
    private bool _canAdd = true;
    public bool CanAdd { get => _canAdd; set => Set(ref _canAdd, value); }
}

public sealed record ReportPaletteGroup(string Title, IReadOnlyList<ReportPaletteItem> Items);

/// <summary>
/// The model of the layout editor: the blocks of a report template in sequence, the settings of the selected
/// block, and the palette of blocks that can be added. Move, add, hide, remove — by drag, buttons or keys; the
/// window owns the drag.
/// Works on copies; <see cref="Result"/> is the edited layout.
/// </summary>
public sealed class ReportLayoutViewModel : ObservableObject
{
    private readonly IReadOnlyList<ReportBlockKind> _catalogue;

    public ReportLayoutViewModel(ReportKind kind, IEnumerable<ReportBlock> blocks)
    {
        Kind = kind;
        _catalogue = ReportBlocks.For(kind);
        foreach (var b in blocks) Blocks.Add(Row(b.Copy()));
        AddCommand = new ParamCommand(p => { if (p is string k) Insert(k); else if (p is ReportBlockKind bk) Insert(bk.Kind); });
        MoveUpCommand = new ParamCommand(p => Move(p as ReportBlockRow ?? Selected, -1));
        MoveDownCommand = new ParamCommand(p => Move(p as ReportBlockRow ?? Selected, +1));
        RemoveCommand = new ParamCommand(p => Remove(p as ReportBlockRow ?? Selected));
        ToggleHiddenCommand = new ParamCommand(p => { var r = p as ReportBlockRow ?? Selected; if (r is null) return; r.Hidden = !r.Hidden; OnChanged(); });
        EverythingCommand = new RelayCommand(() => Replace(ReportBlocks.Everything(kind)));
        ResultsCommand = new RelayCommand(() => Replace(ReportBlocks.ResultsLayout(kind)));
        Palette = ReportBlocks.GroupOrder
            .Select(g => new ReportPaletteGroup(g, _catalogue.Where(k => k.Group == g).Select(k => new ReportPaletteItem(k, AddCommand)).ToList()))
            .Where(g => g.Items.Count > 0).ToList();
        RefreshPalette();
        Selected = Blocks.FirstOrDefault();
    }

    public ReportKind Kind { get; }
    public string KindName => Kind switch { ReportKind.Radiated => "radiated immunity", ReportKind.Emissions => "radiated emissions", _ => "conducted emissions" };

    public ObservableCollection<ReportBlockRow> Blocks { get; } = new();
    public ObservableCollection<ReportSettingRow> Settings { get; } = new();
    public IReadOnlyList<ReportPaletteGroup> Palette { get; }

    public ParamCommand AddCommand { get; }
    public ParamCommand MoveUpCommand { get; }
    public ParamCommand MoveDownCommand { get; }
    public ParamCommand RemoveCommand { get; }
    public ParamCommand ToggleHiddenCommand { get; }
    public RelayCommand EverythingCommand { get; }
    public RelayCommand ResultsCommand { get; }

    /// <summary>Something changed: the window refreshes what it shows other than the bindings.</summary>
    public event Action? Changed;
    private void OnChanged() { Changed?.Invoke(); Raise(nameof(CountText)); Raise(nameof(Summary)); Raise(nameof(AddLabel)); }

    private ReportBlockRow? _selected;
    public ReportBlockRow? Selected
    {
        get => _selected;
        set
        {
            if (_selected is not null) _selected.IsSelected = false;
            if (!Set(ref _selected, value)) { if (value is not null) value.IsSelected = true; return; }
            if (value is not null) value.IsSelected = true;
            Settings.Clear();
            if (value?.Kind is { } kind)
                foreach (var s in kind.Settings) Settings.Add(new ReportSettingRow(value.Block, kind, s, () => { value.Refresh(); OnChanged(); }));
            Raise(nameof(HasSelection)); Raise(nameof(NoSelection)); Raise(nameof(NoSettings)); Raise(nameof(SelectedTitle)); Raise(nameof(SelectedHint)); Raise(nameof(AddLabel));
        }
    }

    public bool HasSelection => Selected is not null;
    public bool NoSelection => Selected is null;
    public bool NoSettings => Selected is not null && Settings.Count == 0;
    public string SelectedTitle => Selected?.Title ?? "";
    public string SelectedHint => Selected?.Hint ?? "";
    public string AddLabel => Selected is null ? "Add a block at the end" : $"Add a block after “{Selected.Title}”";

    public string CountText
    {
        get
        {
            var hidden = Blocks.Count(b => b.Hidden);
            return $"{Blocks.Count} block{(Blocks.Count == 1 ? "" : "s")}" + (hidden > 0 ? $", {hidden} hidden" : "");
        }
    }

    /// <summary>"Heading, Identity, Times, …": the layout in one line.</summary>
    public string Summary => ReportBlocks.Describe(Kind, Blocks.Select(b => b.Block).ToList());

    private ReportBlockRow Row(ReportBlock b) => new(b, _catalogue.FirstOrDefault(k => k.Kind.Equals(b.Kind, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Adds a block of this kind after the selection (at the end if no block is selected) and selects it.</summary>
    public void Insert(string kind)
    {
        var bk = _catalogue.FirstOrDefault(k => k.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase));
        if (bk is null) return;
        if (bk.Once && Blocks.Any(b => b.Block.Kind.Equals(bk.Kind, StringComparison.OrdinalIgnoreCase))) { Selected = Blocks.First(b => b.Block.Kind.Equals(bk.Kind, StringComparison.OrdinalIgnoreCase)); return; }
        var row = Row(bk.New());
        var at = Selected is null ? Blocks.Count : Blocks.IndexOf(Selected) + 1;
        Blocks.Insert(at, row);
        Selected = row;
        RefreshPalette();
        OnChanged();
    }

    public void Move(ReportBlockRow? row, int by)
    {
        if (row is null) return;
        var i = Blocks.IndexOf(row);
        var to = i + by;
        if (i < 0 || to < 0 || to >= Blocks.Count) return;
        Blocks.Move(i, to);
        Selected = row;
        OnChanged();
    }

    /// <summary>The drop of a drag: the block at <paramref name="from"/> goes before the block that is now at <paramref name="to"/> (<paramref name="to"/> = Count: last).</summary>
    public void MoveTo(int from, int to)
    {
        if (from < 0 || from >= Blocks.Count) return;
        var target = to > from ? to - 1 : to;
        target = Math.Clamp(target, 0, Blocks.Count - 1);
        if (target == from) return;
        var row = Blocks[from];
        Blocks.Move(from, target);
        Selected = row;
        OnChanged();
    }

    public void Remove(ReportBlockRow? row)
    {
        if (row is null) return;
        var i = Blocks.IndexOf(row);
        Blocks.Remove(row);
        if (Selected == row) Selected = Blocks.Count == 0 ? null : Blocks[Math.Min(i, Blocks.Count - 1)];
        RefreshPalette();
        OnChanged();
    }

    /// <summary>A preset replaces the layout.</summary>
    public void Replace(IEnumerable<ReportBlock> blocks)
    {
        Blocks.Clear();
        foreach (var b in blocks) Blocks.Add(Row(b));
        Selected = Blocks.FirstOrDefault();
        RefreshPalette();
        OnChanged();
    }

    private void RefreshPalette()
    {
        foreach (var g in Palette) foreach (var item in g.Items)
            item.CanAdd = !item.Kind.Once || !Blocks.Any(b => b.Block.Kind.Equals(item.Kind.Kind, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Clears the drop marks that the window set during the drag.</summary>
    public void ClearDropMarks() { foreach (var b in Blocks) b.DropBefore = false; }

    /// <summary>The edited layout, as copies.</summary>
    public List<ReportBlock> Result() => Blocks.Select(b => b.Block.Copy()).ToList();
}

/// <summary>A report template in the Settings list: its name and description, which can be edited, with the summary of its layout adjacent to it.</summary>
public sealed class ReportTemplateRow<T> : ObservableObject where T : class, new()
{
    public ReportTemplateRow(ReportTemplate<T> template) => Template = template;
    public ReportTemplate<T> Template { get; }
    public string Name { get => Template.Name; set { Template.Name = value ?? ""; Raise(); Raise(nameof(Label)); } }
    public string Description { get => Template.Description; set { Template.Description = value ?? ""; Raise(); } }
    public string Label => Name.Trim().Length > 0 ? Name.Trim() : "(unnamed)";
    /// <summary>"Heading, Identity, Times, …": what the template prints, in sequence.</summary>
    public string LayoutSummary => ReportBlocks.Describe(Template.Kind, Template.EffectiveBlocks());
    public void LayoutChanged() => Raise(nameof(LayoutSummary));
    public override string ToString() => Label;
}

/// <summary>
/// Settings → Reports, one kind of report: the named report templates of the lab, which can be added, copied,
/// renamed and removed, each with its layout (edited in the layout window). Works on a copy of the list. Save in the
/// Settings window takes the edited list, with the layout of each template written as blocks.
/// </summary>
public sealed class ReportTemplatesEditorViewModel<T> : ObservableObject where T : class, new()
{
    public ReportTemplatesEditorViewModel(IEnumerable<ReportTemplate<T>> templates)
    {
        foreach (var t in templates) Templates.Add(new ReportTemplateRow<T>(t.Copy()));
        AddCommand = new RelayCommand(Add);
        DuplicateCommand = new RelayCommand(Duplicate, () => Selected is not null);
        RemoveCommand = new RelayCommand(Remove, () => Selected is not null && Templates.Count > 1);
        EditLayoutCommand = new RelayCommand(EditLayoutNow, () => Selected is not null);
        EverythingCommand = new RelayCommand(() => SetLayout(ReportBlocks.Everything(Kind)), () => Selected is not null);
        ResultsCommand = new RelayCommand(() => SetLayout(ReportBlocks.ResultsLayout(Kind)), () => Selected is not null);
        Selected = Templates.FirstOrDefault();
    }

    public ReportKind Kind => ReportBlocks.KindOf<T>();
    public ObservableCollection<ReportTemplateRow<T>> Templates { get; } = new();
    public RelayCommand AddCommand { get; }
    public RelayCommand DuplicateCommand { get; }
    public RelayCommand RemoveCommand { get; }
    public RelayCommand EditLayoutCommand { get; }
    public RelayCommand EverythingCommand { get; }
    public RelayCommand ResultsCommand { get; }

    /// <summary>Opens the layout editor on the blocks of a template; null = cancelled. The window sets it.</summary>
    public Func<ReportKind, string, List<ReportBlock>, List<ReportBlock>?>? EditLayout { get; set; }

    private ReportTemplateRow<T>? _selected;
    public ReportTemplateRow<T>? Selected
    {
        get => _selected;
        set { if (Set(ref _selected, value)) Raise(nameof(HasSelection)); }
    }
    public bool HasSelection => Selected is not null;

    private void EditLayoutNow()
    {
        if (Selected is null || EditLayout is null) return;
        if (EditLayout(Kind, Selected.Name, Selected.Template.EffectiveBlocks()) is { } edited) SetLayout(edited);
    }

    public void SetLayout(List<ReportBlock> blocks)
    {
        if (Selected is null) return;
        Selected.Template.Blocks = blocks;
        Selected.LayoutChanged();
    }

    private void Add()
    {
        var row = new ReportTemplateRow<T>(new ReportTemplate<T> { Name = Unique("New report"), Blocks = ReportBlocks.Everything(Kind) });
        Templates.Add(row);
        Selected = row;
    }

    private void Duplicate()
    {
        if (Selected is null) return;
        var copy = Selected.Template.Copy();
        copy.Name = Unique(Selected.Name.Trim() + " copy");
        copy.Blocks = Selected.Template.EffectiveBlocks();
        var row = new ReportTemplateRow<T>(copy);
        Templates.Insert(Templates.IndexOf(Selected) + 1, row);
        Selected = row;
    }

    private void Remove()
    {
        if (Selected is null || Templates.Count <= 1) return;
        var i = Templates.IndexOf(Selected);
        Templates.Remove(Selected);
        Selected = Templates[Math.Min(i, Templates.Count - 1)];
    }

    private string Unique(string name)
    {
        var n = name; var i = 2;
        while (Templates.Any(t => t.Name.Trim().Equals(n, StringComparison.OrdinalIgnoreCase))) n = $"{name} {i++}";
        return n;
    }

    /// <summary>The problem with the list, or empty if each template has a name and no two names are the same.</summary>
    public string Problem()
    {
        if (Templates.Any(t => t.Name.Trim().Length == 0)) return "Every report template must have a name.";
        var dup = Templates.GroupBy(t => t.Name.Trim(), StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        return dup is not null ? $"Two report templates have the name '{dup.Key}'." : "";
    }

    /// <summary>The edited list, with trimmed names and each layout written as blocks (a tick template becomes its blocks permanently).</summary>
    public List<ReportTemplate<T>> Result() => Templates.Select(t =>
    {
        t.Template.Name = t.Name.Trim();
        t.Template.Description = t.Description.Trim();
        if (t.Template.Blocks.Count == 0) t.Template.Blocks = t.Template.EffectiveBlocks();
        return t.Template;
    }).ToList();
}

/// <summary>One report template that a test template can name: a tick, with a flag if Settings does not have it now.</summary>
public sealed class ReportPickRow : ObservableObject
{
    private readonly Action _changed;
    private bool _isOn;
    public ReportPickRow(string name, string description, bool known, bool isOn, Action changed)
    {
        Name = name; Description = description; IsKnown = known; _isOn = isOn; _changed = changed;
    }
    public string Name { get; }
    public string Description { get; }
    /// <summary>False if the test template names a report template that Settings does not have (renamed or removed): the program writes nothing for it.</summary>
    public bool IsKnown { get; }
    public string Label => IsKnown ? Name : $"{Name} (not in Settings)";
    public string ToolTip => IsKnown ? (Description.Length > 0 ? Description : $"The program writes this report at close, to Reports\\<record>\\{Name}\\")
                                     : "Settings → Reports has no report template with this name. The program writes no report for it. Clear the tick, or add the template in Settings.";
    public bool IsOn { get => _isOn; set { if (Set(ref _isOn, value)) _changed(); } }
}

/// <summary>
/// The "reports at close" ticks of a test template editor: the report templates of the lab of the correct kind
/// (Settings → Reports), each on or off. The view model writes the selected names back to the list of the template.
/// </summary>
public sealed class ReportPicksViewModel : ObservableObject
{
    private readonly List<string> _chosen;

    /// <param name="chosen">The list of the test template. The view model writes to it when ticks change.</param>
    /// <param name="available">The report templates of the lab of this kind, by name with descriptions.</param>
    public ReportPicksViewModel(List<string> chosen, IEnumerable<(string Name, string Description)> available, Action? changed = null)
    {
        _chosen = chosen;
        var offered = available.ToList();
        void Sync()
        {
            _chosen.Clear();
            _chosen.AddRange(Rows.Where(r => r.IsOn).Select(r => r.Name));
            Raise(nameof(Summary));
            changed?.Invoke();
        }
        foreach (var (name, description) in offered)
            Rows.Add(new ReportPickRow(name, description, true, chosen.Any(c => c.Trim().Equals(name, StringComparison.OrdinalIgnoreCase)), Sync));
        // names that the template has and that Settings does not have now: shown, so that the operator sees why the program writes nothing for them
        foreach (var c in chosen.Where(c => c.Trim().Length > 0 && !offered.Any(o => o.Name.Equals(c.Trim(), StringComparison.OrdinalIgnoreCase))).Distinct(StringComparer.OrdinalIgnoreCase))
            Rows.Add(new ReportPickRow(c.Trim(), "", false, true, Sync));
    }

    public ObservableCollection<ReportPickRow> Rows { get; } = new();
    public bool HasAny => Rows.Count > 0;
    public IReadOnlyList<string> Selected => Rows.Where(r => r.IsOn).Select(r => r.Name).ToList();

    /// <summary>"Results, Customer" or "none: the record's own report only".</summary>
    public string Summary => Selected.Count == 0 ? "none — the record's own report only" : string.Join(", ", Selected);
}
