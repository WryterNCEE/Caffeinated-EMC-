using System.Globalization;
using System.Text.RegularExpressions;
using Caffeinated.Core;

namespace Caffeinated.Data.TdkImport;

/// <summary>
/// TDK test set-ups (.set) → Caffeinated EMC emissions templates. A TDK test is two files in one folder: the file of the
/// prescan ("&lt;name&gt;.set") and the file of its finals ("&lt;name&gt; final.set"). A Caffeinated EMC template contains
/// the two. Each range becomes a band that the run scans in the analyzer, as TDK does on this receiver (its prescans sweep
/// the Spectrum Analyzer application): start, stop, step, RBW, VBW, sweeps and sweep time as TDK has them; the limit of
/// the prescan; the detectors of the finals, each with the final limit that names it, and the final measurement time of
/// TDK as the dwell; the antenna, cable and preamp tables by the names that Import TDK gives them (their file names); the
/// prescan positions and the maximisation of the finals from the mast and turntable of TDK. The program does not guess
/// what TDK keeps outside the .set — the attenuation and preamp of the receiver (its analyzer states): the template uses
/// the defaults of Caffeinated EMC, and its description and the import log say so. Review every imported template in the
/// editor before a run.
/// </summary>
public static class TdkTemplateImport
{
    /// <summary>A finals file has the name of the prescan with the word "final" in it (any case, usually at the end: "… final", "… Final", "…, wPA, final", "… final (avg detector)").</summary>
    private static readonly Regex FinalWord = new(@"[\s,_-]*(?<![A-Za-z])finals?(?![A-Za-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The name of a set-up with the word "final" removed: the name that its prescan and its finals have in common.</summary>
    public static string TestName(string stem) => Regex.Replace(FinalWord.Replace(stem, ""), @"\s{2,}", " ").Trim().TrimEnd(',', ' ').Trim();

    private static bool IsFinal(string stem) => FinalWord.IsMatch(stem);

    /// <summary>Folders with set-ups that the program does not import as templates: superseded copies ("old", "old - DNU") — the log says so.</summary>
    public static bool IsSuperseded(string folderName) =>
        folderName.Equals("old", StringComparison.OrdinalIgnoreCase) || folderName.StartsWith("old ", StringComparison.OrdinalIgnoreCase) ||
        Regex.IsMatch(folderName, @"\bdnu\b", RegexOptions.IgnoreCase);

    /// <summary>The set-ups below a folder, paired into tests and built into templates. Everything that was omitted is in the log with its reason.</summary>
    public static void ImportAll(string root, IEnumerable<string> setFiles, TdkImportResult result)
    {
        var made = new List<(EmissionsTemplate Template, string Folder)>();
        var byFolder = setFiles.GroupBy(f => Path.GetDirectoryName(f) ?? "", StringComparer.OrdinalIgnoreCase);
        foreach (var folder in byFolder.OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            var relativeFolder = Path.GetRelativePath(root, folder.Key);
            if (relativeFolder.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(IsSuperseded))
            {
                result.Note($"templates: skipped {folder.Count()} set-up(s) in {relativeFolder} — a superseded folder (old / DNU)");
                continue;
            }
            // a stem two times (" RE.set" adjacent to "RE.set"): the program uses the first and reports the other
            var stems = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in folder.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                if (!stems.TryAdd(Path.GetFileNameWithoutExtension(f).Trim(), f))
                    result.Note($"templates: not imported {Path.GetRelativePath(root, f)}: another set-up in the folder has the same name");
            // a test: its prescan (no "final" in the name) and its finals (the same name with "final"); it is possible that one of the two is missing
            var tests = stems.Keys.GroupBy(TestName, StringComparer.OrdinalIgnoreCase);
            foreach (var test in tests.OrderBy(t => t.Key, StringComparer.OrdinalIgnoreCase))
            {
                var prescans = test.Where(s => !IsFinal(s)).ToList();
                var finals = test.Where(IsFinal).ToList();
                if (prescans.Count > 1 || finals.Count > 1)
                    result.Note($"templates: {Path.Combine(relativeFolder, test.Key)}: {prescans.Count} prescan and {finals.Count} finals set-up(s) share the name — each imported on its own");
                if (prescans.Count == 1 && finals.Count == 1) Add(Import(root, stems[prescans[0]], stems[finals[0]], result));
                else foreach (var s in test) Add(Import(root, IsFinal(s) ? null : stems[s], IsFinal(s) ? stems[s] : null, result));
            }
            void Add(EmissionsTemplate? t)
            {
                if (t is null) return;
                if (t.Name.Length == 0) t.Name = Path.GetFileName(folder.Key); // a set-up named only "final"
                made.Add((t, relativeFolder));
            }
        }
        // two tests with one name in different folders ("3m\RE Class B", "10m\RE Class B"): each gets a name with its folder, so that the program loses neither
        foreach (var clash in made.GroupBy(m => m.Template.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            foreach (var (t, f) in clash)
            {
                var was = t.Name;
                t.Name = $"{was} ({f})";
                result.Note($"templates: '{was}' is the name of {clash.Count()} tests — this one, from {f}, is named '{t.Name}'");
            }
    }

    /// <summary>One TDK test (its prescan set-up, the set-up of its finals, or the two) as a template, or the reason that it is not a template.</summary>
    public static EmissionsTemplate? Import(string root, string? prescanFile, string? finalFile, TdkImportResult result)
    {
        var main = prescanFile ?? finalFile ?? throw new ArgumentException("no set-up given");
        var relative = Path.GetRelativePath(root, main) + (prescanFile is not null && finalFile is not null ? $" (+ {Path.GetFileName(finalFile)})" : "");
        TdkSetup? scan = null, fin = null;
        try
        {
            if (prescanFile is not null) scan = TdkSetupFile.Read(File.ReadAllBytes(prescanFile));
            if (finalFile is not null) fin = TdkSetupFile.Read(File.ReadAllBytes(finalFile));
        }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException or ArgumentException or IndexOutOfRangeException)
        {
            result.TemplatesRefused++;
            result.Note($"templates: REFUSED {relative}: {ex.Message}");
            return null;
        }
        var source = scan ?? fin!;
        var name = TestName(Path.GetFileNameWithoutExtension(main).Trim());
        if (!source.Ranges.Any(r => r.Files.Any(f => f.EndsWith(".trf", StringComparison.OrdinalIgnoreCase))))
        {
            result.Note($"templates: not imported {relative}: no range has an antenna factor (.trf) — not a radiated-emissions test (conducted, site attenuation, a calibration …)");
            return null;
        }

        var notes = new List<string>(source.ReadNotes);
        if (fin is not null && !ReferenceEquals(fin, source)) notes.AddRange(fin.ReadNotes.Select(n => "finals' set-up: " + n));
        var scanLimit = Stem(source.LimitFiles.FirstOrDefault() ?? "");
        var template = new EmissionsTemplate { Name = name, Standard = scanLimit };
        var limitOf = (fin ?? source).LimitFiles.Select(Stem).ToList();

        for (var k = 0; k < source.Ranges.Count; k++)
        {
            var r = source.Ranges[k];
            var band = new EmissionsBand
            {
                Name = BandName(r.StartHz, r.StopHz),
                StartHz = r.StartHz,
                StopHz = r.StopHz,
                ScanType = EmissionsScanType.Analyzer,
                SweepCount = Math.Max(1, r.Sweeps),
                ScanLimitName = scanLimit,
            };
            var label = band.Name;
            if (TdkSetupFile.Hz(r.Rbw) is { } rbw) band.RbwHz = rbw;
            else
            {
                band.RbwHz = CisprRbw(r.StartHz);
                notes.Add($"{label}: TDK's RBW is {r.Rbw} — set to the CISPR bandwidth for the band ({band.RbwHz / 1e3:G6} kHz)");
            }
            band.VbwHz = TdkSetupFile.Hz(r.Vbw) ?? 0;
            band.SweepTimeS = TdkSetupFile.Seconds(r.SweepTime) ?? 0;
            // the step methods of TDK (decoded with the FreqStepMethod of the reports): 0 linear, 2 a frequency file, 3 the peaks
            // of the last prescan (.pkd: how its finals step). The program keeps the linear step with every one of them
            if (r.StepHz > 0) band.StepHz = r.StepHz;
            else
            {
                band.StepHz = band.RbwHz / 2;
                notes.Add($"{label}: no step in TDK's set-up — the step is half the RBW ({band.StepHz / 1e3:G6} kHz)");
            }
            // an analyzer sweep has at most 40,001 points: the site verifications of TDK keep a 50 Hz step (19.4 million points
            // for 30 MHz–1 GHz), and it is not possible that its analyzer swept that — the program increases the step to the
            // smallest step that the receiver sweeps, and says so
            if ((band.StopHz - band.StartHz) / band.StepHz + 1 > EmissionsPlan.MaxScanPoints)
            {
                var was = band.StepHz;
                band.StepHz = Math.Ceiling((band.StopHz - band.StartHz) / (EmissionsPlan.MaxScanPoints - 1) / 1e3) * 1e3;
                notes.Add($"{label}: TDK's step of {was / 1e3:G6} kHz would be {(band.StopHz - band.StartHz) / was + 1:N0} points; the analyzer sweeps at most " +
                          $"{EmissionsPlan.MaxScanPoints:N0} — the step is {band.StepHz / 1e3:G6} kHz (check it against what TDK's runs show)");
            }
            if (r.StepMethod == 2)
                notes.Add($"{label}: TDK measures a list of frequencies from a file here; Caffeinated EMC scans the range at the {band.StepHz / 1e3:G6} kHz step");
            // the detector of the prescan (the prescans of TDK: PEAK)
            if (scan is not null && Detector(r.Detectors.FirstOrDefault() ?? "PEAK") is { } scanDetector) band.ScanDetector = scanDetector;
            else if (scan is not null) notes.Add($"{label}: TDK's prescan detector {r.Detectors.FirstOrDefault()} has no Caffeinated EMC equivalent — the scan uses peak");
            if (scan is not null && r.Detectors.Count > 1)
                notes.Add($"{label}: TDK's prescan also traces {string.Join(", ", r.Detectors.Skip(1))} — Caffeinated EMC's prescan has one detector ({r.Detectors[0]})");

            // the tables, by the names that Import TDK gives them (the file name without its extension)
            var antenna = r.Files.Where(f => f.EndsWith(".trf", StringComparison.OrdinalIgnoreCase)).ToList();
            band.AntennaFactor = antenna.Count > 0 ? Stem(antenna[0]) : "";
            if (antenna.Count > 1) notes.Add($"{label}: TDK names {antenna.Count} antenna factor files — the first ({Stem(antenna[0])}) is used");
            // cables, preamps and filters (the response of a filter is its insertion loss, imported as a filter-loss table)
            band.Factors.AddRange(r.Files.Where(f => f.EndsWith(".clf", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".pag", StringComparison.OrdinalIgnoreCase) ||
                                                     f.EndsWith(".flr", StringComparison.OrdinalIgnoreCase)).Select(Stem).Distinct());
            foreach (var other in r.Files.Where(f => f.EndsWith(".fac", StringComparison.OrdinalIgnoreCase)))
                notes.Add($"{label}: TDK corrects this range with {Path.GetFileName(other)}, an amplitude response Caffeinated EMC does not import (whether it is a gain or a loss is not pinned) — " +
                          "the readings miss it until it is added as a cable or preamp table");
            // the coupling and bandwidth type are part of the input choice of TDK ("1, EMI, DC"): DC below 30 MHz in its loop-antenna tests
            if (r.Input.Contains("DC", StringComparison.Ordinal)) band.InputCoupling = EmissionsInputCoupling.Dc;
            if (r.Input.Contains("MIL", StringComparison.Ordinal) || r.Input.Contains("3 dB", StringComparison.Ordinal))
                notes.Add($"{label}: TDK's input choice is {r.Input} — MIL-STD or 3 dB bandwidths; Caffeinated EMC measures with the CISPR (6 dB) bandwidths");
            // the finals: the range with the same start and stop in the set-up of the finals, and each of its detectors with the final limit that names it
            var fr = fin?.Ranges.FirstOrDefault(x => Math.Abs(x.StartHz - r.StartHz) <= 1 && Math.Abs(x.StopHz - r.StopHz) <= 1);
            if (fin is not null && fr is null)
                notes.Add($"{label}: the finals' set-up has no range {band.Name} — no finals taken for it; add them in the editor");
            // the input, as TDK has it: the 30 MHz–1 GHz ranges of the 10 m chamber run on Input 2 (20 of 30 decoded runs)
            if (r.OnInputTwo || (fr?.OnInputTwo ?? false))
            {
                band.RfInput = 2;
                notes.Add($"{label}: TDK measures this range on the receiver's RF Input 2 ({(r.OnInputTwo ? r.Input : fr!.Input)}) — the band is set to RF Input 2 too");
                if (fr is not null && fr.OnInputTwo != r.OnInputTwo)
                    notes.Add($"{label}: TDK's prescan is on {r.Input} and its finals on {fr.Input} — Caffeinated EMC measures both on RF Input 2; check which the cable is on");
            }
            if (fr is not null)
            {
                var dwell = TdkSetupFile.Seconds(fr.FinalTime);
                if (dwell is not { } dw || dw < 0.01)
                {
                    notes.Add($"{label}: TDK's final measurement time is {fr.FinalTime} — the finals dwell 1 s (Caffeinated EMC's default)");
                    dwell = 1;
                }
                foreach (var d in fr.Detectors)
                {
                    if (Detector(d) is not { } detector)
                    {
                        notes.Add($"{label}: TDK's final detector {d} has no Caffeinated EMC equivalent (Caffeinated EMC measures peak, quasi-peak and CISPR average) — left out");
                        continue;
                    }
                    var limit = LimitFor(d, limitOf);
                    if (limit.Length == 0) notes.Add($"{label}: no final limit names the {d} detector — {d} is judged against {limitOf.FirstOrDefault() ?? "(none)"}; check it");
                    band.Finals.Add(new EmissionsFinal { Detector = detector, LimitName = limit.Length > 0 ? limit : limitOf.FirstOrDefault() ?? "", DwellS = dwell.Value });
                }
            }
            template.Bands.Add(band);
        }
        if (fin is null) notes.Add("no finals' set-up (\"… final.set\") beside it: the bands have no finals — add them in the editor");
        if (scan is null) notes.Add("no prescan set-up beside this finals' set-up: the scan settings are the finals' (TDK's finals sweep once)");
        notes.Add("not in a TDK set-up, so Caffeinated EMC's defaults: input attenuation 10 dB and the receiver's internal preamp off (TDK keeps both in its analyzer states)");
        Positions(template, scan, fin, notes);

        var finalsFrom = finalFile is not null ? $" and {Path.GetFileName(finalFile)}" : "";
        template.Description = string.Join("\n", new[]
        {
            source.Notes,
            $"Imported from TDK Emissions Lab ({source.Version}): {Path.GetFileName(main)}{finalsFrom}, {DateTime.Now:yyyy-MM-dd}. Review before running:",
        }.Where(s => s.Length > 0).Concat(notes.Select(n => "• " + n)));
        result.Templates.Add(template);
        result.Note($"template '{template.Name}' from {relative}: {template.Bands.Count} band(s), {template.Bands.Sum(b => b.Finals.Count)} final(s)" +
                    (notes.Count > 0 ? "; " + string.Join("; ", notes) : ""));
        return template;
    }

    /// <summary>
    /// The positions of the prescan from the mast and turntable of TDK (range: stepped, continuous: on the move, fixed: one
    /// position), with one motion for the two axes as Caffeinated EMC has it. And, where the finals of TDK move the positioner
    /// continuously, the finals maximised automatically in the ranges of TDK. The limits of the positioner include the
    /// positions of the prescan and the sweeps of the finals. The notes say every choice, after the motion is decided.
    /// </summary>
    private static void Positions(EmissionsTemplate template, TdkSetup? scan, TdkSetup? fin, List<string> notes)
    {
        // the heights of TDK as they are (the masts of the lab travel 1-5.6 m; the travel of the station is the limit for a run, 2026-11-04): the program clamps nothing to 1-4 m
        static double Mast(double m) => m;
        var heights = new List<double>();
        var angles = new List<double>();
        var t = scan?.Tower;
        var tt = scan?.Turntable is { StopDeg: var stop, StartDeg: var start } tr && stop > start ? tr : null;
        if (t is not null)
        {
            var low = Math.Min(t.LowHorizontalM, t.LowVerticalM);
            switch (t.Method)
            {
                case "Range" when t.StepM > 0:
                    for (var h = low; h <= t.HighM + 1e-6 && heights.Count < 40; h += t.StepM) heights.Add(Math.Round(Mast(h), 3));
                    if (low + 40 * t.StepM <= t.HighM) notes.Add($"TDK steps the mast by {Num(t.StepM)} m: the first 40 heights are the prescan positions");
                    break;
                case "Continuous":
                    heights.AddRange(new[] { Mast(low), Mast(t.HighM) });
                    break;
                default: // fixed, a range with no step, or a method not found: the fixed height of TDK
                    heights.Add(Mast(t.PositionM));
                    break;
            }
        }
        if (tt is not null)
            switch (tt.Method)
            {
                case "Range" when tt.StepDeg > 0:
                    for (var a = tt.StartDeg; a <= tt.StopDeg + 1e-6 && angles.Count < 72; a += tt.StepDeg)
                        if (!(Math.Abs(a - tt.StartDeg - 360) < 1e-6)) angles.Add(Math.Round(a, 3)); // 0 and 360 are one position (the manual of TDK)
                    break;
                case "Continuous":
                    angles.AddRange(new[] { tt.StartDeg, tt.StopDeg });
                    break;
                default:
                    angles.Add(Math.Clamp(tt.PositionDeg, tt.StartDeg, tt.StopDeg));
                    break;
            }
        if (heights.Count == 0 && angles.Count > 0) heights.Add(EmissionsPositionerLimits.MastFloorM); // the run turns the antenna at the mast: one height
        template.PrescanHeightsM = heights.Distinct().ToList();
        template.PrescanAnglesDeg = angles.Distinct().ToList();
        var mastOn = t?.Method == "Continuous";
        var tableOn = tt?.Method == "Continuous";
        template.PrescanMotion = (mastOn || tableOn) && template.PrescanPositions().Count >= 2 ? EmissionsPrescanMotion.Continuous : EmissionsPrescanMotion.Positions;
        var moves = template.PrescanMotion == EmissionsPrescanMotion.Continuous;
        if (t is not null)
            notes.Add($"TDK's mast: {(t.Method.Length > 0 ? t.Method.ToLowerInvariant() : "method not found")}, {Num(t.LowHorizontalM)}–{Num(t.HighM)} m (vertical from {Num(t.LowVerticalM)} m), " +
                      $"step {Num(t.StepM)} m, fixed position {Num(t.PositionM)} m" +
                      (t.Method == "Range" && t.StepM <= 0 ? " (a range with no step: its fixed position taken)" : "") +
                      (template.PrescanHeightsM.Count == 1 ? $" — the prescan holds the mast at {Num(template.PrescanHeightsM[0])} m"
                       : template.PrescanHeightsM.Count > 1 ? $" — the prescan {(moves ? "moves" : "steps")} the mast through {string.Join(", ", template.PrescanHeightsM.Select(Num))} m" : "") +
                      (t.HighM > EmissionsPositionerLimits.MastCeilingM + 1e-6 || Math.Min(t.LowHorizontalM, t.LowVerticalM) < EmissionsPositionerLimits.MastFloorM - 1e-6
                          ? " (beyond the 1–4 m the standards scan: the station's mast must travel it — the Positioner tab's Channels)" : ""));
        if (tt is not null)
            notes.Add($"TDK's turntable: {tt.Method.ToLowerInvariant()}, {Num(tt.StartDeg)}–{Num(tt.StopDeg)}°" +
                      (tt.Method == "Range" ? tt.StepDeg > 0 ? $" by {Num(tt.StepDeg)}°" : " with no step (its fixed position taken)" : "") +
                      (template.PrescanAnglesDeg.Count == 1 ? $" — the prescan holds it at {Num(template.PrescanAnglesDeg[0])}°"
                       : template.PrescanAnglesDeg.Count > 1 ? $" — the prescan {(moves ? "turns" : "steps")} it through {string.Join(", ", template.PrescanAnglesDeg.Select(Num))}°" : "") +
                      " (TDK's reports never record the turntable: read from the set-up, check it)");
        else if (scan is null)
            notes.Add("no prescan set-up: no prescan positions — set them in the editor");
        else if (scan.TurntableMethod is { Length: > 0 } method)
            notes.Add($"TDK's turntable: {method.ToLowerInvariant()}, its angles not readable — set the prescan's turntable angles in the editor");
        // one axis on the move, the other through several positions: Caffeinated EMC moves the two (an axis held at a single position is not a conflict)
        if (t is not null && tt is not null && mastOn != tableOn && (mastOn ? template.PrescanAnglesDeg.Count : template.PrescanHeightsM.Count) > 1)
            notes.Add($"TDK {(mastOn ? "moves the mast continuously and steps the turntable" : "steps the mast and turns the turntable continuously")}; Caffeinated EMC has one motion for both: the prescan is on the move through every height and angle");

        // the limits: the positions of the prescan …
        var limits = new EmissionsPositionerLimits();
        if (template.PrescanAnglesDeg.Count > 0 && tt is not null) (limits.TurntableMinDeg, limits.TurntableMaxDeg) = (tt.StartDeg, tt.StopDeg);
        // … and, where the finals of TDK move the positioner continuously, their sweeps — the run of the template also maximises each final in that way
        if (fin is not null && (fin.Tower is { Method: "Continuous" } || fin.Turntable is { Method: "Continuous" }))
        {
            template.AutoMaximiseFinals = true;
            template.MaximiseEachFinal = false;
            if (fin.Turntable is { Method: "Continuous" } ft)
            {
                if (ft.StopDeg > ft.StartDeg)
                    (limits.TurntableMinDeg, limits.TurntableMaxDeg) = (Math.Min(ft.StartDeg, limits.TurntableMinDeg ?? ft.StartDeg), Math.Max(ft.StopDeg, limits.TurntableMaxDeg ?? ft.StopDeg));
                else notes.Add("TDK's finals turn the turntable continuously, its range not readable — set the turntable range in the editor (Station names, limits and speeds)");
            }
            if (fin.Tower is { Method: "Continuous" } fm)
            {
                double lo = Mast(Math.Min(fm.LowHorizontalM, fm.LowVerticalM)), hi = Mast(fm.HighM);
                if (template.PrescanHeightsM.Count > 0) (lo, hi) = (Math.Min(lo, template.PrescanHeightsM.Min()), Math.Max(hi, template.PrescanHeightsM.Max()));
                if (lo < hi) (limits.MastMinM, limits.MastMaxM) = (lo, hi);
                else notes.Add($"TDK's finals' mast range ({Num(fm.LowHorizontalM)}–{Num(fm.HighM)} m) is no range: 1–4 m kept");
            }
            notes.Add($"TDK's finals maximise each emission by moving the positioner themselves: the template does too (Maximise automatically: the {AutoText(template, limits)}), without the operator's prompt — tick 'Maximise each final' for it");
        }
        // prescan heights outside the 1–4 m default increase the mast range of the template to include them (the plan refuses a height outside it)
        if (template.PrescanHeightsM.Count > 0)
            (limits.MastMinM, limits.MastMaxM) = (Math.Min(limits.MastMinM, template.PrescanHeightsM.Min()), Math.Max(limits.MastMaxM, template.PrescanHeightsM.Max()));
        if (limits.TurntableMinDeg is not null || limits.MastMinM != EmissionsPositionerLimits.MastFloorM || limits.MastMaxM != EmissionsPositionerLimits.MastCeilingM)
            template.Positioner = limits;
    }

    /// <summary>What the automatic maximisation will sweep with these limits (the limits of the template itself are set after that).</summary>
    private static string AutoText(EmissionsTemplate t, EmissionsPositionerLimits limits)
    {
        var was = t.Positioner;
        t.Positioner = limits;
        try { return EmissionsPlan.DescribeAutoMaximise(t); }
        finally { t.Positioner = was; }
    }

    /// <summary>The detector names of TDK changed to the names of Caffeinated EMC (PEAK, QP, CISPR AVG, AVG, RMS, CISPR RMS); null for a name that it does not know.</summary>
    public static EmissionsDetector? Detector(string tdk) => tdk.Trim().ToUpperInvariant() switch
    {
        "PEAK" => EmissionsDetector.Peak,
        "QP" => EmissionsDetector.QuasiPeak,
        "CISPR AVG" => EmissionsDetector.CisprAverage,
        "AVG" => EmissionsDetector.Average,
        "RMS" => EmissionsDetector.Rms,
        "CISPR RMS" => EmissionsDetector.CisprRms,
        _ => null,
    };

    /// <summary>The final limit that names a detector: "PK"/"Peak" for peak, "Avg"/"Average" for the averages, "QP"/"QPK"/"Quasi" for quasi-peak; the only limit if there is only one; "" if none names it.</summary>
    public static string LimitFor(string detector, IReadOnlyList<string> limits)
    {
        if (limits.Count == 1) return limits[0];
        var words = detector.Trim().ToUpperInvariant() switch
        {
            "PEAK" => new[] { "PK", "PEAK" },
            "QP" => new[] { "QP", "QPK", "QUASI" },
            "CISPR AVG" or "AVG" => new[] { "AVG", "AVERAGE", "AV" },
            "RMS" or "CISPR RMS" => new[] { "RMS" },
            _ => Array.Empty<string>(),
        };
        return limits.FirstOrDefault(l => Regex.Split(l.ToUpperInvariant(), @"[^A-Z0-9]+").Any(w => words.Contains(w))) ?? "";
    }

    /// <summary>"1 - 3.6 GHz", "30 MHz - 1 GHz", "150 kHz - 30 MHz": as the lab names its bands.</summary>
    public static string BandName(double startHz, double stopHz)
    {
        static (double, string) U(double hz) => hz >= 1e9 ? (hz / 1e9, "GHz") : hz >= 1e6 ? (hz / 1e6, "MHz") : (hz / 1e3, "kHz");
        var (a, ua) = U(startHz);
        var (b, ub) = U(stopHz);
        return ua == ub ? $"{Num(a)} - {Num(b)} {ub}" : $"{Num(a)} {ua} - {Num(b)} {ub}";
    }

    /// <summary>The CISPR 16-1-1 bandwidth for a band that starts at <paramref name="hz"/>.</summary>
    private static double CisprRbw(double hz) => hz < 150e3 ? 200 : hz < 30e6 ? 9e3 : hz < 1e9 ? 120e3 : 1e6;

    /// <summary>The file name of a TDK path without its extension: the name that Import TDK gives the table.</summary>
    public static string Stem(string path) => path.Length == 0 ? "" : Path.GetFileNameWithoutExtension(path.Replace('/', '\\').Split('\\').Last()).Trim();

    private static string Num(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
}
