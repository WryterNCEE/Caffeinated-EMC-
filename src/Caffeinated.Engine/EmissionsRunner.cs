using System.Diagnostics;
using System.Globalization;
using Caffeinated.Core;
using Caffeinated.Drivers;

namespace Caffeinated.Engine;

/// <summary>The person at the chamber: sets the antenna and EUT for each scan, and gets the messages about the work of the run.</summary>
public interface IEmissionsOperator
{
    /// <summary>
    /// True if the operator moved the mast, turntable or antenna from the window during the pause that stopped a
    /// moment before: the next move then asks for the chamber clear again. Also true if the operator cannot tell
    /// (the default).
    /// </summary>
    bool MovedDuringPause => true;

    /// <summary>
    /// Asks the operator to set up for <paramref name="band"/> at <paramref name="polarization"/> (antenna polarisation,
    /// mast height and turntable angle as the procedure says) and to confirm. False stops the run (outcome "aborted").
    /// The run does not ask if it moves the positioner automatically (it calls <see cref="Positioned"/> then).
    /// </summary>
    bool ConfirmPosition(EmissionsBand band, string polarization);

    /// <summary>
    /// The run will measure the finals of a polarisation now, and the antenna is not in that polarisation (every scan
    /// came first, thus the antenna is where the last scan put it). The operator turns the antenna and confirms. False
    /// stops the run. This applies only without a positioner. With a positioner the run turns the antenna
    /// automatically. The default asks in the same way as <see cref="ConfirmPosition"/>.
    /// </summary>
    bool ConfirmPolarization(EmissionsBand band, string polarization) => ConfirmPosition(band, polarization);

    /// <summary>
    /// After a pause in which a person could go into the chamber (maximisation of a final by hand — "turntable, mast,
    /// cables" — or selection of the finals), and before the run moves the mast, turntable or antenna again: is the
    /// chamber clear? <paramref name="next"/> tells what moves next. False stops the run. The confirmation at the start
    /// applies to the run only until the first such pause (the positioner review of 2026-10-26). The default (no
    /// person to ask) answers yes.
    /// </summary>
    bool ConfirmChamberClear(string next) => true;

    void Progress(string message);

    /// <summary>A scan is complete: its corrected trace and the peaks that were chosen from it (a live chart draws it).</summary>
    void ScanDone(EmissionsScanResult scan) { }

    /// <summary>One final measurement is complete.</summary>
    void FinalDone(EmissionsFinalResult final) { }

    /// <summary>
    /// Asks the operator to maximise the emission at <paramref name="hz"/> (turntable 360°, mast 1–4 m, cables) while the
    /// meters of the receiver show it live, and to confirm. Returns the position of the maximum, for the record ("" if
    /// the operator did not give it), or null to stop the run. The default does not ask: a test or a rehearsal without
    /// prompts.
    /// </summary>
    string? MaximiseAt(EmissionsBand band, string polarization, double hz) => "";

    /// <summary>
    /// The same pause with a live readout: <paramref name="live"/> reads the meters while they run and gives the level,
    /// corrected, with its margin. The operator who maximises monitors it. The run calls it on the thread of the runner
    /// only. The default ignores it.
    /// </summary>
    string? MaximiseAt(EmissionsBand band, string polarization, double hz, Func<string> live) => MaximiseAt(band, polarization, hz);

    /// <summary>
    /// True after the operator chose Measure all at a maximise prompt. The run then measures the remaining finals
    /// without the pause, each at the position where the run is (at its prescan maximum if the run moved there), and
    /// each record says so. This continues until the operator chooses the final points again. With the default this
    /// never occurs: every final pauses while the template says to maximise.
    /// </summary>
    bool MeasureRestWithoutPause => false;

    /// <summary>
    /// The points of the scan that go to final measurement. CISPR 16-2-3 8.4 gives that choice to the user. The run calls
    /// this after each scan with the <paramref name="suggested"/> peaks of the prescan (<paramref name="round"/> 0). It
    /// calls it again after those finals with the suggestions that are not measured at that time (round 1, 2…), for more
    /// points that the operator wants, until the choice is empty. The operator can choose any point of the trace (the
    /// run moves an added point to the nearest trace point). Null stops the run. The default is automatic: the
    /// suggestions, then nothing more.
    /// </summary>
    PeakChoice? ChoosePeaks(EmissionsScanResult scan, EmissionsBand band, string polarization, IReadOnlyList<EmissionsPoint> suggested, int round) =>
        new(round == 0 ? suggested : Array.Empty<EmissionsPoint>(), PeakChoice.Automatic);

    /// <summary>
    /// The final points for the full run, chosen after the run scanned every band and polarisation. The operator sees
    /// all the scans (one chart for every band) before the decision about the points to measure, and does not choose
    /// after each scan. One answer for each candidate scan, in the same order; null stops the run. Round 0 gives the
    /// peaks of the prescan; a later round asks for more after the finals. The default asks <see cref="ChoosePeaks"/>
    /// for each scan in turn, and that is the question that the console and a test operator answer.
    /// </summary>
    IReadOnlyList<PeakChoice>? ChooseFinals(IReadOnlyList<FinalCandidates> candidates, int round)
    {
        var answers = new List<PeakChoice>();
        foreach (var c in candidates)
        {
            if (ChoosePeaks(c.Scan, c.Band, c.Polarization, c.Suggested, round) is not { } choice) return null;
            answers.Add(choice);
        }
        return answers;
    }

    /// <summary>
    /// The run moved the mast and turntable to a prescan position automatically (<paramref name="index"/> of
    /// <paramref name="count"/>, the antenna at <paramref name="polarization"/>) and will scan there now. The run asks
    /// nothing: the operator confirmed a moving prescan, chamber clear, when the run started.
    /// </summary>
    void Positioned(EmissionsBand band, string polarization, EmissionsScanPosition position, int index, int count) { }

    /// <summary>
    /// The scan of one position of a moving prescan is done: the trace of the scan is now the maximum of the positions
    /// until now, and it is complete at <see cref="ScanDone"/>.
    /// </summary>
    void PositionScanned(EmissionsScanResult scan, EmissionsScanPosition position) { }
}

/// <summary>The final points chosen for one scan, and who chose them ("automatic", or the operator: "the operator").</summary>
public sealed record PeakChoice(IReadOnlyList<EmissionsPoint> Points, string By)
{
    public const string Automatic = "automatic", Operator = "the operator";
}

/// <summary>The candidates of one scan for final measurement: the peaks of the prescan that are not measured at that time. The operator gets them with the scan that gave them.</summary>
/// <param name="OverLimit">The number of the suggested points that are over the lowest limit that a line of the chain sets there. These points make the run INCOMPLETE if the run does not measure them.</param>
public sealed record FinalCandidates(EmissionsScanResult Scan, EmissionsBand Band, string Polarization, IReadOnlyList<EmissionsPoint> Suggested, int OverLimit = 0);

/// <summary>
/// A rehearsal spectrum made from the limits and factors of a template, so that a run on the simulated receiver has
/// emissions to find. In each band there are a few emissions at known margins below the scan limit (the last one 2 dB
/// OVER it), with alternate polarisations. The second one is broadband (quasi-peak 6 dB and average 20 dB below its
/// peak). For a template that moves the positioner, each emission is strongest at one of its prescan positions, so
/// that the rehearsal shows that the run keeps the maximum.
/// </summary>
public static class EmissionsRehearsal
{
    public static readonly IReadOnlyList<double> Margins = new[] { 15.0, 8, 4, 1.5, -2 };

    public static void Stage(Caffeinated.Drivers.Virtual.VirtualMxe mxe, EmissionsTemplate template,
                             IReadOnlyDictionary<string, EmissionsFactor> factors, IReadOnlyDictionary<string, LimitLine> limits)
    {
        mxe.Emissions.Clear();
        mxe.NoiseFloorDbuv = 8;
        if (template.Polarizations.Count == 0) return;
        // a moving prescan: each emission is strongest at one of the positions. If the positioner moves through them
        // continuously, the positions are spread between the lowest and the highest. If it stops at each, they are the listed positions
        var heights = template.PrescanHeightsM.Distinct().OrderBy(h => h).ToList();
        var angles = template.PrescanAnglesDeg.Distinct().ToList();
        if (template.PrescanIsContinuous)
        {
            static List<double> Spread(List<double> v) => v.Count < 2 ? v : Enumerable.Range(0, Margins.Count).Select(i => v.Min() + (v.Max() - v.Min()) * (i + 0.5) / Margins.Count).ToList();
            heights = Spread(heights);
            angles = Spread(angles);
        }
        // the antenna is on the input on which the bands of the template measure (one band on RF Input 2, as in the 10 m chamber): a cable on each input if the inputs are different
        var inputs = template.Bands.Select(b => b.RfInput).Distinct().ToList();
        mxe.AntennaPort = inputs.Count == 1 ? (inputs[0] == 2 ? "RFIN2" : "RFIN") : "ANY";
        foreach (var band in template.Bands)
            for (var i = 0; i < Margins.Count; i++)
            {
                var pol = template.Polarizations[i % template.Polarizations.Count];
                var chain = EmissionsPlan.Resolve(band, pol, factors, limits);
                if (chain?.ScanLimit is not { } limit || !(band.StepHz > 0)) continue;
                // on the scan grid, so that the prescan measures each emission at its full level
                var steps = Math.Round((band.StartHz * Math.Pow(band.StopHz / band.StartHz, (i + 0.7) / (Margins.Count + 0.4)) - band.StartHz) / band.StepHz);
                var hz = band.StartHz + steps * band.StepHz;
                // a limit or table that does not include the point (the plan refuses a template for this): no emission is put
                // there. The refusal of the run gives the reason, and not a crash in this method
                double reading;
                try { reading = limit.DbAt(hz) - Margins[i] - chain.All.Sum(f => f.ContributionAt(hz)); }
                catch (TableRangeException) { continue; }
                // the limit lines of TDK contain 1000 dB where they set no limit (between FCC restricted bands, the gaps of CISPR 25): no emission below "no limit"
                if (!LimitLine.Limits(limit.DbAt(hz))) continue;
                mxe.Emissions.Add(new Caffeinated.Drivers.Virtual.VirtualEmission(hz, reading, QpBelowPeakDb: i == 1 ? 6 : 0, AvgBelowPeakDb: i == 1 ? 20 : 0, Polarization: pol,
                    BestHeightM: heights.Count > 0 ? heights[i % heights.Count] : null, BestAngleDeg: angles.Count > 0 ? angles[i % angles.Count] : null));
            }
    }
}

/// <summary>
/// Runs a radiated-emissions template on an EMI receiver. The run checks the plan before it sends anything to the
/// receiver. Then, for each band and each polarisation in turn, the operator sets up (or the run moves the mast and
/// turntable automatically through the prescan positions of the template and keeps the highest level at each
/// frequency). The receiver scans (peak). Caffeinated EMC corrects the trace with the factors of the band (at the
/// frequency of each point), chooses the peaks against the scan limit, and measures each with the final detectors. It
/// applies the factors at the frequency to which the meters were tuned, which is the measured frequency (TDK does the
/// same; docs/emissions-tdk-import.md). Every outcome is a record: refused, aborted, error or complete. The run
/// releases the receiver on every exit path.
///
/// Without prescan positions in the template the run moves no mast or turntable: the operator does the maximisation,
/// at the prompt. With them, each final starts at the position of its prescan maximum, then the operator maximises.
/// The record says which of the two applied.
/// </summary>
public sealed class EmissionsRunner
{
    private readonly IReadOnlyDictionary<string, EmissionsFactor> _factors;
    private readonly IReadOnlyDictionary<string, LimitLine> _limits;
    private readonly EquipmentRegister? _equipment;

