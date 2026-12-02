using System.Globalization;

namespace Caffeinated.Core;

/// <summary>
/// Conducted emissions on the AC mains port: a LISN (an artificial mains network) supplies the EUT, and the receiver is
/// on the measuring port of the LISN. The test measures one line at a time, and the LISN is switched by hand between the
/// lines. The lab's conducted-emissions suite of 2026-10 ran this test on the real MXE (docs/conducted-emissions.md);
/// this is that test, in the records of Caffeinated EMC. The standards are cited by clause only: ANSI C63.4 (the AC
/// power-line conducted measurement), CISPR 16-2-1 (the method), CISPR 16-1-1 (bandwidths and detectors), 47 CFR 15.207
/// and CISPR 32 (the limits — in the lab's own limit-line files, never here).
/// </summary>
public static class ConductedLines
{
    /// <summary>The lines of the LISN as a test names them: the phases and the neutral. A single-phase EUT is tested on L1 and N.</summary>
    public static readonly IReadOnlyList<string> All = new[] { "L1", "L2", "L3", "N" };

    public static bool IsLine(string s) => All.Contains(s.Trim(), StringComparer.OrdinalIgnoreCase);

    /// <summary>"L1" → "line 1", "N" → "neutral": for a prompt.</summary>
    public static string Describe(string line) => line.Trim().ToUpperInvariant() switch
    {
        "N" => "neutral (N)",
        "L1" => "line 1 (L1)",
        "L2" => "line 2 (L2)",
        "L3" => "line 3 (L3)",
        var other => other,
    };
}

/// <summary>How the receiver covers a conducted range in the prescan: the MXE's Scan Type (N6141-90001 p.481).</summary>
public enum ConductedScanType
{
    /// <summary>
    /// Time domain scan (the MXE's TDS option): the receiver measures the full range through FFTs. It makes a measurement
    /// at every frequency with the dwell at each, in seconds and not minutes — 150 kHz–30 MHz at 9 kHz in 14 s on the
    /// lab's receiver (2026-10-30). A receiver without the option answers -241: the run then uses the stepped scan as
    /// an alternative and says so.
    /// </summary>
    TimeDomain,
    /// <summary>Discrete: the receiver steps to each frequency and dwells there (CISPR 16-2-1 6.5.3) — this takes minutes for the mains range.</summary>
    Stepped,
}

/// <summary>
/// One frequency range of a conducted test: how the receiver scans it, what the run compares it with, and how its peaks go
/// to final measurement. The receiver scans every enabled range in one scan, each as a range of its scan table.
/// </summary>
public sealed class ConductedRange
{
    public string Name { get; set; } = "";
    public double StartHz { get; set; } = 150e3;
    public double StopHz { get; set; } = 30e6;
    /// <summary>Resolution bandwidth (CISPR 16-1-1: 200 Hz in 9–150 kHz, 9 kHz in 150 kHz–30 MHz).</summary>
    public double RbwHz { get; set; } = 9e3;
    /// <summary>The dwell at each frequency, in seconds (the receiver's Dwell Time; in a time domain scan, the time of each FFT block).</summary>
    public double DwellS { get; set; } = 0.1;
    /// <summary>
    /// The input attenuation of the receiver, in dB. A value less than <see cref="ConductedPlan.MinAttenuationDb"/> is refused
    /// unless the template permits it on purpose. The lab's suite ran 0 dB behind an impulse limiter (its default); that is
    /// a decision of the template, made with a tick.
    /// </summary>
    public double AttenuationDb { get; set; } = 10;
    /// <summary>The receiver's own preamplifier for this range (the receiver corrects its gain internally). Off for a LISN measurement.</summary>
    public bool InternalPreamp { get; set; }
    /// <summary>The RF input of the receiver that has the cable of the LISN: 1 or 2 (the lab's conducted bench: Input 2).</summary>
    public int RfInput { get; set; } = 2;
    /// <summary>A range that stays in the template but is not scanned (9–150 kHz for FCC 15.207, which starts at 150 kHz).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>The limit against which the peak prescan trace is drawn and its peaks are chosen (usually the quasi-peak line); "" = none.</summary>
    public string ScanLimitName { get; set; } = "";
    /// <summary>The limit against which the average prescan trace is drawn (the average line); "" = none.</summary>
    public string AverageLimitName { get; set; } = "";
    /// <summary>The finals at each chosen peak: a detector, its dwell, its limit line (quasi-peak and CISPR average, 5 s each, as the lab's suite measures them).</summary>
    public List<EmissionsFinal> Finals { get; set; } = new();

