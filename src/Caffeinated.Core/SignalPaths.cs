using System.Globalization;
using System.Text.RegularExpressions;

namespace Caffeinated.Core;

/// <summary>
/// One item of equipment as the equipment register of the lab states it: the `instruments` row of the Toolbox if the
/// register came from there, or if not, the data that a person typed into <c>CaffeinatedData\Equipment\signal-paths.json</c>.
/// A path names it by <see cref="Serial"/>: the serial of the manufacturer, or the lab's own tag for a cable ("RE002").
/// </summary>
public sealed class EquipmentItem
{
    public string Serial { get; set; } = "";
    public string Model { get; set; } = "";
    public string Manufacturer { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>The barcode id of the Toolbox, if the register came from there; "" if not.</summary>
    public string Barcode { get; set; } = "";
    /// <summary>It has its own calibration (an antenna, a preamp, the receiver). A cable that is swept as part of a path has none.</summary>
    public bool RequiresCalibration { get; set; }
    public DateOnly? LastCalibration { get; set; }
    public DateOnly? CalibrationDue { get; set; }
    public string Certificate { get; set; } = "";
    public bool Active { get; set; } = true;
    /// <summary>operational · suspect · damaged · out_of_service · lost (the Toolbox's words).</summary>
    public string Condition { get; set; } = "operational";

    public bool Usable => Active && Condition.Equals("operational", StringComparison.OrdinalIgnoreCase);

    public string Describe() => string.Join(" ", new[] { Manufacturer, Model, Serial.Length > 0 ? $"s/n {Serial}" : "" }.Where(s => s.Length > 0));
}

/// <summary>
/// One calibration of a signal path: a sweep made in-house, or the certificate of the cal lab for an antenna. Its
/// points are the named emissions factor table in CaffeinatedData. A path can hold several calibrations; one is current.
/// </summary>
public sealed class PathCalibration
{
    public const string Current = "current", Superseded = "superseded", Withdrawn = "withdrawn";
    public const string InHouse = "in-house sweep", External = "external certificate";

    public string Id { get; set; } = "";
    public DateOnly MeasuredOn { get; set; }
    /// <summary>Null: no validity stated (a warning: the rule of the lab tells how long a sweep stays valid).</summary>
    public DateOnly? ValidUntil { get; set; }
    public string Method { get; set; } = InHouse;
    public string PerformedBy { get; set; } = "";
    public string Certificate { get; set; } = "";
    /// <summary>The emissions factor table (CaffeinatedData\Tables\*.factor.json) that holds the points, by name; a pair with one table for each polarisation is named without its "(H)"/"(V)".</summary>
    public string Table { get; set; } = "";
    public string Status { get; set; } = Current;
    public string Notes { get; set; } = "";

    /// <summary>
    /// The equipment in the path when this calibration was made, by serial: the sweep describes that chain and no
    /// other. A path is a slot in the chamber, and its cables can be replaced during the years. Each calibration tells
    /// what was in the path, so that a record never gives false data about a sweep. Empty on a calibration that did not tell.
    /// </summary>
    public List<string> Instruments { get; set; } = new();

    public bool IsCurrent => Status.Equals(Current, StringComparison.OrdinalIgnoreCase);

    /// <summary>True if the calibration told what it was swept through, and that is not what the path lists now.</summary>
    public bool SweptThroughOther(SignalPath path) => Instruments.Count > 0 && !EquipmentRegister.SameInstruments(Instruments, path.Instruments);
}

/// <summary>
/// A signal path: the one or more items of equipment through which a correction was measured. That is an antenna
/// (its factor), a cable or several cables in series with the pads between them (their loss), or a preamplifier with
/// its cable (its gain). 45 of the 92 cable-loss tables of the lab include two or more items. Thus the calibration
/// belongs to the path, and the path names its equipment. A template names a path; a run uses the current calibration,
/// and the record tells which one. The name is stable: a new sweep is a new calibration of the same path, and no
/// template changes.
/// </summary>
public sealed class SignalPath
{
    public string Name { get; set; } = "";
    public EmissionsFactorKind Kind { get; set; }
    /// <summary>The chamber or station that it belongs to ("3 m chamber"), for the record.</summary>
    public string Station { get; set; } = "";
    /// <summary>The receiver input at which it ends, if that is important ("Input 2").</summary>
    public string Input { get; set; } = "";
    /// <summary>The equipment in the path, by serial, from the antenna end to the receiver end.</summary>
    public List<string> Instruments { get; set; } = new();
    public List<PathCalibration> Calibrations { get; set; } = new();
    public bool Active { get; set; } = true;
    public string Notes { get; set; } = "";