    /// <param name="equipment">The equipment register of the lab, if it has one: factor names can be signal paths, and the run checks and records their equipment and calibrations.</param>
    public EmissionsRunner(IReadOnlyDictionary<string, EmissionsFactor> factors, IReadOnlyDictionary<string, LimitLine> limits, EquipmentRegister? equipment = null)
    {
        _factors = factors;
        _limits = limits;
        _equipment = equipment;
    }

    /// <summary>The day against which the run checks its calibrations; a test sets it.</summary>
    public DateOnly Today { get; init; } = DateOnly.FromDateTime(DateTime.Today);

    /// <summary>
    /// A continuous prescan: the interval at which the run reads the max-hold trace while the positioner moves. The
    /// readings are for the live chart, and for the position where each emission first showed its highest level (the
    /// position that the run read then). Zero: at every position poll.
    /// </summary>
    public TimeSpan PeekEvery { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>The plan check only (the refusals and warnings that a run would give). It sends nothing to an instrument.</summary>
    public EmissionsPlan Check(EmissionsTemplate template) => EmissionsPlan.Check(template, _factors, _limits, _equipment, Today);

    /// <param name="positioner">
    /// The mast and turntable of the station, if the run must move them (the template lists prescan positions). The
    /// caller opens it for the full time of the run, after the operator confirmed that the chamber is clear. If it is
    /// null with such a template, the run refuses before it sends anything to the receiver.
    /// </param>
    public EmissionsRun Run(EmissionsTemplate template, IEmiReceiver receiver, IEmissionsOperator op, EmissionsRun run, CancellationToken cancel = default,
                            IEmissionsPositioner? positioner = null) =>
        // every warning, note and event that this run records has the same text on each PC (R-4), as for the other runners
        Invariant.Run(() => RunCore(template, receiver, op, run, cancel, positioner));

    EmissionsRun RunCore(EmissionsTemplate template, IEmiReceiver receiver, IEmissionsOperator op, EmissionsRun run, CancellationToken cancel,
                         IEmissionsPositioner? positioner)
    {
        run.Template = template;
        run.StartedAt = DateTimeOffset.Now;
        receiver.Cancellation = cancel; // a stop gets to the receiver at its next poll (an abort), not after the scan
        var moving = template.MovesPositioner;
        run.Warnings.Add(moving
            ? (template.PrescanIsContinuous
                  ? $"The prescan was taken with the receiver sweeping in max hold while Caffeinated EMC moved the mast and turntable itself, continuously through {template.DescribePrescanPositions()} for each band and polarisation; where each emission was first seen at its highest was sampled on the way; "
                  : $"The prescan was taken by Caffeinated EMC moving the mast and turntable itself, at {template.DescribePrescanPositions()} for each band and polarisation, the highest level at each frequency over the positions kept; ") +
              (template.AutoMaximiseFinals
                  ? $"each final started at the position of its prescan maximum, then was maximised automatically — the {EmissionsPlan.DescribeAutoMaximise(template)} swept, the receiver live on the emission, measured at the highest reading" +
                    (template.MaximiseEachFinal ? ", then the operator's prompt" : "") + " (each final's Position says where)."
                  : template.MaximiseEachFinal
                  ? "each final started at the position of its prescan maximum, then was maximised by the operator at a prompt with the receiver live on the emission (each final's Position says what was done)."
                  : "each final was measured at the position of its prescan maximum, which the positions only approximate — not a final maximised as CISPR 32 C.3.4 and ANSI C63.4 8.3.2.1 take it.")
            : template.AutoMaximiseFinals
                ? $"The prescan was taken at the position set for each polarisation; each final was maximised automatically — the {EmissionsPlan.DescribeAutoMaximise(template)} swept by the run, the receiver live on the emission, measured at the highest reading" +
                  (template.MaximiseEachFinal ? ", then the operator's prompt" : "") + " (each final's Position says where)."
            : template.MaximiseEachFinal
                ? "No automatic mast or turntable control: each final is maximised by the operator at a prompt, with the receiver live on the emission (each final's Position says what was done); the prescan was taken at the position set for each polarisation."
                : "No mast or turntable control, and the template does not ask for each final to be maximised: the finals are at the positions set for each polarisation — not final measurements as CISPR 32 C.3.4 and ANSI C63.4 8.3.2.1 take them.");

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

        // a moving prescan must have the mast of the station (the run turns the antenna) and, for angles, its turntable.
        // The controller must also accept every position before anything moves: the run finds a refusal here, and not
        // when the mast is half-way up
        if (moving || template.AutoMaximiseFinals)
        {
            string? why;
            try { why = (moving ? MovingRefusal(template, positioner) : null) ?? AutoRefusal(template, positioner); }
            catch (Exception ex)
            {
                run.Outcome = (ex is PositionerFaultException { InnerException: { } inner } ? inner : ex) is BusFaultException ? "bus-fault" : "error";
                run.OutcomeDetail = $"the positioner could not be read before the run: {ex.Message}";
                run.EndedAt = DateTimeOffset.Now;
                return run;
            }
            if (why is not null)
            {
                run.Outcome = "refused";
                run.OutcomeDetail = why;
                run.EndedAt = DateTimeOffset.Now;
                return run;
            }
            if (run.Positioner.Length == 0) run.Positioner = positioner!.Describe();
        }

        // from here a failure of the mast or turntable is marked as a positioner failure (it stops the run, never only
        // one final). After each pause by the operator the next move asks for the chamber clear again
        var marked = positioner is null ? null : new FaultMarkingPositioner(positioner, op.ConfirmChamberClear);
        positioner = marked;
        try
        {
            run.ReceiverIdn = receiver.Identify();
            op.Progress($"receiver: {run.ReceiverIdn}");
            // the calibration of the receiver, found by the serial that it reports (17025 6.4): the register decides, and nothing overrides it
            if (_equipment is not null && !run.Simulated)
            {
                if (_equipment.ItemByIdn(run.ReceiverIdn) is { } rx)
                {
                    run.Equipment.Add(new EquipmentUse("receiver", rx.Describe(), rx.Model, rx.Serial, rx.CalibrationDue, rx.Certificate));
                    var why = !rx.Usable ? $"the receiver {rx.Describe()} is {(rx.Active ? rx.Condition : "retired")} in the equipment register — not to be used"
                        : rx.RequiresCalibration && rx.CalibrationDue is not { } due ? $"the receiver {rx.Describe()} needs calibration but its due date is not recorded in the register (17025 6.4.13)"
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

            var scanned = new List<ScannedBand>();
            EmissionsBand? prepared = null; // the band for which the receiver is set up (its meters, for the finals)
            EmiScanReadback? readback = null;
            // each band in turn; the polarisations in the opposite order on every second band, so that the antenna turns
            // one time for each band change and never two times in sequence (band 1 H, V; band 2 V, H; …)
            foreach (var (band, pol) in ScanOrder(template))
            {
                var settings = EmiScanSettings.Of(band);
                if (!ReferenceEquals(prepared, band))
                {
                    op.Progress($"{band.Name}: the run sets up {Mhz(band.StartHz)}–{Mhz(band.StopHz)} MHz, RBW {band.RbwHz / 1e3:G6} kHz, step {band.StepHz / 1e3:G6} kHz, {band.ScanPoints} points, " +
                                settings.TypeText);
                    readback = receiver.PrepareScan(settings);
                    prepared = band;
                    var correctionsNote = $"The receiver had amplitude corrections of its own on ({readback.Corrections}): Caffeinated EMC switched them off for the scan, so the chain is corrected once, by Caffeinated EMC's factors.";
                    if (readback.CorrectionsWereOn && !run.Warnings.Contains(correctionsNote)) run.Warnings.Add(correctionsNote);
                    // if the receiver chooses the sweep time (auto, the method of TDK), the time is the value that it chose. The
                    // run reports it when it is less than the minimum of the standard for a peak scan of the band. Thus a
                    // template for which the minimum is wanted sets a time
                    if (settings.SweepTimeAuto && (readback.Analyzer || readback.Swept) && readback.ScanTimeS < band.MinimumSweepTimeS * (1 - 1e-9))
                    {
                        var note = $"{band.Name}: the sweep time was left to the receiver (auto): it sweeps the band in {readback.ScanTimeS.ToString("G3", CultureInfo.InvariantCulture)} s, " +
                                   $"under CISPR 16-2-3 Table 1's {band.MinimumSweepTimeS.ToString("G3", CultureInfo.InvariantCulture)} s for a peak scan of it — an emission that comes and goes can be missed between sweeps; " +
                                   "a sweep time in the band holds the minimum.";
                        if (!run.Warnings.Contains(note)) run.Warnings.Add(note);
                        op.Progress(note);
                    }
                }

                {
                    cancel.ThrowIfCancellationRequested();
                    var chain = EmissionsPlan.Resolve(band, pol, _factors, _limits, null, _equipment)!;
                    var scan = new EmissionsScanResult { Band = band.Name, Polarization = pol, At = DateTimeOffset.Now, Settings = Describe(readback!, receiver.DescribeFinals(settings)) };
                    if (moving && template.PrescanIsContinuous)
                        ContinuousPrescan(template, band, pol, settings, chain, scan, receiver, positioner!, op, run, cancel);
                    else if (moving)
                        MovingPrescan(template, band, pol, settings, chain, scan, receiver, positioner!, op, run, cancel);
                    else
                    {
                        if (!op.ConfirmPosition(band, pol))
                        {
                            run.Outcome = "aborted";
                            run.OutcomeDetail = $"the operator stopped the run at {band.Name}, {pol}";
                            return run;
                        }
                        // a pause in which the operator sets the mast, turntable and EUT, possibly in the chamber: the first move of the finals asks
                        if (marked is not null) marked.Paused = true;
                        op.Progress($"{band.Name} {pol}: scan in progress ({settings.ExpectedText})");
                        Integrity(receiver, run, closing: false); // cleared: the status that it latched before this scan does not belong to the scan
                        var trace = receiver.RunScan(settings);
                        scan.At = DateTimeOffset.Now;
                        scan.Integrity = Integrity(receiver, run);
                        foreach (var (hz, dbuv) in trace)
                            scan.Points.Add(new EmissionsPoint(hz, dbuv, chain.Corrected(dbuv, hz), chain.ScanLimit?.LimitAt(hz)));
                    }
                    if (scan.Integrity.Length > 0) op.Progress($"{band.Name} {pol}: {scan.Integrity} — the scan cannot pass anything");
                    // the suggestions: across the band, relative to the noise floor of the trace (the default; the lab, 2026-10-24), or nearest the limit only
                    scan.Peaks.AddRange(band.PeakSelection == EmissionsPeakSelection.AcrossBand
                        ? EmissionsPeaks.FindAcrossBand(scan.Points, band.MaxPeaks, band.EffectivePeakSpacingHz, band.PeakExcursionDb, band.PeakAboveNoiseDb, band.NearLimitDb)
                        : EmissionsPeaks.Find(scan.Points, band.MaxPeaks, band.EffectivePeakSpacingHz, band.PeakExcursionDb,
                                              chain.ScanLimit is null ? double.PositiveInfinity : band.PeakThresholdDb));
                    // a continuous prescan: the samples that give the position where a suggested peak first showed its highest level,
                    // in the order of the samples (every sample stays in scan.Samples for the points that the operator adds; the
                    // samples of the finals replace these below)
                    if (scan.FirstSeen is not null)
                        scan.Positions = scan.SamplesFor(scan.Peaks);
                    run.Scans.Add(scan);
                    op.ScanDone(scan);
                    op.Progress($"{band.Name} {pol}: {scan.Points.Count} points, {scan.Peaks.Count} peak(s)" +
                                (scan.Peaks.Count > 0 && scan.Peaks.Min(p => p.MarginDb) is { } worst ? $", least margin {worst:F1} dB" : "") +
                                (scan.Peaks.Count > 0 ? ""
                                 : band.PeakSelection == EmissionsPeakSelection.AcrossBand ? $" — no point is {band.PeakAboveNoiseDb:G3} dB over the noise floor of the trace"
                                 : chain.ScanLimit is not null ? $" — no point is within {band.PeakThresholdDb:G3} dB of the limit" : ""));

                    // the noise of the receiver as this scan measured it: the 10th percentile of the trace (most points are noise)
                    var noiseDbuv = scan.Points.Count == 0 ? double.NegativeInfinity
                        : scan.Points.Select(p => p.ReadingDbuv).OrderBy(v => v).ElementAt(scan.Points.Count / 10);
                    // the places where that noise, corrected, gets to the limit: the scan can show nothing below the limit there,
                    // and the peaks that the run finds there are noise (the review of 2026-10-22: the run chose noise at the top
                    // of the band and its result was FAIL)
                    scan.Sensitivity = Insensitive(scan, chain, band, noiseDbuv);
                    if (scan.Sensitivity.Length > 0)
                    {
                        var warning = $"{band.Name} {pol}: {scan.Sensitivity}";
                        run.Warnings.Add(warning);
                        op.Progress(warning);
                    }
                    // nothing above the noise of the receiver in all the band: a quiet EUT, or no signal at all (an antenna cable on
                    // the other RF input, a preamp without power, a disconnected cable). The run would PASS on noise with no message (a
                    // rehearsal with the antenna on Input 1 and the band on Input 2 did, 2026-10-26)
                    // the check compares each point with the floor of the trace at that point. Thus a floor with a slope across a wide
                    // band (a preamp, an antenna factor that increases with frequency) is not read as an emission (the review of 2026-10-27)
                    if (StandsAbove(scan.Points) is var above && above < QuietDb)
                    {
                        var quiet = $"{band.Name} {pol}: nothing in the band stands {QuietDb:G2} dB above the receiver's own noise (at most {Math.Max(0, above):F1} dB over the trace's floor; " +
                                    $"noise about {noiseDbuv:F1} dBµV) — a quiet EUT, or no signal from the antenna: check its cable is on RF Input {band.RfInput} (the band's), the preamp powered, every connector on";
                        run.Warnings.Add(quiet);
                        op.Progress(quiet);
                    }
                    scanned.Add(new ScannedBand(band, pol, settings, chain, scan, noiseDbuv));
                }
            }

            // the finals, after the run scanned every band and polarisation: the operator chooses from all the scans
            if (!MeasureFinals(template, scanned, ref prepared, receiver, positioner, op, run, cancel)) return run;
            run.Outcome = "complete";
            run.OutcomeDetail = $"{run.Scans.Count} scan(s), {run.Finals.Count} final measurement(s)" +
                                (run.FinalsNotMeasured.Count > 0 ? $", {run.FinalsNotMeasured.Count} chosen final(s) NOT measured" : "") +
                                (moving ? $", the prescan at {template.PrescanPositions().Count} position(s) each" : "");
        }
        catch (OperationCanceledException ex)
        {
            run.Outcome = "aborted";
            // the effect of the stop ("move cancelled — ST sent, stop read back (at rest)"), or that the operator did not confirm that the chamber is clear
            run.OutcomeDetail = ex.Message == new OperationCanceledException().Message ? "stopped by the operator" : $"stopped by the operator: {ex.Message}";
        }
        catch (Exception ex)
        {
            run.Outcome = (ex is PositionerFaultException { InnerException: { } inner } ? inner : ex) is BusFaultException ? "bus-fault" : "error";
            run.OutcomeDetail = ex.Message;
        }
        finally
        {
            receiver.Cancellation = default; // the waits of Release are the last commands of the run to the receiver: a cancel must never stop them early
            if (receiver.Release() is { Length: > 0 } released) run.Warnings.Add(released);
            if (marked?.Release() is { Length: > 0 } left) run.Warnings.Add(left);
            run.EndedAt = DateTimeOffset.Now;
        }
        return run;
    }

    /// <summary>One band and polarisation as scanned: the data of it that is necessary for the finals.</summary>
    private sealed record ScannedBand(EmissionsBand Band, string Polarization, EmiScanSettings Settings, EmissionsChain Chain, EmissionsScanResult Scan, double NoiseDbuv);

    /// <summary>
    /// The scans in the order in which the run does them: each band in turn (the run sets up the receiver one time for
    /// each band). The polarisations are in the order of the template on the first band and in the opposite order on the
    /// next. Thus each band change turns the antenna one time, and no two adjacent scans turn it two times. A turn on the
    /// rack is quick and the set-up of the receiver is not, so the bands stay the outer loop.
    /// </summary>
    public static IReadOnlyList<(EmissionsBand Band, string Polarization)> ScanOrder(EmissionsTemplate template)
    {
        var order = new List<(EmissionsBand, string)>();
        for (var b = 0; b < template.Bands.Count; b++)
        {
            var pols = b % 2 == 0 ? template.Polarizations.ToList() : Enumerable.Reverse(template.Polarizations).ToList();
            foreach (var pol in pols) order.Add((template.Bands[b], pol));
        }
        return order;
    }

    /// <summary>The full travel of the mast (1–4 m). It gives the cost of a mast move compared with a turn of the turntable (360°).</summary>
    private const double MastSpanM = 3;

    /// <summary>
    /// The path of the prescan, which starts from the end that is nearer to the position of the positioner. The scan
    /// before stopped at the far end, so the next scan starts there and goes back along the path. There is no return
    /// move during which nothing scans (on the rack, 20 s of a full turn between every pair of scans). The positions are
    /// the same in the two directions; the record keeps them in the order of the moves.
    /// </summary>
    private static (IReadOnlyList<EmissionsPrescanPosition> Path, bool Reversed) PathFrom(EmissionsTemplate template, IEmissionsPositioner positioner)
    {
        var forward = template.PrescanPositions();
        if (forward.Count < 2) return (forward, false);
        var (mast, table) = positioner.ReadPositions();
        double Cost(EmissionsPrescanPosition p) =>
            (p.HeightM is { } h && mast is { } m ? Math.Abs(h - m) / MastSpanM : 0) + (p.AngleDeg is { } a && table is { } t ? Math.Abs(a - t) / 360 : 0);
        var reversed = Cost(forward[^1]) + 1e-9 < Cost(forward[0]);
        return (reversed ? forward.Reverse().ToList() : forward, reversed);
    }

    /// <summary>
    /// The finals of one scan in the order that moves the positioner least: from its position now, the nearest prescan
    /// position is next, and then the nearest to that (the full travel of the mast counts the same as a full turn).
    /// Without a positioner, or if the points have no positions, the order is by frequency as before. The report sorts
    /// the finals by frequency, independently of the order of measurement.
    /// </summary>
    private static List<EmissionsPoint> OrderByTravel(List<EmissionsPoint> points, EmissionsScanResult scan, IEmissionsPositioner? positioner)
    {
        if (positioner is null || points.Count < 2 || !points.Any(p => scan.BestPositionAt(p.Hz) is not null)) return points.OrderBy(p => p.Hz).ToList();
        var (mast, table) = positioner.ReadPositions();
        var left = points.OrderBy(p => p.Hz).ToList();
        var ordered = new List<EmissionsPoint>();
        while (left.Count > 0)
        {
            double Cost(EmissionsPoint p)
            {
                if (scan.BestPositionAt(p.Hz) is not { } at) return 0;
                return (at.MastM is { } h && mast is { } m ? Math.Abs(h - m) / MastSpanM : 0) + (at.TurntableDeg is { } a && table is { } t ? Math.Abs(a - t) / 360 : 0);
            }
            var next = left.MinBy(Cost)!;
            ordered.Add(next);
            left.Remove(next);
            if (scan.BestPositionAt(next.Hz) is { } went) { mast = went.MastM ?? mast; table = went.TurntableDeg ?? table; }
        }
        return ordered;
    }

    /// <summary>
    /// The final points: the peaks of the prescan are suggestions. The operator can keep, remove or add points
    /// (CISPR 16-2-3 8.4), for every scan of the run at the same time, and can ask for more after the finals. The
    /// measured points become the Peaks of each scan. The finals go through each band and each polarisation in turn. The
    /// run sets up the receiver again for a band for which it is not set up (its meters use the bandwidth and attenuation
    /// of the band). False: the operator stopped the run.
    /// </summary>
    private bool MeasureFinals(EmissionsTemplate template, List<ScannedBand> scanned, ref EmissionsBand? prepared, IEmiReceiver receiver, IEmissionsPositioner? positioner,
                               IEmissionsOperator op, EmissionsRun run, CancellationToken cancel)
    {
        // the operator gets the choice in the order of the template (each band in turn, its polarisations in its order), independently of the order of the scans
        // marked by Run: a failure of the mast or turntable stops the run, and after a pause by the operator the run asks before the next move
        var marked = positioner as FaultMarkingPositioner;
        var withFinals = scanned.Where(x => x.Chain.Finals.Count > 0)
            .OrderBy(x => template.Bands.IndexOf(x.Band)).ThenBy(x => template.Polarizations.FindIndex(p => p.Equals(x.Polarization, StringComparison.OrdinalIgnoreCase))).ToList();
        var measured = withFinals.ToDictionary(x => x, _ => new List<EmissionsPoint>());
        var kept = withFinals.ToDictionary(x => x, _ => 0);
        var added = withFinals.ToDictionary(x => x, _ => 0);
        var by = withFinals.ToDictionary(x => x, _ => PeakChoice.Automatic);
        var noiseOf = new Dictionary<ScannedBand, EmiMeterReading?>();
        var antenna = scanned.Count > 0 ? scanned[^1].Polarization : ""; // the polarisation in which the last scan put it
        // the finals go through each band in turn (the run sets up the receiver one time for each band, and the band for
        // which it is set up is first). In a band they go through each polarisation in turn, and start with the
        // polarisation of the antenna (the lab, 2026-10-26: a set-up operates the attenuator and preamp relays of the
        // receiver, an antenna turn operates only the boom of the mast — "masts are always cheaper than an analyzer")
        var pols = template.Polarizations.ToList();
        // the order, from the state of the receiver and the antenna now (each round of "more" finals starts where the last round stopped)
        List<ScannedBand> Order(EmissionsBand? onBand, string facing)
        {
            var ordered = new List<ScannedBand>();
            foreach (var band in withFinals.Select(x => x.Band).Distinct().OrderBy(b => ReferenceEquals(b, onBand) ? -1 : template.Bands.IndexOf(b)))
            {
                var startAt = Math.Max(0, pols.FindIndex(p => p.Equals(facing, StringComparison.OrdinalIgnoreCase)));
                int Rank(string pol) => pols.FindIndex(p => p.Equals(pol, StringComparison.OrdinalIgnoreCase)) is var i and >= 0 ? (i - startAt + pols.Count) % pols.Count : int.MaxValue;
                foreach (var x in withFinals.Where(x => ReferenceEquals(x.Band, band)).OrderBy(x => Rank(x.Polarization)))
                {
                    ordered.Add(x);
                    facing = x.Polarization;
                }
            }
            return ordered;
        }
        // if the receiver or the tables cannot give a final (a meter off, a sweep with no data, a peak outside the tables
        // of the band), the run loses that final, not the full run. The run reports it and cannot PASS. A move that the
        // controller refused stops the run
        var failed = withFinals.ToDictionary(x => x, _ => new List<EmissionsPoint>());
        {
            if (withFinals.Count > 0)
            {
                op.Progress($"the run scanned every band and polarisation ({scanned.Count} scan(s), {scanned.Sum(x => x.Scan.Peaks.Count)} peak(s) suggested): the selection of the final points starts");
                for (var round = 0; ; round++)
                {
                    cancel.ThrowIfCancellationRequested();
                    var candidates = withFinals.Select(x =>
                    {
                        var open = x.Scan.Peaks.Where(s => measured[x].All(m => m.Hz != s.Hz) && failed[x].All(m => m.Hz != s.Hz)).ToList();
                        return new FinalCandidates(x.Scan, x.Band, x.Polarization, open, open.Count(p => p.CorrectedDb > Lowest(x.Chain, p.Hz)));
                    }).ToList();
                    var chosen = op.ChooseFinals(candidates, round);
                    // the operator made a choice (a pause): the next move asks for the chamber clear again
                    if (marked is not null && chosen?.Any(c => c.By != PeakChoice.Automatic) == true && op.MovedDuringPause) marked.Paused = true;
                    if (chosen is not { } choices)
                    {
                        run.Outcome = "aborted";
                        run.OutcomeDetail = "the operator stopped the run while choosing the final points";
                        return false;
                    }
                    if (choices.Count != candidates.Count)
                        throw new InvalidOperationException($"the operator gave {choices.Count} selection(s) for {candidates.Count} scan(s)");
                    var any = false;
                    var answer = withFinals.Zip(choices).ToDictionary(z => z.First, z => z.Second);
                    foreach (var x in Order(prepared, antenna))
                    {
                        var choice = answer[x];
                        var (band, pol, settings, chain, scan) = (x.Band, x.Polarization, x.Settings, x.Chain, x.Scan);
                        // every choice is a point of this trace. The run measures it one time, in the order that moves the positioner least
                        var points = OrderByTravel(choice.Points.Select(c => EmissionsPeaks.Nearest(scan.Points, c.Hz)).OfType<EmissionsPoint>()
                            .DistinctBy(p => p.Hz).Where(p => measured[x].All(m => m.Hz != p.Hz) && failed[x].All(m => m.Hz != p.Hz)).ToList(), scan, positioner);
                        if (choice.By != PeakChoice.Automatic) by[x] = choice.By;
                        kept[x] += points.Count(p => scan.Peaks.Any(s => s.Hz == p.Hz));
                        added[x] += points.Count(p => scan.Peaks.All(s => s.Hz != p.Hz));
                        if (points.Count == 0) continue;
                        any = true;
                        if (round > 0 || choice.By != PeakChoice.Automatic)
                            op.Progress($"{band.Name} {pol}: {points.Count} final point(s) selected by {choice.By}" + (round > 0 ? " (more)" : ""));
                        if (!ReferenceEquals(prepared, band))
                        {
                            op.Progress($"{band.Name}: the run sets up the receiver again for the finals of this band");
                            receiver.PrepareScan(settings);
                            prepared = band;
                        }
                        // the antenna goes to this polarisation: the run turns it, or the operator turns it at a prompt
                        if (!antenna.Equals(pol, StringComparison.OrdinalIgnoreCase))
                        {
                            if (positioner is not null)
                            {
                                op.Progress($"{band.Name} {pol}: the run turns the antenna to {pol} for the finals");
                                positioner.SetPolarization(pol, cancel);
                            }
                            else if (!op.ConfirmPolarization(band, pol))
                            {
                                run.Outcome = "aborted";
                                run.OutcomeDetail = $"the operator stopped the run before the {pol} finals ({band.Name})";
                                return false;
                            }
                            antenna = pol;
                        }
                        // the noise of the receiver in this band, read one time with the meters (every detector) at a quiet point of
                        // the trace. The run compares a final over its limit with this noise (the review of the fixes of 2026-10-22:
                        // with one peak-trace value for the full band, noise peaks got FAIL and a real average-detector FAIL
                        // became void)
                        if (!noiseOf.TryGetValue(x, out var noise)) noiseOf[x] = noise = MeasureNoise(scan, settings, chain, receiver, op, run, band, pol, cancel);
                        foreach (var peak in points)
                        {
                            cancel.ThrowIfCancellationRequested();
                            bool went;
                            try { went = MeasureFinal(template, band, pol, settings, chain, scan, peak, x.NoiseDbuv, noise, receiver, positioner, op, run, cancel); }
                            // an error from the receiver or the tables loses this final; an error from the positioner never gets here (FaultMarkingPositioner): it stops the run
                            catch (Exception ex) when (ex is ScpiException or TableRangeException)
                            {
                                var why = $"{band.Name} {pol}: the final at {Mhz(peak.Hz)} MHz was NOT measured — {ex.Message}";
                                run.FinalsNotMeasured.Add(why);
                                op.Progress("  " + why);
                                failed[x].Add(peak);
                                continue;
                            }
                            if (!went)
                            {
                                run.Outcome = "aborted";
                                run.OutcomeDetail = $"the operator stopped the run while maximising at {Mhz(peak.Hz)} MHz ({band.Name}, {pol})";
                                return false;
                            }
                            measured[x].Add(peak);
                        }
                    }
                    if (!any) break;
                }
            }
        }
        // the measured points become the peaks of each scan (a run that stopped before its end keeps the suggestions that it had at the stop: its record is ABORTED)
        Close();
        return true;

        void Close()
        {
            foreach (var x in scanned)
            {
                var (band, pol, chain, scan) = (x.Band, x.Polarization, x.Chain, x.Scan);
                if (chain.Finals.Count > 0)
                {
                    var suggested = scan.Peaks.Count;
                    scan.Peaks.Clear();
                    scan.Peaks.AddRange(measured[x]);
                    if (scan.FirstSeen is not null) scan.Positions = scan.SamplesFor(scan.Peaks); // the position where each measured final first showed, added points included
                    scan.PeaksChosenBy = by[x] == PeakChoice.Automatic ? by[x]
                        : $"{by[x]}: {kept[x]} of {suggested} suggested kept, {added[x]} added";
                }
                // the points that the finals do not include: a prescan point over the lowest applicable limit with no final
                // near it cannot pass on its peak reading (CISPR 32 C.3–C.5, ANSI C63.4 8.3.2)
                scan.Judged = chain.ScanLimit is not null || chain.Finals.Count > 0;
                scan.Uncovered.AddRange(Uncovered(scan, chain, band, run.Finals.Where(f => f.Band == band.Name && f.Polarization == pol)));
                if (scan.Uncovered.Count > 0)
                    op.Progress($"{band.Name} {pol}: {scan.Uncovered.Count} stretch(es) of the prescan over the limit have no final measurement " +
                                $"(highest at {Mhz(scan.Uncovered.MaxBy(p => p.CorrectedDb - Lowest(chain, p.Hz))!.Hz)} MHz) — the run cannot pass them; increase Max peaks");
            }
        }
    }

    /// <summary>The reason why the run cannot maximise the finals automatically with this positioner; null if it can (or the template does not ask for it).</summary>
    private static string? AutoRefusal(EmissionsTemplate t, IEmissionsPositioner? p)
    {
        if (!t.AutoMaximiseFinals) return null;
        var what = EmissionsPlan.DescribeAutoMaximise(t);
        if (p is null || !p.HasMast)
            return $"the template maximises each final automatically ({what}), but no mast is set up for this run — identify the mast of the station (Channels on the Positioner tab; --positioner)";
        if (t.AutoTurntableRange is not null && !p.HasTurntable)
            return $"the template maximises each final automatically ({what}), but no turntable is set up for this run";
        var (lo, hi) = t.AutoMastRange;
        var angles = t.AutoTurntableRange is { } tt ? new[] { tt.FromDeg, tt.ToDeg } : Array.Empty<double>();
        var problems = p.Check(new[] { lo, hi }, angles, t.Polarizations);
        return problems.Count == 0 ? null : "the positioner cannot do the sweep of the automatic maximisation: " + string.Join("; ", problems);
    }

    /// <summary>
    /// A final that the run maximises automatically (the method of TDK). The receiver is live on the emission. The run
    /// moves the turntable across the range of the template from the nearer end and then puts it at the angle of its
    /// highest reading. Then it does the same with the mast. It reads the level at every position that the controller
    /// reports during the move. Returns the sentence for the Position of the final.
    /// </summary>
    private static (string Text, int Readings) AutoMaximise(EmissionsTemplate t, double hz, IEmiReceiver receiver, IEmissionsPositioner p, IEmissionsOperator op, CancellationToken cancel)
    {
        receiver.ShowLive(hz);
        var readings = 0;
        var said = new List<string>();
        (double At, double Db)? Sweep(double a, double b, double? now, Func<double, Action<double>?, double> move)
        {
            // from the nearer end, so that the sweep starts with the shorter move
            var (from, to) = now is { } n && Math.Abs(n - b) < Math.Abs(n - a) ? (b, a) : (a, b);
            move(from, null);
            (double At, double Db)? best = null;
            void Read(double at)
            {
                cancel.ThrowIfCancellationRequested();
                if (receiver.PeekMeters(hz) is not { } m || !double.IsFinite(m.PeakDbuv)) return;
                readings++;
                if (best is null || m.PeakDbuv > best.Value.Db) best = (at, m.PeakDbuv);
            }
            Read(from);
            var end = move(to, Read);
            Read(end);
            return best;
        }
        var (mastNow, tableNow) = p.ReadPositions();
        // the move back goes to a reading from the sweep: a reading made while an axis was past its target (the turntable of
        // the rack at 363°, the mast at 400.02 cm) counts as the edge of the swept range, the same as a prescan sample
        if (t.AutoTurntableRange is { } tt)
        {
            op.Progress($"  {Mhz(hz)} MHz: the run moves the turntable through {tt.FromDeg:0.#}–{tt.ToDeg:0.#}° to maximise");
            if (Sweep(tt.FromDeg, tt.ToDeg, tableNow, (deg, w) => p.MoveTurntable(deg, cancel, w)) is { } swept)
            {
                var best = swept with { At = Math.Clamp(swept.At, tt.FromDeg, tt.ToDeg) };
                p.MoveTurntable(best.At, cancel);
                said.Add($"turntable swept {tt.FromDeg:0.#}–{tt.ToDeg:0.#}°, highest at {best.At:0.#}° ({best.Db:F1} dBµV)");
            }
            else said.Add($"turntable swept {tt.FromDeg:0.#}–{tt.ToDeg:0.#}° with no live reading — left at the sweep's end");
        }
        var (lo, hi) = t.AutoMastRange;
        op.Progress($"  {Mhz(hz)} MHz: the run moves the mast through {lo:0.##}–{hi:0.##} m to maximise");
        if (Sweep(lo, hi, mastNow, (m, w) => p.MoveMast(m, cancel, w)) is { } mastSwept)
        {
            var top = mastSwept with { At = Math.Clamp(mastSwept.At, lo, hi) };
            p.MoveMast(top.At, cancel);
            said.Add($"mast swept {lo:0.##}–{hi:0.##} m, highest at {top.At:0.##} m ({top.Db:F1} dBµV)");
        }
        else said.Add($"mast swept {lo:0.##}–{hi:0.##} m with no live reading — left at the sweep's end");
        return (readings > 0 ? $"maximised automatically ({readings} live readings): " + string.Join(", then ", said)
                             : "NOT maximised: the automatic sweeps had no live reading from the receiver — measured where they ended", readings);
    }

    /// <summary>The reason why a template that moves the positioner cannot run with this positioner; null if it can.</summary>
    private static string? MovingRefusal(EmissionsTemplate t, IEmissionsPositioner? p)
    {
        var where = t.DescribePrescanPositions();
        if (p is null)
            return $"the template takes its prescan at {where}, but no mast or turntable is set up for this run — set up the positioner of the station " +
                   "(the Positioner tab; caffeinated-emissions run --positioner), or remove the prescan positions from the template";
        if (!p.HasMast)
            return $"the template takes its prescan at {where}, and the run turns the antenna itself, but no mast is set up for this run — identify the mast of the station " +
                   "(Channels on the Positioner tab; --positioner \"mast <name>=<uri>\")";
        if (t.PrescanAnglesDeg.Count > 0 && !p.HasTurntable)
            return $"the template takes its prescan at {where}, but no turntable is set up for this run — the turntable channel of the station and the turntable range of the template are both necessary";
        var problems = p.Check(t.PrescanHeightsM, t.PrescanAnglesDeg, t.Polarizations);
        return problems.Count == 0 ? null : "the positioner cannot move to the prescan positions: " + string.Join("; ", problems);
    }

    /// <summary>
    /// The prescan at every position that the template lists. The run moves the mast and turntable there, scans the
    /// band, and keeps the trace for each position. (It turns the antenna at the first position, after the mast is at a
    /// listed height: the controller keeps a vertical antenna between its vertical limits.) The trace of the scan is the
    /// maximum of all these traces at each frequency, and the final points are chosen from it. An operator who steps the
    /// mast by hand keeps the highest reading in the same way. The run reads back and records every move.
    /// </summary>
    private void MovingPrescan(EmissionsTemplate template, EmissionsBand band, string pol, EmiScanSettings settings, EmissionsChain chain, EmissionsScanResult scan,
                               IEmiReceiver receiver, IEmissionsPositioner positioner, IEmissionsOperator op, EmissionsRun run, CancellationToken cancel)
    {
        var (positions, reversed) = PathFrom(template, positioner);
        if (reversed) op.Progress($"{band.Name} {pol}: the run goes through the positions from the far end, where the positioner is");
        var integrity = new List<string>();
        for (var i = 0; i < positions.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var (heightM, angleDeg) = positions[i];
            var p = new EmissionsScanPosition { MastM = heightM, TurntableDeg = angleDeg };
            (p.MastReadM, p.TurntableReadDeg) = positioner.MoveTo(heightM, angleDeg, cancel); // the two axes at the same time
            if (i == 0) positioner.SetPolarization(pol, cancel);
            p.At = DateTimeOffset.Now;
            op.Positioned(band, pol, p, i + 1, positions.Count);
            op.Progress($"{band.Name} {pol}: {p.Describe()} ({i + 1} of {positions.Count}): scan in progress ({settings.ExpectedText})");
            Integrity(receiver, run, closing: false); // cleared: the status that it latched before this scan does not belong to the scan
            var trace = receiver.RunScan(settings);
            p.Integrity = Integrity(receiver, run);
            if (p.Integrity.Length > 0) integrity.Add(p.Integrity);
            foreach (var (hz, dbuv) in trace)
                p.Points.Add(new EmissionsPoint(hz, dbuv, chain.Corrected(dbuv, hz), chain.ScanLimit?.LimitAt(hz)));
            if (p.Points.MaxBy(x => x.CorrectedDb) is { } top) (p.MaxCorrectedDb, p.MaxHz) = (top.CorrectedDb, top.Hz);
            scan.Positions.Add(p);
            // the trace of the scan until now: the maximum at each point (the trace of every position is on the grid of the
            // scan). A new list each time, never the list that a live chart can be drawing
            if (scan.Points.Count == 0) scan.Points = p.Points.ToList();
            else
            {
                if (p.Points.Count != scan.Points.Count)
                    throw new ScpiException($"{band.Name} {pol}: the trace at {p.Describe()} has {p.Points.Count} points, but the trace at the first position has {scan.Points.Count} points — the scan of the receiver changed between positions");
                var merged = new List<EmissionsPoint>(scan.Points.Count);
                for (var k = 0; k < scan.Points.Count; k++) merged.Add(p.Points[k].CorrectedDb > scan.Points[k].CorrectedDb ? p.Points[k] : scan.Points[k]);
                scan.Points = merged;
            }
            op.PositionScanned(scan, p);
            op.Progress($"  {p.Describe()}: highest {p.MaxCorrectedDb:F1} at {Mhz(p.MaxHz)} MHz" + (p.Integrity.Length > 0 ? $" — {p.Integrity}" : ""));
        }
        if (scan.Positions.Count > 0) scan.At = scan.Positions[0].At;
        scan.Integrity = string.Join("; ", integrity.Distinct());
    }

    /// <summary>
    /// The prescan during the motion, the same as that of TDK. The run moves to the first position (and turns the antenna
    /// there). Then the receiver sweeps the band again and again with its trace in max hold while the mast and turntable
    /// move through the other positions without a stop. During the motion the run reads the max-hold trace every
    /// <see cref="PeekEvery"/>, together with the position at that time. The chart grows. The first sample at which a
    /// point got to the final level of the max hold gives the position where that emission was highest, and its final
    /// starts there. After the last move one more sweep includes the position where the motion stopped. Then the run
    /// reads the trace and stops the scan.
    /// </summary>
    private void ContinuousPrescan(EmissionsTemplate template, EmissionsBand band, string pol, EmiScanSettings settings, EmissionsChain chain, EmissionsScanResult scan,
                                   IEmiReceiver receiver, IEmissionsPositioner positioner, IEmissionsOperator op, EmissionsRun run, CancellationToken cancel)
    {
        var (path, reversed) = PathFrom(template, positioner);
        var first = path[0];
        positioner.MoveTo(first.HeightM, first.AngleDeg, cancel); // the two axes at the same time; no operation if the scan before stopped here
        positioner.SetPolarization(pol, cancel);
        var (mastNow, tableNow) = positioner.ReadPositions();
        op.Positioned(band, pol, new EmissionsScanPosition { MastM = first.HeightM, TurntableDeg = first.AngleDeg, MastReadM = mastNow, TurntableReadDeg = tableNow, At = DateTimeOffset.Now }, 1, path.Count);
        op.Progress($"{band.Name} {pol}: at {first.Describe()}{(reversed ? " (the far end, where the positioner was: the run goes through the path in the opposite direction)" : "")} — " +
                    $"the receiver sweeps in max hold ({settings.ExpectedText}) while the positioner moves through {path.Count - 1} more position(s)");
        Integrity(receiver, run, closing: false); // cleared: the status that it latched before this scan does not belong to the scan
        receiver.StartMaxHold(settings);
        scan.At = DateTimeOffset.Now;
        var clock = Stopwatch.StartNew();
        TimeSpan? lastPeek = null;
        var samples = scan.Samples;
        samples.Clear();
        // for each point, by its frequency: the highest level that the hold showed until now, and the read at which it got
        // there. The hold only increases. Thus the read that last increased a point is the first read at which the point
        // was at its final level: the position where that emission first showed its highest level. The run keeps this for
        // every point (the operator can add any of them), and keeps no trace for each read (a 28,801-point copy each
        // second was half a gigabyte for each scan)
        var best = new Dictionary<long, (double Dbuv, int Sample)>();
        // a sampled position, as the start of a final: in the range of the template (the controller would refuse the move of
        // the final to a read made while an axis was past its target — the turntable of the rack stayed at 363° for
        // seconds); the raw read is kept with it
        EmissionsScanPosition SampleHere()
        {
            var (m, d) = InRange(template, mastNow, tableNow);
            return new EmissionsScanPosition { Sampled = true, MastM = m, MastReadM = mastNow, TurntableDeg = d, TurntableReadDeg = tableNow, At = DateTimeOffset.Now };
        }
        void Peek()
        {
            if (lastPeek is { } last && clock.Elapsed - last < PeekEvery) return;
            lastPeek = clock.Elapsed;
            cancel.ThrowIfCancellationRequested();
            IReadOnlyList<(double Hz, double Dbuv)> trace;
            try { trace = receiver.PeekTrace(settings); }
            catch (ScpiException ex)
            {
                // if the receiver refuses a read during the motion (a condition in the queue), the run loses that read only: the
                // hold continues, and the run checks the read that completes the scan as always. The warnings of the run
                // report it one time
                var note = $"{band.Name} {pol}: a read of the max hold on the move was refused ({ex.Message}); that read was skipped — where the points rose then is placed at the next read";
                if (!run.Warnings.Contains(note)) run.Warnings.Add(note);
                return;
            }
            if (trace.Count == 0) return;
            var sample = SampleHere();
            var index = samples.Count;
            var points = new List<EmissionsPoint>(trace.Count);
            foreach (var (hz, dbuv) in trace)
            {
                points.Add(new EmissionsPoint(hz, dbuv, chain.Corrected(dbuv, hz), chain.ScanLimit?.LimitAt(hz)));
                var key = (long)Math.Round(hz);
                if (!best.TryGetValue(key, out var b) || dbuv > b.Dbuv) best[key] = (dbuv, index);
            }
            if (points.MaxBy(x => x.CorrectedDb) is { } top) (sample.MaxCorrectedDb, sample.MaxHz) = (top.CorrectedDb, top.Hz);
            samples.Add(sample);
            scan.Points = points; // the max hold until now, for the chart (a new list: never the list that the chart is drawing)
            op.PositionScanned(scan, sample);
        }
        for (var i = 1; i < path.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var (h, a) = path[i];
            op.Progress($"{band.Name} {pol}: the positioner moves to {path[i].Describe()} ({i + 1} of {path.Count})");
            if (h is { } hm && (path[i - 1].HeightM is not { } hp || Math.Abs(hp - hm) > 1e-9))
                mastNow = positioner.MoveMast(hm, cancel, m => { mastNow = m; Peek(); });
            if (a is { } ad && (path[i - 1].AngleDeg is not { } ap || Math.Abs(ap - ad) > 1e-9))
                tableNow = positioner.MoveTurntable(ad, cancel, d => { tableNow = d; Peek(); });
        }
        var moved = clock.Elapsed;
        op.Progress($"{band.Name} {pol}: the positioner completed the path after {moved.TotalSeconds:F0} s — the receiver does one more sweep, then the run reads the max hold");
        var end = SampleHere(); // the position where the motion stopped: the last sweep includes it
        var final = receiver.StopMaxHold(settings);
        scan.Integrity = Integrity(receiver, run);
        scan.Points = final.Select(t => new EmissionsPoint(t.Hz, t.Dbuv, chain.Corrected(t.Dbuv, t.Hz), chain.ScanLimit?.LimitAt(t.Hz))).ToList();
        // the first-seen read of each point; a point that increased only in the last sweep (after the last read) gets the position where the motion stopped
        var seen = new int[scan.Points.Count];
        var endIndex = -1;
        var late = 0;
        for (var k = 0; k < seen.Length; k++)
        {
            var p = scan.Points[k];
            if (best.TryGetValue((long)Math.Round(p.Hz), out var b) && p.ReadingDbuv <= b.Dbuv + 0.005) { seen[k] = b.Sample; continue; }
            if (endIndex < 0)
            {
                if (scan.Points.MaxBy(x => x.CorrectedDb) is { } top) (end.MaxCorrectedDb, end.MaxHz) = (top.CorrectedDb, top.Hz);
                endIndex = samples.Count;
                samples.Add(end);
            }
            seen[k] = endIndex;
            late++;
        }
        scan.FirstSeen = seen;
        // the resolution of the position of a point: the travel between two reads (the emission showed at some position between them)
        double stepCm = 0, stepDeg = 0;
        for (var k = 1; k < samples.Count; k++)
        {
            if (samples[k].MastReadM is { } m1 && samples[k - 1].MastReadM is { } m0) stepCm = Math.Max(stepCm, Math.Abs(m1 - m0) * 100);
            if (samples[k].TurntableReadDeg is { } d1 && samples[k - 1].TurntableReadDeg is { } d0) stepDeg = Math.Max(stepDeg, Math.Abs(d1 - d0));
        }
        var sweepS = settings.SweepS;
        var sweeps = sweepS > 0 ? (moved.TotalSeconds + sweepS) / sweepS : 0;
        var held = receiver.DescribeMaxHold();
        scan.Motion = $"continuous: {path.Count - 1} move(s) through {template.DescribePrescanPositions()}{(reversed ? " from the far end" : "")} in {moved.TotalSeconds:F0} s, " +
                      $"about {sweeps:F0} sweep(s) of {sweepS.ToString("G3", CultureInfo.InvariantCulture)} s in max hold, {samples.Count} sample(s) on the way" +
                      $"; each point placed where the hold first showed its level, to within the travel between two reads (up to {stepCm:F0} cm of mast, {stepDeg:F0}° of turntable)" +
                      (late > 0 ? $", {late} point(s) that rose only in the last sweep placed where the motion ended" : "") +
                      (held.Length > 0 ? $"; {held}" : "");
    }

    /// <summary>
    /// A sampled position, as the start of a final, in the range of the template: a read made while an axis was past its
    /// target (the turntable of the rack at 363° for seconds, the mast at 400.02 cm) becomes the edge of the range. The
    /// raw read stays in the MastReadM / TurntableReadDeg of the sample.
    /// </summary>
    private static (double? MastM, double? TurntableDeg) InRange(EmissionsTemplate t, double? mastM, double? deg)
    {
        var l = t.Positioner ?? new EmissionsPositionerLimits();
        double? m = mastM is { } x ? Math.Clamp(x, l.MastMinM, l.MastMaxM) : null;
        double? d = deg is { } a && l.TurntableMinDeg is { } lo && l.TurntableMaxDeg is { } hi && hi >= lo ? Math.Clamp(a, lo, hi) : deg;
        // and in the path of the prescan: the run checked its positions against the controller's soft limits (and the
        // vertical limits). A read outside them (the turntable overshoots: 363° on a 0–360° path) would be a move that the controller refuses
        if (m is { } mm && t.PrescanHeightsM.Count > 0) m = Math.Clamp(mm, t.PrescanHeightsM.Min(), t.PrescanHeightsM.Max());
        if (d is { } dd && t.PrescanAnglesDeg.Count > 0) d = Math.Clamp(dd, t.PrescanAnglesDeg.Min(), t.PrescanAnglesDeg.Max());
        return (m, d);
    }

    /// <summary>
    /// One final: re-centre on the emission. Move to the best position of the prescan if the run moves the positioner.
    /// Let the operator maximise it with the meters live. Measure. Measure again with the long dwell if a reading is near
    /// its limit. Record each detector against its limit, with the contribution of every table at the measured frequency.
    /// False if the operator stopped the run.
    /// </summary>
    private bool MeasureFinal(EmissionsTemplate template, EmissionsBand band, string pol, EmiScanSettings settings, EmissionsChain chain, EmissionsScanResult scan,
                              EmissionsPoint peak, double noiseDbuv, EmiMeterReading? noise, IEmiReceiver receiver, IEmissionsPositioner? positioner, IEmissionsOperator op, EmissionsRun run, CancellationToken cancel)
    {
        // a moving prescan: the final starts at the position where the prescan found the highest level of this emission
        var prescanPosition = "";
        if (positioner is not null && scan.BestPositionAt(peak.Hz) is { } best)
        {
            prescanPosition = best.Describe();
            op.Progress($"  {Mhz(peak.Hz)} MHz: the positioner moves to the prescan maximum, {prescanPosition}");
            positioner.MoveTo(best.MastM, best.TurntableDeg, cancel); // the two axes at the same time
        }

        // an EMI band re-centres with the meters at quarter steps; the final of an analyzer band does its own peak search in
        // the zoomed span (the method of TDK), and the reading gives its frequency
        var hz = band.RecentreFinals && !settings.Analyzer ? Recentre(receiver, settings, band, peak.Hz, cancel) : peak.Hz;
        var notes = new List<string>();
        if (Math.Abs(hz - peak.Hz) > 1) notes.Add($"re-centred from the prescan point {Mhz(peak.Hz)} MHz to the maximum at {Mhz(hz)} MHz");

        // the record contains the words of the operator without a change: "" if the run asked nobody (a test), never "maximised" in the name of the operator
        var parts = new List<string>();
        // the method of TDK: the run sweeps the turntable and the mast automatically and puts each at the highest reading of the emission
        var auto = template.AutoMaximiseFinals && positioner is not null;
        var maximise = template.MaximiseEachFinal && !op.MeasureRestWithoutPause;
        if (prescanPosition.Length > 0) parts.Add($"{(auto || maximise ? "started" : "measured")} at the prescan maximum ({prescanPosition})");
        if (auto)
        {
            var (said, readings) = AutoMaximise(template, hz, receiver, positioner!, op, cancel);
            parts.Add(said);
            if (readings == 0) notes.Add("the automatic maximisation had no live reading from the receiver: the final was measured where the sweeps ended, not at a maximum");
        }
        if (maximise)
        {
            receiver.ShowLive(hz);
            // the level while the operator maximises: each meter corrected with the factors of the band, and the worst margin against the limits of the finals
            string Live()
            {
                if (receiver.PeekMeters(hz) is not { } m) return "";
                var factors = chain.All.Sum(f => f.ContributionAt(m.Hz));
                var parts = new List<string>();
                double? worst = null;
                foreach (var (final, limit) in chain.Finals)
                {
                    if (!double.IsFinite(m.Of(final.Detector))) continue; // live: only the peak of the analyzer; the run measures the other detectors and does not show them live
                    var level = m.Of(final.Detector) + factors;
                    var margin = limit.DbAt(m.Hz) - level;
                    parts.Add($"{EmissionsDetectors.Short(final.Detector)} {level:F1}");
                    worst = worst is { } w ? Math.Min(w, margin) : margin;
                }
                if (chain.Finals.All(f => f.Final.Detector != EmissionsDetector.Peak)) parts.Insert(0, $"peak {m.PeakDbuv + factors:F1}");
                return string.Join(" · ", parts) + " dBµV/m" + (worst is { } ww ? $" · margin {ww:F1} dB" : "");
            }
            // maximised with the antenna in this polarisation, or maximised again: if a person turned the antenna by hand during
            // this time (the front panel of the controller — the window locks H / V during a run), the run turns it back and
            // the operator maximises the emission again, at most twice
            var asks = 0;
            while (true)
            {
                var answer = op.MaximiseAt(band, pol, hz, Live);
                // Measure tells the run that the chamber is clear for the next move (the prompt says so); after a jog from the window during this time the run must ask again
                if (positioner is FaultMarkingPositioner m && op.MovedDuringPause) m.Paused = true;
                if (answer is not { } said) return false;
                if (AntennaTurnedBack(positioner, pol, hz, notes, op, cancel) is not { } was) { if (said.Length > 0) parts.Add(said); break; }
                if (++asks >= 3)
                {
                    if (said.Length > 0) parts.Add(said);
                    notes.Add($"the antenna was found {was} after maximising three times and turned back to {pol} each time: maximised in the other polarisation");
                    break;
                }
                op.Progress($"  {Mhz(hz)} MHz: maximise again, the antenna is in {pol} again");
            }
        }
        else
        {
            // Measure all: the run measures this final without the pause, at the position where the run is, and its record says so
            if (template.MaximiseEachFinal)
            {
                parts.Add("not maximised further: the operator chose Measure all");
                op.Progress($"  {Mhz(hz)} MHz: measured without a pause (Measure all)");
            }
            AntennaTurnedBack(positioner, pol, hz, notes, op, cancel);
            if (positioner is not null && positioner.ReadPosition() is { Length: > 0 } read) parts.Add(read);
        }
        // made after the run knows that the antenna is in this polarisation, so that it never names the other polarisation
        var position = string.Join("; ", parts);
        // the position of the final, in numbers, for the finals table: read immediately before the measurement (a jog during the maximisation is included)
        var (mastM, turntableDeg) = positioner is null ? default((double?, double?)) : positioner.ReadPositions();

        var dwell = chain.Finals.Max(f => f.Final.DwellS);
        Integrity(receiver, run, closing: false); // cleared: an overload during the maximisation (the meters live) does not belong to the final
        var meters = receiver.Measure(hz, settings, dwell);
        // near the limit a reading can fluctuate: the run measures it again for the long dwell, and that reading is the result (CISPR 16-2-3 8.5).
        // "Near" applies on the two sides. A reading far over the limit is a FAIL without a second measurement (noise finals got 15 s each and a false note)
        if (band.LongDwellWithinDb > 0 && band.LongDwellS > dwell &&
            chain.Finals.Any(f => Math.Abs(f.Limit.DbAt(meters.Hz) - (meters.Of(f.Final.Detector) + chain.All.Sum(x => x.ContributionAt(meters.Hz)))) < band.LongDwellWithinDb))
        {
            cancel.ThrowIfCancellationRequested();
            op.Progress($"  {Mhz(meters.Hz)} MHz: the reading is within {band.LongDwellWithinDb:G3} dB of the limit — the run measures again for {band.LongDwellS:G3} s");
            var first = meters;
            meters = receiver.Measure(meters.Hz, settings, band.LongDwellS);
            notes.Add($"within {band.LongDwellWithinDb:G3} dB of the limit at {dwell:G3} s: measured again for {band.LongDwellS:G3} s" +
                      (settings.Analyzer ? $" (one sweep of that time across the {SpanText(settings.EffectiveFinalSpanHz)} span)" : "") + $" (the {dwell:G3} s readings were " +
                      string.Join(", ", chain.Finals.Select(f => $"{f.Final.Detector} {first.Of(f.Final.Detector):F2}")) + " dBµV)");
            dwell = band.LongDwellS;
        }
        if (settings.Analyzer && Math.Abs(meters.Hz - hz) > 1)
            notes.Add($"re-centred from the prescan point {Mhz(hz)} MHz to the maximum at {Mhz(meters.Hz)} MHz (the analyzer's peak search in a {SpanText(settings.EffectiveFinalSpanHz)} span)");
        // the final of an analyzer band came from one sweep: the sweep is longer than the requested dwell if the own time of the analyzer (that of an EMI detector) is longer
        if (double.IsFinite(meters.SweepTimeS) && meters.SweepTimeS > dwell * 1.01)
        {
            notes.Add($"measured over the analyzer's own sweep time of {meters.SweepTimeS:G3} s, longer than the {dwell:G3} s asked (the detector takes it)");
            dwell = meters.SweepTimeS;
        }
        if (meters.Preselector.Length > 0) notes.Add(meters.Preselector); // above 3.6 GHz: the preselector centred on the final, or the reason why it is not
        // a reading this near to the noise of the receiver includes the noise (CISPR 16-1-1 4.7.1: less than 1 dB only with a margin of approximately 6 dB)
        if (meters.PeakDbuv < noiseDbuv + 6)
            notes.Add($"within 6 dB of the receiver noise (about {noiseDbuv:F1} dBµV in this scan): the reading includes noise");

        var integrity = Integrity(receiver, run);

        var contributions = chain.All.ToDictionary(f => f.Name, f => Math.Round(f.ContributionAt(meters.Hz), 4));
        var factorsDb = contributions.Values.Sum();
        foreach (var (final, limit) in chain.Finals)
        {
            var reading = meters.Of(final.Detector);
            // the reading is over the limit, but without the noise of the receiver in this detector it would not get to the
            // limit. There the receiver cannot tell the difference between an emission and its noise. Thus the reading cannot
            // fail the EUT and cannot pass it. The run says INCOMPLETE (not sensitive enough), not FAIL on noise (the
            // chamber, 2026-10-22: the preamp bypassed, the noise 30–60 dB over the limit). A reading that is far from the
            // noise is valid, FAIL included
            var own = integrity;
            // no reading in this detector (a meter or sweep that gave none): it decides nothing, and is never a FAIL on NaN (the records review of 2026-10-26)
            if (!double.IsFinite(reading))
                own = string.Join("; ", new[] { integrity, $"the receiver gave no {EmissionsDetectors.Long(final.Detector)} reading" }.Where(x => x.Length > 0));
            else if (noise is not null && reading + factorsDb > limit.DbAt(meters.Hz) && !Reaches(reading, noise.Of(final.Detector), limit.DbAt(meters.Hz) - factorsDb))
                own = string.Join("; ", new[] { integrity, $"over the limit, but not once the receiver's own noise ({EmissionsDetectors.Short(final.Detector)} {noise.Of(final.Detector):F1} dBµV, read at {Mhz(noise.Hz)} MHz) is taken out: not sensitive enough here to tell an emission from noise — {SensitivityAdvice(band, chain)}" }.Where(s => s.Length > 0));
            var result = new EmissionsFinalResult(band.Name, pol, meters.Hz, final.Detector, dwell,
                reading, factorsDb, reading + factorsDb, limit.Name, limit.DbAt(meters.Hz))
            {
                ScanHz = peak.Hz, RbwHz = settings.RbwHz, VbwHz = double.IsFinite(meters.VbwHz) ? meters.VbwHz : 0,
                Contributions = contributions, Position = position, PrescanPosition = prescanPosition,
                MastM = mastM, TurntableDeg = turntableDeg, Notes = notes.ToList(), Integrity = own
            };
            run.Finals.Add(result);
            op.FinalDone(result);
        }
        var last = run.Finals.TakeLast(chain.Finals.Count).ToList();
        op.Progress($"  {Mhz(meters.Hz)} MHz: " + string.Join(", ", last.Select(f => $"{f.Detector} {f.CorrectedDb:F1} (margin {f.MarginDb:F1} dB{(f.Pass ? "" : f.Integrity.Length > 0 ? " over" : " FAIL")})")) +
                    (last.FirstOrDefault(f => f.Integrity.Length > 0) is { } voided ? $" — {voided.Integrity}: decides nothing" : ""));
        return true;
    }

    /// <summary>
    /// Reads the antenna (P?) before a final. If it is in this polarisation: null. If a person turned it (by hand, at the
    /// controller): the run turns it back and returns the polarisation that it had, with a note. If the run cannot read
    /// it although a mast is set up: the notes of the final say so.
    /// </summary>
    private static string? AntennaTurnedBack(IEmissionsPositioner? positioner, string pol, double hz, List<string> notes, IEmissionsOperator op, CancellationToken cancel)
    {
        if (positioner is null || !positioner.HasMast) return null;
        var now = positioner.ReadPolarization();
        if (now is null)
        {
            const string unread = "the antenna's polarisation could not be read before the measurement";
            if (!notes.Contains(unread)) notes.Add(unread);
            return null;
        }
        if (now.Equals(pol, StringComparison.OrdinalIgnoreCase)) return null;
        op.Progress($"  {Mhz(hz)} MHz: the antenna reads {now}, not {pol} — the run turns it back to {pol} before the measurement");
        positioner.SetPolarization(pol, cancel);
        notes.Add($"the antenna was found {now} before the measurement and turned back to {pol}");
        return now;
    }

    /// <summary>
    /// True if a reading over a limit comes from the emission and not from the noise of the receiver: without the power
    /// of the noise (10·log10(10^(R/10) − 10^(N/10))), the level is still more than <paramref name="limitAtReceiverDbuv"/>.
    /// For a reading at or below the noise this is never true.
    /// </summary>
    public static bool Reaches(double readingDbuv, double noiseDbuv, double limitAtReceiverDbuv)
    {
        if (readingDbuv <= noiseDbuv) return false;
        var emission = 10 * Math.Log10(Math.Pow(10, readingDbuv / 10) - Math.Pow(10, noiseDbuv / 10));
        return emission > limitAtReceiverDbuv;
    }


    /// <summary>The change that decreases the noise: a preamp if the chain has none, more gain or less attenuation if it has one.</summary>
    private static string SensitivityAdvice(EmissionsBand band, EmissionsChain chain) =>
        band.InternalPreamp || chain.All.Any(f => f.Kind == EmissionsFactorKind.PreampGain)
            ? $"the chain already has a preamp: less attenuation (now {band.AttenuationDb:G3} dB) or more gain lowers it"
            : "a preamp in the chain (or the receiver's internal preamp) lowers it";

    /// <summary>
    /// The noise of the receiver in a band, read one time with the meters at a quiet point of the trace of the scan (the
    /// point at its 10th percentile, not near the edges of the band). It includes every detector. The run compares the
    /// finals over a limit with it. The scan records it. Null if the trace is too short for a choice.
    /// </summary>
    private static EmiMeterReading? MeasureNoise(EmissionsScanResult scan, EmiScanSettings settings, EmissionsChain chain, IEmiReceiver receiver,
                                          IEmissionsOperator op, EmissionsRun run, EmissionsBand band, string pol, CancellationToken cancel)
    {
        var inner = scan.Points.Skip(scan.Points.Count / 50).Take(scan.Points.Count - 2 * (scan.Points.Count / 50)).ToList();
        if (inner.Count < 10) return null;
        cancel.ThrowIfCancellationRequested();
        var quiet = inner.OrderBy(p => p.ReadingDbuv).ElementAt(inner.Count / 10);
        var dwell = chain.Finals.Count > 0 ? chain.Finals.Max(f => f.Final.DwellS) : 1;
        Integrity(receiver, run, closing: false); // cleared: the status from before does not belong to the noise reading
        var n = receiver.Measure(quiet.Hz, settings, dwell);
        Integrity(receiver, run, closing: false); // the noise reading alone decides nothing; the run reports the status that it latched and does not pass it on to a final
        // the measured detectors (an analyzer band reads only the detectors that its finals ask for)
        scan.NoiseMeters = string.Join(", ", Enum.GetValues<EmissionsDetector>().Where(n.Has).Select(d => $"{EmissionsDetectors.Short(d)} {n.Of(d):F1}"))
                           + $" dBµV at {Mhz(n.Hz)} MHz";
        op.Progress($"{band.Name} {pol}: the receiver's own noise, read at a quiet point: {scan.NoiseMeters}");
        return n;
    }

    /// <summary>
    /// Reads (and thus clears) the status that the receiver latched about its measurements: the sentence for the record,
    /// "" if there is none. If the status of a receiver cannot be read, the warnings of the run say so one time, and
    /// the receiver decides as before.
    /// </summary>
    private static string Integrity(IEmiReceiver receiver, EmissionsRun run, bool closing = true)
    {
        var i = receiver.Integrity();
        if (i.Unreadable.Length > 0)
        {
            var warning = $"The receiver's overload status could not be read ({i.Unreadable}): an input overload would go unnoticed — watch the MXE's display for IF/ADC overload.";
            if (!run.Warnings.Contains(warning)) run.Warnings.Add(warning);
        }
        // the messages of the receiver after the last check (2026-10-22: +1066 "Align 20 Hz to 30 MHz required" stopped a run as
        // a rejection), each on the record. An alignment that RAN ("… - CLEARED") stops and restarts each measurement in
        // progress (Align Now in the manual: "restart the measurement from the beginning"), and a max hold in progress loses
        // its held levels. Thus the measurement that this check closes decides nothing; an alignment that the receiver only
        // asked for is a warning
        // A check that CLOSES a measurement (closing) applies to that measurement: an alignment that ran, or a condition that
        // Caffeinated EMC does not interpret, makes it void. A check before a measurement (the set-up, an alignment before
        // the run) only writes the warning
        var voids = new List<string>();
        foreach (var a in receiver.TakeAdvisories())
        {
            var done = Caffeinated.Drivers.Keysight.MxeScanner.IsAlignmentDone(a);
            var asked = !done && Caffeinated.Drivers.Keysight.MxeScanner.IsAlignmentMessage(a);
            var note = done && closing
                ? $"The receiver ran an alignment during the run ({a}): an alignment restarts the measurement under way, so the scan or final it fell in decides nothing (said there). Align the receiver before a run (the run offers it) and keep auto align off for it."
                : done
                ? $"The receiver finished an alignment before a measurement ({a}): nothing measured was affected."
                : asked
                ? $"The receiver asked for an alignment ({a}): readings in that range may be outside its specifications until it is aligned — Align Now before the next run."
                : closing
                ? $"The receiver reported {a} during a measurement — a condition Caffeinated EMC does not interpret, so that measurement decides nothing (said there); look at the MXE's display."
                : $"The receiver reported {a} while being set up — a condition Caffeinated EMC does not interpret; look at the MXE's display.";
            if (!run.Warnings.Contains(note)) run.Warnings.Add(note);
            if (closing && (done || !asked)) voids.Add(a);
        }
        var said = i.Describe();
        if (voids.Count > 0)
            said = string.Join("; ", new[] { said, $"the receiver reported {string.Join("; ", voids)} during it: the measurement restarted or is in doubt" }.Where(s => s.Length > 0));
        return said;
    }

    /// <summary>
    /// The maximum of the emission near a prescan point: the peak reading of the meters at quarter steps, not more than
    /// half a step to each side (5 readings, 50 ms each), never outside the band. An emission between two steps is then
    /// measured on its centre, not on the skirt of the resolution filter.
    /// </summary>
    private static double Recentre(IEmiReceiver receiver, EmiScanSettings settings, EmissionsBand band, double hz, CancellationToken cancel)
    {
        var best = (Hz: hz, Db: double.NegativeInfinity);
        for (var k = -2; k <= 2; k++)
        {
            cancel.ThrowIfCancellationRequested();
            var f = hz + k * settings.StepHz / 4;
            if (f < band.StartHz || f > band.StopHz) continue;
            var r = receiver.Measure(f, settings, RecentreDwellS);
            if (r.PeakDbuv > best.Db) best = (f, r.PeakDbuv);
        }
        return best.Hz;
    }

    /// <summary>The dwell of each re-centring reading: for the peak detector, no time for a meter time constant to become stable is necessary.</summary>
    public const double RecentreDwellS = 0.05;

    /// <summary>If no point of a scan is this much above the noise floor of the trace at that point, the scan found nothing. The run reports it, and tells the operator to check the input of the antenna.</summary>
    public const double QuietDb = 6;

    /// <summary>The distance of the highest point of the scan above the noise floor of the trace at its frequency (<see cref="EmissionsPeaks.NoiseFloor"/>); +∞ for no points.</summary>
    public static double StandsAbove(IReadOnlyList<EmissionsPoint> trace)
    {
        if (trace.Count == 0) return double.PositiveInfinity;
        var floor = EmissionsPeaks.NoiseFloor(trace);
        var most = double.NegativeInfinity;
        for (var i = 0; i < trace.Count; i++)
            if (double.IsFinite(trace[i].CorrectedDb) && double.IsFinite(floor[i])) most = Math.Max(most, trace[i].CorrectedDb - floor[i]);
        return double.IsNegativeInfinity(most) ? double.PositiveInfinity : most;
    }

    /// <summary>
    /// The stretches of a scan where the noise of the receiver (its <paramref name="noiseDbuv"/>, corrected the same as each
    /// point) is less than 6 dB below the lowest applicable limit, or over it: "" if there are none. There the prescan
    /// cannot show an emission below the limit (CISPR 16-1-1 4.7.1: a reading less than 6 dB above the noise includes it),
    /// and a final reading near the noise decides nothing.
    /// </summary>
    private static string Insensitive(EmissionsScanResult scan, EmissionsChain chain, EmissionsBand band, double noiseDbuv)
    {
        if (!double.IsFinite(noiseDbuv) || scan.Points.Count == 0) return "";
        // the noise of the trace is the noise of its detector (peak, the detector of a prescan). The run compares it with the
        // limit for that detector (the limit of a peak final, or if there is none, the scan limit). It never compares it
        // with an average limit, which the peak noise sits ~10 dB over by nature
        var same = chain.Finals.FirstOrDefault(f => f.Final.Detector == band.ScanDetector).Limit ?? chain.ScanLimit;
        double LimitAt(double hz) => same is { } l ? l.DbAt(hz) : Lowest(chain, hz);
        var stretches = new List<(double From, double To, double Floor, double Limit)>();
        (double From, double To, double Floor, double Limit)? open = null;
        var points = 0;
        foreach (var p in scan.Points)
        {
            var limit = LimitAt(p.Hz);
            var floor = noiseDbuv + (p.CorrectedDb - p.ReadingDbuv);
            if (double.IsFinite(limit) && LimitLine.Limits(limit) && floor > limit - 6)
            {
                points++;
                // each stretch keeps its worst point: the noise that is farthest over (or least below) the limit
                open = open is { } o ? (floor - limit > o.Floor - o.Limit ? (o.From, p.Hz, floor, limit) : (o.From, p.Hz, o.Floor, o.Limit)) : (p.Hz, p.Hz, floor, limit);
            }
            else if (open is { } done) { stretches.Add(done); open = null; }
        }
        if (open is { } last) stretches.Add(last);
        if (stretches.Count == 0) return "";
        var worst = stretches.MaxBy(s => s.Floor - s.Limit);
        var listed = string.Join(", ", stretches.Take(3).Select(s => $"{Mhz(s.From)}–{Mhz(s.To)} MHz")) + (stretches.Count > 3 ? $" and {stretches.Count - 3} more" : "");
        return $"NOT SENSITIVE ENOUGH over {points * 100.0 / scan.Points.Count:F0} % of the band ({listed}): the receiver's own noise ({EmissionsDetectors.Short(band.ScanDetector)} detector), corrected, comes within 6 dB of the {(same is { } named ? $"limit '{named.Name}'" : "limit")} " +
               $"(up to {worst.Floor:F1} dBµV/m against {worst.Limit:F1}) — no emission under the limit can be seen there, and the peaks found there are noise: a final there decides only if it stands clear of the noise. " +
               SensitivityAdvice(band, chain);
    }

    /// <summary>The lowest limit that a line of the chain sets at <paramref name="hz"/>: a peak reading must be below it to pass on that reading.</summary>
    private static double Lowest(EmissionsChain chain, double hz) =>
        new[] { chain.ScanLimit }.Concat(chain.Finals.Select(f => f.Limit)).OfType<LimitLine>().Select(l => l.DbAt(hz)).DefaultIfEmpty(double.PositiveInfinity).Min();

    /// <summary>
    /// The prescan stretches over the lowest applicable limit that have no final nearer than the peak spacing: the highest
    /// point of each contiguous stretch.
    /// </summary>
    private static IEnumerable<EmissionsPoint> Uncovered(EmissionsScanResult scan, EmissionsChain chain, EmissionsBand band, IEnumerable<EmissionsFinalResult> finals)
    {
        var measured = finals.Select(f => f.Hz).Concat(finals.Select(f => f.ScanHz)).Distinct().ToList();
        var spacing = band.EffectivePeakSpacingHz;
        EmissionsPoint? top = null;
        foreach (var p in scan.Points)
        {
            var open = p.CorrectedDb > Lowest(chain, p.Hz) && !measured.Any(m => Math.Abs(m - p.Hz) <= spacing);
            if (open) { if (top is null || p.CorrectedDb - Lowest(chain, p.Hz) > top.CorrectedDb - Lowest(chain, top.Hz)) top = p; continue; }
            if (top is not null) { yield return top; top = null; }
        }
        if (top is not null) yield return top;
    }

    /// <summary>Every table that the template names, with its source and a hash of its contents, for the record.</summary>
    private void RecordTables(EmissionsTemplate template, EmissionsRun run)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var band in template.Bands)
            foreach (var pol in template.Polarizations)
            {
                var chain = EmissionsPlan.Resolve(band, pol, _factors, _limits, null, _equipment);
                if (chain is null) continue;
                foreach (var f in chain.All.Where(f => seen.Add("f:" + f.Name)))
                {
                    // a table that came through a signal path records the path, its calibration and its equipment (17025 6.4.13, 7.8.2)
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
                foreach (var l in new[] { chain.ScanLimit }.Concat(chain.Finals.Select(x => x.Limit)).OfType<LimitLine>().Where(l => seen.Add("l:" + l.Name)))
                    run.Tables.Add(new EmissionsTableUse(l.Name, "LimitLine", l.Source?.File ?? "", l.Source?.Sha256 ?? "", Hash(l.Points)));
            }
    }

    private static string Hash(IEnumerable<CorrectionPoint> points) => CalDependencies.HashOf(new CorrectionTable { Points = points.ToList() });

    /// <param name="finals">The method by which the receiver measures the finals of this band (its meters, or the analyzer zoomed to each emission).</param>
    private static Dictionary<string, string> Describe(EmiScanReadback r, string finals)
    {
        var ci = CultureInfo.InvariantCulture;
        var d = new Dictionary<string, string>
        {
            ["mode"] = r.Mode,
            ["start_hz"] = r.StartHz.ToString("R", ci),
            ["stop_hz"] = r.StopHz.ToString("R", ci),
            ["rbw_hz"] = r.RbwHz.ToString("R", ci),
            ["step_hz"] = r.StepHz.ToString("R", ci),
            ["dwell_s"] = r.DwellS.ToString("R", ci),
            ["attenuation_db"] = r.AttenuationDb.ToString("R", ci),
            ["internal_preamp"] = r.PreampText,
            ["input_port"] = r.InputPort,
            ["input_coupling"] = r.Coupling,
            ["external_gain_db"] = double.IsFinite(r.ExternalGainDb) ? r.ExternalGainDb.ToString("R", ci) : "",
            ["rf_preselector"] = r.RfPreselector,
            ["scan_detector"] = r.Detector,
            ["unit"] = r.Unit,
            ["receiver_corrections"] = r.Corrections,
            ["scan_type"] = r.TypeText,
            ["scan_time_s"] = r.ScanTimeS.ToString("R", ci),
            ["finals"] = finals,
        };
        if (r.Swept || r.Analyzer)
        {
            d["receiver_calibrated_sweep_time_s"] = r.AutoScanTimeS.ToString("R", ci);
            d["sweep_time_auto"] = r.SweepTimeAuto ? "on" : "off"; // the auto setting that the band editor shows, as the read-back of the receiver gives it (item 1 of 2026-10-23)
        }
        if (r.Swept) d["dwell_auto"] = r.DwellAuto ? "on" : "off";
        if (r.Analyzer)
        {
            d["vbw_hz"] = r.VbwHz.ToString("R", ci);
            d["sweeps"] = r.SweepCount.ToString(ci);
            if (double.IsFinite(r.ReferenceLevelDbuv)) d["reference_level_dbuv"] = r.ReferenceLevelDbuv.ToString("R", ci);
        }
        return d;
    }

    private static string Mhz(double hz) => (hz / 1e6).ToString("G9", CultureInfo.InvariantCulture);
    private static string Seconds(TimeSpan t) => t.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture);
    private static string SpanText(double hz) => hz >= 1e6 ? $"{(hz / 1e6).ToString("G4", CultureInfo.InvariantCulture)} MHz" : $"{(hz / 1e3).ToString("G4", CultureInfo.InvariantCulture)} kHz";
}