    /// <summary>A maximum of this number of peaks of this range go to final measurement for each line (the lab's suite: six for each range, always).</summary>
    public int MaxPeaks { get; set; } = 6;
    /// <summary>Two peaks that are nearer than this are one emission (the stronger peak is kept). 0 = ten resolution bandwidths.</summary>
    public double PeakSpacingHz { get; set; }
    /// <summary>A peak must be a minimum of this value above the trace on the two sides (in the peak spacing): noise ripple is not an emission.</summary>
    public double PeakExcursionDb { get; set; } = 6;
    /// <summary>Only peaks that are less than this number of dB from the scan limit go to final measurement; null = any peak, at any distance below the limit (the default of the lab's suite).</summary>
    public double? PeakThresholdDb { get; set; }
    /// <summary>The lab's expanded measurement uncertainty for this range, in dB (k = 2). It is reported with the results (ANSI C63.4-2014 10.2.8.2; CISPR 32 clause 11), but it is not used to decide them. A test that is run to CISPR 16-4-2 4.1 compares it with U_cispr first, and the report says so.</summary>
    public double? UncertaintyDb { get; set; }

    // derived, never written: a template file or the copy of one in a record holds the inputs only (the same as those of EmissionsRun)
    [System.Text.Json.Serialization.JsonIgnore] public double EffectivePeakSpacingHz => PeakSpacingHz > 0 ? PeakSpacingHz : 10 * RbwHz;

    /// <summary>"150 kHz–30 MHz": for a prompt or a column.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string SpanText => $"{FreqText(StartHz)}–{FreqText(StopHz)}";

    /// <summary>The CISPR band that contains the range: A (9–150 kHz) or B (150 kHz–30 MHz); "" if the range goes across the two bands or is outside them.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string CisprBand => StartHz >= 9e3 * (1 - 1e-9) && StopHz <= 150e3 * (1 + 1e-9) ? "A"
                             : StartHz >= 150e3 * (1 - 1e-9) && StopHz <= 30e6 * (1 + 1e-9) ? "B" : "";

    /// <summary>The CISPR 16-1-1 resolution bandwidth for the band that contains the range; null outside bands A and B.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public double? CisprRbwHz => CisprBand switch { "A" => 200, "B" => 9e3, _ => null };

    /// <summary>The approximate number of points that the time domain scan writes for this range: the receiver's own grid is a quarter of the RBW or finer (the lab's receiver, 2026-10-30: 13,268 points for 150 kHz–30 MHz at 9 kHz, 2249.8 Hz apart).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public int EstimatedPoints => RbwHz > 0 && StopHz > StartHz ? (int)Math.Ceiling((StopHz - StartHz) / (RbwHz / 4) - 1e-9) + 1 : 0;

    public static string FreqText(double hz) => hz >= 1e9 ? $"{(hz / 1e9).ToString("G4", CultureInfo.InvariantCulture)} GHz"
        : hz >= 1e6 ? $"{(hz / 1e6).ToString("G4", CultureInfo.InvariantCulture)} MHz"
        : hz >= 1e3 ? $"{(hz / 1e3).ToString("G4", CultureInfo.InvariantCulture)} kHz"
        : $"{hz.ToString("G4", CultureInfo.InvariantCulture)} Hz";
}

/// <summary>
/// A conducted-emissions test as the lab runs it: the lines, the ranges, the corrections of the reading (the factor of
/// the LISN, the loss of the impulse limiter, the loss of the cable — each is a table or a signal path, and each is
/// added to the reading), the scan type and the coupling. Kept as CaffeinatedData\Templates\&lt;name&gt;.conducted.json.
/// </summary>
public sealed class ConductedTemplate
{
    public const int CurrentSchema = 1;
    public int Schema { get; set; } = CurrentSchema;
    public string Id { get; set; } = Guid.NewGuid().ToString("n");
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>The standard and the clause to which the test is run, as the record cites it ("47 CFR 15.207(a), ANSI C63.4 §7").</summary>
    public string Standard { get; set; } = "";

    /// <summary>The LISN lines that are measured, in order; each line has its own scan, and the LISN is switched to it by hand.</summary>
    public List<string> Lines { get; set; } = new() { "L1", "N" };
    public List<ConductedRange> Ranges { get; set; } = new();

    /// <summary>
    /// The tables that correct the receiver reading to the level at the EUT port of the LISN, by name — the factor of the
    /// LISN (TDK's .lsn or .clf), the loss of the impulse limiter, the loss of the cable — or by signal path in the
    /// equipment register. Each one is a loss: it is added to the reading.
    /// </summary>
    public List<string> Factors { get; set; } = new();

