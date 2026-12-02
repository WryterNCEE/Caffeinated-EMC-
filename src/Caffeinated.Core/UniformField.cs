namespace Caffeinated.Core;

/// <summary>The part of one grid position in the combined table at one frequency.</summary>
public sealed record UniformFieldPositionRow(string Position, double ForwardW, double FieldDbReTarget, bool Kept);

/// <summary>One frequency of the combined table: what was chosen and why.</summary>
public sealed record UniformFieldRow(
    double FrequencyHz,
    string ChosenPosition,
    double ForwardW,
    double GeneratorLevelDbm,
    int KeptCount,
    int PositionCount,
    bool IsUniform,
    IReadOnlyList<UniformFieldPositionRow> Positions)
{
    /// <summary>The window with which this frequency was judged: the rule's own window, or its relaxed window if that was granted.</summary>
    public double WindowDbUsed { get; init; }

    /// <summary>Spread of the kept positions: the strongest kept point in dB above target (≤ window if uniform).</summary>
    public double KeptSpreadDb => Positions.Where(p => p.Kept).Select(p => p.FieldDbReTarget).DefaultIfEmpty(0).Max();
}

/// <summary>The corner in which P01 is. The numbering goes along the rows from there, then row by row away from it.</summary>
public enum GridNumbering { BottomLeft, BottomRight, TopLeft, TopRight }

/// <summary>
/// The grid as the operator sees it when the operator looks at the plane from the antenna: rows ×
/// columns at one spacing, with positions numbered row by row from the corner that
/// <paramref name="Numbering"/> names. Physical places are always given from the bottom-left: row 1
/// is the lowest row (the standard's 0.8 m row), and column 1 is the leftmost column. The lab's
/// March 2026 area is 4 × 4 at 15 cm. It is not known which corner EMC32 numbered first (the person
/// who knows is away). Thus it is a setting, and the lab's own sketch (P1 top-right, P2 to its left)
/// is the default.
/// </summary>
/// <summary>
/// What IEC 61000-4-3:2020 6.3.1 accepts as a uniform field area: points on a 0,5 m grid, the
/// area made of 0,5 m squares, at least 0,5 m × 0,5 m. At that minimum, there is also a fifth point
/// in the centre (the 5-point method preset). A grid at a different spacing can still be combined by
/// the same rule, as the lab's own, but it is never labelled an IEC 61000-4-3 area.
/// </summary>
public static class UniformFieldGeometry
{
    public const double IecGridSpacingCm = 50;

    /// <summary>Rows × columns of points at this spacing form an IEC 61000-4-3 area (a 2 × 2 square must have the centre point, and a plain grid does not have it).</summary>
    public static bool IsIecArea(int rows, int columns, double spacingCm) =>
        Math.Abs(spacingCm - IecGridSpacingCm) < 0.5 && rows >= 2 && columns >= 2 && !(rows == 2 && columns == 2);

    public static string WhyNotIec(int rows, int columns, double spacingCm)
    {
        if (Math.Abs(spacingCm - IecGridSpacingCm) >= 0.5)
            return $"Lab rule — the IEC 61000-4-3 combination on a {spacingCm:0.#} cm grid. Not an IEC 61000-4-3 uniform field area: 6.3.1 builds one from 0.5 m squares.";
        if (rows < 2 || columns < 2)
            return "Lab rule — a line of points is not an area. IEC 61000-4-3 6.3.1 needs at least 0.5 m × 0.5 m.";
        return "Lab rule — a 0.5 m × 0.5 m square of four points. IEC 61000-4-3 6.3.1 adds a fifth point in the centre: use the 5-point method.";
    }
}

public sealed record UniformFieldLayout(int Rows, int Columns, double SpacingCm, GridNumbering Numbering = GridNumbering.BottomLeft)
{
    public int Count => Rows * Columns;

    /// <summary>1-based (row, column) in NUMBERING space: row 1 / column 1 is where P01 is.</summary>
    public (int Row, int Column) Cell(int index)
    {
        if (index < 1 || index > Count) throw new ArgumentOutOfRangeException(nameof(index));
        return ((index - 1) / Columns + 1, (index - 1) % Columns + 1);
    }

