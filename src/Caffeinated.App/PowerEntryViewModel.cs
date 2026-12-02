using Caffeinated.Core;

namespace Caffeinated.App;

/// <summary>
/// One safety limit as three linked text boxes — dBm | dBW | W — the same as in the lab's
/// vibration-table software: type in the unit that you think in, and the other two follow.
/// All the rules are in <see cref="LinkedPowerEntry"/> (one canonical value, the typed field
/// kept verbatim, a rejected edit changes nothing, blank = no limit, never zero). This class
/// only decides what the screen gets.
///
/// The one screen rule: the program never rewrites a box while the engineer types in it.
/// After an accepted edit, the program refreshes the OTHER two boxes. After a rejected edit, it
/// refreshes nothing: the bad text stays where the engineer typed it, with the reason adjacent
/// to it, until the engineer corrects it.
/// </summary>
public sealed class PowerEntryViewModel : ObservableObject
{
    private readonly LinkedPowerEntry _entry;
    private readonly Action<LinkedPowerEntry> _commit;

    /// <param name="commit">Writes the accepted value into the model (watts, or dBm for a drive ceiling).</param>
    public PowerEntryViewModel(LinkedPowerEntry entry, Action<LinkedPowerEntry> commit)
    {
        _entry = entry;
        _commit = commit;
    }

    public string Dbm { get => _entry.DbmText; set => Apply(PowerUnit.Dbm, value, nameof(Dbm)); }
    public string Dbw { get => _entry.DbwText; set => Apply(PowerUnit.Dbw, value, nameof(Dbw)); }
    public string Watts { get => _entry.WattText; set => Apply(PowerUnit.Watt, value, nameof(Watts)); }

    /// <summary>The reason why the program refused the last edit. Empty if the entry is good.</summary>
    public string Error => _entry.Error ?? "";
    public bool HasError => _entry.Error is not null;

    private void Apply(PowerUnit unit, string? text, string editedProperty)
    {
        if (_entry.TrySet(unit, text))
        {
            _commit(_entry);
            foreach (var name in new[] { nameof(Dbm), nameof(Dbw), nameof(Watts) })
                if (name != editedProperty) Raise(name);
        }
        Raise(nameof(Error));
        Raise(nameof(HasError));
    }
}