    public ConductedScanType ScanType { get; set; } = ConductedScanType.TimeDomain;
    /// <summary>The receiver's RF coupling: DC (the lab's suite; AC coupling is not specified at the low end of a conducted scan) or AC.</summary>
    public EmissionsInputCoupling InputCoupling { get; set; } = EmissionsInputCoupling.Dc;
    /// <summary>Lets a range run with less than <see cref="ConductedPlan.MinAttenuationDb"/> of input attenuation. Off by default: the risk is to the receiver input.</summary>
    public bool AllowLowAttenuation { get; set; }

    /// <summary>The report templates (Settings → Reports) that are written when a run closes; empty = only the report that is issued at close.</summary>
    public List<string> ReportTemplates { get; set; } = new();

    [System.Text.Json.Serialization.JsonIgnore] public IEnumerable<ConductedRange> EnabledRanges => Ranges.Where(r => r.Enabled);

    /// <summary>"L1, N": the lines as a prompt names them.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string LinesText => string.Join(", ", Lines);

    public override string ToString() => Name;
}

/// <summary>What a range resolves to: its factors (tables, through paths or by name) and its limit lines.</summary>
public sealed record ConductedChain(IReadOnlyList<EmissionsFactor> Factors, LimitLine? ScanLimit, LimitLine? AverageLimit,
                                    IReadOnlyList<(EmissionsFinal Final, LimitLine Limit)> Finals, IReadOnlyList<EmissionsPathUse> Paths)
{
    public double Corrected(double readingDbuv, double hz) => EmissionsLevel.Corrected(readingDbuv, hz, Factors);

    /// <summary>The contribution of each factor at <paramref name="hz"/>, in dB, by name.</summary>
    public Dictionary<string, double> Contributions(double hz) => Factors.ToDictionary(f => f.Name, f => f.ContributionAt(hz));

    /// <summary>The lowest limit that applies at <paramref name="hz"/> among the scan limit and the limits of the finals; null if there is none.</summary>
    public double? LowestLimitAt(double hz)
    {
        double? lowest = null;
        foreach (var l in new[] { ScanLimit, AverageLimit }.Concat(Finals.Select(f => f.Limit)).OfType<LimitLine>())
        {
            double? at;
            try { at = l.LimitAt(hz); } catch (TableRangeException) { continue; }
            if (at is not { } v) continue;
            lowest = lowest is { } cur ? Math.Min(cur, v) : v;
        }
        return lowest;
    }
}

/// <summary>
/// Every check that is made before the receiver is touched (invariant 4): the names resolve, every table covers its range,
/// and the scan is one that the receiver and the standard accept. Problems refuse the run; warnings are said and recorded.
/// </summary>
public sealed class ConductedPlan
{
    public List<string> Problems { get; } = new();
    public List<string> Warnings { get; } = new();
    public bool Ok => Problems.Count == 0;

    /// <summary>The minimum input attenuation with which a range runs unless the template permits less on purpose (the same guard as that of the radiated bands).</summary>
    public const double MinAttenuationDb = EmissionsPlan.MinAttenuationDb;

    /// <summary>The receiver sets a range with more points than this to off without an error (N6141-90001 p.460).</summary>
    public const int MaxScanPoints = EmissionsPlan.MaxScanPoints;

    /// <summary>The minimum dwell for a quasi-peak final, in seconds: CISPR 16-2-1 6.5.1 and B.7 give 200 s/MHz for quasi-peak in band B (approximately a second for each step at a quarter of 9 kHz). The time constants of the detector are in CISPR 16-1-1 Table 1; the lab's suite dwells 5 s.</summary>
    public const double MinFinalDwellS = 1;

    public static ConductedPlan Check(ConductedTemplate t, IReadOnlyDictionary<string, EmissionsFactor> factors, IReadOnlyDictionary<string, LimitLine> limits,
                                      EquipmentRegister? equipment = null, DateOnly? today = null) =>
        Invariant.Run(() => CheckCore(t, factors, limits, equipment, today ?? DateOnly.FromDateTime(DateTime.Today)));