    /// <summary>The index at a PHYSICAL place: row from the bottom, column from the left.</summary>
    public int IndexAt(int rowFromBottom, int columnFromLeft)
    {
        if (rowFromBottom < 1 || rowFromBottom > Rows || columnFromLeft < 1 || columnFromLeft > Columns) throw new ArgumentOutOfRangeException(nameof(rowFromBottom));
        var row = Numbering is GridNumbering.TopLeft or GridNumbering.TopRight ? Rows - rowFromBottom + 1 : rowFromBottom;
        var col = Numbering is GridNumbering.BottomRight or GridNumbering.TopRight ? Columns - columnFromLeft + 1 : columnFromLeft;
        return (row - 1) * Columns + col;
    }

    public int RowFromBottom(int index)
    {
        var (row, _) = Cell(index);
        return Numbering is GridNumbering.TopLeft or GridNumbering.TopRight ? Rows - row + 1 : row;
    }

    public int ColumnFromLeft(int index)
    {
        var (_, col) = Cell(index);
        return Numbering is GridNumbering.BottomRight or GridNumbering.TopRight ? Columns - col + 1 : col;
    }

    /// <summary>Distance from the bottom-left position, in cm: x across, y up.</summary>
    public (double XCm, double YCm) Coordinates(int index) =>
        ((ColumnFromLeft(index) - 1) * SpacingCm, (RowFromBottom(index) - 1) * SpacingCm);

    public string Describe(int index)
    {
        var (x, y) = Coordinates(index);
        return Invariant.Run(() => $"P{index:00} · row {RowFromBottom(index)} of {Rows} from the bottom, column {ColumnFromLeft(index)} of {Columns} from the left · x {x:0.#} cm, y {y:0.#} cm");
    }

    /// <summary>Position indices in the order in which they are drawn: top row first, left to right.</summary>
    public IEnumerable<int> DisplayOrder()
    {
        for (var rowFromBottom = Rows; rowFromBottom >= 1; rowFromBottom--)
            for (var col = 1; col <= Columns; col++) yield return IndexAt(rowFromBottom, col);
    }
}

/// <summary>How the tables for each position of an area are named in the store: "&lt;area&gt; · P07".</summary>
public static class UniformFieldNaming
{
    public const string Separator = " · P";

    public static string PositionTableName(string area, int index) => $"{area}{Separator}{index:00}";

    /// <summary>The position index that a table name has under this area, or null if it is not one of the positions of the area.</summary>
    public static int? PositionIndex(string tableName, string area)
    {
        if (!tableName.StartsWith(area + Separator, StringComparison.Ordinal)) return null;
        return int.TryParse(tableName[(area.Length + Separator.Length)..], out var i) && i > 0 ? i : null;
    }
}

public sealed class UniformFieldResult
{
    public required CalTable Table { get; init; }
    public required IReadOnlyList<UniformFieldRow> Rows { get; init; }
    public required double TargetLevel { get; init; }
    public required double WindowDb { get; init; }
    public required int MinimumKept { get; init; }
    public UniformityRule Rule { get; init; } = new();
    /// <summary>Frequencies that were judged with the relaxed window, and how many the rule permitted.</summary>
    public int RelaxedCount { get; init; }
    public int RelaxedAllowed { get; init; }

    public int UniformCount => Rows.Count(r => r.IsUniform);
    public IEnumerable<UniformFieldRow> NonUniform => Rows.Where(r => !r.IsUniform);

    /// <summary>How often each position was in the window. A position that is rarely kept is the weak corner of the area.</summary>
    public IReadOnlyDictionary<string, int> KeptCountByPosition => Rows
        .SelectMany(r => r.Positions.Where(p => p.Kept).Select(p => p.Position))
        .GroupBy(p => p).ToDictionary(g => g.Key, g => g.Count());

