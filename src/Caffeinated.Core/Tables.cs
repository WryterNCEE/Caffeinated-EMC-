using System.Globalization;

namespace Caffeinated.Core;

/// <summary>A table got a request for a value outside its coverage. The program refuses extrapolation and says so clearly (§8.3).</summary>
public sealed class TableRangeException : Exception
{
    public TableRangeException(string message) : base(message) { }
}

public sealed class FrequencyList
{
    public const int CurrentSchema = 1;
    public int Schema { get; set; } = CurrentSchema;
    public string Name { get; set; } = "";
    public List<double> PointsHz { get; set; } = new();

    /// <summary>Standard log stepping (61000-4-3 uses 1 % steps).</summary>
    public static FrequencyList LogSteps(string name, double startHz, double stopHz, double stepPercent)
    {
        // written so that NaN and infinity also fail (every comparison with NaN is false)
        if (!(startHz > 0) || !(stopHz > startHz) || !double.IsFinite(stopHz) || !(stepPercent > 0) || !double.IsFinite(stepPercent))
            throw new ArgumentException($"Incorrect log sweep: {startHz}–{stopHz} Hz @ {stepPercent} %");
        var factor = 1.0 + stepPercent / 100.0;
        // 0.00001 % typed for 1 % is tens of millions of frequencies: the program reports this, the same as the linear case, and does not compute them
        var count = Math.Log(stopHz / startHz) / Math.Log(factor);
        if (!(count <= MaxPoints))
            throw new ArgumentException($"Log sweep {startHz / 1e6:G6}–{stopHz / 1e6:G6} MHz in {stepPercent:G4} % steps is {count:F0} frequencies, and this is more than {MaxPoints}");
        var points = new List<double>();
        for (var f = startHz; f < stopHz; f *= factor) points.Add(f);
        // if the last step is already on the stop (in the same-point tolerance), the stop is not
        // a second point: the bench templates stop on a cal-grid frequency, and the run swept,
        // dwelt on and recorded 99.577 MHz twice (BENCH 1, 2026-09-22)
        if (points.Count == 0 || Math.Abs(points[^1] - stopHz) > stopHz * CalTable.SamePointTolerance) points.Add(stopHz);
        return new FrequencyList { Name = name, PointsHz = points };
    }

    /// <summary>More frequencies than this in one band is a typing error (a 10 kHz step across 80–1000 MHz is 92 000 points), not a test.</summary>
    public const int MaxPoints = 20000;

    /// <summary>Fixed steps in hertz from start to stop; the stop is always included (ISO 11452-1 4.6 permits linear steps).</summary>
    public static FrequencyList LinearSteps(string name, double startHz, double stopHz, double stepHz)
    {
        if (!(startHz > 0) || !(stopHz > startHz) || !double.IsFinite(stopHz) || !(stepHz > 0) || !double.IsFinite(stepHz))
            throw new ArgumentException($"Incorrect linear sweep: {startHz}–{stopHz} Hz @ {stepHz} Hz");
        var count = (stopHz - startHz) / stepHz;
        if (count > MaxPoints)
            throw new ArgumentException($"Linear sweep {startHz / 1e6:G6}–{stopHz / 1e6:G6} MHz in {stepHz / 1e6:G4} MHz steps is {count:F0} frequencies, and this is more than {MaxPoints}");
        var points = new List<double>();
        // computed from the index, not accumulated, so that the 500th step is not incorrect by 500 rounding errors
        for (var i = 0; ; i++)
        {
            var f = startHz + i * stepHz;
            if (f >= stopHz - stopHz * CalTable.SamePointTolerance) break;
            points.Add(f);
        }
        points.Add(stopHz);
        return new FrequencyList { Name = name, PointsHz = points };
    }

