using System.Globalization;
using System.Text;
using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.SelfTest;

/// <summary>
/// caffeinated-selftest --validate [folder]: the software validation record (ISO/IEC 17025 7.11.2 —
/// software validated for functionality before use, and again after a change). It is a fixed set of
/// checks. A person can calculate their expected values by hand from the physics and the standards.
/// The checks run against the virtual bench and the shipped data. The program prints them as a table
/// and writes them to validation-&lt;version&gt;-&lt;stamp&gt;.txt. Run it again for every release; the file
/// goes in the validation file, adjacent to the SHA-256 of the release. It uses the same code that
/// the rack runs.
/// </summary>
public static class ValidationCommand
{
    public sealed record Check(string Area, string Name, string Expected, string Actual, bool Ok);

    public static int Run(string outDir)
    {
        var checks = RunChecksAsync().GetAwaiter().GetResult();
        var text = Render(checks);
        Console.Write(text);
        try
        {
            Directory.CreateDirectory(outDir);
            var safeVersion = CaffeinatedDataLayout.SafeFile(SoftwareIdentity.Version.Split('+')[0]);
            var path = Path.Combine(outDir, $"validation-{safeVersion}-{DateTime.Now:yyyyMMdd-HHmm}.txt");
            File.WriteAllText(path, text, new UTF8Encoding(false));
            Console.WriteLine($"The program wrote the validation record: {path}");
        }
        catch (Exception ex)
        {
            // the record IS the deliverable: checks that passed, with no file written, are not a validation record
            Console.WriteLine($"The program could NOT write the validation record: {ex.Message}");
            return checks.All(c => c.Ok) ? 2 : 1;
        }
        return checks.All(c => c.Ok) ? 0 : 1;
    }