    public string Summary => Invariant.Run(() =>
        $"{Rows.Count} frequencies, {UniformCount} uniform ({Rule.Describe(Rows.FirstOrDefault()?.PositionCount ?? 0)})" +
        (RelaxedCount > 0 ? $"; {RelaxedCount} of them only within the relaxed 0..+{Rule.RelaxedWindowDb:0.#} dB window ({RelaxedAllowed} allowed)" : "") +
        (NonUniform.Any() ? $"; NOT uniform at {Rows.Count - UniformCount}: " +
            string.Join(", ", NonUniform.Take(8).Select(r => $"{r.FrequencyHz / 1e6:0.###} MHz ({r.KeptCount} kept)")) +
            (Rows.Count - UniformCount > 8 ? ", …" : "") : ""));
}

/// <summary>
/// IEC 61000-4-3 uniform field area: N grid positions, each calibrated independently (the drive
/// and forward power that made the target field AT that position, frequency by frequency),
/// combined into ONE table for the full area.
///
/// The rule, as the lab's EMC32 applies it (reproduced against every one of the 736 rows of
/// the March 2026 chamber calibration, 734 exact, 2 different only by rounding at the window edge):
/// at each frequency, put the positions in the order of the forward power that they need. If the
/// k-th weakest position is brought to target, every stronger position is ABOVE target by
/// 10·log10(P_k/P_n). The positions in 0..+6 dB are those with P_n ≥ P_k / 10^0.6. Choose the
/// LARGEST k for which at least 75 % of the positions (12 of 16) are in the window. That is the
/// most power that the window permits, so that as few positions as possible are below target. The
/// combined drive and forward power are those of the chosen position. If no k satisfies the rule,
/// the field is not uniform at that frequency: the row is flagged and the weakest position is
/// used. EMC32 also wrote that there.
///
/// The need of each position at the target follows the field-to-power law from what its power
/// actually MADE there (the point's AchievedLevel; if there is none, the table's CalLevel): power ×
/// (E_target / E_made)², level + 20·log10(E_target / E_made). The March files record 5–18 V/m for
/// each row and were combined to 10 V/m exactly that way.
/// </summary>
public static class UniformFieldCombiner
{
    public const double DefaultWindowDb = 6.0;
    public const double DefaultMinimumFraction = 0.75;

    public static UniformFieldResult Combine(
        IReadOnlyList<CalTable> positions,
        double targetLevel,
        string name,
        double windowDb = DefaultWindowDb,
        double minimumFraction = DefaultMinimumFraction)
    {
        if (windowDb <= 0 || minimumFraction is <= 0 or > 1) throw new ArgumentOutOfRangeException(nameof(windowDb));
        return Combine(positions, targetLevel, name, new UniformityRule { WindowDb = windowDb, MinimumFraction = minimumFraction });
    }

    /// <summary>
    /// The general form: the rule says how the positions combine. WeakestKept is the IEC
    /// 61000-4-3 procedure above, with the relaxed window granted to at most its share of the
    /// frequencies (the lowest frequencies first, so that it is reproducible which frequencies got it).
    /// MeanField is the average of the probes from ISO 11451-2. SinglePoint is one reference point.
    /// </summary>
    public static UniformFieldResult Combine(IReadOnlyList<CalTable> positions, double targetLevel, string name, UniformityRule rule) =>
        Invariant.Run(() => CombineHere(positions, targetLevel, name, rule)); // the table's description is a record