    /// <summary>
    /// A list of frequencies typed in MHz ("385, 450; 710 745"), separated by commas, semicolons,
    /// spaces or new lines, decimal point only (a comma separates). False, with the incorrect
    /// entry in <paramref name="error"/>, if an entry is not a positive number.
    /// </summary>
    public static bool TryParseMhzList(string? text, out List<double> hz, out string error)
    {
        hz = new List<double>();
        error = "";
        foreach (var token in (text ?? "").Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!double.TryParse(token, System.Globalization.NumberStyles.Float, CultureInfo.InvariantCulture, out var mhz) ||
                !(mhz > 0) || !double.IsFinite(mhz))
            {
                error = $"'{token}' is not a frequency in MHz";
                hz.Clear();
                return false;
            }
            hz.Add(mhz * 1e6);
        }
        return true;
    }

    /// <summary>
    /// Spot frequencies, as a product standard names them: sorted, each one time (two in the
    /// same-point tolerance are one), every one a positive number. The program refuses an empty list.
    /// </summary>
    public static FrequencyList Spots(string name, IEnumerable<double> hz)
    {
        var list = hz.ToList();
        if (list.Count == 0) throw new ArgumentException("There are no spot frequencies: add a minimum of one");
        var bad = list.Where(f => !(f > 0) || !double.IsFinite(f)).ToList();
        if (bad.Count > 0) throw new ArgumentException($"Spot frequencies must be positive numbers ({string.Join(", ", bad)})");
        if (list.Count > MaxPoints) throw new ArgumentException($"{list.Count} spot frequencies is more than {MaxPoints}");
        var points = new List<double>();
        foreach (var f in list.OrderBy(f => f))
            if (points.Count == 0 || Math.Abs(points[^1] - f) > f * CalTable.SamePointTolerance) points.Add(f);
        return new FrequencyList { Name = name, PointsHz = points };
    }
}

public sealed record CorrectionPoint(double FrequencyHz, double ValueDb);

/// <summary>
/// A frequency-dependent correction (antenna factor, cable loss, coupler factor).
/// It interpolates linearly in dB against log frequency (industry convention, §8.3);
/// it never extrapolates.
/// </summary>
public sealed class CorrectionTable
{
    public const int CurrentSchema = 1;
    public int Schema { get; set; } = CurrentSchema;
    public string Name { get; set; } = "";
    public List<CorrectionPoint> Points { get; set; } = new();

    public double DbAt(double hz)
    {
        if (Points.Count == 0) throw new TableRangeException($"Correction table '{Name}' is empty");
        var pts = Points.OrderBy(p => p.FrequencyHz).ToList();
        if (hz < pts[0].FrequencyHz || hz > pts[^1].FrequencyHz)
            throw new TableRangeException(
                $"Correction table '{Name}': {hz.ToString("G6", CultureInfo.InvariantCulture)} Hz is outside the coverage of the table " +
                $"({pts[0].FrequencyHz:G6}–{pts[^1].FrequencyHz:G6} Hz). The program refuses extrapolation.");
        for (var i = 0; i < pts.Count - 1; i++)
        {
            if (hz < pts[i].FrequencyHz || hz > pts[i + 1].FrequencyHz) continue;
            var (a, b) = (pts[i], pts[i + 1]);
            if (Math.Abs(b.FrequencyHz - a.FrequencyHz) < 1e-9) return a.ValueDb;
            var t = (Math.Log(hz) - Math.Log(a.FrequencyHz)) / (Math.Log(b.FrequencyHz) - Math.Log(a.FrequencyHz));
            return a.ValueDb + t * (b.ValueDb - a.ValueDb);
        }
        return pts[^1].ValueDb;
    }
}

