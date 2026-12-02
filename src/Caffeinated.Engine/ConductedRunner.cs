using System.Globalization;
using Caffeinated.Core;
using Caffeinated.Drivers;

namespace Caffeinated.Engine;

/// <summary>The person at the conducted bench, as the run speaks to that person.</summary>
public interface IConductedOperator
{
    /// <summary>
    /// The next line: the operator switches the LISN to it (and makes sure that the EUT is running) and confirms. False
    /// stops the run (outcome "aborted"). <paramref name="index"/> and <paramref name="count"/> give the position in the run.
    /// </summary>
    bool ConfirmLine(string line, int index, int count);

    void Progress(string message);

    /// <summary>The prescan of a line is complete: its traces and the peaks that the run suggests from them (a live chart draws it).</summary>
    void LineScanned(ConductedLineResult line) { }

    /// <summary>One final measurement is complete.</summary>
    void FinalDone(ConductedFinalResult final) { }

    /// <summary>
    /// The final points of a line: the peaks of the prescan for each range are suggestions. The operator can keep,
    /// remove or add points (CISPR 16-2-1 8.4). Returns the points to measure, or null to stop the run. The default
    /// keeps every suggestion.
    /// </summary>
    IReadOnlyList<EmissionsPoint>? ChooseFinals(ConductedLineResult line, IReadOnlyList<ConductedFinalCandidates> candidates) =>
        candidates.SelectMany(c => c.Suggested).ToList();

    /// <summary>The receiver says that an alignment is overdue: align first (true), run without alignment (false), or stop (null). The default aligns.</summary>
    bool? AlignFirst(EmiAlignment alignment) => true;
}

/// <summary>The suggested final points of one range on one line, and the number of them that are over a limit.</summary>
public sealed record ConductedFinalCandidates(ConductedRange Range, IReadOnlyList<EmissionsPoint> Suggested, int OverLimit);

/// <summary>
/// A conducted-emissions run on a LISN. The run checks the plan and sets up the receiver (every range in one scan, peak
/// and average traces). It scans each line after the operator switched the LISN to it. For each range, the Measure at
/// Marker of the receiver measures the peaks nearest the limit with the detectors of the finals. The run compares each
/// with its own limit. The caller writes the record. Every exit (complete, stopped, a fault) goes through the Release of
/// the receiver, which puts back the settings that the run changed. Nothing in a conducted run radiates. The plan
/// protects the receiver input.
/// </summary>
public sealed class ConductedRunner
{
    private readonly IReadOnlyDictionary<string, EmissionsFactor> _factors;
    private readonly IReadOnlyDictionary<string, LimitLine> _limits;
    private readonly EquipmentRegister? _equipment;

    public ConductedRunner(IReadOnlyDictionary<string, EmissionsFactor> factors, IReadOnlyDictionary<string, LimitLine> limits, EquipmentRegister? equipment = null)
    {
        _factors = factors;
        _limits = limits;
        _equipment = equipment;
    }

    /// <summary>The day against which the run checks its calibrations; a test sets it.</summary>
    public DateOnly Today { get; init; } = DateOnly.FromDateTime(DateTime.Today);

    /// <summary>At some point, the prescan must be this much above the floor of the trace. If not, the line is "quiet": most probably there is no signal from the LISN.</summary>
    public const double QuietDb = 6;

    public ConductedPlan Check(ConductedTemplate template) => ConductedPlan.Check(template, _factors, _limits, _equipment, Today);

    public ConductedRun Run(ConductedTemplate template, IConductedReceiver receiver, IConductedOperator op, ConductedRun run, CancellationToken cancel = default) =>
        Invariant.Run(() => RunCore(template, receiver, op, run, cancel));