    private static ConductedPlan CheckCore(ConductedTemplate t, IReadOnlyDictionary<string, EmissionsFactor> factors, IReadOnlyDictionary<string, LimitLine> limits,
                                           EquipmentRegister? equipment, DateOnly today)
    {
        var plan = new ConductedPlan();
        if (t.Lines.Count == 0) plan.Problems.Add("no line to measure: give a minimum of one of L1, L2, L3, N");
        foreach (var line in t.Lines.Where(l => !ConductedLines.IsLine(l)))
            plan.Problems.Add($"'{line}' is not a LISN line (L1, L2, L3 or N)");
        foreach (var dup in t.Lines.GroupBy(l => l.Trim().ToUpperInvariant()).Where(g => g.Count() > 1))
            plan.Problems.Add($"line {dup.Key} is listed twice");
        // the method measures every conductor that carries current (ANSI C63.4-2014 7.3.1 and 7.3.4; CISPR 32 C.3.5): with one line, or no neutral, the record claims the method on a part of the port
        if (t.Lines.Count == 1 && ConductedLines.IsLine(t.Lines[0]))
            plan.Warnings.Add($"one line only ({t.Lines[0].Trim().ToUpperInvariant()}) — the method measures each conductor that carries current (ANSI C63.4-2014 7.3.4; CISPR 32 C.3.5): for a single-phase EUT these are L1 and N");
        else if (t.Lines.Count > 1 && !t.Lines.Any(l => l.Trim().Equals("N", StringComparison.OrdinalIgnoreCase)))
            plan.Warnings.Add("the neutral (N) is not among the lines — the method measures each conductor that carries current, and the neutral is one of them (ANSI C63.4-2014 7.3.4; CISPR 32 C.3.5)");
        var ranges = t.EnabledRanges.OrderBy(r => r.StartHz).ToList();
        if (ranges.Count == 0) plan.Problems.Add("no range is enabled: select a minimum of one");
        if (ranges.Count > 10) plan.Problems.Add($"{ranges.Count} ranges are enabled — the receiver's scan table holds a maximum of ten");
        if (t.Factors.Count == 0) plan.Problems.Add("no correction table: give the LISN's factor (and the losses of the limiter and the cable) — a reading at the receiver is not the level at the LISN");

        for (var i = 1; i < ranges.Count; i++)
            if (ranges[i].StartHz < ranges[i - 1].StopHz * (1 - 1e-9))
                plan.Problems.Add($"ranges '{ranges[i - 1].Name}' and '{ranges[i].Name}' overlap");

        foreach (var r in ranges)
        {
            var b = $"range '{r.Name}'";
            if (!(r.StopHz > r.StartHz)) plan.Problems.Add($"{b}: the stop frequency must be above the start frequency");
            if (!(r.RbwHz > 0)) plan.Problems.Add($"{b}: the resolution bandwidth must be above 0");
            if (!(r.DwellS > 0)) plan.Problems.Add($"{b}: the dwell must be above 0");
            if (r.StartHz < 9e3 * (1 - 1e-9)) plan.Problems.Add($"{b}: starts below 9 kHz, and that is below the receiver's EMI range and below CISPR 16-1-1's band A");
            if (r.StopHz > 30e6 * (1 + 1e-9)) plan.Warnings.Add($"{b}: goes above 30 MHz, and that is above the mains-port range of CISPR 32 and 47 CFR 15.207 — make sure that the limit line covers it");
            if (r.CisprBand.Length == 0 && r.StopHz <= 30e6 * (1 + 1e-9) && r.StartHz >= 9e3)
                plan.Warnings.Add($"{b}: goes across 150 kHz, where CISPR 16-1-1's bandwidth changes from 200 Hz to 9 kHz — divide the range at 150 kHz so that each part has its own RBW");
            // the plan refuses a bandwidth narrower than the bandwidth of the band: a peak reading gives a pass to a frequency only at the
            // specified bandwidth or a wider bandwidth (ANSI C63.4-2014 4.2.4.1; 47 CFR 15.35(a)), and the verdict of the plan depends on
            // that; a wider bandwidth is a warning that the record keeps
            if (r.CisprRbwHz is { } cispr && r.RbwHz < cispr * (1 - 0.01))
                plan.Problems.Add($"{b}: RBW {ConductedRange.FreqText(r.RbwHz)} is narrower than CISPR 16-1-1's {ConductedRange.FreqText(cispr)} for band {r.CisprBand} — a peak reading gives a pass to a frequency only at the specified bandwidth or a wider bandwidth (ANSI C63.4-2014 4.2.4.1; 47 CFR 15.35(a)). Set the RBW to the bandwidth of the band");
            else if (r.CisprRbwHz is { } cisprWide && Math.Abs(r.RbwHz - cisprWide) > cisprWide * 0.01)
                plan.Warnings.Add($"{b}: RBW {ConductedRange.FreqText(r.RbwHz)} where CISPR 16-1-1 gives {ConductedRange.FreqText(cisprWide)} for band {r.CisprBand} — this is not a CISPR measurement unless the test plan says that it is");
            if (r.AttenuationDb < MinAttenuationDb && !t.AllowLowAttenuation)
                plan.Problems.Add($"{b}: {r.AttenuationDb.ToString("G4", CultureInfo.InvariantCulture)} dB of input attenuation is below {MinAttenuationDb.ToString("G4", CultureInfo.InvariantCulture)} dB — a strong emission (for example, from a switching supply) can cause damage to the receiver input. Increase the attenuation, or, if less attenuation is intentional, select 'Allow less than 10 dB of input attenuation' in the editor and put an impulse limiter in the path");
            if (r.AttenuationDb < MinAttenuationDb && t.AllowLowAttenuation && !t.Factors.Any(f => f.Contains("limit", StringComparison.OrdinalIgnoreCase) || f.Contains("Begrenzer", StringComparison.OrdinalIgnoreCase)))
                plan.Warnings.Add($"{b}: {r.AttenuationDb.ToString("G4", CultureInfo.InvariantCulture)} dB of attenuation with no impulse limiter among the factors — the receiver input has no protection from the LISN's switching transients");
            if (r.InternalPreamp) plan.Warnings.Add($"{b}: the receiver's internal preamp is on — this is not usual for a LISN measurement, where the level is high and the preamp has an overload first");
            if (r.RfInput is not (1 or 2)) plan.Problems.Add($"{b}: RF input must be 1 or 2");
            if (r.EstimatedPoints > MaxScanPoints)
                plan.Problems.Add($"{b}: about {r.EstimatedPoints.ToString("N0", CultureInfo.InvariantCulture)} points at a quarter of the RBW — more than the receiver's {MaxScanPoints.ToString("N0", CultureInfo.InvariantCulture)} per range (N6141-90001 p.460): divide the range into smaller ranges");
            if (r.MaxPeaks < 1) plan.Warnings.Add($"{b}: Max peaks is 0 — there are no finals, and the verdict comes from the prescan only");
            if (r.Finals.Count == 0 && r.MaxPeaks > 0) plan.Warnings.Add($"{b}: no finals — the verdict of the range comes from its prescan only, and a prescan with a peak reading above the limit cannot pass (ANSI C63.4-2014 4.2.4.1)");
            if (r.Finals.Count(f => EmissionsDetectors.IsEmi(f.Detector)) > 2)
                plan.Problems.Add($"{b}: more than two EMI detectors among the finals — the receiver measures a maximum of two at a marker (quasi-peak and CISPR average)");
            if (r.Finals.Any(f => f.Detector == EmissionsDetector.Rms)) plan.Problems.Add($"{b}: the finals use an RMS detector — the receiver's finals at a marker have no plain RMS (CISPR RMS is RAV)");
            foreach (var f in r.Finals.Where(f => f.Detector == EmissionsDetector.QuasiPeak && f.DwellS < MinFinalDwellS))
                plan.Warnings.Add($"{b}: the quasi-peak final's dwell is {f.DwellS.ToString("G3", CultureInfo.InvariantCulture)} s — below {MinFinalDwellS.ToString("G3", CultureInfo.InvariantCulture)} s a quasi-peak detector is not stable (CISPR 16-2-1 6.5.1 and B.7; the time constants are CISPR 16-1-1 Table 1). The lab's suite dwells for 5 s");

            var chain = Resolve(t, r, factors, limits, plan.Problems, equipment);
            if (chain is null) continue;
            // every table covers the full range: a point after the end of a table has no correction and no limit
            foreach (var f in chain.Factors)
            {
                try { f.DbAt(r.StartHz); f.DbAt(r.StopHz); }
                catch (TableRangeException ex) { plan.Problems.Add($"{b}: {ex.Message}"); }
            }
            foreach (var (name, l) in new[] { ("scan limit", chain.ScanLimit), ("average limit", chain.AverageLimit) }.Concat(chain.Finals.Select(x => ($"{EmissionsDetectors.Long(x.Final.Detector)} limit", (LimitLine?)x.Limit))))
            {
                if (l is null) continue;
                try { l.LimitAt(r.StartHz); l.LimitAt(r.StopHz); }
                catch (TableRangeException ex) { plan.Warnings.Add($"{b}: the {name} '{l.Name}' does not cover the whole range ({ex.Message}) — the peaks in that part are the highest peaks, not the peaks nearest to a limit"); }
            }
            if (chain.ScanLimit is null && chain.Finals.Count > 0) plan.Warnings.Add($"{b}: no scan limit — the peaks that go to final measurement are the highest peaks, not the peaks nearest to the limit");
            if (equipment is not null) EquipmentChecks(plan, b, chain, equipment, factors, today);
            if (r.UncertaintyDb is null) plan.Warnings.Add($"{b}: no measurement uncertainty is stated — the report says this (ANSI C63.4-2014 10.2.8.2; CISPR 32 clause 11)");
        }
        if (equipment is null && t.Factors.Count > 0)
            plan.Warnings.Add("no equipment register: the tables are named directly, thus the program does not examine or record a calibration validity for them (17025 6.4.13)");
        return plan;
    }

