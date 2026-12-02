using System.Globalization;

namespace Caffeinated.Core;

public enum PowerUnit
{
    Dbm,
    Dbw,
    Watt
}

/// <summary>
/// One power value shown as three linked fields — dBm, dBW and W. If you type in one field, the
/// program writes the other two again. (The lab's vibration-table software works this way. The
/// team thinks about amplifier limits in dB, but the front panel of the amplifier shows watts.)
///
/// UI-free on purpose: a view binds three text boxes to this and calls
/// <see cref="TrySet"/> from the box that the engineer edited. These rules keep it correct:
///  • exactly one canonical value (watts, full precision): the program stores this value, and
///    the watchdog compares with it; the schema does not get a unit;
///  • the field in which the engineer typed keeps its text VERBATIM. The program never calculates
///    it again from the canonical value. Thus "150" does not become "149.99" by a round trip
///    through dB;
///  • a rejected edit changes nothing — not the value, and not the other two fields;
///  • blank is a legitimate value: "no limit entered" (null). The plan validator gives a warning
///    about it. It is never zero.
/// </summary>
public sealed class LinkedPowerEntry
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Canonical value; null = no limit entered.</summary>
    public double? Watts { get; private set; }

    /// <summary>The field in which the engineer last typed (the program shows that text verbatim).</summary>
    public PowerUnit EnteredAs { get; private set; } = PowerUnit.Watt;

    public string DbmText { get; private set; } = "";
    public string DbwText { get; private set; } = "";
    public string WattText { get; private set; } = "";

    /// <summary>The reason why the program refused the last edit; null after an accepted edit.</summary>
    public string? Error { get; private set; }

    public static LinkedPowerEntry FromWatts(double? watts)
    {
        var entry = new LinkedPowerEntry();
        if (watts is > 0 and < double.PositiveInfinity) entry.Apply(watts.Value, PowerUnit.Watt, FormatWatts(watts.Value));
        return entry;
    }

    /// <summary>For limits that are stored as dBm (the drive ceiling of the generator).</summary>
    public static LinkedPowerEntry FromDbm(double? dbm)
    {
        var entry = new LinkedPowerEntry();
        if (dbm is { } d && double.IsFinite(d)) entry.Apply(Rf.DbmToW(d), PowerUnit.Dbm, FormatDb(d));
        return entry;
    }

    public double? Dbm => Watts is { } w ? Rf.WToDbm(w) : null;
    public double? Dbw => Dbm - 30.0;

    /// <summary>
    /// The engineer edited one field. Returns false (and sets <see cref="Error"/>) if the text
    /// is not a usable power. In that case, nothing at all changes.
    /// </summary>
    /// <summary>1 MW (90 dBm): more than the power of any amplifier that a limit here can be for.</summary>
    public const double MaxPlausibleW = 1e6;

    public bool TrySet(PowerUnit unit, string? text)
    {
        var trimmed = StripUnitSuffix(text ?? "", unit);
        if (trimmed.Length == 0)
        {
            Watts = null;
            DbmText = DbwText = WattText = "";
            EnteredAs = unit;
            Error = null;
            return true;
        }

        if (!double.TryParse(trimmed, NumberStyles.Float, Inv, out var value) || !double.IsFinite(value))
        {
            Error = $"'{text}' is not a number";
            return false;
        }

        double watts;
        switch (unit)
        {
            case PowerUnit.Watt:
                if (value <= 0)
                {
                    Error = "Power in watts must be more than zero. Leave the field empty for \"no limit entered\"";
                    return false;
                }
                watts = value;
                break;
            case PowerUnit.Dbm:
                watts = Rf.DbmToW(value);
                break;
            default:
                watts = Rf.DbmToW(value + 30.0);
                break;
        }

        if (!double.IsFinite(watts) || watts <= 0)
        {
            Error = $"'{text}' is outside all possible power ranges";
            return false;
        }

        // a number of watts typed in a log box: "150" in dBm is 10^12 W, a limit that limits nothing
        if (unit != PowerUnit.Watt && watts > MaxPlausibleW)
        {
            Error = $"{trimmed} {(unit == PowerUnit.Dbm ? "dBm" : "dBW")} is more than {Both(MaxPlausibleW)}. " +
                    "Type a number of watts in the W box";
            return false;
        }

        Apply(watts, unit, trimmed);
        return true;
    }

    private void Apply(double watts, PowerUnit enteredAs, string enteredText)
    {
        Watts = watts;
        EnteredAs = enteredAs;
        Error = null;
        var dbm = Rf.WToDbm(watts);
        DbmText = enteredAs == PowerUnit.Dbm ? enteredText : FormatDb(dbm);
        DbwText = enteredAs == PowerUnit.Dbw ? enteredText : FormatDb(dbm - 30.0);
        WattText = enteredAs == PowerUnit.Watt ? enteredText : FormatWatts(watts);
    }

    /// <summary>Two decimals: 0.01 dB is 0.2 % in power — this is finer than the precision of any limit on this bench.</summary>
    public static string FormatDb(double db) => db.ToString("0.00", Inv);

    /// <summary>Four significant figures, no exponent for the range that a bench uses (1 µW … 100 kW).</summary>
    public static string FormatWatts(double watts)
    {
        if (watts is >= 1e-6 and < 1e6)
        {
            var decimals = Math.Max(0, 3 - (int)Math.Floor(Math.Log10(watts)));
            return Math.Round(watts, Math.Min(decimals, 15)).ToString("0." + new string('#', Math.Min(decimals, 15)), Inv);
        }
        return watts.ToString("0.###E+0", Inv);
    }

    /// <summary>
    /// A power as the lab reads it: dB first, with the watt figure adjacent to it — "51.76 dBm (150 W)".
    /// The team thinks about amplifier limits in dB. The front panel of the amplifier shows watts. A
    /// message that gives only one of the two makes a person convert mentally at the worst moment.
    /// </summary>
    public static string Both(double watts) =>
        watts > 0 && double.IsFinite(watts)
            ? $"{FormatDb(Rf.WToDbm(watts))} dBm ({FormatWatts(watts)} W)"
            : $"{watts.ToString("G4", Inv)} W";

    // "51.8 dBm", "150W", "21.8dBW" — the program accepts a unit that the engineer typed by habit,
    // but only the unit of that column: "150 W" in the dBm column is a mistake
    private static string StripUnitSuffix(string text, PowerUnit unit)
    {
        var t = text.Trim();
        var suffix = unit switch { PowerUnit.Dbm => "dbm", PowerUnit.Dbw => "dbw", _ => "w" };
        if (t.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) t = t[..^suffix.Length].TrimEnd();
        return t;
    }
}