    /// <summary>The calibration that a run uses: the newest that is marked current. Null if none is.</summary>
    public PathCalibration? Current => Calibrations.Where(c => c.IsCurrent).OrderByDescending(c => c.MeasuredOn).ThenByDescending(c => c.Id).FirstOrDefault();
}

/// <summary>A path, and the calibration and table to which a chain resolved it.</summary>
public sealed record EmissionsPathUse(SignalPath Path, PathCalibration Calibration, EmissionsFactor Factor);

/// <summary>
/// The equipment register of the lab as Caffeinated EMC reads it: <c>CaffeinatedData\Equipment\signal-paths.json</c>. A person
/// writes it by hand until the Toolbox exports it; after that, the export writes it. It holds the paths and the equipment
/// that they are made of. The factor tables themselves stay in CaffeinatedData\Tables (imported from TDK, or included in
/// the export).
/// </summary>
public sealed class EquipmentRegister
{
    public const int CurrentSchema = 1;
    public const string FileName = "signal-paths.json";
    /// <summary>How long before a due date the plan starts to say so.</summary>
    public const int DueSoonDays = 30;

    public int Schema { get; set; } = CurrentSchema;
    /// <summary>"hand-made", or the item that wrote it ("Toolbox export 2026-10-21").</summary>
    public string Source { get; set; } = "hand-made";
    /// <summary>The source from which the local copy was fetched (a share, an export folder) and the time; "" / null for a file made here.</summary>
    public string FetchedFrom { get; set; } = "";
    public DateTimeOffset? FetchedAt { get; set; }

    /// <summary>One line about the source of this register, for the record of a run.</summary>
    public string Provenance =>
        (FetchedFrom.Length > 0 ? $"{FetchedFrom}, fetched {FetchedAt:yyyy-MM-dd HH:mm}" : "the local file") + $" ({Source})";
    public List<EquipmentItem> Instruments { get; set; } = new();
    public List<SignalPath> Paths { get; set; } = new();