    /// <summary>
    /// The chain through which a range measures: each factor is a table by name, or a signal path in the equipment register
    /// with a current calibration whose table is in CaffeinatedData; the limit lines are by name. Null (with the problems said)
    /// if something is missing. The same rules as those of the radiated bands (<see cref="EmissionsPlan.Resolve"/>), without the antenna.
    /// </summary>
    public static ConductedChain? Resolve(ConductedTemplate t, ConductedRange r, IReadOnlyDictionary<string, EmissionsFactor> factors,
                                          IReadOnlyDictionary<string, LimitLine> limits, List<string>? problems = null, EquipmentRegister? equipment = null)
    {
        var ok = true;
        void Missing(string what) { ok = false; problems?.Add($"range '{r.Name}': {what}"); }
        var uses = new List<EmissionsPathUse>();
        var chain = new List<EmissionsFactor>();
        foreach (var name in t.Factors)
        {
            EmissionsFactor? f;
            if (equipment?.PathNamed(name) is { } path)
            {
                if (!path.Active) { Missing($"signal path '{path.Name}' is retired in the equipment register"); continue; }
                if (path.Current is not { } cal) { Missing($"signal path '{path.Name}' has no current calibration in the equipment register — record its sweep, or mark one calibration as current"); continue; }
                f = EquipmentRegister.TableFor(factors, cal.Table, "");
                if (f is null) { Missing($"signal path '{path.Name}': its calibration {EquipmentRegister.Describe(cal)} names table '{cal.Table}', but that table is not in CaffeinatedData (import it with caffeinated-import --tdk)"); continue; }
                if (f.Kind != path.Kind) { Missing($"signal path '{path.Name}' is a {EmissionsFactorKinds.Describe(path.Kind)} but its calibration's table '{f.Name}' is a {EmissionsFactorKinds.Describe(f.Kind)}"); continue; }
                uses.Add(new EmissionsPathUse(path, cal, f));
            }
            else
            {
                f = EquipmentRegister.TableFor(factors, name, "");
                if (f is null)
                {
                    var near = EmissionsPlan.Nearest(name, factors.Keys);
                    Missing($"factor '{name}' is not in CaffeinatedData{(equipment is null ? "" : ", and it is not a signal path in the equipment register")} (import it with caffeinated-import --tdk)" +
                            (near.Count > 0 ? $" — in CaffeinatedData: {string.Join("; ", near.Select(n => $"'{n}'"))}" : ""));
                    continue;
                }
            }
            if (f.Kind == EmissionsFactorKind.AntennaFactor) { Missing($"'{f.Name}' is an antenna factor — a conducted test has no antenna. Give the LISN's factor and the losses"); continue; }
            if (f.Kind == EmissionsFactorKind.PreampGain) { Missing($"'{f.Name}' is a preamplifier gain — a LISN measurement has no external preamp in its path"); continue; }
            if (chain.Any(o => ReferenceEquals(o, f) || o.Name.Equals(f.Name, StringComparison.OrdinalIgnoreCase)))
            { Missing($"'{f.Name}' is among the factors twice{(f.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ? "" : $" (through '{name}')")} — this adds it to each reading two times"); continue; }
            chain.Add(f);
        }
        LimitLine? Limit(string what, string name)
        {
            if (name.Trim().Length == 0) return null;
            if (limits.TryGetValue(name, out var l) || limits.TryGetValue(name.Trim(), out l)) return l; // caffeinated-import --tdk trims the name of the file; a template can contain the trailing space of the file
            var near = EmissionsPlan.Nearest(name, limits.Keys);
            Missing($"{what} '{name}' is not in CaffeinatedData" + (near.Count > 0 ? $" — in CaffeinatedData: {string.Join("; ", near.Select(n => $"'{n}'"))}" : ""));
            return null;
        }
        var scan = Limit("scan limit line", r.ScanLimitName);
        var average = Limit("average limit line", r.AverageLimitName);
        var finals = new List<(EmissionsFinal, LimitLine)>();
        foreach (var f in r.Finals)
        {
            if (f.LimitName.Trim().Length == 0) { Missing($"the {EmissionsDetectors.Long(f.Detector)} final has no limit line"); continue; }
            // a line that was found missing above (the scan limit and the quasi-peak limit are often one file) is said one time
            if (limits.TryGetValue(f.LimitName, out var l) || limits.TryGetValue(f.LimitName.Trim(), out l)) finals.Add((f, l));
            else if (!f.LimitName.Equals(r.ScanLimitName, StringComparison.OrdinalIgnoreCase) && !f.LimitName.Equals(r.AverageLimitName, StringComparison.OrdinalIgnoreCase))
                Limit($"limit line for the {EmissionsDetectors.Long(f.Detector)} final", f.LimitName);
            else ok = false;
        }
        return ok ? new ConductedChain(chain, scan, average, finals, uses) : null;
    }

