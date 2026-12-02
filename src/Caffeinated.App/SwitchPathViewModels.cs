using System.Collections.ObjectModel;
using System.Globalization;
using Caffeinated.Core;

namespace Caffeinated.App;

/// <summary>
/// Edits the relay map and the named paths of a switch unit (the "how do we assign the channels of
/// the switch box" question). Works on a clone of the map; Save puts the clone on the profile and
/// writes it. A path is a set of relay positions with a name — the PathCmd of EMC32 ("K1_NC K2_NO")
/// as a table. The preview shows the bytes that the composer will send for the path, or why the
/// composer refuses.
/// </summary>
public sealed class SwitchPathEditorViewModel : ObservableObject
{
    public static readonly string[] Tokens = { "—", "NC", "NO", "1", "2" };

    public DeviceProfile Unit { get; }
    public SwitchUnitMap Map { get; }

    public ObservableCollection<PathItem> Paths { get; } = new();
    public ObservableCollection<RelayItem> Relays { get; } = new();
    public ObservableCollection<RelayStateRow> Rows { get; } = new();

    public RelayCommand NewPathCommand { get; }
    public RelayCommand DuplicatePathCommand { get; }
    public RelayCommand DeletePathCommand { get; }
    public RelayCommand NewRelayCommand { get; }

    public SwitchPathEditorViewModel(DeviceProfile unit)
    {
        Unit = unit;
        Map = (unit.SwitchMap ?? new SwitchUnitMap()).Clone();
        foreach (var p in Map.Paths) Paths.Add(new PathItem(p, this));
        foreach (var r in Map.Relays) Relays.Add(new RelayItem(r, this));
        NewPathCommand = new RelayCommand(() => NewPath(null));
        DuplicatePathCommand = new RelayCommand(() => NewPath(Selected), () => Selected is not null);
        DeletePathCommand = new RelayCommand(DeletePath, () => Selected is not null);
        NewRelayCommand = new RelayCommand(NewRelay);
        Selected = Paths.FirstOrDefault();
    }

    public string Title => $"{Unit.Name} — paths and relays";

    public bool HasCommandTemplate => Map.CommandTemplate.Length > 0;

    public string MapNote => HasCommandTemplate
        ? $"Wire command {Map.CommandTemplate} · {Map.Relays.Count} relay(s) mapped, {Map.Relays.Count(r => r.Verified)} proven by capture. " +
          "A physical unit refuses to move a relay that is not proven. Mark a relay Verified only if a capture shows that the vendor software moves it."
        : "This profile has no wire command. First apply its device pack in Device List (the TS-RSP pack contains the WD{data}{reg}10 form and the relay map).";

    private PathItem? _selected;
    public PathItem? Selected
    {
        get => _selected;
        set
        {
            Set(ref _selected, value);
            RebuildRows();
        }
    }

    public bool HasSelection => Selected is not null;

    /// <summary>One row for each relay of the map, then each relay that the path names and that the map does not know.</summary>
    public void RebuildRows()
    {
        Rows.Clear();
        if (Selected is not null)
        {
            var path = Selected.Path;
            foreach (var relay in Map.Relays)
                Rows.Add(new RelayStateRow(relay.Name, $"register {relay.Register} bit {relay.Bit} · {(relay.Verified ? "verified" : "UNVERIFIED")}", path, this));
            foreach (var name in path.States.Keys.Where(k => !Map.Relays.Any(r => r.Name.Equals(k, StringComparison.OrdinalIgnoreCase))))
                Rows.Add(new RelayStateRow(name, "not in the relay map — the program can assume only its rest state", path, this));
        }
        Raise(nameof(HasSelection));
        Recompute();
    }

    public string PathCmd { get; private set; } = "";
    public string Preview { get; private set; } = "";
    public bool PreviewIsProblem { get; private set; }

    /// <summary>The EMC32 form of the selected path and the bytes that it will send from the init state.</summary>
    public void Recompute()
    {
        if (Selected is null) { PathCmd = ""; Preview = ""; PreviewIsProblem = false; }
        else
        {
            var path = Selected.Path;
            PathCmd = path.States.Count == 0 ? "(no relay set — the path does nothing)" : string.Join(' ', path.States.Select(kv => $"{kv.Key}_{kv.Value}"));
            if (!HasCommandTemplate) { Preview = "no wire command on this profile"; PreviewIsProblem = true; }
            else
            {
                var afterInit = Map.InitCommands.Select(Map.TryParse).Where(p => p is not null)
                    .GroupBy(p => p!.Value.Register, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.Last()!.Value.Value, StringComparer.OrdinalIgnoreCase);
                var plan = SwitchRouteComposer.Compose(Map, new[] { path.Name }, afterInit, runStart: false);
                if (plan.Errors.Count > 0) { Preview = "✕ " + string.Join("  ", plan.Errors); PreviewIsProblem = true; }
                else
                {
                    var sends = plan.Commands.Count == 0 ? "nothing to send — each relay that the path names is at rest after init" : "sends " + string.Join(' ', plan.Commands);
                    var unverified = plan.UnverifiedMoves.Count > 0
                        ? $"   ✕ moves unverified relay(s) {string.Join(", ", plan.UnverifiedMoves)} — a physical unit refuses this"
                        : "";
                    Preview = $"From the init state: {sends}{unverified}";
                    PreviewIsProblem = plan.UnverifiedMoves.Count > 0;
                }
            }
        }
        Raise(nameof(PathCmd)); Raise(nameof(Preview)); Raise(nameof(PreviewIsProblem));
    }