/// <summary>
/// One point of a field-uniformity calibration: at this frequency, this generator
/// level gave this forward power (and thus the target field). HeadroomDb is the
/// margin measured to amplifier compression at cal time (§12.3).
/// <paramref name="AchievedLevel"/> is the field that the probe actually read at the end of leveling
/// (V/m); null = "the table's CalLevel, within the leveling tolerance". A single-position table
/// that is used alone never needs it. The combination of positions into a uniform field needs it: EMC32's
/// per-position files are measurements (this power gave 5.3 V/m here, 18.5 V/m there), and the
/// power that a position NEEDS for the target is its power × (target / achieved)². Optional and
/// additive: every table written before it loads unchanged.
/// </summary>
/// <param name="SaturationDropDb">IEC 61000-4-3 6.3.2 step 5: the quantity by which forward power decreased when the drive
/// decreased by the <see cref="CalTable.SaturationCheck"/> step of the table. Null = not checked (imports, older tables).</param>
/// <param name="ReflectedPowerW">Reflected power at the level-setting drive, W (ISO 11452-1 6.2.2: forward and
/// reflected power recorded during calibration). Null = the path has no reflected sensor, or an older table.</param>
public sealed record CalPoint(double FrequencyHz, double GeneratorLevelDbm, double ForwardPowerW, double HeadroomDb,
                             double? AchievedLevel = null, double? SaturationDropDb = null, double? ReflectedPowerW = null);

/// <summary>
/// A stored uniformity calibration: the input to playback mode (substitution: the run plays back the forward power found here).
/// Validity guards (§8.3): setup hash binding, age, coverage.
/// </summary>
public sealed class CalTable
{
    public const int CurrentSchema = 1;
    public int Schema { get; set; } = CurrentSchema;
    public string Name { get; set; } = "";
    public string SetupHash { get; set; } = "";

    /// <summary>
    /// The frequencies that the calibration could NOT reach (the maximum of the generator, no convergence, no
    /// field reading). No false point was made there, and interpolation never bridges a span that holds one of
    /// them. The chain could not make the level there, and a level calculated from the adjacent points would
    /// say that it could. Older tables have none recorded, and interpolate as they did before.
    /// </summary>
    public List<double> FailedFrequenciesHz { get; set; } = new();

    /// <summary>
    /// The content hashes of the correction tables and switch paths that the setup named when this table was recorded
    /// ("correction:&lt;name&gt;", "path:&lt;name&gt;"; <see cref="CalDependencies"/>). The setup hash binds by name;
    /// this binds by contents. Empty on older tables and imports.
    /// </summary>
    public Dictionary<string, string> Dependencies { get; set; } = new(StringComparer.Ordinal);

    public string ProbeSerial { get; set; } = "";
    public string TargetDescription { get; set; } = "";

    /// <summary>The calibration method (its name) that made this table, if one was used; "" for an import or a plain single-point calibration.</summary>
    public string Method { get; set; } = "";

    /// <summary>The id of that method ("" on tables from before the program kept it): a lab copy of a preset has a different name and the same id.</summary>
    public string MethodId { get; set; } = "";

    /// <summary>
    /// The field at which the level setting was actually done (E_L of IEC 61000-4-3 6.3.1), if it
    /// is different from <see cref="CalLevel"/>: a uniform area whose positions were set at 18 V/m and
    /// combined to a 10 V/m table has E_L = 18 and CalLevel = 10. Null = the same as CalLevel.
    /// The plan limits a carrier-held AM test to E_T ≤ E_L / 1,8 against this (S-4).
    /// </summary>
    public double? LevelSettingLevel { get; set; }

    /// <summary>E_L: the level-setting field, or the level of the table if nothing else is known.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public double? LevelSettingField => LevelSettingLevel ?? CalLevel;

    /// <summary>The saturation check made at every point (IEC 61000-4-3 6.3.2 step 5); null = none was made.</summary>
    public LinearityCheck? SaturationCheck { get; set; }

    /// <summary>
    /// The reason why this table is used although its saturation check failed at some point: who, when and
    /// why, recorded when it was saved. Empty = no override: the plan refuses the frequencies that failed.
    /// </summary>
    public string SaturationOverride { get; set; } = "";

    /// <summary>
    /// A uniform-field table: the frequencies where the uniformity was met only with the relaxed
    /// window (IEC 61000-4-3 6.3.1: 0..+10 dB for up to 3 % of the frequencies up to 1 GHz, and
    /// the test report must state this; roadmap S-5). Empty: none.
    /// </summary>
    public List<double> RelaxedUniformityHz { get; set; } = new();