    private ConductedRun RunCore(ConductedTemplate template, IConductedReceiver receiver, IConductedOperator op, ConductedRun run, CancellationToken cancel)
    {
        run.Template = template;
        run.StartedAt = DateTimeOffset.Now;
        receiver.Cancellation = cancel;
        run.Warnings.Add("Conducted emissions on the AC mains port through a LISN, one line at a time, the LISN switched by hand between lines: " +
                         "a time domain (or stepped) prescan with the peak and average detectors over every range in one scan, the peaks nearest the limit per range " +
                         "measured by the receiver's Measure at Marker with each final's detector for its dwell, each judged against its own limit line.");

        var plan = Check(template);
        run.Warnings.AddRange(plan.Warnings);
        run.EquipmentRegister = _equipment?.Provenance ?? "";
        RecordTables(template, run);
        if (!plan.Ok)
        {
            run.Outcome = "refused";
            run.OutcomeDetail = string.Join(" | ", plan.Problems);
            run.EndedAt = DateTimeOffset.Now;
            return run;
        }

        var ranges = template.EnabledRanges.OrderBy(r => r.StartHz).ToList();
        var chains = ranges.ToDictionary(r => r, r => ConductedPlan.Resolve(template, r, _factors, _limits, null, _equipment)!);
        var settings = ConductedScanSettings.Of(template);
        try
        {
            run.ReceiverIdn = receiver.Identify();
            op.Progress($"receiver: {run.ReceiverIdn}");
            if (_equipment is not null && !run.Simulated)
            {
                if (_equipment.ItemByIdn(run.ReceiverIdn) is { } rx)
                {
                    run.Equipment.Add(new EquipmentUse("receiver", rx.Describe(), rx.Model, rx.Serial, rx.CalibrationDue, rx.Certificate));
                    var why = !rx.Usable ? $"the receiver {rx.Describe()} is {(rx.Active ? rx.Condition : "retired")} in the equipment register — not to be used"
                        : rx.RequiresCalibration && rx.CalibrationDue is null ? $"the receiver {rx.Describe()} needs calibration but its due date is not recorded in the register (17025 6.4.13)"
                        : rx.RequiresCalibration && rx.CalibrationDue < Today ? $"the receiver {rx.Describe()}: its calibration ran out on {rx.CalibrationDue:yyyy-MM-dd} — not to be used until recalibrated (17025 6.4)"
                        : null;
                    if (why is not null)
                    {
                        run.Outcome = "refused";
                        run.OutcomeDetail = why;
                        return run;
                    }
                    if (rx.RequiresCalibration && rx.CalibrationDue is { } soon && soon <= Today.AddDays(EquipmentRegister.DueSoonDays))
                        run.Warnings.Add($"The receiver {rx.Describe()}: its calibration is due on {soon:yyyy-MM-dd}.");
                }
                else run.Warnings.Add($"The receiver ({run.ReceiverIdn}) is not in the equipment register by its serial: its calibration was not checked.");
            }
            receiver.EnsureIdle();
            run.ReceiverOptions = receiver.Options();

            // the alignment of the receiver first (the lab's list of 2026-10-23, item 5). Overdue: the run asks the operator.
            // The receiver aligns automatically: auto align is off for the run, so that it cannot align during a scan.
            // Release puts it back
            if (receiver.Alignment() is { } alignment)
            {
                op.Progress($"receiver alignment: {alignment.Describe()}");
                switch (alignment.Plan)
                {
                    case AlignmentPlan.Ask:
                        var answer = op.AlignFirst(alignment);
                        if (answer is null) { run.Outcome = "aborted"; run.OutcomeDetail = "the operator stopped the run at the alignment question"; return run; }
                        if (answer == true)
                        {
                            op.Progress("the run aligns the receiver (Align Now, All: one or two minutes)");
                            var said = receiver.Align();
                            if (said.Length > 0) { run.Outcome = "refused"; run.OutcomeDetail = said; return run; }
                            run.Warnings.Add("The receiver reported an alignment overdue; Align Now, All was run before the first scan and passed.");
                        }
                        else run.Warnings.Add("The receiver reported an alignment overdue and the run went on without aligning: readings may be outside its specifications.");
                        if (alignment.AutoAlignOn) receiver.SetAutoAlign(false);
                        break;
                    case AlignmentPlan.SwitchAutoAlignOff:
                        receiver.SetAutoAlign(false);
                        op.Progress("the run set auto align to off (the run sets it back at the end)");
                        break;
                }
            }

            var lines = template.Lines.Select(l => l.Trim().ToUpperInvariant()).ToList();
            for (var li = 0; li < lines.Count; li++)
            {
                var line = lines[li];
                cancel.ThrowIfCancellationRequested();
                if (!op.ConfirmLine(line, li, lines.Count))
                {
                    run.Outcome = "aborted";
                    run.OutcomeDetail = $"the operator stopped the run before {line}";
                    return run;
                }
                // the run sets up the receiver again for every line. If not, the run would not see a front-panel change
                // between lines, or an alignment. The run reads back every setting before each scan
                op.Progress($"{line}: the run sets up the receiver ({ranges.Count} range(s), {settings.ExpectedText}, {settings.CouplingText} coupled)");
                var readback = receiver.PrepareScan(settings);
                var correctionsNote = $"The receiver had amplitude corrections of its own on ({readback.Corrections}): Caffeinated EMC switched them off for the scan, so the chain is corrected once, by Caffeinated EMC's factors.";
                if (readback.CorrectionsWereOn && !run.Warnings.Contains(correctionsNote)) run.Warnings.Add(correctionsNote);
                if (readback.TimeDomainNote.Length > 0 && !run.Warnings.Contains(readback.TimeDomainNote)) { run.Warnings.Add(readback.TimeDomainNote); op.Progress(readback.TimeDomainNote); }

                var result = new ConductedLineResult { Line = line, At = DateTimeOffset.Now, Settings = readback.Describe() };
                result.Settings["finals"] = receiver.DescribeFinals();
                Integrity(receiver, run, closing: false); // cleared: the status that it latched before this scan does not belong to the scan
                op.Progress($"{line}: scan in progress ({settings.ExpectedText})");
                var traces = receiver.RunScan(settings);
                result.At = DateTimeOffset.Now;
                result.Integrity = Integrity(receiver, run);
                if (result.Integrity.Length > 0) op.Progress($"{line}: {result.Integrity} — the scan cannot pass anything");

                // the run corrects every point through the chain of its range and compares it with the limits of its range
                foreach (var ((hz, peak), (_, avg)) in traces.Peak.Zip(traces.Average))
                {
                    var r = RangeOf(ranges, hz);
                    if (r is null) continue; // a point outside every range (a shared edge, the rounding of a receiver): it does not belong to the test
                    var chain = chains[r];
                    result.PeakPoints.Add(new EmissionsPoint(hz, peak, chain.Corrected(peak, hz), LimitAt(chain.ScanLimit, hz)));
                    result.AveragePoints.Add(new EmissionsPoint(hz, avg, chain.Corrected(avg, hz), LimitAt(chain.AverageLimit, hz)));
                }
                if (result.PeakPoints.Count == 0) throw new ScpiException("the points of the scan are outside every range of the template");

                // the suggestions, for each range: the local maxima nearest a limit. The run compares the peak trace with the scan
                // limit and the average trace with the average limit. It ranks each point by the smaller of its two margins (an
                // emission can be nearer the average limit than the quasi-peak limit). The lab's suite: six for each range,
                // nearest the limit, at any distance below it
                var candidates = new List<ConductedFinalCandidates>();
                foreach (var r in ranges)
                {
                    var chain = chains[r];
                    var judge = new List<EmissionsPoint>();
                    for (var i = 0; i < result.PeakPoints.Count; i++)
                    {
                        var p = result.PeakPoints[i];
                        if (p.Hz < r.StartHz * (1 - 1e-9) || p.Hz > r.StopHz * (1 + 1e-9)) continue;
                        var a = result.AveragePoints[i];
                        var margins = new[] { p.MarginDb, a.MarginDb }.OfType<double>().ToList();
                        judge.Add(new EmissionsPoint(p.Hz, p.ReadingDbuv, p.CorrectedDb, margins.Count > 0 ? p.CorrectedDb + margins.Min() : null));
                    }
                    var threshold = chain.ScanLimit is null && chain.AverageLimit is null ? double.PositiveInfinity : r.PeakThresholdDb ?? double.PositiveInfinity;
                    var chosen = r.MaxPeaks < 1 ? new List<EmissionsPoint>()
                        : EmissionsPeaks.Find(judge, r.MaxPeaks, r.EffectivePeakSpacingHz, r.PeakExcursionDb, threshold).ToList();
                    // never fewer than Max peaks if the trace has them (the lab's suite: six for each range, always). The excursion
                    // rule removes band-edge ripple and a flat hump. On the lab's October traces it kept one suggestion of six.
                    // Thus the run completes the count with the next local maxima nearest the limit, without the excursion rule,
                    // at the same spacing
                    if (r.MaxPeaks >= 1 && chosen.Count < r.MaxPeaks)
                        foreach (var more in EmissionsPeaks.Find(judge, r.MaxPeaks, r.EffectivePeakSpacingHz, 0, threshold))
                        {
                            if (chosen.Count >= r.MaxPeaks) break;
                            if (chosen.All(c => Math.Abs(c.Hz - more.Hz) > r.EffectivePeakSpacingHz)) chosen.Add(more);
                        }
                    var suggested = chosen.Select(c => EmissionsPeaks.Nearest(result.PeakPoints, c.Hz)!).ToList();
                    candidates.Add(new ConductedFinalCandidates(r, suggested, chosen.Count(c => c.MarginDb is < 0)));
                    result.Judged |= chain.ScanLimit is not null || chain.AverageLimit is not null || chain.Finals.Count > 0;
                }
                result.Peaks.AddRange(candidates.SelectMany(c => c.Suggested).OrderBy(p => p.Hz));
                result.PeaksChosenBy = candidates.Any(c => c.Range.Finals.Count > 0) ? "automatic" : "";
                run.Lines.Add(result);
                op.LineScanned(result);
                op.Progress($"{line}: {result.PeakPoints.Count} points, {result.Peaks.Count} peak(s) suggested" +
                            (result.Peaks.Count > 0 && result.Peaks.Min(p => p.MarginDb) is { } worst ? $", least margin {worst.ToString("F1", CultureInfo.InvariantCulture)} dB" : ""));

                // the noise of the receiver as this scan measured it, compared with the limit. Also a line with nothing above its
                // own floor: no signal from the LISN (its cable on the other input, the EUT off). Such a line would PASS on noise
                // with no message
                foreach (var r in ranges)
                {
                    var inRange = result.PeakPoints.Where(p => p.Hz >= r.StartHz * (1 - 1e-9) && p.Hz <= r.StopHz * (1 + 1e-9)).ToList();
                    if (inRange.Count < 10) continue;
                    var floor = inRange.Select(p => p.CorrectedDb).OrderBy(v => v).ElementAt(inRange.Count / 10);
                    var limited = inRange.Where(p => p.LimitDb is { } l && LimitLine.Limits(l)).ToList();
                    if (limited.Count > 0)
                    {
                        var close = limited.Count(p => p.LimitDb!.Value - floor < 6);
                        if (close > 0)
                        {
                            var note = $"{r.Name}: the receiver's own noise ({floor.ToString("F1", CultureInfo.InvariantCulture)} dBµV corrected) comes within 6 dB of the limit over {(100.0 * close / limited.Count).ToString("F0", CultureInfo.InvariantCulture)} % of the range — NOT SENSITIVE ENOUGH there: an emission under the limit cannot be seen";
                            result.Sensitivity = string.Join("; ", new[] { result.Sensitivity, note }.Where(s => s.Length > 0));
                            run.Warnings.Add($"{line} {note}");
                            op.Progress($"{line} {note}");
                        }
                    }
                }
                if (EmissionsRunner.StandsAbove(result.PeakPoints) is var above && above < QuietDb)
                {
                    var quiet = $"{line}: nothing in the scan stands {QuietDb.ToString("G2", CultureInfo.InvariantCulture)} dB above the receiver's own noise (at most {Math.Max(0, above).ToString("F1", CultureInfo.InvariantCulture)} dB over the trace's floor) — " +
                                $"a quiet EUT, or no signal from the LISN: check its cable is on RF Input {ranges[0].RfInput} (the range's), the LISN switched to {line}, the EUT running";
                    run.Warnings.Add(quiet);
                    op.Progress(quiet);
                }

                // the finals: the operator can keep, remove or add points. Then the run measures each chosen point at a marker with the detectors of its range
                var points = op.ChooseFinals(result, candidates);
                if (points is null)
                {
                    run.Outcome = "aborted";
                    run.OutcomeDetail = $"the operator stopped the run while choosing the final points of {line}";
                    return run;
                }
                var measured = new List<EmissionsPoint>();
                var kept = 0; var added = 0;
                foreach (var chosen in points.Select(c => EmissionsPeaks.Nearest(result.PeakPoints, c.Hz)).OfType<EmissionsPoint>().DistinctBy(p => p.Hz).OrderBy(p => p.Hz))
                {
                    cancel.ThrowIfCancellationRequested();
                    var r = RangeOf(ranges, chosen.Hz);
                    if (r is null || r.Finals.Count == 0) continue;
                    var chain = chains[r];
                    if (result.Peaks.Any(s => s.Hz == chosen.Hz)) kept++; else added++;
                    var detectors = r.Finals.Select(f => (f.Detector, f.DwellS)).ToList();
                    op.Progress($"{line}: final at {Mhz(chosen.Hz)} MHz ({string.Join(" + ", r.Finals.Select(f => $"{EmissionsDetectors.Long(f.Detector)} {f.DwellS.ToString("G3", CultureInfo.InvariantCulture)} s"))})");
                    Integrity(receiver, run, closing: false);
                    ConductedMarkerReading reading;
                    try { reading = receiver.MeasureAtMarker(chosen.Hz, detectors); }
                    catch (ScpiException ex)
                    {
                        var why = $"{line}: the final at {Mhz(chosen.Hz)} MHz was NOT measured — {ex.Message}";
                        run.FinalsNotMeasured.Add(why);
                        op.Progress("  " + why);
                        continue;
                    }
                    var integrity = Integrity(receiver, run);
                    foreach (var f in r.Finals)
                    {
                        var readingDb = reading.Of(f.Detector);
                        var limit = chain.Finals.FirstOrDefault(x => ReferenceEquals(x.Final, f)).Limit;
                        double corrected, limitDb;
                        Dictionary<string, double> contributions;
                        try
                        {
                            corrected = chain.Corrected(readingDb, chosen.Hz);
                            contributions = chain.Contributions(chosen.Hz);
                            limitDb = limit is null ? LimitLine.NoLimitDb : limit.LimitAt(chosen.Hz) ?? LimitLine.NoLimitDb;
                        }
                        catch (TableRangeException ex)
                        {
                            var why = $"{line}: the {EmissionsDetectors.Long(f.Detector)} final at {Mhz(chosen.Hz)} MHz was NOT judged — {ex.Message}";
                            run.FinalsNotMeasured.Add(why);
                            op.Progress("  " + why);
                            continue;
                        }
                        var notes = new List<string>();
                        if (Math.Abs(reading.AnsweredHz - chosen.Hz) > Math.Max(1, chosen.Hz * 1e-5))
                            notes.Add($"the receiver answered {Mhz(reading.AnsweredHz)} MHz for the marker put at {Mhz(chosen.Hz)} MHz (its reply rounds to five figures)");
                        if (limit is null) notes.Add("no limit line for this detector in the template: a reading only");
                        var final = new ConductedFinalResult(line, r.Name, chosen.Hz, f.Detector, f.DwellS, readingDb, corrected - readingDb, corrected, limit?.Name ?? "", limitDb)
                        {
                            ScanHz = chosen.Hz, RbwHz = r.RbwHz, Contributions = contributions, Notes = notes, Integrity = integrity,
                        };
                        run.Finals.Add(final);
                        op.FinalDone(final);
                        op.Progress($"  {EmissionsDetectors.Long(f.Detector)}: {readingDb.ToString("F2", CultureInfo.InvariantCulture)} dBµV read, {corrected.ToString("F2", CultureInfo.InvariantCulture)} dBµV corrected" +
                                    (final.Limited ? $", {final.MarginDb.ToString("F2", CultureInfo.InvariantCulture)} dB {(final.Pass ? "under" : "OVER")} {final.LimitName}" : ", no limit") +
                                    (integrity.Length > 0 ? $" — {integrity}: decides nothing" : ""));
                    }
                    measured.Add(chosen);
                }
                var suggestedCount = result.Peaks.Count;
                result.Peaks.Clear();
                result.Peaks.AddRange(measured);
                if (result.PeaksChosenBy.Length > 0 && (kept != suggestedCount || added > 0))
                    result.PeaksChosenBy = $"the operator: {kept} of {suggestedCount} suggested kept, {added} added";
                // the points that the finals do not include: a prescan point over the lowest applicable limit with no final near
                // it cannot pass on its peak reading (ANSI C63.4-2014 4.2.4.1)
                result.Uncovered.AddRange(Uncovered(result, ranges, chains, run.Finals.Where(f => f.Line == line)));
                if (result.Uncovered.Count > 0)
                    op.Progress($"{line}: {result.Uncovered.Count} stretch(es) of the peak trace over the lowest limit there (the quasi-peak or the average line) have no final measurement — the run cannot pass them; increase Max peaks");
                op.Progress($"{line}: {run.LineVerdict(line)}");
            }
            run.Outcome = "complete";
            run.OutcomeDetail = $"{run.Lines.Count} line(s), {run.Finals.Count} final measurement(s)" +
                                (run.FinalsNotMeasured.Count > 0 ? $", {run.FinalsNotMeasured.Count} chosen final(s) NOT measured" : "");
        }
        catch (OperationCanceledException ex)
        {
            run.Outcome = "aborted";
            run.OutcomeDetail = ex.Message == new OperationCanceledException().Message ? "stopped by the operator" : $"stopped by the operator: {ex.Message}";
        }
        catch (Exception ex)
        {
            run.Outcome = ex is BusFaultException ? "bus-fault" : "error";
            run.OutcomeDetail = ex.Message;
        }
        finally
        {
            receiver.Cancellation = default; // the waits of Release are the last commands of the run to the receiver: a cancel must never stop them early
            if (receiver.Release() is { Length: > 0 } released) run.Warnings.Add(released);
            run.EndedAt = DateTimeOffset.Now;
        }
        return run;
    }