    private void NewPath(PathItem? from)
    {
        var baseName = from is null ? "NEW-PATH" : from.Name;
        var name = baseName;
        for (var n = 2; Map.Paths.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); n++) name = $"{baseName} {n}";
        var path = new SwitchPath { Name = name };
        if (from is not null) foreach (var kv in from.Path.States) path.States[kv.Key] = kv.Value;
        Map.Paths.Add(path);
        var item = new PathItem(path, this);
        Paths.Add(item);
        Selected = item;
    }

    private void DeletePath()
    {
        if (Selected is null) return;
        Map.Paths.Remove(Selected.Path);
        var index = Paths.IndexOf(Selected);
        Paths.Remove(Selected);
        Selected = Paths.Count == 0 ? null : Paths[Math.Min(index, Paths.Count - 1)];
    }

    private void NewRelay()
    {
        var n = Map.Relays.Count + 1;
        var name = $"K{n}";
        while (Map.Relays.Any(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) name = $"K{++n}";
        var relay = new SwitchRelay { Name = name, Register = Map.Relays.LastOrDefault()?.Register ?? "95", Bit = 0, Verified = false };
        Map.Relays.Add(relay);
        Relays.Add(new RelayItem(relay, this));
        RebuildRows();
    }

    public void RemoveRelay(RelayItem item)
    {
        Map.Relays.Remove(item.Relay);
        Relays.Remove(item);
        RebuildRows();
    }

    /// <summary>Empty = fine; if not, the reason why the map cannot be saved yet.</summary>
    public string Validate()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Map.Paths)
        {
            if (string.IsNullOrWhiteSpace(p.Name)) return "Each path must have a name.";
            if (!names.Add(p.Name.Trim())) return $"Two paths have the name '{p.Name.Trim()}'.";
        }
        var relayNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in Map.Relays)
        {
            if (string.IsNullOrWhiteSpace(r.Name)) return "Each relay must have a name (K1, K2, …).";
            if (!relayNames.Add(r.Name.Trim())) return $"Two relays have the name '{r.Name.Trim()}'.";
            if (r.Register.Length != 2 || !int.TryParse(r.Register, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
                return $"Relay {r.Name}: the register is two hex digits as the wire shows them (95, 94).";
            if (r.Bit is < 0 or > 7) return $"Relay {r.Name}: the bit is 0 to 7.";
        }
        foreach (var p in Map.Paths) p.Name = p.Name.Trim();
        foreach (var r in Map.Relays) { r.Name = r.Name.Trim(); r.Register = r.Register.ToUpperInvariant(); }
        return "";
    }
}

public sealed class PathItem : ObservableObject
{
    public SwitchPath Path { get; }
    private readonly SwitchPathEditorViewModel _owner;
    public PathItem(SwitchPath path, SwitchPathEditorViewModel owner) { Path = path; _owner = owner; }

    public string Name
    {
        get => Path.Name;
        set { Path.Name = value; Raise(); Raise(nameof(Summary)); _owner.Recompute(); }
    }

    public string Summary => Path.States.Count == 0 ? "no relay set" : string.Join(' ', Path.States.Select(kv => $"{kv.Key}_{kv.Value}"));

    public void SummaryChanged() => Raise(nameof(Summary));
}

public sealed class RelayItem : ObservableObject
{
    public SwitchRelay Relay { get; }
    private readonly SwitchPathEditorViewModel _owner;
    public RelayItem(SwitchRelay relay, SwitchPathEditorViewModel owner)
    {
        Relay = relay; _owner = owner;
        RemoveCommand = new RelayCommand(() => _owner.RemoveRelay(this));
    }

    public RelayCommand RemoveCommand { get; }

    public string Name { get => Relay.Name; set { Relay.Name = value; Raise(); _owner.RebuildRows(); } }
    public string Register { get => Relay.Register; set { Relay.Register = value; Raise(); _owner.RebuildRows(); } }
    public string Bit
    {
        get => Relay.Bit.ToString();
        set { if (int.TryParse(value, out var b)) Relay.Bit = b; Raise(); _owner.RebuildRows(); }
    }
    public bool Verified { get => Relay.Verified; set { Relay.Verified = value; Raise(); _owner.RebuildRows(); } }
}

/// <summary>The position of one relay in the selected path: "—" does not change the relay.</summary>
public sealed class RelayStateRow : ObservableObject
{
    private readonly SwitchPath _path;
    private readonly SwitchPathEditorViewModel _owner;

    public RelayStateRow(string relay, string caption, SwitchPath path, SwitchPathEditorViewModel owner)
    {
        Relay = relay; Caption = caption; _path = path; _owner = owner;
    }

    public string Relay { get; }
    public string Caption { get; }
    public IReadOnlyList<string> Tokens => SwitchPathEditorViewModel.Tokens;

    public string Token
    {
        get => _path.States.TryGetValue(Relay, out var t) ? t : "—";
        set
        {
            if (value == "—" || string.IsNullOrEmpty(value)) _path.States.Remove(Relay);
            else _path.States[Relay] = value.ToUpperInvariant();
            Raise(); Raise(nameof(Meaning));
            _owner.Selected?.SummaryChanged();
            _owner.Recompute();
        }
    }

    public string Meaning => Token switch
    {
        "NC" or "1" => "rest (bit clear)",
        "NO" or "2" => "set (bit set)",
        "—" => "not touched by this path",
        _ => "unknown token"
    };
}