    private static UniformFieldResult CombineHere(IReadOnlyList<CalTable> positions, double targetLevel, string name, UniformityRule rule)
    {
        if (positions.Count == 0) throw new ArgumentException("there are no positions", nameof(positions));
        if (positions.Count < 2 && rule.Reference != CombineReference.SinglePoint)
            throw new ArgumentException("a uniform field must have a minimum of two positions", nameof(positions));
        if (rule.Reference == CombineReference.SinglePoint && positions.Count != 1)
            throw new ArgumentException("a single-point method must have only one position", nameof(positions));
        if (targetLevel <= 0) throw new ArgumentOutOfRangeException(nameof(targetLevel));
        if (rule.WindowDb < 0 || rule.MinimumFraction is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(rule));
        var windowDb = rule.WindowDb;
        foreach (var p in positions)
        {
            if (p.Points.Count == 0) throw new ArgumentException($"position '{p.Name}' has no points", nameof(positions));
            if (p.CalLevel is not > 0 && p.Points.Any(pt => pt.AchievedLevel is not > 0))
                throw new ArgumentException($"position '{p.Name}' has no calibration level, and some of its points do not record the field that they made", nameof(positions));
        }
        var hashes = positions.Select(p => p.SetupHash).Distinct().ToList();
        if (hashes.Count > 1) throw new ArgumentException("the positions were calibrated on different hardware setups: " + string.Join(", ", positions.Select(p => $"{p.Name} ({p.SetupHash})")), nameof(positions));

        // The highest field that a position MADE is the highest field at which the area can be combined. Above
        // it, every drive and every forward power in the table would be scaled UP from what was measured. That
        // is amplifier linearity that nobody demonstrated. The table would also carry that level as its own, so
        // the plan's refusal to scale a table up would never see it. (Constant-power positions make different
        // fields at one power, and to combine between them is the method. 0.5 dB of slack is the levelling
        // tolerance.)
        double Made(CalTable p, CalPoint pt) => pt.AchievedLevel is > 0 ? pt.AchievedLevel.Value : p.CalLevel ?? 0;
        var highestMade = positions.Max(p => p.Points.Max(pt => Made(p, pt)));
        if (highestMade > 0 && targetLevel > highestMade * Math.Pow(10, 0.5 / 20))
            throw new ArgumentException(
                $"the combine-at level {targetLevel:0.##} is above the highest field any position made ({highestMade:0.##}). Each level in the table would " +
                $"be scaled up from the measured values. Combine at {highestMade:0.##} or below, or calibrate the positions at the higher level.",
                nameof(targetLevel));
        // E_L: the field at which the positions were SET (the lowest, if they are different). Only if every
        // position records one: positions that do not (EMC32 position files, a field for each row) say nothing
        // about a level setting. The table then stays as it always was: its E_L is the level at which it is combined
        var levelSet = positions.All(p => p.LevelSettingField is > 0) ? positions.Min(p => p.LevelSettingField!.Value) : 0;

        var minimumKept = rule.MinimumKept(positions.Count);
        var windowRatio = Math.Pow(10.0, windowDb / 10.0);   // in power: +6 dB of field = ×4 of forward power
        var relaxedRatio = rule.HasRelaxedWindow ? Math.Pow(10.0, rule.RelaxedWindowDb!.Value / 10.0) : windowRatio;

        // the frequencies that every position has (a missing point at one position is a hole at which
        // the area cannot be certified, so it is reported, not silently skipped)
        // taken from EVERY position: a frequency that is missing at the first position is a hole the same as
        // all others, and is refused below. Before, it disappeared from the area with no message
        var frequencies = new List<double>();
        foreach (var hz in positions.SelectMany(p => p.Points.Select(pt => pt.FrequencyHz)).OrderBy(f => f))
            if (frequencies.Count == 0 || hz - frequencies[^1] > hz * CalTable.SamePointTolerance) frequencies.Add(hz);
        var rows = new List<UniformFieldRow>();
        var table = new CalTable
        {
            Name = name,
            SetupHash = positions[0].SetupHash,
            ProbeSerial = positions[0].ProbeSerial,
            CalLevel = targetLevel,
            // E_L is the field at which the positions were set (the lowest, if they are different): a combination below it only rescales
            LevelSettingLevel = levelSet > 0 && Math.Abs(levelSet - targetLevel) > targetLevel * 1e-6 ? levelSet : null,
            // the saturation check of the positions goes with the points that they supply
            SaturationCheck = positions.All(p => p.SaturationCheck is { Enabled: true }) ? positions[0].SaturationCheck!.Clone() : null,
            SaturationOverride = string.Join(" | ", positions.Select(p => p.SaturationOverride).Where(o => o.Length > 0).Distinct()),
            // as old as its OLDEST position: the validity of the area starts then, and to do one position again does not renew the others
            PerformedAt = positions.Min(p => p.PerformedAt),
            TargetDescription = $"uniform field, {positions.Count} positions, {rule.Describe(positions.Count)}, combined at {targetLevel:0.##}"
        };

        // the relaxed window is granted to at most its share of the frequencies to which it can apply.
        // IEC 61000-4-3 6.3.1: 3 % of those up to 1 GHz, not of the full sweep (roadmap S-5). Those
        // that need it are collected first, then the lowest frequencies get it
        var eligible = frequencies.Count(rule.RelaxedAppliesAt);
        var relaxedAllowed = rule.HasRelaxedWindow ? (int)Math.Floor(eligible * rule.RelaxedMaxFraction + 1e-9) : 0;
        var needsRelaxed = new HashSet<double>();
        var perFrequency = new Dictionary<double, List<(string Name, double ForwardW, double LevelDbm, double HeadroomDb)>>();
        // the saturation-check result of each position at each frequency, carried to the point that the position supplies:
        // the check was made at the level-setting drive of that position, which is also E_L for the combined table
        var drops = new Dictionary<(string, double), double?>();
        var reflected = new Dictionary<(string, double), double?>();

        foreach (var hz in frequencies)
        {
            // the need of each position at THIS target: power scaled by (target / its own level)²
            var need = new List<(string Name, double ForwardW, double LevelDbm, double HeadroomDb)>();
            foreach (var pos in positions)
            {
                var point = pos.Points.FirstOrDefault(p => Math.Abs(p.FrequencyHz - hz) <= hz * CalTable.SamePointTolerance);
                if (point is null)
                    throw new ArgumentException($"position '{pos.Name}' has no point at {hz / 1e6:0.######} MHz. All positions must be calibrated on the same frequency grid", nameof(positions));
                var made = point.AchievedLevel is > 0 ? point.AchievedLevel.Value : pos.CalLevel!.Value;
                var scale = targetLevel / made;
                need.Add((pos.Name, point.ForwardPowerW * scale * scale, point.GeneratorLevelDbm + 20 * Math.Log10(scale),
                          point.HeadroomDb - 20 * Math.Log10(scale)));
                drops[(pos.Name, hz)] = point.SaturationDropDb;
                reflected[(pos.Name, hz)] = point.ReflectedPowerW is { } rw ? rw * scale * scale : null; // at the power that this position needs
            }
            perFrequency[hz] = need;
            if (rule.Reference == CombineReference.WeakestKept && rule.HasRelaxedWindow && rule.RelaxedAppliesAt(hz)
                && !WeakestKept(need, windowRatio, minimumKept).Uniform && WeakestKept(need, relaxedRatio, minimumKept).Uniform)
                needsRelaxed.Add(hz);
        }
        var relaxedGranted = new HashSet<double>(needsRelaxed.OrderBy(f => f).Take(relaxedAllowed));
        // the frequencies that used it go with the table: every report that uses it says so (S-5)
        table.RelaxedUniformityHz = relaxedGranted.OrderBy(f => f).ToList();
        table.RelaxedUniformityWindowDb = relaxedGranted.Count > 0 ? rule.RelaxedWindowDb : null;

        foreach (var hz in frequencies)
        {
            var need = perFrequency[hz];
            var ordered = need.OrderBy(n => n.ForwardW).ToList();
            var granted = relaxedGranted.Contains(hz);
            var ratio = granted ? relaxedRatio : windowRatio;
            var windowUsed = granted ? rule.RelaxedWindowDb!.Value : windowDb;

            (string Name, double ForwardW, double LevelDbm, double HeadroomDb) chosen;
            bool uniform;
            List<UniformFieldPositionRow> perPosition;
            switch (rule.Reference)
            {
                case CombineReference.SinglePoint:
                    chosen = ordered[0];
                    uniform = true;
                    perPosition = new List<UniformFieldPositionRow> { new(chosen.Name, chosen.ForwardW, 0, true) };
                    break;
                case CombineReference.MeanField:
                {
                    // at a common power P the field of every position is target × sqrt(P / P_n): the mean is the
                    // target if sqrt(P) = 1 / mean(1 / sqrt(P_n)). Drive and headroom come from the position
                    // whose own need is nearest, scaled by the power ratio
                    var meanInvRoot = ordered.Average(n => 1 / Math.Sqrt(n.ForwardW));
                    var power = 1 / (meanInvRoot * meanInvRoot);
                    var nearest = ordered.OrderBy(n => Math.Abs(Math.Log(n.ForwardW / power))).First();
                    var shift = 10 * Math.Log10(power / nearest.ForwardW);
                    chosen = ("mean", power, nearest.LevelDbm + shift, nearest.HeadroomDb - shift);
                    perPosition = ordered.Select(n =>
                    {
                        var db = 10 * Math.Log10(power / n.ForwardW);
                        var kept = !rule.HasCriterion || (db >= -windowUsed / 2 - 1e-9 && db <= windowUsed / 2 + 1e-9);
                        return new UniformFieldPositionRow(n.Name, n.ForwardW, db, kept);
                    }).ToList();
                    uniform = !rule.HasCriterion || perPosition.Count(p => p.Kept) >= minimumKept;
                    break;
                }
                default:
                {
                    var (k, isUniform) = WeakestKept(need, ratio, minimumKept);
                    uniform = isUniform;
                    chosen = ordered[k - 1];
                    var pick = chosen;
                    perPosition = ordered.Select(n =>
                    {
                        var db = 10 * Math.Log10(pick.ForwardW / n.ForwardW);          // field at this position, dB re target
                        var kept = n.ForwardW >= pick.ForwardW / ratio * (1 - 1e-9) && n.ForwardW <= pick.ForwardW * (1 + 1e-9);
                        return new UniformFieldPositionRow(n.Name, n.ForwardW, db, kept);
                    }).ToList();
                    break;
                }
            }

            rows.Add(new UniformFieldRow(hz, chosen.Name, chosen.ForwardW, chosen.LevelDbm,
                perPosition.Count(p => p.Kept), ordered.Count, uniform, perPosition) { WindowDbUsed = windowUsed });
            // the mean-field reference is not one position: the worst drop of the positions represents it
            var chosenDrop = drops.TryGetValue((chosen.Name, hz), out var cd) ? cd
                : table.SaturationCheck is { } chk
                    ? ordered.Select(n => drops.GetValueOrDefault((n.Name, hz))).OrderBy(d => d is { } v && chk.Accepts(v) ? 1 : 0).FirstOrDefault()
                    : null;
            table.Points.Add(new CalPoint(hz, chosen.LevelDbm, chosen.ForwardW, chosen.HeadroomDb, SaturationDropDb: chosenDrop,
                ReflectedPowerW: reflected.GetValueOrDefault((chosen.Name, hz))));
        }

        // the frequencies at which the criterion was not met go with the table: the plan refuses to test there
        // (IEC 61000-4-3 6.3.1). It is not left to a status line that nobody reads again
        table.NonUniformHz = rows.Where(r => !r.IsUniform).Select(r => r.FrequencyHz).OrderBy(f => f).ToList();

        return new UniformFieldResult
        {
            Table = table, Rows = rows, TargetLevel = targetLevel, WindowDb = windowDb, MinimumKept = minimumKept,
            Rule = rule.Clone(), RelaxedCount = relaxedGranted.Count, RelaxedAllowed = relaxedAllowed
        };
    }

    /// <summary>IEC 61000-4-3: the largest k for which the k-th weakest position at target keeps at least <paramref name="minimumKept"/> in the window; the last position if no k does.</summary>
    private static (int K, bool Uniform) WeakestKept(List<(string Name, double ForwardW, double LevelDbm, double HeadroomDb)> need, double windowRatio, int minimumKept)
    {
        var ordered = need.OrderBy(n => n.ForwardW).ToList();
        int Inside(int k)
        {
            var pk = ordered[k - 1].ForwardW;
            return ordered.Count(n => n.ForwardW >= pk / windowRatio * (1 - 1e-9) && n.ForwardW <= pk * (1 + 1e-9));
        }
        var candidates = Enumerable.Range(1, ordered.Count).Where(k => Inside(k) >= minimumKept).ToList();
        return candidates.Count > 0 ? (candidates.Max(), true) : (ordered.Count, false);
    }
}