    /// <summary>ISO/IEC 17025 6.4: the equipment through which a chain measures is in calibration and fit for use on the day (the same rules as those of the radiated plan).</summary>
    private static void EquipmentChecks(ConductedPlan plan, string b, ConductedChain chain, EquipmentRegister register,
                                        IReadOnlyDictionary<string, EmissionsFactor> factors, DateOnly today)
    {
        var soon = today.AddDays(EquipmentRegister.DueSoonDays);
        foreach (var use in chain.Paths)
        {
            var (path, cal) = (use.Path, use.Calibration);
            var what = $"{b}: signal path '{path.Name}', calibration {EquipmentRegister.Describe(cal)}";
            if (cal.ValidUntil is { } until && until < today) plan.Problems.Add($"{what} ran out on {until:yyyy-MM-dd} — sweep the path again, or mark a calibration as current (17025 6.4)");
            else if (cal.ValidUntil is { } due && due <= soon) plan.Warnings.Add($"{what} is valid until {due:yyyy-MM-dd} — a new calibration is due soon");
            else if (cal.ValidUntil is null) plan.Warnings.Add($"{what} states no validity");
            if (cal.SweptThroughOther(path))
                plan.Warnings.Add($"{what} was swept through {string.Join(", ", register.Describe(cal.Instruments))}, but the path now lists {string.Join(", ", register.Describe(path.Instruments))} — it is possible that the sweep is not for this chain");
            foreach (var serial in path.Instruments)
            {
                var item = register.ItemBySerial(serial);
                if (item is null) { plan.Warnings.Add($"{b}: '{serial}' in path '{path.Name}' is not in the equipment register"); continue; }
                if (!item.Usable) plan.Problems.Add($"{b}: {item.Describe()} in path '{path.Name}' is {(item.Active ? item.Condition : "retired")} in the register — do not use it");
                else if (item.RequiresCalibration && item.CalibrationDue is null) plan.Problems.Add($"{b}: {item.Describe()} in path '{path.Name}' must have calibration, but its due date is not recorded (17025 6.4.13)");
                else if (item.RequiresCalibration && item.CalibrationDue < today) plan.Problems.Add($"{b}: {item.Describe()} in path '{path.Name}': its calibration ran out on {item.CalibrationDue:yyyy-MM-dd} (17025 6.4)");
                else if (item.RequiresCalibration && item.CalibrationDue <= soon) plan.Warnings.Add($"{b}: {item.Describe()} in path '{path.Name}': its calibration is due on {item.CalibrationDue:yyyy-MM-dd}");
                if (item.RequiresCalibration && item.LastCalibration is { } last && last > cal.MeasuredOn)
                    plan.Warnings.Add($"{b}: {item.Describe()} was calibrated on {last:yyyy-MM-dd}, after path '{path.Name}' was swept on {cal.MeasuredOn:yyyy-MM-dd} — it is possible that the sweep does not describe the path now");
            }
        }
        var direct = chain.Factors.Where(f => chain.Paths.All(u => !ReferenceEquals(u.Factor, f))).Select(f => f.Name).ToList();
        if (direct.Count > 0) plan.Warnings.Add($"{b}: named as tables, not signal paths — the program examines no equipment or calibration for {string.Join("; ", direct)}");
        foreach (var problem in register.Problems(factors)) plan.Warnings.Add($"equipment register: {problem}");
    }