    private static ConductedRange? RangeOf(IReadOnlyList<ConductedRange> ranges, double hz) =>
        ranges.FirstOrDefault(r => hz >= r.StartHz * (1 - 1e-9) && hz <= r.StopHz * (1 + 1e-9));

    private static double? LimitAt(LimitLine? limit, double hz)
    {
        if (limit is null) return null;
        try { return limit.LimitAt(hz); } catch (TableRangeException) { return null; }
    }

    /// <summary>
    /// The highest point of each stretch of the peak trace that is over the lowest limit that applies there (the scan
    /// limit, the average limit or the limit of a final), if no final of this line is nearer to it than the peak spacing
    /// of the range. The point that this method gives has THAT limit, so that the record says which limit line the
    /// stretch is over.
    /// </summary>
    private static IEnumerable<EmissionsPoint> Uncovered(ConductedLineResult line, IReadOnlyList<ConductedRange> ranges, IReadOnlyDictionary<ConductedRange, ConductedChain> chains,
                                                         IEnumerable<ConductedFinalResult> finals)
    {
        var measured = finals.Select(f => f.ScanHz > 0 ? f.ScanHz : f.Hz).Distinct().ToList();
        EmissionsPoint? top = null;
        ConductedRange? inRange = null;
        foreach (var p in line.PeakPoints.Concat(new[] { new EmissionsPoint(double.MaxValue, 0, 0, null) }))
        {
            var r = p.Hz == double.MaxValue ? null : RangeOf(ranges, p.Hz);
            var lowest = r is null ? null : chains[r].LowestLimitAt(p.Hz);
            var over = lowest is { } low && p.CorrectedDb > low;
            if (over)
            {
                if (top is null || p.CorrectedDb > top.CorrectedDb) { top = new EmissionsPoint(p.Hz, p.ReadingDbuv, p.CorrectedDb, lowest); inRange = r; }
                continue;
            }
            if (top is not null)
            {
                var spacing = inRange!.EffectivePeakSpacingHz;
                if (!measured.Any(m => Math.Abs(m - top.Hz) <= spacing)) yield return top;
                top = null;
            }
        }
    }