    public SignalPath? PathNamed(string name) => Paths.FirstOrDefault(p => p.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>By serial: letters and digits only, and case is ignored.</summary>
    public EquipmentItem? ItemBySerial(string serial)
    {
        var s = Norm(serial);
        return s.Length == 0 ? null : Instruments.FirstOrDefault(i => Norm(i.Serial) == s);
    }

    /// <summary>
    /// The register entry that the identity of the receiver names: an item whose serial is the serial in the *IDN? reply.
    /// That is the full serial, or its last part if the register holds only that part (at least 4 characters, so that a
    /// short tag never matches accidentally). Null if no item matches.
    /// </summary>
    public EquipmentItem? ItemByIdn(string idn)
    {
        var fields = idn.Split(',', StringSplitOptions.TrimEntries);
        if (fields.Length < 3) return null;
        var serial = Norm(fields[2]);
        return serial.Length < 4 ? null
            : Instruments.FirstOrDefault(i => Norm(i.Serial).Length >= 4 && (Norm(i.Serial) == serial || serial.EndsWith(Norm(i.Serial), StringComparison.Ordinal)));
    }

    public static string Norm(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    /// <summary>The same equipment, for any order or spelling of the serials.</summary>
    public static bool SameInstruments(IEnumerable<string> a, IEnumerable<string> b) =>
        new HashSet<string>(a.Select(Norm).Where(s => s.Length > 0)).SetEquals(b.Select(Norm).Where(s => s.Length > 0));

    /// <summary>Each serial as the register describes it, or the serial itself if it is not there.</summary>
    public IEnumerable<string> Describe(IEnumerable<string> serials) =>
        serials.Select(s => ItemBySerial(s)?.Describe() ?? $"{s} (not in the register)");

    /// <summary>
    /// The problems of the register itself, for any template that is run: a path named twice or without a name, two
    /// current calibrations, a calibration whose table is not in CaffeinatedData or is of another kind, an unknown serial.
    /// </summary>
    public IReadOnlyList<string> Problems(IReadOnlyDictionary<string, EmissionsFactor> factors)
    {
        var problems = new List<string>();
        foreach (var dup in Paths.GroupBy(p => p.Name.Trim(), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            problems.Add($"path '{dup.Key}' is listed {dup.Count()} times: keep only one");
        foreach (var dup in Instruments.GroupBy(i => Norm(i.Serial)).Where(g => g.Key.Length > 0 && g.Count() > 1))
            problems.Add($"serial '{dup.First().Serial}' is listed {dup.Count()} times: keep only one");
        foreach (var path in Paths)
        {
            var p = $"path '{path.Name}'";
            if (path.Name.Trim().Length == 0) { problems.Add("a path has no name"); continue; }
            if (path.Calibrations.Count(c => c.IsCurrent) > 1) problems.Add($"{p}: {path.Calibrations.Count(c => c.IsCurrent)} calibrations are marked current. The program would use the newest calibration: mark the others superseded");
            foreach (var cal in path.Calibrations)
            {
                if (cal.Table.Trim().Length == 0) { problems.Add($"{p}: calibration {Describe(cal)} names no table"); continue; }
                var table = TableFor(factors, cal.Table, "H") ?? TableFor(factors, cal.Table, "V") ?? TableFor(factors, cal.Table, "");
                if (table is null) problems.Add($"{p}: calibration {Describe(cal)} names table '{cal.Table}', which is not in CaffeinatedData");
                else if (table.Kind != path.Kind) problems.Add($"{p} is a {EmissionsFactorKinds.Describe(path.Kind)} but its calibration {Describe(cal)} names '{table.Name}', a {EmissionsFactorKinds.Describe(table.Kind)}");
            }
            foreach (var serial in path.Instruments.Where(s => ItemBySerial(s) is null))
                problems.Add($"{p} names '{serial}', which is not in the register's instruments");
            // the items that the current calibration was swept through must also be in the register (a replaced cable is retired, not deleted)
            if (path.Current is { } current)
                foreach (var serial in current.Instruments.Where(s => ItemBySerial(s) is null))
                    problems.Add($"{p}: its current calibration {Describe(current)} was swept through '{serial}', which is not in the register's instruments");
        }
        return problems;
    }

    /// <summary>The table that a calibration names, for a polarisation: "&lt;table&gt; (H)" if that exists, or if not, the plain name; null if neither exists.</summary>
    public static EmissionsFactor? TableFor(IReadOnlyDictionary<string, EmissionsFactor> factors, string table, string polarization) =>
        polarization.Length > 0 && factors.TryGetValue($"{table.Trim()} ({polarization})", out var perPol) ? perPol
        : factors.TryGetValue(table.Trim(), out var plain) ? plain : null;

    public static string Describe(PathCalibration c) => $"{c.MeasuredOn:yyyy-MM-dd}" + (c.Id.Length > 0 ? $" ({c.Id})" : "");

    // ---- a first file, from the tables already in CaffeinatedData ----

    private static readonly Regex Serials = new(@"\bSN\s*:?\s*([A-Z0-9][A-Z0-9-]{2,})|\b(RE\d{3}|RI\d{3})\b|\b(\d{6}-\d{3})\b|\(([A-Z]{1,2}\d{4,}[A-Z0-9]*)\)",
                                               RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Dates = new(@"\b(\d{4})-(\d{1,2})-(\d{1,2})\b|\b(\d{1,2})-(\d{1,2})-(\d{4})\b|\((?:Cal'd\s*)?(\d{4})-(\d{1,2})-(\d{1,2})\)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>The serials that the name of a table contains ("SN 10000001", "RE002", "100200-004", "(1A2345)"), in order, each one time.</summary>
    public static IReadOnlyList<string> SerialsIn(string name) =>
        Serials.Matches(name).Select(m => m.Groups.Cast<Group>().Skip(1).First(g => g.Success).Value.ToUpperInvariant()).Distinct().ToList();

    /// <summary>The calibration date that the name of a table contains (2026-06-23, 07-23-2026, "Cal'd 2023-7-31"); null if none.</summary>
    public static DateOnly? DateIn(string name)
    {
        foreach (Match m in Dates.Matches(name))
        {
            var g = m.Groups.Cast<Group>().Skip(1).Where(x => x.Success).Select(x => int.Parse(x.Value, CultureInfo.InvariantCulture)).ToList();
            if (g.Count != 3) continue;
            var (y, mo, d) = g[0] > 31 ? (g[0], g[1], g[2]) : (g[2], g[0], g[1]);
            if (mo is >= 1 and <= 12 && d is >= 1 and <= 31 && y is >= 2000 and <= 2100) return new DateOnly(y, mo, Math.Min(d, DateTime.DaysInMonth(y, mo)));
        }
        return null;
    }

    /// <summary>A path name from the name of a table: without the date and the punctuation that stays after the date is removed ("3m Storm Cable (RE002) + 4m Mast cable (100200-004), X1 Under Floor").</summary>
    public static string PathNameFrom(string table)
    {
        var name = Dates.Replace(table, "");
        name = Regex.Replace(name, @"\s*\(\s*\)", "");
        name = Regex.Replace(name, @"\s*,(\s*,)+", ",");   // ", ," where a date was between two commas
        name = Regex.Replace(name, @"\s{2,}", " ");
        return name.Trim().TrimEnd(',', '-', ' ', '·').Trim();
    }

    /// <summary>
    /// A register to start from. Tables whose names are different only in their date are one path with a calibration
    /// for each table. That is what they are: the same cables swept again. The newest dated table is current, the others
    /// are superseded. The program reads serials and dates from the names. Each calibration is valid for
    /// <paramref name="validityDays"/> from its date (a rule of the lab that is to be confirmed), and there is one
    /// instrument for each serial. Everything in it is a guess for a person to read and correct. The program writes it
    /// only where no register exists.
    /// </summary>
    public static EquipmentRegister Skeleton(IEnumerable<EmissionsFactor> tables, DateOnly today, int validityDays = 365)
    {
        var register = new EquipmentRegister { Source = "hand-made (skeleton from the tables in CaffeinatedData; every line is a guess to check)" };
        var groups = tables.Select(t => (Name: StripPolarization(t.Name), t.Kind)).Distinct()
            .GroupBy(t => (Path: PathNameFrom(t.Name), t.Kind))
            .OrderBy(g => g.Key.Path, StringComparer.OrdinalIgnoreCase).ThenBy(g => g.Key.Kind);
        foreach (var group in groups)
        {
            var dated = group.Select(t => (t.Name, Date: DateIn(t.Name))).OrderByDescending(t => t.Date ?? DateOnly.MinValue).ThenBy(t => t.Name).ToList();
            var newest = dated.FirstOrDefault(t => t.Date is not null).Name ?? dated[0].Name;
            var serials = group.SelectMany(t => SerialsIn(t.Name)).Distinct().ToList();
            var path = new SignalPath
            {
                Name = group.Key.Path, Kind = group.Key.Kind, Instruments = serials,
                Notes = serials.Count == 0 ? "no serial in the table's name: name the equipment" : "",
            };
            if (register.PathNamed(path.Name) is not null) path.Name += $" ({group.Key.Kind})";
            foreach (var (name, date) in dated)
            {
                var measured = date ?? today;
                path.Calibrations.Add(new PathCalibration
                {
                    Id = $"{measured:yyyyMMdd}-{Math.Abs(name.GetHashCode() % 1000):000}", MeasuredOn = measured, ValidUntil = measured.AddDays(validityDays),
                    Method = group.Key.Kind == EmissionsFactorKind.AntennaFactor ? PathCalibration.External : PathCalibration.InHouse,
                    Table = name, Status = name == newest ? PathCalibration.Current : PathCalibration.Superseded,
                    Instruments = SerialsIn(name).ToList(), // the items that it was swept through, as the name of that table tells
                    Notes = date is null ? "no date in the table's name: the date is today's" : ""
                });
            }
            register.Paths.Add(path);
            foreach (var s in serials.Where(s => register.ItemBySerial(s) is null))
                register.Instruments.Add(new EquipmentItem { Serial = s, RequiresCalibration = group.Key.Kind != EmissionsFactorKind.CableLoss, Description = "from the table's name: fill in" });
        }
        return register;
    }

    public static string StripPolarization(string name)
    {
        foreach (var suffix in new[] { " (H)", " (V)" })
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return name[..^suffix.Length];
        return name;
    }
}