    /// <summary>The relaxed window that those frequencies used, in dB; null if none did.</summary>
    public double? RelaxedUniformityWindowDb { get; set; }

    /// <summary>
    /// A uniform-field table: the frequencies where the uniformity criterion was NOT met (IEC 61000-4-3 6.3.1:
    /// fewer than 75 % of the positions, or fewer than five, in the window). The table keeps a point there
    /// (the weakest position, the same as EMC32 did) so that the picture for each frequency is complete. But the
    /// standard says that the field is not usable for tests at those frequencies: the plan refuses them. Empty: all
    /// met (and also on tables from before this field, which were not checked).
    /// </summary>
    public List<double> NonUniformHz { get; set; } = new();

    /// <summary>The points of <see cref="NonUniformHz"/> in a frequency range (inclusive, with the same-point tolerance).</summary>
    public IReadOnlyList<double> NonUniformIn(double lowHz, double highHz) =>
        NonUniformHz.Where(f => f >= lowHz * (1 - SamePointTolerance) && f <= highHz * (1 + SamePointTolerance)).OrderBy(f => f).ToList();

    /// <summary>Points where the saturation check failed (or was not made although the table says it was).</summary>
    public IReadOnlyList<CalPoint> SaturationFailures() => SaturationCheck is { Enabled: true } check
        ? Points.Where(p => p.SaturationDropDb is not { } d || !check.Accepts(d)).ToList()
        : Array.Empty<CalPoint>();

    /// <summary>
    /// The time that this level setting stays valid, in days, copied from the method that made it
    /// (0 = the method sets no limit). Null on imports and on tables from before it was recorded:
    /// those get the flat one-year warning as an alternative. After that time the plan refuses to run
    /// (a level setting after its date is not evidence of anything) until the area is calibrated again.
    /// </summary>
    public int? ValidityDays { get; set; }

    /// <summary>
    /// The level AT which this table was calibrated, in the unit of the template (V/m for radiated).
    /// Playback scales from it: a 3 V/m test against a 10 V/m cal runs 10.46 dB below the
    /// recorded generator levels. To scale DOWN is the substitution method (IEC 61000-4-3
    /// calibrates at or above the test level). To scale UP would extrapolate amplifier
    /// linearity that the cal never showed, and the plan validator refuses it.
    /// Null = unknown (legacy tables): levels play back exactly as recorded, with a warning.
    /// </summary>
    public double? CalLevel { get; set; }

    /// <summary>
    /// True if the forward-power column was COMPUTED, not measured. EMC32 does this when its
    /// power meter is not in the loop: it writes generator level + one fixed amplifier-gain
    /// figure. The live March 2026 cal of the lab is exactly that: 56.0 dB at every point to 1 GHz,
    /// 35.5 dB above. But the real chain, measured 2026-09-21, is 54.1 to 59.9 dB across
    /// the same band (+3.9 dB at 150 MHz). Such an "expectation" is an assumption: a tight
    /// comparison of a real reading with it gives false alarms, not evidence. The importer sets it
    /// (<see cref="LooksNominal"/>). A calibration that Caffeinated EMC does always measures, and thus it is false.
    /// </summary>
    public bool ForwardPowerIsNominal { get; set; }

    /// <summary>
    /// The sign of a computed column: the implied gain (forward dBm − drive dBm) has only a
    /// few different values across the full table, one for each amplifier band. A measured
    /// chain changes by tenths of a dB from point to point and never does that.
    /// </summary>
    public bool LooksNominal()
    {
        var gains = Points.Where(p => p.ForwardPowerW > 0)
            .Select(p => Math.Round((Rf.WToDbm(p.ForwardPowerW) - p.GeneratorLevelDbm) / 0.05) * 0.05)
            .ToList();
        return gains.Count >= 10 && gains.Distinct().Count() <= 3;
    }

    public DateTimeOffset PerformedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<CalPoint> Points { get; set; } = new();