    private static string Integrity(IConductedReceiver receiver, ConductedRun run, bool closing = true)
    {
        var i = receiver.Integrity();
        if (i.Unreadable.Length > 0)
        {
            var warning = $"The receiver's overload status could not be read ({i.Unreadable}): an input overload would go unnoticed — watch the MXE's display for IF/ADC overload.";
            if (!run.Warnings.Contains(warning)) run.Warnings.Add(warning);
        }
        var voids = new List<string>();
        foreach (var a in receiver.TakeAdvisories())
        {
            var done = Caffeinated.Drivers.Keysight.MxeScanner.IsAlignmentDone(a);
            var asked = !done && Caffeinated.Drivers.Keysight.MxeScanner.IsAlignmentMessage(a);
            var note = done && closing
                ? $"The receiver ran an alignment during the run ({a}): an alignment restarts the measurement under way, so the scan or final it fell in decides nothing (said there). Align the receiver before a run (the run offers it) and keep auto align off for it."
                : done ? $"The receiver finished an alignment before a measurement ({a}): nothing measured was affected."
                : asked ? $"The receiver asked for an alignment ({a}): readings in that range may be outside its specifications until it is aligned — Align Now before the next run."
                : closing ? $"The receiver reported {a} during a measurement — a condition Caffeinated EMC does not interpret, so that measurement decides nothing (said there); look at the MXE's display."
                : $"The receiver reported {a} while being set up — a condition Caffeinated EMC does not interpret; look at the MXE's display.";
            if (!run.Warnings.Contains(note)) run.Warnings.Add(note);
            if (closing && (done || !asked)) voids.Add(a);
        }
        var said = i.Describe();
        if (voids.Count > 0)
            said = string.Join("; ", new[] { said, $"the receiver reported {string.Join("; ", voids)} during it: the measurement restarted or is in doubt" }.Where(s => s.Length > 0));
        return said;
    }