    public static string Render(IReadOnlyList<Check> checks)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine("Caffeinated EMC software validation record");
        sb.AppendLine($"Software      {SoftwareIdentity.Version} (build tree {SoftwareIdentity.BuildState}; " +
                      $"{(SoftwareIdentity.IsRelease(SoftwareIdentity.Version) ? "RELEASE build" : "NOT a release build")})");
        sb.AppendLine($"Run           {DateTime.Now.ToString("yyyy-MM-dd HH:mm", inv)} local by {Environment.UserName}@{Environment.MachineName}");
        sb.AppendLine("What this is  every check below has an expected value derivable by hand (the physics of the");
        sb.AppendLine("              virtual bench, the arithmetic of the standards, a worked uniformity case); the actual");
        sb.AppendLine("              value comes from the same code that drives the rack. A FAIL means the software does");
        sb.AppendLine("              not do what the validation plan says it does.");
        sb.AppendLine();
        foreach (var c in checks)
            sb.AppendLine($"{(c.Ok ? "[ OK ]" : "[FAIL]")} {c.Area,-11} {c.Name,-58} expected {c.Expected,-26} actual {c.Actual}");
        sb.AppendLine();
        var failed = checks.Count(c => !c.Ok);
        sb.AppendLine(failed == 0 ? $"All {checks.Count} checks passed." : $"{failed} of {checks.Count} checks FAILED.");
        return sb.ToString();
    }

    public static async Task<List<Check>> RunChecksAsync()
    {
        var inv = CultureInfo.InvariantCulture;
        var c = new List<Check>();
        string F(double v) => v.ToString("0.###", inv);
        void Num(string area, string name, double expected, double actual, double tol, string unit = "") =>
            c.Add(new Check(area, name, F(expected) + unit, F(actual) + unit, Math.Abs(expected - actual) <= tol));
        void Yes(string area, string name, bool ok, string expected, string actual) =>
            c.Add(new Check(area, name, expected, actual, ok));

        // ── identity ──
        c.Add(new Check("identity", "software version", "recorded", SoftwareIdentity.Version, true));
        Yes("identity", "release build (tagged, clean tree)", SoftwareIdentity.IsRelease(SoftwareIdentity.Version),
            "yes", SoftwareIdentity.IsRelease(SoftwareIdentity.Version) ? "yes" : $"no ({SoftwareIdentity.BuildState} tree)");

        // ── RF arithmetic ──
        Num("rf", "0 dBm is 1 mW", 0.001, Rf.DbmToW(0), 1e-12, " W");
        Num("rf", "30 dBm is 1 W", 1.0, Rf.DbmToW(30), 1e-12, " W");
        Num("rf", "123.457 W is 50.915 dBm", 50.915, Rf.WToDbm(123.457), 0.001, " dBm");
        Num("rf", "80 % AM peak power factor (1+m)^2", 3.24, Rf.AmPeakPowerFactor(80), 1e-9);
        Num("rf", "80 % AM peak headroom, carrier held (IEC 61000-4-3)", 5.105, Rf.AmPeakHeadroomDb(80), 0.001, " dB");
        Num("rf", "80 % AM carrier offset, constant peak (ISO 11452-1)", -5.105, Rf.AmPeakConservingOffsetDb(80), 0.001, " dB");
        Num("rf", "pulse duty 577 us / 4600 us", 12.543, Modulation.Iso11452Pulse().PulseDutyCycle * 100, 0.001, " %");
        Yes("rf", "modulation presets describe themselves",
            Modulation.Iec61000_4_3().Describe() == "AM 80 % 1 kHz" && Modulation.Iso11452Am().Describe().Contains("peak-conserving") &&
            Modulation.Iso11452Pulse().Describe().Contains("217") && Modulation.Cw().Describe() == "CW",
            "AM 80 % 1 kHz / peak-conserving / 217 Hz / CW",
            $"{Modulation.Iec61000_4_3().Describe()} / {Modulation.Iso11452Am().Describe()} / {Modulation.Iso11452Pulse().Describe()} / {Modulation.Cw().Describe()}");

        // ── the virtual bench: field k = 0.9 V/m per sqrt(W), amplifier gain 45 dB ──
        // for 10 V/m, (10/0.9)^2 = 123.457 W forward = 50.915 dBm is necessary, thus 5.915 dBm of drive
        {
            var w = new World();
            Num("bench", "10 V/m needs 123.457 W forward (k = 0.9 V/m per sqrt W)", 123.457, w.ForwardW, 0.001, " W");
            Num("bench", "which is 5.915 dBm of drive through 45 dB of gain", 5.915, w.DriveDbm, 0.001, " dBm");

            // calibration: the leveling loop must find that drive at every frequency from the probe alone
            var cal = await new CalibrationRunner(w.NewGenerator(), w.NewMeter(), w.NewProbe(), w.Setup, maxDriveDbm: 15)
                .RunAsync(FrequencyList.LogSteps("val", 80e6, 100e6, 5), 10.0, "VAL-CAL", "000003");
            Yes("calibrate", "closed-loop level setting completes at 6 frequencies", cal.Complete && cal.Table.Points.Count == 6,
                "complete, 6 points", $"{(cal.Complete ? "complete" : "INCOMPLETE")}, {cal.Table.Points.Count} points");
            var worstLevel = cal.Table.Points.Select(p => Math.Abs(p.GeneratorLevelDbm - w.DriveDbm)).DefaultIfEmpty(99).Max();
            Num("calibrate", "levels found within 0.2 dB of 5.915 dBm (worst deviation)", 0, worstLevel, 0.2, " dB");
            var worstField = cal.Table.Points.Select(p => Math.Abs((p.AchievedLevel ?? 0) - 10)).DefaultIfEmpty(99).Max();
            Num("calibrate", "field achieved within 0.2 V/m of 10 V/m (worst deviation)", 0, worstField, 0.2, " V/m");
            var worstDrop = cal.Table.Points.Select(p => Math.Abs((p.SaturationDropDb ?? 99) - 5.1)).DefaultIfEmpty(99).Max();
            Num("calibrate", "saturation check (IEC 61000-4-3 6.3.2 step 5): -5.1 dB of drive drops forward power 5.1 dB (worst deviation)",
                0, worstDrop, 0.1, " dB");
            Yes("calibrate", "calibration is CW and leaves the generator RF off", !w.Bench.AmOn && !w.Bench.RfOn, "AM off, RF off",
                $"AM {(w.Bench.AmOn ? "ON" : "off")}, RF {(w.Bench.RfOn ? "ON" : "off")}");
        }

        // playback: the substitution method replays the cal's drive and expects the cal's forward power
        {
            var w = new World();
            var plan = w.BuildPlan();
            Yes("playback", "plan runnable, one point per calibrated frequency", plan.IsRunnable && plan.Points.Count == w.Cal.Points.Count,
                $"runnable, {w.Cal.Points.Count} points", $"{(plan.IsRunnable ? "runnable" : "REFUSED")}, {plan.Points.Count} points");
            Num("playback", "AM held: planned peak = 3.24 x CW forward", w.ForwardW * 3.24, plan.Points[0].PeakForwardW, 0.01, " W");
            var s = await w.Runner().RunAsync(plan, new TestSession { Operator = "validation" });
            Yes("playback", "run completes, every point Pass", s.Outcome == "completed" && s.Points.All(p => p.Verdict == PointVerdict.Pass),
                "completed, all Pass", $"{s.Outcome}, {s.Points.Count(p => p.Verdict == PointVerdict.Pass)} of {s.Points.Count} Pass");
            var worstFwd = s.Points.Select(p => Math.Abs(10 * Math.Log10(p.MeasuredForwardW / p.ExpectedForwardW))).DefaultIfEmpty(99).Max();
            Num("playback", "CW forward power verified against the cal (worst deviation)", 0, worstFwd, 0.01, " dB");
            var log = w.Bench.GetInstrument("gen").CommandLog;
            Yes("playback", "each point: AM off, set, RF on, verify, AM on for the dwell",
                log.IndexOf("AM:STAT OFF") < log.IndexOf("OUTP ON") && log.IndexOf("OUTP ON") < log.IndexOf("AM:STAT ON") &&
                log.Count(x => x == "AM:STAT ON") == s.Points.Count,
                "in that order, once per point", $"{log.Count(x => x == "AM:STAT ON")} dwells modulated");
            Yes("playback", "field witness read at every point", s.Points.All(p => p.FieldVm is { } f && Math.Abs(f - 10) < 0.05),
                "10 V/m at every point", $"{s.Points.Count(p => p.FieldVm is { } f && Math.Abs(f - 10) < 0.05)} of {s.Points.Count}");
            Yes("playback", "generator left benign: RF off, level parked, AM off", !w.Bench.RfOn && !w.Bench.AmOn && w.Bench.LevelDbm <= -50,
                "RF off, <= -50 dBm, AM off", $"RF {(w.Bench.RfOn ? "ON" : "off")}, {F(w.Bench.LevelDbm)} dBm, AM {(w.Bench.AmOn ? "ON" : "off")}");
            Yes("record", "session records the signal per point and the accepted readiness issues",
                s.Points.All(p => p.Modulation == "AM 80 % 1 kHz") && s.PlanIssues.Count == plan.Issues.Count,
                "AM 80 % 1 kHz, issues copied", $"{s.Points.FirstOrDefault()?.Modulation}, {s.PlanIssues.Count} issue(s)");
        }

        // Annex D linearity (S-3): a replayed 3 V/m test on the 18 V/m table runs 15.6 dB below E_L. The plan refuses
        // it until a linearity check shows that the amplifier is linear from 3.4 to 36 W. The check on the linear
        // virtual amplifier passes within ±1 dB, and an amplifier that saturates fails the check
        {
            var w = new World();
            w.Template.TargetValue = 3.0;
            w.Template.Levelling = PlaybackLevelling.GeneratorLevel;
            var refused = w.BuildPlan();
            Yes("linearity", "a replayed test 15.6 dB below E_L is refused without a linearity record",
                !refused.IsRunnable && refused.Issues.Any(i => i.Message.Contains(SweepPlanBuilder.LinearityGapMarker)),
                "refused (Annex D)", refused.IsRunnable ? "RUNNABLE" : "refused");
            var check = await w.Linearity().RunAsync(refused);
            var record = check.Records.FirstOrDefault();
            Yes("linearity", "the check on a linear amplifier passes at 3 frequencies within ±1 dB",
                record is { Passed: true } && record.Frequencies.Count == 3, "passed, 3 frequencies",
                record is null ? check.Outcome : record.Summary);
            w.LinearityRecords.Add(record!);
            Yes("linearity", "with that record the test plans", w.BuildPlan().IsRunnable, "runnable", w.BuildPlan().IsRunnable ? "runnable" : "REFUSED");
            var s = new World();
            s.Template.TargetValue = 3.0;
            s.Template.Levelling = PlaybackLevelling.GeneratorLevel;
            s.Bench.AmpSaturationW = 30;
            var bad = (await s.Linearity().RunAsync(s.BuildPlan())).Records.FirstOrDefault();
            Yes("linearity", "a saturating amplifier (30 W) fails the check", bad is { Passed: false }, "failed", bad?.Summary ?? "no record");
        }

        // substitution on forward power (S-1): the chain has 1.5 dB more gain than on cal day. The run levels it
        // back to the recorded forward power with 1.5 dB less drive. The replay choice does not level it, but shows the drift
        {
            var w = new World(ampMaxForwardW: 2000);   // the AM peak of the chain with more gain stays below the rating: the margins are the subject
            w.Bench.AmpGainDb += 1.5;
            var s = await w.Runner().RunAsync(w.BuildPlan(), new TestSession { Operator = "validation" });
            var worst = s.Points.Select(p => Math.Abs(10 * Math.Log10(p.MeasuredForwardW / w.ForwardW))).DefaultIfEmpty(99).Max();
            Num("substitution", "forward power levelled back to the cal's with the chain +1.5 dB (worst deviation)", 0, worst, 0.2, " dB");
            var drive = s.Points.Select(p => p.SetLevelDbm - w.DriveDbm).DefaultIfEmpty(0).Average();
            Num("substitution", "drive used recorded: 1.5 dB below the calibrated drive", -1.5, drive, 0.2, " dB");
            var r = new World(ampMaxForwardW: 2000);
            r.Bench.AmpGainDb += 1.5;
            r.Template.Levelling = PlaybackLevelling.GeneratorLevel;
            var replay = await r.Runner().RunAsync(r.BuildPlan(), new TestSession { Operator = "validation" });
            Yes("substitution", "replay by choice keeps the calibrated drive and shows the drift as Degraded",
                replay.Points.All(p => p.Verdict == PointVerdict.Degraded && Math.Abs(p.SetLevelDbm - r.DriveDbm) < 1e-6),
                "all Degraded at the calibrated drive", $"{replay.Points.Count(p => p.Verdict == PointVerdict.Degraded)} of {replay.Points.Count} Degraded");
        }

        // scaling: a 3 V/m test against the 10 V/m cal runs 20 log(0.3) = -10.458 dB lower, 9 % of the power
        {
            var w = new World();
            w.Template.TargetValue = 3.0;
            var plan = w.BuildPlan();
            Num("scaling", "3 V/m against a 10 V/m cal: drive -10.458 dB", w.DriveDbm - 10.458, plan.Points[0].GeneratorLevelDbm, 0.001, " dBm");
            Num("scaling", "and 9 % of the forward power", w.ForwardW * 0.09, plan.Points[0].ExpectedForwardW, 0.01, " W");
            var s = await w.Runner().RunAsync(plan, new TestSession { Operator = "validation" });
            Yes("scaling", "the scaled run passes at the scaled power", s.Outcome == "completed" && s.Points.All(p => p.Verdict == PointVerdict.Pass),
                "completed, all Pass", $"{s.Outcome}, {s.Points.Count(p => p.Verdict == PointVerdict.Pass)} of {s.Points.Count} Pass");
            // above the 18 V/m at which the table was set, and not modulated. Thus the refusal can come only from the
            // scale-up guard (the plan also refuses a 12 V/m AM test, but because of the E_L / 1.8 rule: that line
            // passes also without the guard)
            w.Template.TargetValue = 20.0;
            w.Template.Modulation = new Modulation { Enabled = false };
            var up = w.BuildPlan();
            var guard = up.Issues.Any(i => i.Severity == IssueSeverity.Error && i.Message.Contains("scaling up would extrapolate"));
            Yes("scaling", "20 V/m CW against the 18 V/m level setting is refused: a table is never scaled up", !up.IsRunnable && guard, "refused",
                up.IsRunnable ? "ALLOWED" : guard ? "refused" : "refused, but not by the scale-up rule");
        }

        // ISO 11452-1 constant peak: the run verifies CW at the cal level, then the carrier decreases by 5.105 dB before AM
        {
            var w = new World();
            w.Template.Modulation = Modulation.Iso11452Am();
            var plan = w.BuildPlan();
            Num("iso11452", "peak-conserving: planned peak = CW forward (factor 1)", w.ForwardW, plan.Points[0].PeakForwardW, 0.001, " W");
            var s = await w.Runner().RunAsync(plan, new TestSession { Operator = "validation" });
            var log = w.Bench.GetInstrument("gen").CommandLog;
            var on = log.IndexOf("OUTP ON");
            var after = log.Skip(on).FirstOrDefault(x => x.StartsWith("POW "));
            var dropped = after is not null ? double.Parse(after[4..], inv) : double.NaN;
            Num("iso11452", "carrier during the dwell = cal level - 5.105 dB", w.DriveDbm - 5.105, dropped, 0.001, " dBm");
            Yes("iso11452", "CW check still made at the cal level, all Pass",
                s.Points.All(p => p.Verdict == PointVerdict.Pass && Math.Abs(p.SetLevelDbm - w.DriveDbm) < 1e-6), "yes",
                s.Points.All(p => p.Verdict == PointVerdict.Pass) ? "yes" : "NO");
        }

        // safety: the watchdog against an amplifier that changed after cal day
        {
            var w = new World();
            w.Bench.AmpGainDb += 5;   // 5 dB more gain than the cal: forward is then +5 dB over expectation (trip at +3)
            var s = await w.Runner().RunAsync(w.BuildPlan(), new TestSession { Operator = "validation" });
            Yes("safety", "forward +5 dB over expectation: RF off, run halted (trip at +3 dB)",
                s.Outcome == "halted-by-watchdog" && !w.Bench.RfOn && s.Events.Any(e => e.Type == "watchdog.RfOff"),
                "halted-by-watchdog, RF off", $"{s.Outcome}, RF {(w.Bench.RfOn ? "ON" : "off")}");
        }
        {
            var w = new World();
            w.Bench.AmpGainDb -= 8;   // 8 dB less gain: no field on the EUT (halt at -6 dB under expectation)
            var s = await w.Runner().RunAsync(w.BuildPlan(), new TestSession { Operator = "validation" });
            Yes("safety", "forward -8 dB under expectation: halted rather than a pass against no field",
                s.Outcome == "halted-by-watchdog" && !w.Bench.RfOn, "halted-by-watchdog, RF off", $"{s.Outcome}, RF {(w.Bench.RfOn ? "ON" : "off")}");
        }
        {
            var w = new World(ampMaxForwardW: 200);   // 123 W CW is satisfactory; the 400 W AM peak is not
            var plan = w.BuildPlan();
            Yes("safety", "400 W AM peak into a 200 W amplifier is refused before RF", !plan.IsRunnable &&
                plan.Issues.Any(i => i.Severity == IssueSeverity.Error && i.Message.Contains("exceeds amplifier rating")),
                "refused", plan.IsRunnable ? "ALLOWED" : "refused");
        }
        {
            var w = new World();
            w.Cal.ValidityDays = 30;
            w.Cal.PerformedAt = DateTimeOffset.UtcNow.AddDays(-40);
            Yes("safety", "a cal past its method's validity is refused", !w.BuildPlan().IsRunnable, "refused",
                w.BuildPlan().IsRunnable ? "ALLOWED" : "refused");
        }
        {
            var w = new World();
            w.Template.Margins.OverExpectationTripDb = 30;   // outside the permitted 1..10 dB
            Yes("safety", "a safety margin outside its bounds is refused, not clamped", !w.BuildPlan().IsRunnable, "refused",
                w.BuildPlan().IsRunnable ? "ALLOWED" : "refused");
        }

        // ── IEC 61000-4-3 uniform field: a worked case ──
        // Four positions at 100 MHz, 1 W forward each, that give 10, 12, 8 and 20 V/m. For 10 V/m, 1, 0.694,
        // 1.5625 and 0.25 W are necessary. Rule: 75 % of points within 0..+6 dB, the weakest kept
        // point sets the power. With the 1.5625 W of P03, P01 gives 12.5 V/m (+1.9 dB), P02 15 V/m
        // (+3.5 dB), P03 10 V/m and P04 25 V/m (+8 dB, outside): 3 of 4 kept, table power 1.5625 W,
        // drive 0 dBm + 10 log 1.5625 = +1.938 dBm.
        {
            var fields = new[] { 10.0, 12.0, 8.0, 20.0 };
            var positions = fields.Select((e, i) => new CalTable
            {
                Name = $"VAL · P{i + 1:00}", CalLevel = e, PerformedAt = DateTimeOffset.UtcNow,
                Points = { new CalPoint(100e6, 0.0, 1.0, 6.0, e) }
            }).ToList();
            var rule = new UniformityRule { WindowDb = 6, MinimumFraction = 0.75, Reference = CombineReference.WeakestKept };
            var r = UniformFieldCombiner.Combine(positions, 10.0, "VAL", rule);
            var row = r.Rows[0];
            Yes("uniformity", "75 %/6 dB rule keeps 3 of 4 and calls the frequency uniform", row.IsUniform && row.KeptCount == 3,
                "uniform, 3 kept", $"{(row.IsUniform ? "uniform" : "NOT uniform")}, {row.KeptCount} kept");
            Num("uniformity", "the weakest kept point (P03, 8 V/m) sets the power: 1.5625 W", 1.5625, row.ForwardW, 1e-6, " W");
            Num("uniformity", "drive for it: 0 dBm + 10 log 1.5625 = 1.938 dBm", 1.938, row.GeneratorLevelDbm, 0.001, " dBm");
            Yes("uniformity", "P04 (20 V/m, +8 dB) is the one excluded",
                row.Positions.Count(p => !p.Kept) == 1 && row.Positions.Single(p => !p.Kept).Position.EndsWith("P04"),
                "P04 out", string.Join(" ", row.Positions.Select(p => $"{p.Position}:{(p.Kept ? "in" : "out")}")));
            var all = UniformFieldCombiner.Combine(positions, 10.0, "VAL-ALL", UniformityRule.Iec61000_4_3(4));
            Yes("uniformity", "the 5-point-or-fewer rule (all points inside) calls the same data NOT uniform", !all.Rows[0].IsUniform,
                "not uniform", all.Rows[0].IsUniform ? "uniform" : "not uniform");
            var mean = UniformFieldCombiner.Combine(positions, 10.0, "VAL-MEAN", UniformityRule.None(CombineReference.MeanField));
            Num("uniformity", "ISO 11451-2 mean-of-probes reference: 1 / mean(1/sqrt P)^2 = 0.64 W", 0.64, mean.Rows[0].ForwardW, 1e-6, " W");
        }

        // ── shipped calibration methods ──
        {
            var dir = FindCalMethods();
            var presets = dir is null ? new List<CalibrationMethod>() : CalMethodLibrary.LoadFrom(dir, builtIn: true);
            Yes("presets", "six calibration methods ship and are sound", presets.Count == 6 && presets.All(p => p.Problems().Count == 0),
                "6 presets, 0 problems", dir is null ? "calmethods folder not found" : $"{presets.Count} presets, {presets.Sum(p => p.Problems().Count)} problem(s)");
            var five = presets.FirstOrDefault(p => p.Id == "iec-61000-4-3-ufa-min");
            Yes("presets", "IEC 61000-4-3 minimum area: 5 points, all within 6 dB, factor 1.8",
                five is { PositionCount: 5, LevelFactor: 1.8 } && five.Uniformity.MinimumFraction == 1.0 && five.Uniformity.WindowDb == 6,
                "5 / 1.0 / 6 dB / 1.8", five is null ? "missing" : $"{five.PositionCount} / {five.Uniformity.MinimumFraction} / {five.Uniformity.WindowDb} dB / {five.LevelFactor}");
            var iso = presets.FirstOrDefault(p => p.Id == "iso-11452-2-reference-point");
            Yes("presets", "ISO 11452-2 reference point: one position, factor 1, no linearity step",
                iso is { PositionCount: 1, LevelFactor: 1.0 } && !iso.Linearity.Enabled, "1 / 1 / off",
                iso is null ? "missing" : $"{iso.PositionCount} / {iso.LevelFactor} / {(iso.Linearity.Enabled ? "on" : "off")}");
        }

        // ── the session record ──
        {
            var root = Path.Combine(Path.GetTempPath(), "caffeinated-validate-" + Guid.NewGuid().ToString("N"));
            try
            {
                var w = new World();
                var plan = w.BuildPlan();
                var s = await w.Runner().RunAsync(plan, new TestSession { Operator = "validation" });
                var dir = SessionExport.Write(s, root, plan.Snapshot);
                var files = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(dir, f).Replace('\\', '/')).ToList();
                Yes("record", "session folder: json, csv, log, report, snapshot/, manifest",
                    files.Contains("session.json") && files.Contains("points.csv") && files.Contains("events.log") && files.Contains("report.html") &&
                    files.Contains("snapshot/template.json") && files.Any(f => f.StartsWith("snapshot/cal-")) && files.Contains("manifest.sha256"),
                    "all present", $"{files.Count} files");
                var ok = SessionIntegrity.Verify(dir);
                Yes("record", "manifest verifies the untouched record", ok.Ok, "verified", ok.Describe());
                File.AppendAllText(Path.Combine(dir, "points.csv"), "tampered\n");
                var bad = SessionIntegrity.Verify(dir);
                Yes("record", "an edited points.csv is detected", !bad.Ok && bad.Modified.Contains("points.csv"), "MODIFIED: points.csv", bad.Describe());
            }
            finally { try { Directory.Delete(root, true); } catch { /* temp */ } }
        }

        return c;
    }

    /// <summary>calmethods/ adjacent to the executable (the published folder), or, if not there, higher in the tree (a source checkout).</summary>
    private static string? FindCalMethods()
    {
        if (Directory.Exists(CalMethodLibrary.ShippedDirectory)) return CalMethodLibrary.ShippedDirectory;
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 7 && dir is not null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "calmethods");
            if (Directory.Exists(candidate) && Directory.EnumerateFiles(candidate, "*.calmethod.json").Any()) return candidate;
        }
        return null;
    }

    /// <summary>
    /// The validation bench: the virtual instruments with a cal table made to agree with the
    /// bench physics exactly (field 0.9 V/m per sqrt W, 45 dB gain). Thus an undisturbed playback
    /// passes every point, and a person can calculate every number by hand.
    /// </summary>
    private sealed class World
    {
        public VirtualBench Bench { get; } = new();
        public DeviceProfile Gen { get; }
        public DeviceProfile Meter { get; }
        public DeviceProfile Amp { get; }
        public DeviceProfile Probe { get; }
        public HardwareSetup Setup { get; }
        public CalTable Cal { get; }
        public TestTemplate Template { get; }
        public double ForwardW => Math.Pow(10.0 / Bench.FieldKPerSqrtW, 2);
        public double DriveDbm => Rf.WToDbm(ForwardW) - 45.0;
        private readonly double _ampMaxForwardW;

        public World(double ampMaxForwardW = 500)
        {
            _ampMaxForwardW = ampMaxForwardW;
            Gen = new DeviceProfile
            {
                Name = "VAL-GEN", Class = DeviceClass.Generator, Model = "SML03-SIM", SerialNumber = "000001", TransportUri = "virtual://gen",
                Limits = new SafetyLimits { MaxDriveDbm = 15 },
                Quirks = { ["settleMs"] = "0", ["drainErrorQueueOnConnect"] = "true", ["pulseModulator"] = "true" }
            };
            Meter = new DeviceProfile
            {
                Name = "VAL-METER", Class = DeviceClass.PowerMeter, Model = "NRVD-SIM", SerialNumber = "000002", TransportUri = "virtual://meter",
                Quirks = { ["settleMs"] = "0", ["meterCh2Read"] = "SENS2:DATA?" }
            };
            Amp = new DeviceProfile
            {
                Name = "VAL-AMP", Class = DeviceClass.Amplifier, Model = "AMP-SIM", SerialNumber = "000004",
                Limits = new SafetyLimits { MaxForwardPowerW = ampMaxForwardW }
            };
            Probe = new DeviceProfile
            {
                Name = "VAL-PROBE", Class = DeviceClass.FieldProbe, Model = "PROBE-SIM", SerialNumber = "000003", TransportUri = "virtual://probe",
                Quirks = { ["settleMs"] = "0" }
            };
            Setup = new HardwareSetup
            {
                Name = "VAL-SETUP", StationId = "VALIDATION", GeneratorProfileId = Gen.Id, PowerMeterProfileId = Meter.Id,
                FieldProbeProfileId = Probe.Id, ForwardChannel = 1, ReflectedChannel = 2,
                Elements =
                {
                    new PathElement { Name = "VAL-AMP", Role = PathRole.Amplifier, DeviceProfileId = Amp.Id },
                    new PathElement { Name = "VAL-COUPLER", Role = PathRole.Coupler, MaxPowerW = 1000 },
                    new PathElement { Name = "VAL-ANTENNA", Role = PathRole.Antenna }
                }
            };
            Template = new TestTemplate
            {
                Name = "VAL 61000-4-3 subset", Standard = "Caffeinated EMC validation (not a standard test)", TargetValue = 10.0, DwellSeconds = 0.01,
                Segments = { new BandSegment { Name = "seg-80-100M", StartHz = 80e6, StopHz = 100e6, StepPercent = 5, HardwareSetupId = "VAL-SETUP", CalTableName = "VAL-CAL" } }
            };
            var freqs = FrequencyList.LogSteps("cal", 80e6, 100e6, 5);
            // set by the IEC 61000-4-3 procedure (6.3.1): at E_L = 1.8 × the 10 V/m test, thus the 80 % AM peak of
            // the test is exactly E_L; playback scales down 5.1 dB to DriveDbm and ForwardW
            Cal = new CalTable
            {
                Name = "VAL-CAL", SetupHash = Setup.ContentHash(), ProbeSerial = "000003", TargetDescription = "18 V/m", CalLevel = 18.0,
                PerformedAt = DateTimeOffset.UtcNow.AddDays(-1),
                SaturationCheck = new LinearityCheck(),
                Points = freqs.PointsHz.Select(hz => new CalPoint(hz, DriveDbm + 20 * Math.Log10(1.8), ForwardW * 3.24, 0, 18.0,
                                                                  SaturationDropDb: 20 * Math.Log10(1.8))).ToList()
            };
        }

        public List<LinearityRecord> LinearityRecords { get; } = new();

        private Dictionary<string, DeviceProfile> Profiles => new() { [Gen.Id] = Gen, [Meter.Id] = Meter, [Amp.Id] = Amp, [Probe.Id] = Probe };

        public SweepPlan BuildPlan() => SweepPlanBuilder.Build(Template,
            new Dictionary<string, HardwareSetup> { [Setup.Id] = Setup, [Setup.Name] = Setup },
            new Dictionary<string, CalTable> { [Cal.Name] = Cal },
            Profiles, linearity: LinearityRecords);

        public LinearityRunner Linearity() => new(NewGenerator(), NewMeter(), new Watchdog(20, maxForwardW: _ampMaxForwardW), new LinearityOptions
        {
            SetupContexts = new Dictionary<string, SetupContext> { [Setup.Id] = SetupContext.Resolve(Setup, Profiles, null) }
        });

        public ScpiGenerator NewGenerator() => new(Gen, TransportFactory.Create(Gen.TransportUri, Bench));
        public ScpiPowerMeter NewMeter() => new(Meter, TransportFactory.Create(Meter.TransportUri, Bench));
        public ScpiFieldProbe NewProbe() => new(Probe, TransportFactory.Create(Probe.TransportUri, Bench));

        public PlaybackRunner Runner() => new(NewGenerator(), NewMeter(), Setup, new Watchdog(20, maxForwardW: _ampMaxForwardW),
            new PlaybackOptions { FieldProbe = NewProbe() });
    }
}