    /// <summary>The approximate time that one line takes: the scan, then the finals — for the plan pane and the timeouts of the run.</summary>
    public static TimeSpan EstimatePerLine(ConductedTemplate t)
    {
        double s = 0;
        foreach (var r in t.EnabledRanges)
        {
            // a time domain scan of the mains range took 13.7 s on the lab's receiver at a 100 ms dwell (2026-10-30): approximately a
            // hundred points for each dwell (13,268 × 0.1 / 100 ≈ 13 s); a stepped scan dwells at every point
            s += t.ScanType == ConductedScanType.TimeDomain ? r.EstimatedPoints * r.DwellS / 100 + 1 : r.EstimatedPoints * (r.DwellS + EmissionsPlan.PointOverheadS);
            // the detectors of the finals measure together: a quasi-peak and an average of 5 s each took 6.4 s (2026-10-30)
            s += r.MaxPeaks * (r.Finals.Count == 0 ? 0 : r.Finals.Max(f => f.DwellS) * 1.3 + 2);
        }
        return TimeSpan.FromSeconds(s);
    }
}

/// <summary>
/// Conducted templates from which the lab starts. Each names the lab's own limit-line files as caffeinated-import --tdk
/// names them (the name of the file without its extension). The limits themselves are never here: the plan refuses a
/// preset whose line is not in CaffeinatedData, and names the nearest lines there.
/// </summary>
public static class ConductedPresets
{
    public sealed record Preset(string Id, string Title, string Description, Func<ConductedTemplate> Build);