    private void RecordTables(ConductedTemplate template, ConductedRun run)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in template.EnabledRanges)
        {
            var chain = ConductedPlan.Resolve(template, r, _factors, _limits, null, _equipment);
            if (chain is null) continue;
            foreach (var f in chain.Factors.Where(f => seen.Add("f:" + f.Name)))
            {
                var use = chain.Paths.FirstOrDefault(u => ReferenceEquals(u.Factor, f));
                var items = use is null ? new List<EquipmentItem>() : use.Path.Instruments.Select(s => _equipment!.ItemBySerial(s) ?? new EquipmentItem { Serial = s, Description = "not in the register" }).ToList();
                run.Tables.Add(new EmissionsTableUse(f.Name, f.Kind.ToString(), f.Source?.File ?? "", f.Source?.Sha256 ?? "", Hash(f.Points))
                {
                    Path = use?.Path.Name ?? "", CalibrationId = use?.Calibration.Id ?? "", MeasuredOn = use?.Calibration.MeasuredOn, ValidUntil = use?.Calibration.ValidUntil,
                    Method = use?.Calibration.Method ?? "", Certificate = use?.Calibration.Certificate ?? "",
                    Instruments = items.Select(i => i.Describe()).ToList(),
                    SweptThrough = use is null ? new List<string>() : _equipment!.Describe(use.Calibration.Instruments).ToList()
                });
                foreach (var i in items.Where(i => seen.Add("e:" + i.Serial)))
                    run.Equipment.Add(new EquipmentUse($"{EmissionsFactorKinds.Describe(f.Kind)} · {use!.Path.Name}", i.Describe(), i.Model, i.Serial, i.RequiresCalibration ? i.CalibrationDue : null, i.Certificate));
            }
            foreach (var l in new[] { chain.ScanLimit, chain.AverageLimit }.Concat(chain.Finals.Select(x => x.Limit)).OfType<LimitLine>().Where(l => seen.Add("l:" + l.Name)))
                run.Tables.Add(new EmissionsTableUse(l.Name, "LimitLine", l.Source?.File ?? "", l.Source?.Sha256 ?? "", Hash(l.Points)));
        }
    }

    private static string Hash(IEnumerable<CorrectionPoint> points) => CalDependencies.HashOf(new CorrectionTable { Points = points.ToList() });

    private static string Mhz(double hz) => (hz / 1e6).ToString("G9", CultureInfo.InvariantCulture);
}