    public int AgeDays => (int)(DateTimeOffset.UtcNow - PerformedAt).TotalDays;

    /// <summary>
    /// Two frequencies that are not more than 1 ppm apart are the same calibration point. This is not
    /// a convenience. To build its 1 % grid, EMC32 rounds EACH step to ~10 significant digits and steps
    /// on from the rounded value. Thus at the 50th point a real lab cal is 1.2e-9 away from exact
    /// arithmetic (131.5705459 and not 131.57054574751 MHz), and the difference increases from there. A
    /// tighter tolerance refused every real cal table above 131 MHz. 1 ppm is 100 Hz at 100 MHz. That is
    /// a thousand times finer than anything that the field, the antenna or the reference of the generator
    /// itself can resolve, and much less than the 1 % spacing. Thus it can never bridge two points.
    /// </summary>
    public const double SamePointTolerance = 1e-6;

    public CalPoint PointAt(double hz, bool allowInterpolation)
    {
        if (Points.Count == 0) throw new TableRangeException($"Cal table '{Name}' is empty");
        var pts = Points.OrderBy(p => p.FrequencyHz).ToList();

        var exact = pts.FirstOrDefault(p => Math.Abs(p.FrequencyHz - hz) <= hz * SamePointTolerance);
        if (exact is not null) return exact;

        if (!allowInterpolation)
            throw new TableRangeException(
                $"Cal table '{Name}' has no point at {hz:G6} Hz, and interpolation is off for this template.");

        if (hz < pts[0].FrequencyHz || hz > pts[^1].FrequencyHz)
            throw new TableRangeException(
                $"Cal table '{Name}': {hz:G6} Hz is outside the calibrated coverage " +
                $"({pts[0].FrequencyHz:G6}–{pts[^1].FrequencyHz:G6} Hz). The program refuses extrapolation.");

        for (var i = 0; i < pts.Count - 1; i++)
        {
            if (hz < pts[i].FrequencyHz || hz > pts[i + 1].FrequencyHz) continue;
            var (a, b) = (pts[i], pts[i + 1]);
            // a span in which the calibration failed is not bridged: the chain could not make the level there
            var failedInside = FailedFrequenciesHz.Where(f => f > a.FrequencyHz && f < b.FrequencyHz).OrderBy(f => f).ToList();
            if (failedInside.Count > 0)
                throw new TableRangeException(
                    $"Cal table '{Name}': there is no point at {hz:G6} Hz, and the calibration FAILED at " +
                    $"{string.Join(", ", failedInside.Select(f => (f / 1e6).ToString("F3", CultureInfo.InvariantCulture) + " MHz"))} between the adjacent points " +
                    $"({(a.FrequencyHz / 1e6).ToString("F3", CultureInfo.InvariantCulture)} and {(b.FrequencyHz / 1e6).ToString("F3", CultureInfo.InvariantCulture)} MHz). An interpolation across those frequencies would give a level that the chain could not make. " +
                    "Calibrate those frequencies again, or do not do the test at them.");
            var t = (Math.Log(hz) - Math.Log(a.FrequencyHz)) / (Math.Log(b.FrequencyHz) - Math.Log(a.FrequencyHz));
            var levelDbm = a.GeneratorLevelDbm + t * (b.GeneratorLevelDbm - a.GeneratorLevelDbm);
            var fwdDbm = Rf.WToDbm(a.ForwardPowerW) + t * (Rf.WToDbm(b.ForwardPowerW) - Rf.WToDbm(a.ForwardPowerW));
            var headroom = Math.Min(a.HeadroomDb, b.HeadroomDb);
            // between two checked points the worse of the two applies (if an adjacent point fails, the span fails)
            double? drop = a.SaturationDropDb is { } da && b.SaturationDropDb is { } db
                ? (SaturationCheck is { } c && !c.Accepts(da) ? da : db)
                : null;
            return new CalPoint(hz, levelDbm, Rf.DbmToW(fwdDbm), headroom, SaturationDropDb: drop);
        }
        return pts[^1];
    }
}