    private static ConductedRange MainsRange(string qp, string av) => new()
    {
        Name = "150 kHz–30 MHz", StartHz = 150e3, StopHz = 30e6, RbwHz = 9e3, DwellS = 0.1, AttenuationDb = 10, RfInput = 2,
        ScanLimitName = qp, AverageLimitName = av,
        Finals =
        {
            new EmissionsFinal { Detector = EmissionsDetector.QuasiPeak, LimitName = qp, DwellS = 5 },
            new EmissionsFinal { Detector = EmissionsDetector.CisprAverage, LimitName = av, DwellS = 5 },
        },
    };

    /// <summary>9–150 kHz at 200 Hz: it stays in the template, set to off — FCC 15.207 starts at 150 kHz. A product standard that wants this range ticks it and names its lines.</summary>
    private static ConductedRange LowRange() => new()
    {
        Name = "9–150 kHz", StartHz = 9e3, StopHz = 150e3, RbwHz = 200, DwellS = 0.1, AttenuationDb = 10, RfInput = 2, Enabled = false,
    };

    /// <param name="clause">The clause of the limit: 47 CFR 15.207(a) has one table and no classes (intentional radiators); the classes are 15.107(b) (Class A) and 15.107(a) (Class B, the same line as 15.207(a)) — digital devices.</param>
    private static ConductedTemplate Fcc(string cls, string clause, string qp, string av) => new()
    {
        Name = $"FCC Part 15 Class {cls} — AC mains, 150 kHz–30 MHz",
        Description = $"Conducted emissions on the AC power port against {clause} (quasi-peak and average), the method of ANSI C63.4-2014 clause 7: " +
                      "a time domain prescan with peak and average traces on L1 and N, six finals per range at a marker (quasi-peak and CISPR average, 5 s). " +
                      "Name the LISN's factor, the impulse limiter's loss and the cable's loss under Factors (tables, or signal paths in the equipment register).",
        Standard = $"{clause}; ANSI C63.4-2014 clause 7; CISPR 16-2-1",
        Lines = new() { "L1", "N" },
        Ranges = { LowRange(), MainsRange(qp, av) },
    };

    // the lab's limit-line files as caffeinated-import --tdk names them: the name of the file without its extension, trimmed (one of the lab's files ends in a space)
    public static IReadOnlyList<Preset> All { get; } = new[]
    {
        new Preset("fcc-15-207-class-a", "FCC Part 15 Class A (15.107(b))", "47 CFR 15.107(b) Class A digital devices, quasi-peak and average, 150 kHz–30 MHz; the lab's limit lines by name",
                   () => Fcc("A", "47 CFR 15.107(b) Class A", "FCC 15 Conducted 15 kHz-30 MHz Class A QP", "FCC 15 Conducted 15 kHz-30 MHz Class A AVG")),
        new Preset("fcc-15-207-class-b", "FCC Part 15 Class B (15.107(a), 15.207(a))", "47 CFR 15.107(a) Class B digital devices and 15.207(a) intentional radiators (the non-Class-A line), quasi-peak and average, 150 kHz–30 MHz",
                   () => Fcc("B", "47 CFR 15.107(a) Class B / 15.207(a)", "FCC 15 Conducted 15 kHz-30 MHz QP (non-Class A)", "FCC 15 Conducted 15 kHz-30 MHz AVG  (non-Class A)")),
        new Preset("mains-blank", "AC mains, limits to name", "The two CISPR ranges (9–150 kHz off, 150 kHz–30 MHz on), DC coupled, time domain; name the limit lines and factors",
                   () => new ConductedTemplate
                   {
                       Name = "Conducted emissions — AC mains (limits to name)",
                       Description = "A conducted-emissions template with no limit line named: pick the product standard's quasi-peak and average lines in each range, and the factors.",
                       Standard = "CISPR 16-2-1",
                       Lines = new() { "L1", "N" },
                       Ranges = { LowRange(), MainsRange("", "") },
                   }),
    };
}