/// <summary>
/// A rehearsal on the simulation twin. This class puts a conducted spectrum on the twin: the harmonics of a switching
/// supply on the mains line, the type of signal that the lab's suite measured on 2026-10-30. Thus a run on the twin
/// scans, chooses peaks, measures finals and writes a record the same as a real run (marked REHEARSAL).
/// </summary>
public static class ConductedRehearsal
{
    public static void Stage(Caffeinated.Drivers.Virtual.VirtualMxe mxe, ConductedTemplate template, IReadOnlyDictionary<string, EmissionsFactor> factors, IReadOnlyDictionary<string, LimitLine> limits)
    {
        mxe.Emissions.Clear();
        mxe.NoiseFloorDbuv = 14;
        mxe.NoiseQpBelowPeakDb = 3;
        mxe.NoiseAvgBelowPeakDb = 10;
        // the cable of the LISN is on the input of the template: on the other input the twin measures only its noise (the same as the real receiver would)
        var first = template.EnabledRanges.OrderBy(r => r.StartHz).FirstOrDefault();
        mxe.AntennaPort = first?.RfInput == 2 ? "RFIN2" : "RFIN";
        // readings at the receiver, before the chain (0.15 dB of a LISN, 10 dB of a limiter, 0.4 dB of a cable): after
        // correction they are a few dB below the FCC Class A lines, and one of them is near the average line
        foreach (var (hz, peak, qpBelow, avgBelow) in new[]
                 {
                     (235.5e3, 55.0, 2.0, 9.0), (470e3, 44.0, 4.0, 12.0), (1.997e6, 47.0, 5.0, 12.0), (4.1e6, 38.0, 3.0, 8.0),
                     (16.707e6, 42.0, 2.0, 6.0), (17.639e6, 44.0, 2.0, 7.0), (18.570e6, 44.0, 3.0, 9.0), (19.569e6, 42.0, 2.0, 8.0), (27.1e6, 36.0, 1.0, 5.0),
                 })
            mxe.Emissions.Add(new Caffeinated.Drivers.Virtual.VirtualEmission(hz, peak, qpBelow, avgBelow));
        _ = factors; _ = limits;
    }
}
