using System.Diagnostics;
using System.Globalization;
using Caffeinated.Core;

namespace Caffeinated.Drivers.Keysight;

/// <summary>
/// Keysight N9038A MXE in the EMI receiver application, as a radiated-emissions scan uses it: the Frequency
/// Scan measurement with one range of the scan table, a single stepped scan, the trace as (Hz, dBµV) pairs,
/// and final measurements with the three meters (peak, quasi-peak, EMI average).
///
/// Every command is the documented command (Keysight, "EMI Receiver Mode User's and Programmer's Reference",
/// N6141-90001, 2014 — each command cites its page). The read-only half is <see cref="MxeReceiver"/>. Before a
/// scan runs, the driver checks every group of settings against the error queue and does a READ BACK. Without
/// this, a receiver that rounded the RBW, refused an attenuation or stayed in a different mode would give a record
/// of a scan that nobody asked for. Nothing here can cause damage to the EUT. This class protects the receiver
/// input (attenuation: the plan refuses less than 10 dB) and the record.
/// </summary>
public sealed class MxeScanner : ScpiInstrument, IEmiReceiver
{
    public MxeScanner(DeviceProfile profile, ITransport transport) : base(profile, transport) { }

    /// <summary>Opens the connection only — the scan itself sets everything that is necessary for it, and init quirks would race with it.</summary>
    public override void Connect()
    {
        if (Profile.InitCommands().Count > 0)
            throw new SafetyException($"{Profile.Name}: the emissions scan itself sets up the receiver. Remove the init quirks from the profile");
        Transport.Open();
    }

    /// <summary>p.110: STATus:OPERation bit 0 = calibrating (an alignment is running).</summary>
    public void EnsureIdle()
    {
        var cond = (int)ParseNumber(GuardedQuery(":STATus:OPERation:CONDition?"), $"{Profile.Name} status");
        if ((cond & 1) != 0)
            throw new ScpiException($"{Profile.Name} does an alignment at this time. Wait until the alignment is complete (one or two minutes). Then start again");
    }

    /// <summary>The EMI application's detector names (the scan trace and the meters): POS, QPE, EAV, AVER (average), RAV (RMS average). RMS has none there: the plan keeps it to analyzer bands.</summary>
    public static string ScpiDetector(EmissionsDetector d) => d switch
    {
        EmissionsDetector.Peak => "POS",
        EmissionsDetector.QuasiPeak => "QPE",
        EmissionsDetector.CisprAverage => "EAV",
        EmissionsDetector.Average => "AVER",
        EmissionsDetector.CisprRms => "RAV",
        _ => throw new ArgumentOutOfRangeException(nameof(d), d, "the EMI receiver's meters and scan have no plain RMS detector (CISPR RMS is RAV)")
    };

    /// <summary>A detector as it reads back. The comparison is on its first three letters (the MXE answers "AVER" or "AVE", "RAV" …).</summary>
    private static string Head3(string s) => (s.Length >= 3 ? s[..3] : s).ToUpperInvariant();

    /// <summary>
    /// What the three meters measure for a band: meter 1 measures peak, and meters 2 and 3 measure the other detectors of
    /// the finals — quasi-peak and EMI average if the finals ask for nothing else (the CISPR defaults). The MXE keeps the
    /// average detector apart from its EMI detectors. With that detector, a meter that remains reads negative peak, and
    /// the driver does not use it (null).
    /// </summary>
    public static IReadOnlyList<EmissionsDetector?> MeterPlan(EmiScanSettings s)
    {
        var others = (s.FinalDetectors ?? Array.Empty<EmissionsDetector>())
            .Where(d => d is not (EmissionsDetector.Peak or EmissionsDetector.Rms)).Distinct().Take(2).ToList();
        if (!others.Contains(EmissionsDetector.Average))
            foreach (var d in new[] { EmissionsDetector.QuasiPeak, EmissionsDetector.CisprAverage })
                if (others.Count < 2 && !others.Contains(d)) others.Add(d);
        var plan = new List<EmissionsDetector?> { EmissionsDetector.Peak };
        plan.AddRange(others.Select(d => (EmissionsDetector?)d));
        while (plan.Count < 3) plan.Add(null);
        return plan;
    }

    /// <summary>Sets the three meters to the detectors of the band. Meters 2 and 3 go to peak first, so that no sequence of changes breaks the rules of the MXE (a maximum of two EMI detectors, and average apart from them).</summary>
    private void SetMeters(EmiScanSettings s)
    {
        var plan = MeterPlan(s);
        Send(":SENSe:METer2:DETector POS");
        Send(":SENSe:METer3:DETector POS");
        for (var m = 0; m < 3; m++) Send($":SENSe:METer{m + 1}:DETector {(plan[m] is { } d ? ScpiDetector(d) : "NEG")}");
    }

    /// <summary>The three values of the meters as a reading of the detectors of the band.</summary>
    private static EmiMeterReading MeterReading(double hz, EmiScanSettings s, IReadOnlyList<double> values)
    {
        var plan = MeterPlan(s);
        var read = new Dictionary<EmissionsDetector, double>();
        for (var m = 0; m < 3 && m < values.Count; m++)
            if (plan[m] is { } d) read[d] = values[m];
        return EmiMeterReading.From(hz, read);
    }

    // ---- the receiver's alignment (the lab's list of 2026-10-23, item 5) ----
    //
    // The X-Series aligns itself when its temperature drifts or its last alignment becomes old (Auto Align ON). It does
    // so during any operation that is in progress: the chamber's run of 2026-10-22 got "+1066, Align 20 Hz to 30 MHz
    // required". At the start of a run, Caffeinated EMC reads the state. The window offers to run Align Now, All and to
    // set Auto Align to off for the run; Release puts the setting back. The commands are those of the X-Series
    // (:CALibration, the same in every application). The rack did not see any of them yet — the first run with the
    // question is the rack check.

    /// <summary>The auto-align setting as the run found it before the run changed it; null = the run did not change it (nothing to put back).</summary>
    private string? _autoAlignWas;

    public EmiAlignment? Alignment()
    {
        var auto = Text(":CALibration:AUTO?");
        // if an alignment is due, READ-ONLY: the Questionable Calibration condition register — bit 14 "Align Now, All
        // required", bit 12 "Align Now, RF required" (N6141 p.141; the read does not clear a condition register).
        // NOT :CALibration:EXPired?, which RUNS the expired alignments and answers if they passed (the manual,
        // "Execute Expired Alignments") — the review of the changes of 2026-10-22 found that the driver sent it here, and
        // nobody asked for it. A firmware that does not answer gives "cannot say", never a bus fault. The driver keeps
        // for the record what the firmware leaves in the queue
        var reply = TryQuery(":STATus:QUEStionable:CALibration:CONDition?")?.Trim().TrimStart('+');
        Refusals(PollErrors());
        bool? due = int.TryParse(reply, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bits) ? (bits & (AlignAllRequiredBit | AlignRfRequiredBit)) != 0 : null;
        return new EmiAlignment(auto, due);
    }

    /// <summary>The Questionable Calibration register's "Align Now, All required" (bit 14) and "Align Now, RF required" (bit 12).</summary>
    public const int AlignAllRequiredBit = 1 << 14, AlignRfRequiredBit = 1 << 12;

    /// <summary>Align Now, All: the query form waits for the alignment (minutes) and answers 0 if it passed.</summary>
    public string Align()
    {
        var before = QueryTimeoutMs;
        QueryTimeoutMs = (int)TimeSpan.FromMinutes(10).TotalMilliseconds;
        string reply;
        try { reply = RawQuery(":CALibration:ALL?").Trim().TrimStart('+'); }
        finally { QueryTimeoutMs = before; }
        var entries = PollErrors();
        var rejected = entries.Where(e => e.TrimStart().StartsWith('-')).ToList();
        if (rejected.Count > 0) return $"the receiver refused Align Now, All: {string.Join("; ", rejected)}";
        // "An interfering user signal is not grounds for failure of Align Now, All" (the manual): it is possible that the
        // receiver skipped the RF part ("Align skipped: 50 MHz interference") and the answer is still 0 — the driver
        // reports this and does not ignore it. The alignment's own "… required - CLEARED" messages are its success, not
        // news for the run. The driver keeps anything else for the record
        var trouble = entries.Where(e => !rejected.Contains(e) && (e.Contains("skipped", StringComparison.OrdinalIgnoreCase) || e.Contains("fail", StringComparison.OrdinalIgnoreCase))).ToList();
        foreach (var e in entries.Where(e => !rejected.Contains(e) && !trouble.Contains(e) && !IsAlignmentDone(e))) NoteAdvisory(e);
        if (reply != "0") return $"the receiver's alignment did not pass (the receiver answered '{reply}', and 0 is a pass). Examine System > Alignments on the MXE";
        if (trouble.Count > 0)
            return $"the receiver's alignment answered 'passed' but also said {string.Join("; ", trouble)}. The receiver skipped a part of the alignment, or a part failed (an interfering signal: set the EUT to off and do the alignment again)";
        return "";
    }

    public void SetAutoAlign(bool on)
    {
        var was = Text(":CALibration:AUTO?");
        var wanted = on ? "ON" : "OFF";
        Send($":CALibration:AUTO {wanted}");
        RequireAccepted($"the change of auto align to {wanted}");
        var now = Text(":CALibration:AUTO?");
        if (!now.StartsWith(wanted, StringComparison.OrdinalIgnoreCase))
            throw new ScpiException($"{Profile.Name}: auto align reads back {now}, but the program set {wanted}");
        if (!was.StartsWith(wanted, StringComparison.OrdinalIgnoreCase)) _autoAlignWas ??= was; // Release puts back the setting from before the first change; if there is no change, there is nothing to report
    }

    public EmiScanReadback PrepareScan(EmiScanSettings s)
    {
        // an EMI band: the Frequency Scan of the EMI application and its meters. An analyzer band: the Spectrum Analyzer
        // application only — its sweep for the prescan and, with a zoom to each emission, its finals (TDK's current
        // method on this receiver; the lab, 2026-10-23: "it leaves it in SA and cuts span down, then uses clear write").
        // Nothing changes the application between a scan and its finals. On 2026-10-23, the finals through the meters
        // made the receiver go EMI ↔ SA at every final and set its path again, and the receiver centred the preselector
        // six times for each final
        _prepared = s;
        _live = null;
        return s.Analyzer ? PrepareAnalyzer(s) : PrepareEmi(s);
    }

    /// <summary>The band for which the receiver was last set up. It tells which application its finals and live display use.</summary>
    private EmiScanSettings? _prepared;

    private EmiScanReadback PrepareEmi(EmiScanSettings s)
    {
        // the application and the measurement (p.222, p.379). CONF:FSC is the measurement preset, so nothing that
        // a previous user or TDK left in the scan table stays for this scan.
        // The driver selects the application and does the measurement preset one time for each run. For a later set-up
        // (a band set up a second time, the next band) it writes each setting over the current value and reads it back
        // as before, without the preset. The preset sets the attenuator to its default and the preamp to off before the
        // driver sets them again: relay steps for no purpose (the lab, 2026-10-26: keep the receiver's mechanical
        // switching down)
        var first = !_presetEmi;
        if (!_selectedEmi || _inAnalyzer)
        {
            Send(":INSTrument:SELect EMI");
            Opc(TimeSpan.FromSeconds(60));
        }
        _selectedEmi = true; // from this point, the run changed the application of the receiver: Release puts SA back
        _inAnalyzer = false;
        if (first)
        {
            Send(":CONFigure:FSCan");
            Opc(TimeSpan.FromSeconds(60));
            _presetEmi = true;
        }
        StopScanSequence();
        UseInputNoExternalGain(s);

        Send(":SENSe:EMC:STANdard CISPr");                 // p.246: CISPR bandwidths and detector couplings
        Send(":UNIT:POWer DBUV");                           // p.385
        Send(":FORMat:TRACe:DATA ASCii");                   // p.437
        Send(":SENSe:FSCan:SEQuence SCAN");                 // p.473: scan only; Caffeinated EMC searches and measures
        // p.481: stepped (Discrete), a real dwell at every frequency — or swept (Smooth), one sweep across the band.
        // p.451: each has its own pair of range settings — step size and dwell time, or scan time and points — and
        // the keys of the other pair are then grey, and the receiver refuses their commands with -221
        var swept = s.Swept;
        Send(swept ? ":SENSe:FSCan:SCAN:TYPE SMOoth" : ":SENSe:FSCan:SCAN:TYPE DISCrete");
        Send(swept ? ":SENSe:FSCan:SCAN:CONTrol STPoints" : ":SENSe:FSCan:SCAN:CONTrol SDWell");
        Send(":SENSe:FSCan:SWEep:COUNt 1");                 // p.481
        // every range off, then range 1 set up while it is off, then on (p.452). The receiver examines the points of a
        // range (a maximum of 40,001, p.460) when the range goes on and when its step changes, and sets the range to OFF
        // by itself. If the driver set a range while it was on, the range would have the step of the previous scan with
        // the span of this scan for a moment, and that could cause the receiver to set it to OFF
        for (var r = 1; r <= 10; r++) Send($":SENSe:FSCan:SCAN{r}:STATe OFF");
        Send($":SENSe:FSCan:SCAN1:STARt {Num(s.StartHz)}"); // p.453
        Send($":SENSe:FSCan:SCAN1:STOP {Num(s.StopHz)}");   // p.454
        Send($":SENSe:FSCan:SCAN1:BANDwidth {Num(s.RbwHz)}"); // p.455
        if (swept)
        {
            // p.461: the points; the step follows from them (span / (points − 1)). If a smooth scan gets a step directly,
            // the receiver adjusts it to a whole number of sweep points and tells this with a -221 (p.459) — the points
            // prevent that
            Send($":SENSe:FSCan:SCAN1:POINts {s.Points}");
            Send(":SENSe:FSCan:SCAN1:TIME:AUTO ON");          // Dwell Time Auto: the smooth scan's dwell follows its sweep (the manual: in Smooth Scan only)
        }
        else
        {
            Send($":SENSe:FSCan:SCAN1:STEP {Num(s.StepHz)}");   // p.458
            Send($":SENSe:FSCan:SCAN1:TIME {Num(s.DwellS)}");   // p.457: the dwell per step
        }
        // p.467: the Autorange of the range increases the attenuation by itself on an overload (and that of its preamp),
        // during the scan, and the read-back before the scan does not see it. Thus it is off, as the preset has it, for
        // any setting that a state left
        Send(":SENSe:FSCan:SCAN1:INPut:ATTenuation:AUTO OFF");
        Send(":SENSe:FSCan:SCAN1:POWer:GAIN:AUTO OFF");
        Send($":SENSe:FSCan:SCAN1:INPut:ATTenuation {Num(s.AttenuationDb)}"); // p.465
        Send($":SENSe:FSCan:SCAN1:POWer:GAIN {(s.InternalPreamp ? "ON" : "OFF")}"); // p.465: the receiver's own preamp when the band asks for it (the receiver corrects its gain internally)
        // the scan range has a preamp band of its own, apart from that of the meters (the manual's FSCan:SCAN:POWer:GAIN:BAND,
        // LOW at preset — CONF:FSC presets it). Without this command, a 3.6–18 GHz range scanned with the low-band preamp,
        // that is, with no preamp above 3.6 GHz
        if (s.InternalPreamp) Send($":SENSe:FSCan:SCAN1:POWer:GAIN:BAND {s.PreampBandText}");
        if (_inputPortWas is not null) Send($":SENSe:FSCan:SCAN1:FEED:RF:PORT {s.PortText}"); // the range's own input (a receiver with a choice of inputs)
        Send(":SENSe:FSCan:SCAN1:STATe ON");
        if (swept)
        {
            // p.460-461: the receiver's own calibrated sweep time for this span, bandwidth and points (Scan Time Auto, the
            // sweep-time rules of the analyzer). A band that lets the receiver set the time keeps Scan Time Auto ON — a
            // time written here would set it to off, and "auto" would never get to the receiver (the lab's list of
            // 2026-10-23, item 1). A band with a time of its own gets the longer of that time and the receiver's time:
            // with less than its own time the receiver would show "Meas Uncal"; with more, the scan is only slower
            Send(":SENSe:FSCan:SCAN1:STIMe:AUTO ON");
            RequireAccepted("the settings for the swept scan");
            _autoScanTimeS = Number(":SENSe:FSCan:SCAN1:STIMe?");
            if (s.SweepTimeAuto) _askedScanTimeS = _autoScanTimeS;
            else
            {
                _askedScanTimeS = Math.Max(s.SweepTimeS, _autoScanTimeS);
                Send($":SENSe:FSCan:SCAN1:STIMe {Num(_askedScanTimeS)}");
            }
        }
        Send($":SENSe:FSCan:DETector:TRACe1 {ScpiDetector(s.Detector)}"); // p.582
        Send(":TRACe1:FSCan:UPDate ON");                    // p.581
        Send(":TRACe1:FSCan:DISPlay ON");
        Send(":TRACe2:FSCan:UPDate OFF");
        Send(":TRACe3:FSCan:UPDate OFF");
        Send(":DISPlay:WINDow:TRACe1:MODE WRITe");          // p.580: clear-write, not a hold from before

        // the meters, for the final measurements (p.249-255, p.382, p.398): fixed attenuation, no autorange,
        // peak / quasi-peak / EMI average on meters 1-3 (the CISPR defaults), the band's RBW
        Send(":SENSe:METer:ATTenuation:AUTO OFF");
        Send(":SENSe:METer:GAIN:AUTO OFF");
        Send($":SENSe:POWer:RF:ATTenuation {Num(s.AttenuationDb)}");
        Send($":SENSe:POWer:RF:GAIN:STATe {(s.InternalPreamp ? "ON" : "OFF")}"); // the input of the meters is the same as that of the scan
        // which preamp: the full-band preamp by default (the lab's list of 2026-10-23, item 4) — the low-band preamp stops
        // at 3.6 GHz, and a receiver that stays on it would scan 3.6–8 GHz with no preamp. This is one setting for all the
        // applications; the code below reads it back
        if (s.InternalPreamp) Send($":SENSe:POWer:RF:GAIN:BAND {s.PreampBandText}");
        Send($":SENSe:BANDwidth {Num(s.RbwHz)}");
        SetMeters(s);                                       // peak, and the finals' detectors (QP and EMI average by default)
        RequireAccepted("the settings for the scan");
        // the RF preselector below 3.6 GHz is an Input/Output setting. It is global to every application, and no preset
        // changes it. Caffeinated EMC keeps it as the receiver has it (TDK's states keep it on below 1 GHz, off above) and
        // READS it into the record (rf_preselector). When the driver forced it on, the setting went into the analyzer
        // prescan and stayed for TDK (the review of the fixes of 2026-10-22). If the finals want it on is a question for
        // the lab, not a silent change

        var corrections = SwitchOffReceiverCorrections();

        var rb = ReadBack(swept) with { Corrections = corrections };
        Compare("mode", rb.Mode, "EMI");
        Compare("scan type", Head3(rb.ScanType), swept ? "SMO" : "DIS");
        // the lab's MXE, 2026-10-21: the receiver accepted a range of 103,334 points setting by setting, read it back
        // exactly, and set it to OFF with no error in the queue (p.460: more than 40,001 points). The scan then ran for
        // 96 s and wrote nothing. The state of the range is the one read-back that shows this
        if (!rb.RangeOn)
            throw new ScpiException($"{Profile.Name}: scan range 1 reads back OFF. The receiver itself set the range to off (the receiver sets a range of more than " +
                                    $"{MaxRangePoints.ToString("N0", CultureInfo.InvariantCulture)} points to off without an error, N6141-90001 p.460. This scan specifies {s.Points.ToString("N0", CultureInfo.InvariantCulture)} points). Increase the step or divide the band");
        Compare("start", rb.StartHz, s.StartHz, 1);
        Compare("stop", rb.StopHz, s.StopHz, 1);
        Compare("resolution bandwidth", rb.RbwHz, s.RbwHz, s.RbwHz * 0.01);
        if (swept)
        {
            // the step is the span divided by the points minus one; the dwell follows the sweep time (p.457), so the driver checks the sweep time
            Compare("step", rb.StepHz, (s.StopHz - s.StartHz) / Math.Max(s.Points - 1, 1), s.StepHz * 0.01);
            if (rb.ScanTimeS < _askedScanTimeS * 0.99)
                throw new ScpiException($"{Profile.Name}: the sweep time reads back {rb.ScanTimeS.ToString("G4", CultureInfo.InvariantCulture)} s, but a minimum of {_askedScanTimeS.ToString("G4", CultureInfo.InvariantCulture)} s is necessary " +
                                        $"(the receiver's own calibrated time is {_autoScanTimeS.ToString("G4", CultureInfo.InvariantCulture)} s)");
            // the driver reads back the two autos that the band editor shows (item 1 of 2026-10-23): Scan Time Auto as the band has it, Dwell Time Auto always
            if (rb.SweepTimeAuto != s.SweepTimeAuto)
                throw new ScpiException($"{Profile.Name}: Scan Time Auto reads back {(rb.SweepTimeAuto ? "ON" : "OFF")}, but the band {(s.SweepTimeAuto ? "lets the receiver set the sweep time" : $"specifies {s.SweepTimeS.ToString("G4", CultureInfo.InvariantCulture)} s")}");
            // p.458, p.461: "Auto Scan Time and Auto Dwell Time are always coupled" — a scan time of the band's own sets both to off
            if (rb.DwellAuto != s.SweepTimeAuto)
                throw new ScpiException($"{Profile.Name}: Dwell Time Auto reads back {(rb.DwellAuto ? "ON" : "OFF")}, but Scan Time Auto is {(s.SweepTimeAuto ? "ON" : "OFF")}. The manual says that the two are always coupled (p.461)");
        }
        else
        {
            Compare("step", rb.StepHz, s.StepHz, s.StepHz * 0.01);
            Compare("dwell", rb.DwellS, s.DwellS, Math.Max(s.DwellS * 0.01, 1e-6));
        }
        Compare("attenuation", rb.AttenuationDb, s.AttenuationDb, 0.01);
        if (rb.InternalPreamp != s.InternalPreamp) throw new ScpiException($"{Profile.Name}: the internal preamp reads back {(rb.InternalPreamp ? "ON" : "OFF")}, but the program set {(s.InternalPreamp ? "ON" : "OFF")}");
        ComparePreampBand(rb, s);
        if (s.InternalPreamp)
        {
            // the scan range's own band and the meters' preamp state (the finals measure through the meters)
            ComparePreampBand(rb with { PreampBand = Text(":SENSe:FSCan:SCAN1:POWer:GAIN:BAND?") }, s);
            if (Text(":SENSe:POWer:RF:GAIN:STATe?") is not ("1" or "ON"))
                throw new ScpiException($"{Profile.Name}: the meters' internal preamp reads back OFF, but the band specifies the preamp. The meters would measure the finals without the preamp");
        }
        Compare("scan detector", Head3(rb.Detector), Head3(ScpiDetector(s.Detector)));
        if (Text(":SENSe:FSCan:SCAN1:INPut:ATTenuation:AUTO?") is "1" or "ON")
            throw new ScpiException($"{Profile.Name}: the scan range's Autorange reads back ON. The receiver itself would change the attenuation during the scan");
        var meters = MeterPlan(s);
        for (var m = 0; m < 3; m++)
            if (meters[m] is { } md) Compare($"meter {m + 1} detector", Head3(Text($":SENSe:METer{m + 1}:DETector?")), Head3(ScpiDetector(md)));
        Compare("amplitude unit", rb.Unit, "DBUV");
        rb = WithInput(rb, s);
        if (_inputPortWas is not null && PortName(Text(":SENSe:FSCan:SCAN1:FEED:RF:PORT?")) is var rangePort && rangePort != s.PortText)
            throw new ScpiException($"{Profile.Name}: scan range 1 reads back input {rangePort}, but the program set {s.InputText}");
        return rb with { RfPreselector = ReadRfPreselector() };
    }

    // ---- the input: the band's (RF Input 1 unless it says 2), no External Gain (the review of 2026-10-22; per band 2026-10-24) ----

    /// <summary>The RF input as the run found it (null: the receiver has no choice of input, or the driver did not ask yet); Release puts it back.</summary>
    private string? _inputPortWas;
    /// <summary>The RF coupling as the run found it ("AC"/"DC"; null: the receiver has no choice, or the driver did not ask yet); Release puts it back.</summary>
    private string? _couplingWas;
    private string _couplingUsed = "";
    /// <summary>The External Gain as the run found it, dB (null: the driver did not ask yet); Release puts it back.</summary>
    private double? _externalGainWas;
    private bool _inputAsked;

    /// <summary>The RF preselector (below 3.6 GHz) as the receiver has it, read only: "on", "off", or "not read" (a receiver or measurement without one).</summary>
    private string ReadRfPreselector()
    {
        var presel = TryQuery(":SENSe:POWer:RF:RFPSelector?")?.Trim().TrimStart('+').ToUpperInvariant();
        Refusals(PollErrors());
        return presel is "1" or "ON" ? "on" : presel is "0" or "OFF" ? "off" : "not read";
    }

    /// <summary>
    /// Sets the RF input of the band (1 unless the band says 2) and no External Gain, as the tables of Caffeinated EMC
    /// assume. The two are Input/Output settings that no mode preset or measurement preset changes (the manual). Thus
    /// the settings that TDK or the front panel left would have gone into the run, and nobody would have seen them: the
    /// other input (TDK runs the 30 MHz–1 GHz of the 10 m chamber on Input 2), or an External Gain that the receiver
    /// subtracts from every reading. The driver keeps the settings that were there, and Release puts them back. A
    /// receiver with one input refuses the question (-113/-221): it has nothing to select, and the driver sends
    /// nothing — and the driver refuses a band that asks for Input 2.
    /// </summary>
    private void UseInputNoExternalGain(EmiScanSettings s)
    {
        if (!_inputAsked)
        {
            _inputAsked = true;
            var port = TryQuery(":SENSe:FEED:RF:PORT?")?.Trim().Trim('"').ToUpperInvariant();
            var refused = Refusals(PollErrors());
            _inputPortWas = refused.Count == 0 && port is { Length: > 0 } ? port : null;
            _externalGainWas = Number(":SENSe:CORRection:SA:RF:GAIN?");
            var coupling = TryQuery(":INPut:COUPling?")?.Trim().Trim('"').ToUpperInvariant();
            var noCoupling = Refusals(PollErrors());
            _couplingWas = noCoupling.Count == 0 && coupling is "AC" or "DC" ? coupling : null;
            _couplingUsed = _couplingWas ?? "";
        }
        if (_inputPortWas is null && s.RfInput == 2)
            throw new ScpiException($"{Profile.Name} cannot select an RF input (the receiver refused the query), but the band specifies RF Input 2");
        // the driver remembers immediately what it sends: after a refusal below, Release still knows what to put back
        if (_inputPortWas is not null) { Send($":SENSe:FEED:RF:PORT {s.PortText}"); _inputPortUsed = s.PortText; }
        Send(":SENSe:CORRection:SA:RF:GAIN 0");
        // the coupling of the band (TDK: DC below 30 MHz, where the AC coupling of the MXE is not specified). A model with
        // one coupling answers the question with that coupling (the manual: some models are AC only, the 30 GHz and up DC
        // only) and refuses the other value (-224). The driver sends the command only when the band asks for a change.
        // Thus a band on the receiver's own coupling runs on any model, and the driver refuses a band that asks for the
        // other coupling, with the message of the receiver
        if (_couplingWas is null && s.Coupling == EmissionsInputCoupling.Dc)
            throw new ScpiException($"{Profile.Name} cannot select an RF coupling (the receiver refused the query), but the band specifies DC coupling");
        if (_couplingWas is not null && _couplingUsed != s.CouplingText)
        {
            Send($":INPut:COUPling {s.CouplingText}");
            _couplingUsed = s.CouplingText;
        }
        RequireAccepted($"the selection of {s.InputText}, {s.CouplingText} coupled, with no External Gain (a receiver with only one coupling refuses the other coupling)");
    }

    /// <summary>An input as the receiver answers it, with the name that Caffeinated EMC gives it: RFIN or RFIN2 (the manual's own example writes INP2, p.468).</summary>
    private static string PortName(string reply) => reply.Trim().Trim('"').ToUpperInvariant() switch
    {
        "INP2" or "INPUT2" => "RFIN2",
        "INP" or "INP1" or "INPUT" or "INPUT1" => "RFIN",
        var p => p,
    };

    /// <summary>The input on which this run last measured (RFIN or RFIN2): Release reports it together with the input that it puts back.</summary>
    private string _inputPortUsed = "RFIN";

    /// <summary>Reads the input and the External Gain back into a read-back. The driver refuses them unless they are the input of the band and 0 dB.</summary>
    private EmiScanReadback WithInput(EmiScanReadback rb, EmiScanSettings s)
    {
        var port = _inputPortWas is null ? "one input" : Text(":SENSe:FEED:RF:PORT?").Trim().Trim('"').ToUpperInvariant();
        if (_inputPortWas is not null && port != s.PortText)
            throw new ScpiException($"{Profile.Name}: the RF input reads back {port}, but the program set {s.InputText}. The receiver measures the band's antenna cable on {s.InputText}");
        var gain = Number(":SENSe:CORRection:SA:RF:GAIN?");
        if (Math.Abs(gain) > 0.005)
            throw new ScpiException($"{Profile.Name}: the External Gain reads back {gain.ToString("G4", CultureInfo.InvariantCulture)} dB, but the program set 0. Each reading would be incorrect by this value");
        var coupling = _couplingWas is null ? "fixed" : Text(":INPut:COUPling?").Trim().Trim('"').ToUpperInvariant();
        if (_couplingWas is not null && coupling != s.CouplingText)
            throw new ScpiException($"{Profile.Name}: the RF coupling reads back {coupling}, but the program set {s.CouplingText}");
        return rb with { InputPort = port, ExternalGainDb = gain, Coupling = coupling };
    }

    /// <summary>With the preamp on, its band must read back as set: a low-band preamp above 3.6 GHz is no preamp, and the levels would be incorrect by its gain.</summary>
    private void ComparePreampBand(EmiScanReadback rb, EmiScanSettings s)
    {
        if (!s.InternalPreamp) return;
        if (!rb.PreampBand.StartsWith(s.PreampBandText, StringComparison.OrdinalIgnoreCase))
            throw new ScpiException($"{Profile.Name}: the internal preamp's band reads back '{rb.PreampBand}', but the program set {s.PreampBandText}. " +
                                    (s.PreampFullBand ? "A receiver without the full-band preamp option has only the low band (to 3.6 GHz). Set the band's preamp to low band, or use an external preamp"
                                                      : "The receiver selected a different band. The scan would not be the specified scan"));
    }

    // ---- the Spectrum Analyzer application: TDK's prescan on this receiver ----
    //
    // TDK's states for the lab's MXE ([share]\state screen shots, 2020-02-13: Mode Analyzer,
    // 5 sweeps, max hold, sweep time Auto, input "1, EMI, AC", RBW 9 kHz / VBW 30 Hz below 1 GHz and 1 MHz / 3 MHz
    // above, internal preamp on, the preselector on below 1 GHz) run the prescan as a spectrum analyzer sweep, not as
    // the Frequency Scan of the EMI application. The commands are those of the X-Series Spectrum Analyzer mode (the
    // swept SA measurement). The lab's MXE ran them from 2026-10-22, and the driver reads back every one. An analyzer
    // band never selects the EMI application: its finals are also in the analyzer ("the finals in the analyzer",
    // below). Thus the driver sets the path of the receiver one time for each band, and nothing changes between a scan
    // and its finals.

    /// <summary>The reference level, in dBµV, of the analyzer if a band names none: the 100 dBµV of TDK's states, so that a loud emission stays on the screen (a band can set its own: the Analyzer tab of the editor).</summary>
    public const double ReferenceLevelDbuv = EmissionsBand.DefaultReferenceLevelDbuv;

    /// <summary>The receiver is in the Spectrum Analyzer application with the sweep of the band set up. The finals of an EMI band select the EMI application again; the finals of an analyzer band stay here.</summary>
    private bool _inAnalyzer;

    /// <inheritdoc/>
    public CancellationToken Cancellation { get; set; }

    /// <summary>How frequently a wait asks the receiver if it is complete, and thus how soon a stop gets to the receiver.</summary>
    public static readonly TimeSpan CompletionPoll = TimeSpan.FromMilliseconds(250);

    /// <summary>The X-Series detector names: POSitive (peak), QPEak, EAVerage (CISPR average). They read back as their short forms.</summary>
    public static string AnalyzerDetector(EmissionsDetector d) => d switch
    {
        EmissionsDetector.Peak => "POSitive",
        EmissionsDetector.QuasiPeak => "QPEak",
        EmissionsDetector.CisprAverage => "EAVerage",
        EmissionsDetector.Average => "AVERage",
        EmissionsDetector.Rms => "AVERage",
        EmissionsDetector.CisprRms => "RAVerage",
        _ => throw new ArgumentOutOfRangeException(nameof(d))
    };

    /// <summary>The Legacy trace switch as the run found it ("1"/"ON" = on; "" = off or no such switch; null = the driver did not ask yet); Release puts it back.</summary>
    private string? _legacyTraceWas;

    /// <summary>
    /// Sets the Legacy trace behaviour of the Swept SA to off for the run (SA manual p.393, :CONTrol:COMPatible:TRACe).
    /// When it is on, a single Max Hold "causes one sweep only" — TDK's 5-sweep hold would be one sweep, and the record
    /// would still say 5. No preset changes it, so the setting that a state or the front panel left stays. The driver
    /// reads it one time for each run and sets it to off if it is on, and Release puts it back. A receiver without the
    /// switch refuses the question: there is nothing to do. The rack did not see this yet.
    /// </summary>
    private void LegacyTraceOff()
    {
        if (_legacyTraceWas is not null) return;
        var reply = TryQuery(":CONTrol:COMPatible:TRACe?")?.Trim().ToUpperInvariant();
        _legacyTraceWas = Refusals(PollErrors()).Count == 0 && reply is "1" or "ON" ? reply : "";
        if (_legacyTraceWas.Length == 0) return;
        Send(":CONTrol:COMPatible:TRACe OFF");
        RequireAccepted("the change of the analyzer's Legacy trace behaviour to off (a single max hold would be one sweep)");
        if (Text(":CONTrol:COMPatible:TRACe?") is "1" or "ON")
            throw new ScpiException($"{Profile.Name}: the analyzer's Legacy trace switch reads back ON. A max hold of two or more sweeps would be one sweep");
    }

    private EmiScanReadback PrepareAnalyzer(EmiScanSettings s)
    {
        if (s.Points > MaxRangePoints)
            throw new ScpiException($"{Profile.Name}: an analyzer sweep of {s.Points.ToString("N0", CultureInfo.InvariantCulture)} points is more than the {MaxRangePoints.ToString("N0", CultureInfo.InvariantCulture)} points that the receiver can sweep. Increase the step or divide the band");
        if (!_inAnalyzer)
        {
            Send(":INSTrument:SELect SA");
            Opc(TimeSpan.FromSeconds(60));
        }
        _inAnalyzer = true;
        if (!_presetSa)
        {
            Send(":CONFigure:SANalyzer");                   // the swept SA measurement, preset: one time for each run (see PrepareEmi)
            Opc(TimeSpan.FromSeconds(60));
            _presetSa = true;
        }
        else
        {
            // the setting that the finals of a band left and that the preset would have cleared: the analyzer's own average type
            if (_averageTypeSet) { Send(":SENSe:AVERage:TYPE:AUTO ON"); _averageTypeSet = false; }
            Send(":CALCulate:MARKer1:MODE OFF");
        }
        LegacyTraceOff();
        UseInputNoExternalGain(s);                          // the input settings belong to the instrument, in every application: the driver sets them again and reads them back below
        var corrections = SwitchOffReceiverCorrections();   // the receiver's own corrections off — Input/Output, the same in every application
        Send(":INITiate:CONTinuous OFF");                   // single: nothing sweeps until the scan starts a sweep
        Send(":SENSe:EMC:STANdard CISPr");                  // the CISPR (6 dB) bandwidths, also in the analyzer
        Send(":UNIT:POWer DBUV");
        Send(":FORMat:TRACe:DATA ASCii");
        Send($":SENSe:FREQuency:STARt {Num(s.StartHz)}");
        Send($":SENSe:FREQuency:STOP {Num(s.StopHz)}");
        Send(":SENSe:BANDwidth:RESolution:AUTO OFF");
        Send($":SENSe:BANDwidth:RESolution {Num(s.RbwHz)}");
        if (s.VbwHz > 0)
        {
            Send(":SENSe:BANDwidth:VIDeo:AUTO OFF");
            Send($":SENSe:BANDwidth:VIDeo {Num(s.VbwHz)}");
        }
        else Send(":SENSe:BANDwidth:VIDeo:AUTO ON");
        Send($":SENSe:SWEep:POINts {s.Points}");           // a point at every step: the grid of the trace is the grid of the template
        Send($":SENSe:DETector:TRACe1 {AnalyzerDetector(s.Detector)}");
        SetAverageType(s.Detector);
        Send(":SENSe:POWer:RF:ATTenuation:AUTO OFF");
        Send($":SENSe:POWer:RF:ATTenuation {Num(s.AttenuationDb)}");
        Send($":SENSe:POWer:RF:GAIN:STATe {(s.InternalPreamp ? "ON" : "OFF")}"); // the receiver's own preamp when the band asks for it
        if (s.InternalPreamp) Send($":SENSe:POWer:RF:GAIN:BAND {s.PreampBandText}"); // full band by default (item 4 of 2026-10-23); the low band stops at 3.6 GHz
        RequireAccepted("the settings for the analyzer");
        Send($":DISPlay:WINDow:TRACe:Y:SCALe:RLEVel {Num(s.ReferenceLevelDbuv)}");
        // the reference level is display scaling: with low attenuation the MXE clips it to its maximum and tells this with
        // -222 "clipped" (chamber 2026-10-22: at 0 dB, 100 dBµV clipped to -20 dBm, and the run refused). Its maximum is
        // the value that is necessary here, and the driver reads the value that the MXE selected back into the record
        foreach (var e in Refusals(PollErrors()))
            if (!(e.Contains("-222") && e.Contains("clipped", StringComparison.OrdinalIgnoreCase)))
                throw new ScpiException($"{Profile.Name} refused the reference level: {e}");
        Send(":TRACe1:TYPE WRITe");                         // clear-write until a scan holds
        Send(":TRACe1:UPDate ON");
        Send(":TRACe1:DISPlay ON");
        for (var t = 2; t <= 6; t++)
        {
            Send($":TRACe{t}:UPDate OFF");
            Send($":TRACe{t}:DISPlay OFF");
        }
        Send($":SENSe:AVERage:COUNt {s.SweepCount}");      // the hold number: a single scan runs this many sweeps into the max hold
        // the analyzer's own calibrated sweep time for this span, bandwidth and points (Sweep Time Auto, as TDK's states
        // run it). A band that lets the analyzer set the time keeps Auto ON: a time written here sets it to off. The
        // chamber's run of 2026-10-22 shows the effect — the driver read the analyzer's own 34.7 ms, then wrote 2.6 s,
        // and every sweep was 75 times slower than TDK's (the lab's list of 2026-10-23, item 1). A band with a time of its
        // own gets the longer of that time and the analyzer's time: with less than its own time the analyzer would show
        // "Meas Uncal"; with more, the sweep is only slower
        Send(":SENSe:SWEep:TIME:AUTO ON");
        RequireAccepted("the settings for the analyzer sweep");
        _autoScanTimeS = Number(":SENSe:SWEep:TIME?");
        if (s.SweepTimeAuto) _askedScanTimeS = _autoScanTimeS;
        else
        {
            _askedScanTimeS = Math.Max(s.SweepTimeS, _autoScanTimeS);
            Send($":SENSe:SWEep:TIME {Num(_askedScanTimeS)}");
            RequireAccepted("the analyzer's sweep time");
        }

        var rb = ReadBackAnalyzer();
        Compare("mode", rb.Mode, "SA");
        Compare("start", rb.StartHz, s.StartHz, 1);
        Compare("stop", rb.StopHz, s.StopHz, 1);
        Compare("resolution bandwidth", rb.RbwHz, s.RbwHz, s.RbwHz * 0.01);
        if (s.VbwHz > 0) Compare("video bandwidth", rb.VbwHz, s.VbwHz, s.VbwHz * 0.01);
        Compare("step (sweep points)", rb.StepHz, (s.StopHz - s.StartHz) / Math.Max(s.Points - 1, 1), s.StepHz * 0.01);
        if (rb.ScanTimeS < _askedScanTimeS * 0.99)
            throw new ScpiException($"{Profile.Name}: the sweep time reads back {rb.ScanTimeS.ToString("G4", CultureInfo.InvariantCulture)} s, but a minimum of {_askedScanTimeS.ToString("G4", CultureInfo.InvariantCulture)} s is necessary (the analyzer's own calibrated time is {_autoScanTimeS.ToString("G4", CultureInfo.InvariantCulture)} s)");
        if (rb.SweepTimeAuto != s.SweepTimeAuto)
            throw new ScpiException($"{Profile.Name}: Sweep Time Auto reads back {(rb.SweepTimeAuto ? "ON" : "OFF")}, but the band {(s.SweepTimeAuto ? "lets the analyzer set the sweep time" : $"specifies {s.SweepTimeS.ToString("G4", CultureInfo.InvariantCulture)} s")}");
        Compare("attenuation", rb.AttenuationDb, s.AttenuationDb, 0.01);
        if (rb.InternalPreamp != s.InternalPreamp) throw new ScpiException($"{Profile.Name}: the internal preamp reads back {(rb.InternalPreamp ? "ON" : "OFF")}, but the program set {(s.InternalPreamp ? "ON" : "OFF")}");
        ComparePreampBand(rb, s);
        Compare("scan detector", Head3(rb.Detector), Head3(AnalyzerDetector(s.Detector)));
        CheckAverageType(s.Detector);
        Compare("amplitude unit", rb.Unit, "DBUV");
        if (rb.SweepCount != s.SweepCount) throw new ScpiException($"{Profile.Name}: the hold number reads back {rb.SweepCount}, but the band specifies {s.SweepCount} sweep(s)");
        return WithInput(rb, s) with { Corrections = corrections, RfPreselector = ReadRfPreselector() };
    }

    /// <summary>The settings that the Spectrum Analyzer application reports.</summary>
    public EmiScanReadback ReadBackAnalyzer()
    {
        var start = Number(":SENSe:FREQuency:STARt?");
        var stop = Number(":SENSe:FREQuency:STOP?");
        var points = (int)Number(":SENSe:SWEep:POINts?");
        return new EmiScanReadback(
            Text(":INSTrument:SELect?"),
            start, stop,
            Number(":SENSe:BANDwidth:RESolution?"),
            points > 1 ? (stop - start) / (points - 1) : 0,
            0,
            Number(":SENSe:POWer:RF:ATTenuation?"),
            Text(":SENSe:POWer:RF:GAIN:STATe?") is "1" or "ON",
            Text(":SENSe:DETector:TRACe1?"),
            Text(":UNIT:POWer?"),
            ScanType: "SA",
            ScanTimeS: Number(":SENSe:SWEep:TIME?"),
            AutoScanTimeS: _autoScanTimeS,
            VbwHz: Number(":SENSe:BANDwidth:VIDeo?"),
            SweepCount: (int)Number(":SENSe:AVERage:COUNt?"),
            ReferenceLevelDbuv: Number(":DISPlay:WINDow:TRACe:Y:SCALe:RLEVel?"),
            SweepTimeAuto: Text(":SENSe:SWEep:TIME:AUTO?") is "1" or "ON",
            PreampBand: Text(":SENSe:POWer:RF:GAIN:BAND?"));
    }

    /// <summary>Trace 1 of the analyzer as (Hz, dBµV): the amplitudes that it lists, on the grid of the sweep (start, stop, points).</summary>
    private List<(double Hz, double Dbuv)> AnalyzerTrace(EmiScanSettings s, out int noData)
    {
        var reply = GuardedQuery(":TRACe:DATA? TRACE1");
        var values = reply.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                          .Select(v => ParseNumber(v, $"{Profile.Name} trace point")).ToList();
        var n = values.Count;
        var step = n > 1 ? (s.StopHz - s.StartHz) / (n - 1) : 0;
        var trace = new List<(double Hz, double Dbuv)>(n);
        noData = 0;
        for (var i = 0; i < n; i++)
        {
            // the analyzer's own "no data" (−1000 dBm, or a hold point that no sweep wrote) is much less than any reading, and much less than the mark
            if (values[i] < NoDataDbuv) { noData++; continue; }
            trace.Add((s.StartHz + i * step, values[i]));
        }
        return trace;
    }

    /// <summary>Marks every point of the analyzer's trace 1 (its length is the sweep points), so that a point that a sweep never writes is known.</summary>
    private void MarkAnalyzerTrace(EmiScanSettings s)
    {
        Send(":TRACe:DATA TRACE1," + string.Join(",", Enumerable.Repeat(TraceMarkDbuv.ToString("F0", CultureInfo.InvariantCulture), s.Points)));
        RequireAccepted($"the marks on the analyzer's trace 1 ({s.Points} points) before the sweep (without the marks, Caffeinated EMC cannot show that the trace is the trace of this scan)");
    }

    /// <summary>A scan at a fixed position: the hold number of sweeps into the max hold, single, then the trace (TDK's five sweeps).</summary>
    private IReadOnlyList<(double Hz, double Dbuv)> RunAnalyzerSweeps(EmiScanSettings s)
    {
        EnsureAnalyzer();
        _live = null;
        Send(":INITiate:CONTinuous OFF");
        Send(s.SweepCount > 1 ? ":TRACe1:TYPE MAXHold" : ":TRACe1:TYPE WRITe");
        MarkAnalyzerTrace(s);
        Send(":INITiate:IMMediate");
        Opc(ScanTimeout(s));
        RequireAccepted("the analyzer's sweeps");
        var trace = AnalyzerTrace(s, out var noData);
        Send(":TRACe1:TYPE WRITe");
        RequireAccepted("the end of the analyzer's hold");
        CheckAnalyzerTrace(s, trace, noData, $"{s.SweepCount} sweep(s)");
        return trace;
    }

    private void CheckAnalyzerTrace(EmiScanSettings s, List<(double Hz, double Dbuv)> trace, int noData, string what)
    {
        var marks = trace.Count(p => Math.Abs(p.Dbuv - TraceMarkDbuv) < 0.01);
        var total = trace.Count + noData;
        if (total > 0 && noData == total)
            throw new ScpiException($"{Profile.Name}: the analyzer wrote nothing. Each of the {total} trace points holds the analyzer's 'no data' value");
        if (marks + noData > 0)
            throw new ScpiException($"{Profile.Name}: the analyzer never swept {marks + noData} of {total} trace points in {what}. The trace is not a complete scan. The program records nothing from the trace");
        if (trace.Count == 0) throw new ScpiException($"{Profile.Name}: the analyzer gave no trace");
        if (trace.Count != s.Points)
            throw new ScpiException($"{Profile.Name}: the trace has {trace.Count} points, but the sweep has {s.Points}. This is not the trace of this scan");
    }

    /// <summary>
    /// The max hold of the analyzer during a movement: trace 1 in max hold, marked, and the sweep continuous until
    /// <see cref="StopAnalyzerMaxHold"/>. The hold must run through the full travel. The driver first sets the Avg Mode
    /// of the analyzer (<c>AVERage:TCONtrol</c>) to Exponential, because in Repeat the analyzer clears a hold trace
    /// after each hold number of sweeps (the 5 of the band) and starts again — and it is possible that the last user of
    /// the receiver left it in Repeat. The lab's list of 2026-10-23, item 3 ("maxhold not resetting every 5 sweeps"):
    /// the chamber's trace of 2026-10-22 shows that the hold increased for 39 s, approximately 15 sweeps, without a
    /// decrease. That was the mode in which the receiver was by chance. Now the driver sets it, reads it back and
    /// records it (<see cref="DescribeMaxHold"/>).
    /// </summary>
    private void StartAnalyzerMaxHold(EmiScanSettings s)
    {
        EnsureAnalyzer();
        _live = null;
        Send(":INITiate:CONTinuous OFF");
        Opc(TimeSpan.FromSeconds(60));
        Send(":TRACe1:TYPE MAXHold");
        // Avg Mode (AVERage:TCONtrol) is not a command of the Swept SA of the MXE: the lab's receiver answered -113
        // "Undefined header" (chamber, 2026-10-23, the first run with it) and the manual names no such command. There,
        // the Average/Hold Number only counts the sweeps of a hold, and a restart "does not restart Max Hold and Min
        // Hold", so the analyzer never clears a hold at the count. The driver asks and accepts a refusal: it sets a
        // receiver with the key to Exponential and reads it back; a receiver without the key continues, and the record
        // tells which of the two applied. Anything else in the queue is a refusal as before
        Send(":SENSe:AVERage:TCONtrol EXPonential");
        var refused = Refusals(PollErrors());
        if (refused.Count == 0)
        {
            var mode = Text(":SENSe:AVERage:TCONtrol?");
            if (!mode.StartsWith("EXP", StringComparison.OrdinalIgnoreCase))
                throw new ScpiException($"{Profile.Name}: Avg Mode reads back '{mode}', but the program set Exponential. In Repeat, the analyzer would clear the max hold after each {s.SweepCount} sweep(s) while the positioner moves");
            _maxHoldNote = $"the hold ran through the whole travel, never cleared (Avg Mode Exponential, read back; the band's {s.SweepCount} sweeps apply at a fixed position)";
        }
        else if (refused.All(e => e.Contains("-113")))
            _maxHoldNote = $"the hold ran through the whole travel: this receiver's analyzer has no Avg Mode (-113 to AVERage:TCONtrol), and its max hold is never cleared at the hold number (the band's {s.SweepCount} sweeps apply at a fixed position)";
        else
            throw new ScpiException($"{Profile.Name} refused the setting that lets the analyzer's hold continue after the hold number (Avg Mode Exponential):{string.Join("; ", refused)}");
        MarkAnalyzerTrace(s);
        Send(":INITiate:CONTinuous ON");
        RequireAccepted("the start of the analyzer's max hold");
        _maxHold = Stopwatch.StartNew();
    }

    private string _maxHoldNote = "";

    /// <summary>How the receiver held the last max hold during a movement, for the record: "" for the EMI application's own scan, which has no hold number at which it resets.</summary>
    public string DescribeMaxHold() => _maxHoldNote;

    /// <summary>The time of one sweep as the receiver runs it: the time that the receiver selected if the band left it to auto. If not, the longer of the requested time and the yardstick.</summary>
    private double OneSweepS(EmiScanSettings s) => s.SweepTimeAuto && _askedScanTimeS > 0 ? _askedScanTimeS : Math.Max(_askedScanTimeS, s.SweepS);

    private IReadOnlyList<(double Hz, double Dbuv)> StopAnalyzerMaxHold(EmiScanSettings s)
    {
        var sweep = OneSweepS(s);
        Pause(TimeSpan.FromSeconds(sweep * 1.2 + 0.3));
        var trace = AnalyzerTrace(s, out var noData);
        LastMaxHold = _maxHold?.Elapsed ?? TimeSpan.Zero;
        _maxHold = null;
        Send(":INITiate:CONTinuous OFF");
        Opc(TimeSpan.FromSeconds(60));
        Send(":TRACe1:TYPE WRITe");
        RequireAccepted("the stop of the analyzer's max hold");
        CheckAnalyzerTrace(s, trace, noData, $"{LastMaxHold.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture)} s of max hold");
        return trace;
    }

    /// <summary>Selects the Spectrum Analyzer application again after the meters of a final (the settings of the sweep are its own and stay through the change).</summary>
    private void EnsureAnalyzer()
    {
        if (_inAnalyzer) return;
        Send(":INSTrument:SELect SA");
        Opc(TimeSpan.FromSeconds(60));
        if (!Text(":INSTrument:SELect?").Equals("SA", StringComparison.OrdinalIgnoreCase))
            throw new ScpiException($"{Profile.Name} did not select the Spectrum Analyzer application again for the scan");
        _inAnalyzer = true;
    }

    /// <summary>Selects the EMI application again for the meters after an analyzer sweep (their settings stay through the change).</summary>
    private void EnsureEmi()
    {
        if (!_inAnalyzer) return;
        Send(":INSTrument:SELect EMI");
        Opc(TimeSpan.FromSeconds(60));
        if (!Text(":INSTrument:SELect?").Equals("EMI", StringComparison.OrdinalIgnoreCase))
            throw new ScpiException($"{Profile.Name} did not select the EMI application again for the meters");
        _inAnalyzer = false;
    }

    /// <summary>
    /// After the measurement preset, the Frequency Scan runs continuously. The receiver refuses every scan-sequence
    /// setting while a scan sequence runs (the EMC standard p.246, the sequence p.473, the scan type and control, the
    /// sweep count, the scan table while several ranges run, the single/continuous of the meters p.576): "-221,
    /// Settings conflict; Function not available while measurement is running" — the lab's MXE, 2026-10-20, three times.
    /// Single first, then the Stop key, then *OPC?. This sequence is necessary because "when the scan sequence = Scan
    /// Only and no scan is running, changing [continuous/single] will start a scan", and with a scan in progress it
    /// "will finish the current scan and stop" (p.573) — in the two cases a scan would still be in progress.
    /// [:SENSe]:FSCan:SCAN:ABORt is the Stop key (p.574).
    /// </summary>
    private void StopScanSequence()
    {
        Send(":INITiate2:CONTinuous OFF");   // p.573: single scan
        Send(":SENSe:FSCan:SCAN:ABORt");      // p.574: Stop — the scan in progress, or the scan that single started
        Opc(TimeSpan.FromSeconds(60));
        RequireAccepted("the stop of the scan that the measurement preset started");
    }

    /// <summary>The highest correction set that the receiver has (p.184: CSET1-8; older firmware had four).</summary>
    public const int CorrectionSets = 8;

    /// <summary>The "Apply Corrections" switch as the receiver had it before this connection first set it to off; null = this connection did not change it yet.</summary>
    private bool? _correctionsWereApplied;
    private string _correctionsWere = "";

    /// <summary>
    /// The receiver's own amplitude corrections (p.183-193): a maximum of eight sets of frequency/dB pairs that the
    /// receiver adds to every trace and meter reading when "Apply Corrections" is on. It is possible that TDK or a
    /// front-panel user left them on; they stay through a measurement preset and a power cycle. Caffeinated EMC applies
    /// the antenna factor, cable loss and preamp gain itself. Thus a receiver correction that stays on would count the
    /// chain two times — an incorrect level that the read-back of the scan settings cannot see. For this reason the
    /// driver reads what is on, sets "Apply Corrections" to off and reads it back. It does not change the sets
    /// themselves, and <see cref="Release"/> puts the switch back as it was, for the next program.
    /// Returns "off", or what was on, for the record.
    /// </summary>
    private string SwitchOffReceiverCorrections()
    {
        var applied = Text(":SENSe:CORRection:CSET:ALL:STATe?") is "1" or "ON";
        var on = new List<int>();
        // sets 1-4 are in every X-Series firmware: the driver asks with the strict query. Sets 5-8 came later (p.184,
        // x.14.50): a firmware without them gives NO reply, and the guarded query would read that as a dead bus. Thus the
        // driver asks for them one time without the ladder, and no reply (or anything but 0/1) means "no such set"; the
        // driver clears the error that the query leaves
        for (var n = 1; n <= 4; n++)
            if (Text($":SENSe:CORRection:CSET{n}:STATe?") is "1" or "ON") on.Add(n);
        for (var n = 5; n <= CorrectionSets; n++)
        {
            var reply = TryQuery($":SENSe:CORRection:CSET{n}:STATe?")?.Trim().ToUpperInvariant();
            if (reply is not ("0" or "1" or "ON" or "OFF")) { DrainErrors(); break; }
            if (reply is "1" or "ON") on.Add(n);
        }
        // the first band of a run sees the receiver as the last user left it; later bands see it as this run left it
        if (_correctionsWereApplied is null)
        {
            _correctionsWereApplied = applied;
            _correctionsMattered = applied && on.Count > 0;
            _correctionsWere = !applied ? "off"
                : on.Count == 0 ? "Apply Corrections was on with no set on (nothing applied)"
                : $"Apply Corrections was on, correction set(s) {string.Join(", ", on)} on";
        }
        Send(":SENSe:CORRection:CSET:ALL:STATe OFF"); // p.193: the receiver applies no set, for any state of the set itself
        RequireAccepted("the change of the receiver's amplitude corrections to off");
        if (Text(":SENSe:CORRection:CSET:ALL:STATe?") is "1" or "ON")
            throw new ScpiException($"{Profile.Name}: Apply Corrections reads back ON after the program set it to OFF. The receiver would add its own corrections to the corrections of Caffeinated EMC");
        return _correctionsMattered ? $"switched off for the scan ({_correctionsWere}); restored at the end" : "off";
    }

    private bool _correctionsMattered;

    /// <summary>The maximum number of points that a Frequency Scan range (and all ranges together) can hold: with more, the receiver sets the range to off (p.460).</summary>
    public const int MaxRangePoints = 40_001;

    /// <summary>
    /// The receiver's "no data": −1000 dBm, which the dBµV unit shows as −893.01. A trace point holds it before a scan
    /// writes the point, and after a scan that wrote nothing (2026-10-21: every point, after a 96 s "scan" for which
    /// the receiver set the range to off).
    /// </summary>
    public const double NoDataDbuv = -500;

    /// <summary>A swept scan: the receiver's own calibrated sweep time, and the time that the driver requested (the longer of that time and the time of the template).</summary>
    private double _autoScanTimeS, _askedScanTimeS;

    /// <param name="swept">The scan is a swept scan: the driver also reads back its sweep time (in a stepped scan that key is grey, and the time is the dwell multiplied by the steps).</param>
    public EmiScanReadback ReadBack(bool swept = false)
    {
        var rb = new EmiScanReadback(
            Text(":INSTrument:SELect?"),
            Number(":SENSe:FSCan:SCAN1:STARt?"),
            Number(":SENSe:FSCan:SCAN1:STOP?"),
            Number(":SENSe:FSCan:SCAN1:BANDwidth?"),
            Number(":SENSe:FSCan:SCAN1:STEP?"),
            Number(":SENSe:FSCan:SCAN1:TIME?"),
            Number(":SENSe:FSCan:SCAN1:INPut:ATTenuation?"),
            Text(":SENSe:FSCan:SCAN1:POWer:GAIN?") is "1" or "ON",
            Text(":SENSe:FSCan:DETector:TRACe1?"),
            Text(":UNIT:POWer?"),
            RangeOn: Text(":SENSe:FSCan:SCAN1:STATe?") is "1" or "ON", // p.452
            ScanType: Text(":SENSe:FSCan:SCAN:TYPE?"),                  // p.481
            PreampBand: Text(":SENSe:POWer:RF:GAIN:BAND?"));            // the internal preamp's band: FULL or LOW (item 4 of 2026-10-23)
        if (swept) return rb with
        {
            ScanTimeS = Number(":SENSe:FSCan:SCAN1:STIMe?"), AutoScanTimeS = _autoScanTimeS, // p.460
            SweepTimeAuto = Text(":SENSe:FSCan:SCAN1:STIMe:AUTO?") is "1" or "ON",            // p.461: Scan Time Auto
            DwellAuto = Text(":SENSe:FSCan:SCAN1:TIME:AUTO?") is "1" or "ON",                 // p.457: Dwell Time Auto
        };
        var points = rb.StepHz > 0 && rb.StopHz > rb.StartHz ? (int)Math.Floor((rb.StopHz - rb.StartHz) / rb.StepHz + 1e-9) + 1 : 0;
        return rb with { ScanTimeS = Math.Round(rb.DwellS * Math.Max(points - 1, 0), 6) };
    }

    /// <summary>
    /// The level that the driver writes into every point of trace 1 before a scan. It is much less than any level that
    /// the receiver can read (its noise floor is above −20 dBµV at 200 Hz RBW), so the scan did not write a point that
    /// still holds it.
    /// </summary>
    public const double TraceMarkDbuv = -150;

    /// <summary>The time, after *OPC?, that the trace is permitted to take to lose its last mark before the driver refuses the scan; null (the default) = the scan's own timeout.</summary>
    public TimeSpan? FreshTraceTimeout { get; set; }

    /// <summary>The number of times that the driver fetched the trace of the last scan again because *OPC? answered before the scan wrote every point.</summary>
    public int LastScanRefetches { get; private set; }

    public IReadOnlyList<(double Hz, double Dbuv)> RunScan(EmiScanSettings s)
    {
        if (s.Analyzer) return RunAnalyzerSweeps(s);
        // The proof that the trace is the trace of THIS scan: the driver marks every point first (p.587: TRACe:FSCan
        // TRACE1,<data> writes the trace). Thus the driver can never fetch a trace from an earlier scan — that of the
        // other polarisation, with the same frequencies and point count — as the trace of this scan. *OPC? (p.144) can
        // also answer before the full sequence is complete. The trace then still holds marks, and the driver fetches
        // it again until no mark remains.
        //
        // The list that the driver sends must be as long as the trace is NOW ("sweep points will affect the amount of
        // data", p.587). A trace keeps the length of the scan that last wrote it — the aborted scan of the preset, a
        // scan of TDK — until this scan runs: the lab's MXE refused a list with the length of this scan with -222 "Data
        // out of range;Invalid list data" (2026-10-20). Thus the driver asks the trace for its length and marks all of
        // it. An old trace of a different length is then all marks, and so is a trace of this length; an empty trace
        // has nothing that could look like the trace of this scan.
        MarkTrace();

        // p.574: INIT2:IMM starts the scan sequence
        Send(":INITiate2:IMMediate");
        Opc(ScanTimeout(s));
        RequireAccepted("the scan");

        var deadline = DateTime.UtcNow + (FreshTraceTimeout ?? ScanTimeout(s));
        var pause = TimeSpan.FromSeconds(Math.Clamp(s.Expected.TotalSeconds / 20, 0.2, 5));
        LastScanRefetches = 0;
        List<(double Hz, double Dbuv)> trace;
        while (true)
        {
            // p.379: FETCh:FSCan2? returns trace 1 as x,y pairs — Hz and the Y-axis unit (dBµV, set above)
            trace = ParsePairs(GuardedQuery(":FETCh:FSCan2?"), out var unwritten, out var noData);
            var marks = trace.Count(p => Math.Abs(p.Dbuv - TraceMarkDbuv) < 0.01);
            var total = trace.Count + unwritten + noData;
            // the first fetch shows two conditions, and no wait for late points is necessary. The lab's MXE, 2026-10-21:
            // the 16,167 points of the previous scan, 30–1000 MHz, each at "no data", after a 96 s "scan" through
            // 1.8–8 GHz for which the receiver set the range to off (p.460): the receiver cleared the trace (the marks
            // were not there) and wrote nothing. A trace that still holds its marks is a different condition: a scan
            // that is not complete (the code below waits for it)
            if (trace.Count > 0)
            {
                var lo = trace.Min(p => p.Hz);
                var hi = trace.Max(p => p.Hz);
                if (lo < s.StartHz - s.StepHz || hi > s.StopHz + s.StepHz)
                    throw new ScpiException($"{Profile.Name}: the trace is for {(lo / 1e6).ToString("G9", CultureInfo.InvariantCulture)}–{(hi / 1e6).ToString("G9", CultureInfo.InvariantCulture)} MHz, not the {(s.StartHz / 1e6).ToString("G9", CultureInfo.InvariantCulture)}–{(s.StopHz / 1e6).ToString("G9", CultureInfo.InvariantCulture)} MHz of this scan. " +
                                            "The receiver still holds the trace of the previous scan, thus this scan wrote nothing. The receiver set the range of this scan to off or refused the range (more than 40,001 points?). This is not the trace of this scan");
            }
            if (total > 0 && noData == total)
                throw new ScpiException($"{Profile.Name}: the scan wrote nothing. Each of the {total} trace points holds the receiver's 'no data' value (−1000 dBm). " +
                                        "The receiver cleared the trace and measured nothing, thus the receiver did not apply the scan table (a range that the receiver set to off: more than 40,001 points?)");
            var pending = marks + unwritten + noData;
            if (pending == 0 && trace.Count > 0) break;
            if (DateTime.UtcNow > deadline)
                throw new ScpiException($"{Profile.Name}: the scan never wrote {pending} of {total} trace points " +
                                        $"(after {(FreshTraceTimeout ?? ScanTimeout(s)).TotalSeconds.ToString("F0", CultureInfo.InvariantCulture)} s, these points still hold the mark that the program set before the scan). The trace is not the trace of this scan. The program records nothing from the trace");
            LastScanRefetches++;
            Pause(pause);
        }

        if (trace.Count == 0) throw new ScpiException($"{Profile.Name}: the scan gave no trace");
        if (trace.Count < s.Points * 0.9)
            throw new ScpiException($"{Profile.Name}: the trace has {trace.Count} points, but the scan has {s.Points}. The scan is not complete");
        return trace;
    }

    /// <summary>Marks every point of trace 1, with its current length, so that a point that a scan never writes is known (see <see cref="RunScan"/>).</summary>
    private void MarkTrace()
    {
        var current = CurrentTraceLength();
        if (current > 0)
        {
            Send(":TRACe:FSCan:DATA TRACE1," + string.Join(",", Enumerable.Repeat(TraceMarkDbuv.ToString("F0", CultureInfo.InvariantCulture), current)));
            RequireAccepted($"the marks on trace 1 ({current} points) before the scan (without the marks, Caffeinated EMC cannot show that the trace is the trace of this scan)");
        }
    }

    private Stopwatch? _maxHold;

    /// <summary>The time that the last max-hold scan ran, from its start to the fetch that stopped it.</summary>
    public TimeSpan LastMaxHold { get; private set; }

    /// <summary>
    /// p.580: trace 1 in max hold. Then p.573: with the sequence Scan Only and no scan in progress, a change to
    /// continuous starts a scan, and the scan runs sweep after sweep until Stop. The trace holds the highest level at
    /// each frequency while the positioner moves. Only a CHANGE of single/continuous starts a scan, so the driver first
    /// puts the receiver in the known state — single, stopped — as the set-up does. Then it marks the trace, so that a
    /// point that a sweep never wrote is known at the end.
    /// </summary>
    public void StartMaxHold(EmiScanSettings s)
    {
        _maxHoldNote = "";
        if (s.Analyzer) { StartAnalyzerMaxHold(s); return; }
        StopScanSequence();
        MarkTrace();
        Send(":DISPlay:WINDow:TRACe1:MODE MAXHold");
        Send(":INITiate2:CONTinuous ON");
        RequireAccepted("the start of the max-hold scan");
        _maxHold = Stopwatch.StartNew();
    }

    /// <summary>The max-hold trace as it is while the scan continues. A point that still holds the mark (no sweep yet, in the seconds of the first sweep) is not included.</summary>
    public IReadOnlyList<(double Hz, double Dbuv)> PeekTrace(EmiScanSettings s) =>
        (s.Analyzer ? AnalyzerTrace(s, out _) : ParsePairs(GuardedQuery(":FETCh:FSCan2?"), out _, out _)).Where(p => p.Dbuv > TraceMarkDbuv + 1).ToList();

    /// <summary>
    /// One more sweep after the movement (so that the sweep includes the position where the movement stopped), then the
    /// trace, then Stop (p.574) and the trace mode back to clear-write. The driver checks the trace as it checks the
    /// trace of a scan: a minimum of one sweep on every point (no point still marked), the frequencies of this band,
    /// and no "no data".
    /// </summary>
    public IReadOnlyList<(double Hz, double Dbuv)> StopMaxHold(EmiScanSettings s)
    {
        if (s.Analyzer) return StopAnalyzerMaxHold(s);
        var sweep = OneSweepS(s);
        Pause(TimeSpan.FromSeconds(sweep * 1.2 + 0.3));
        var trace = ParsePairs(GuardedQuery(":FETCh:FSCan2?"), out var unwritten, out var noData);
        LastMaxHold = _maxHold?.Elapsed ?? TimeSpan.Zero;
        _maxHold = null;
        Send(":SENSe:FSCan:SCAN:ABORt");
        Opc(TimeSpan.FromSeconds(60));
        Send(":DISPlay:WINDow:TRACe1:MODE WRITe");
        RequireAccepted("the stop of the max-hold scan");

        var marks = trace.Count(p => Math.Abs(p.Dbuv - TraceMarkDbuv) < 0.01);
        var total = trace.Count + unwritten + noData;
        if (trace.Count > 0)
        {
            var lo = trace.Min(p => p.Hz);
            var hi = trace.Max(p => p.Hz);
            if (lo < s.StartHz - s.StepHz || hi > s.StopHz + s.StepHz)
                throw new ScpiException($"{Profile.Name}: the trace is for {(lo / 1e6).ToString("G9", CultureInfo.InvariantCulture)}–{(hi / 1e6).ToString("G9", CultureInfo.InvariantCulture)} MHz, not the {(s.StartHz / 1e6).ToString("G9", CultureInfo.InvariantCulture)}–{(s.StopHz / 1e6).ToString("G9", CultureInfo.InvariantCulture)} MHz of this scan. This is not the trace of this scan");
        }
        if (total > 0 && noData == total)
            throw new ScpiException($"{Profile.Name}: the max-hold scan wrote nothing. Each of the {total} trace points holds the receiver's 'no data' value");
        if (marks + unwritten + noData > 0)
            throw new ScpiException($"{Profile.Name}: the receiver never swept {marks + unwritten + noData} of {total} trace points in {LastMaxHold.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture)} s of max hold. The trace is not a complete scan. The program records nothing from the trace");
        if (trace.Count == 0) throw new ScpiException($"{Profile.Name}: the max-hold scan gave no trace");
        if (trace.Count < s.Points * 0.9)
            throw new ScpiException($"{Profile.Name}: the trace has {trace.Count} points, but the scan has {s.Points}. The scan is not complete");
        return trace;
    }

    /// <summary>
    /// An EMI band: p.403, FREQ:CENT tunes the meters; p.576, continuous — the meter display of the MXE then shows the
    /// emission live. An analyzer band: the analyzer has a zoom to the emission and sweeps (<see cref="ShowLiveInAnalyzer"/>).
    /// </summary>
    public void ShowLive(double hz)
    {
        if (_prepared is { Analyzer: true } band) { ShowLiveInAnalyzer(hz, band); return; }
        EnsureEmi();
        Send($":SENSe:FREQuency:CENTer {Num(hz)}");
        Send(":INITiate:CONTinuous ON");
        RequireAccepted($"the commands to tune the meters to {(hz / 1e6).ToString("G9", CultureInfo.InvariantCulture)} MHz to maximise the emission");
    }

    /// <summary>
    /// p.252: CALCulate:METer:POWer? answers the current values of the meters. While the meters run (ShowLive), that is
    /// the level at that moment, and the caller can read it as frequently as it asks. A value that is not a reading (a
    /// meter off, -1000 dBm) is null. The rack did not show yet if the query answers while the meters are continuous.
    /// </summary>
    public EmiMeterReading? PeekMeters(double hz)
    {
        if (_prepared is { Analyzer: true } band) return PeekInAnalyzer(band);
        string reply;
        try { reply = GuardedQuery(":CALCulate:METer:POWer?"); }
        catch (ScpiException) { return null; }
        var values = reply.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(v => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : double.NaN).ToList();
        if (values.Count < 3 || values.Take(3).Any(v => !double.IsFinite(v) || v < -150 || v > 300)) return null;
        return _prepared is { } prepared ? MeterReading(hz, prepared, values) : new EmiMeterReading(hz, values[0], values[1], values[2]);
    }

    /// <summary>
    /// The Questionable Integrity event register latches until a read, and the read clears it (N6141-90001 p.128).
    /// The X-Series Instrument Messages manual (N9020-90095, "Condition Errors 101 to 199, Measurement Integrity"):
    /// bit 4 is Input Overload — ADC over range, I/Q over range, the RF Preselector Overload of the MXE. It "always
    /// sets the status bit", but it gets to the error queue only with SYST:ERR:OVER on. Bit 3 is the Uncalibrated
    /// summary (its sub-register: bit 0 Meas Uncal); bit 0 is the Signal summary; bit 13 is Settings Alert (a warning:
    /// sweep rate unavailable, span:RBW too big …); bit 12 has no message in that manual. The EMI Receiver reference
    /// (p.275) was read to name bit 12 for the receiver's own overload, so bit 12 still counts as an overload in the
    /// EMI application — but not in the Spectrum Analyzer application. There, the lab's MXE set it after every sweep of
    /// the first analyzer prescans (2026-10-21: 4096 after each scan, 12288 immediately after the EMI→SA change) with
    /// no overload, and the scans got the incorrect mark "input overload". In the two cases, the record keeps the bits
    /// that the driver read together with the verdict.
    /// </summary>
    public EmiIntegrity Integrity()
    {
        string reply;
        try { reply = GuardedQuery(":STATus:QUEStionable:INTegrity:EVENt?").Trim().TrimStart('+'); }
        catch (ScpiException ex) { return new EmiIntegrity(false, false, ex.Message); }
        if (!int.TryParse(reply, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bits))
            return new EmiIntegrity(false, false, $"answered '{reply}', not a number");
        var detail = $"integrity {bits}";
        // the sub-registers behind the summary bits. The driver reads them (and thus clears them) only when their summary shows that something is there
        if ((bits & 1) != 0) detail += $", signal {SubRegister(":STATus:QUEStionable:INTegrity:SIGNal:EVENt?")}";
        if ((bits & 8) != 0) detail += $", uncalibrated {SubRegister(":STATus:QUEStionable:INTegrity:UNCalibrated:EVENt?")}";
        var overload = (bits & 16) != 0 || (!_inAnalyzer && (bits & 4096) != 0);
        // the two manuals name bit 12 Input Overload (EMI p.275; the Input Overload Enable of the SA reference). In the
        // analyzer the driver does not count it — the lab's MXE set it after every analyzer sweep with no overload
        // (2026-10-21) — but reports it. Thus the record shows it until the rack shows what it means there (SYST:ERR:OVER ON
        // gives the message with it)
        if (_inAnalyzer && (bits & 4096) != 0) detail += " (bit 12 set: Input Overload by the manuals; not counted in the analyzer — see the record's notes)";
        return new EmiIntegrity(overload, (bits & 8) != 0, Bits: detail);
    }

    private string SubRegister(string query)
    {
        try { return GuardedQuery(query).Trim().TrimStart('+'); }
        catch (ScpiException ex) { return $"unreadable ({ex.Message})"; }
    }

    /// <summary>
    /// The number of points that trace 1 holds at this moment (p.587: TRACe:FSCan:DATA? TRACE1 lists its amplitudes) —
    /// the length that a list written to it must have. A receiver that has no trace to give (an error for the query)
    /// holds no points.
    /// </summary>
    private int CurrentTraceLength()
    {
        string reply;
        try { reply = GuardedQuery(":TRACe:FSCan:DATA? TRACE1"); }
        catch (ScpiException) { return 0; }
        return reply.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length;
    }

    public EmiMeterReading Measure(double hz, EmiScanSettings band, double dwellS) =>
        band.Analyzer ? MeasureInAnalyzer(hz, band, dwellS) : MeasureWithMeters(hz, band, dwellS);

    /// <summary>An EMI band's final: the receiver's meters tuned to the frequency, one dwell, all three detectors.</summary>
    private EmiMeterReading MeasureWithMeters(double hz, EmiScanSettings band, double dwellS)
    {
        // p.403: FREQ:CENT tunes the meters; p.252: one dwell for all three; p.576: single, then INIT:IMM
        EnsureEmi();
        Send($":SENSe:FREQuency:CENTer {Num(hz)}");
        Send($":SENSe:METer:DETector:DWELl {Num(dwellS)}");
        Send(":INITiate:CONTinuous OFF");
        RequireAccepted($"the commands to tune the meters to {(hz / 1e6).ToString("G9", CultureInfo.InvariantCulture)} MHz");
        // above 3.6 GHz the driver first centres the YIG preselector on the frequency: "Presel Center is required prior to
        // any measurement for best (and warranted) amplitude accuracy" (the manual; its tuning drifts with temperature
        // and time, and a passband with incorrect tuning only attenuates — the final reads low, in the direction of a
        // pass). TDK's finals do it through Measure at Marker with Center Presel on. Here: marker 1 at the frequency,
        // Presel Center, then the measurement. The *OPC? of the measurement waits for the two. If a receiver does not
        // centre (no preselector, key grey), the record tells this
        var centring = band.CentrePreselector && hz > PreselectorFromHz;
        var presel = centring ? CentrePreselector(hz, ":CALCulate:FSCan:MARKer1") : NotCentred(band, hz);
        Send(":INITiate:IMMediate");
        // for a quasi-peak meter, its filter time is necessary in addition to the dwell (p.403 notes); the centring of the preselector takes a few seconds more
        Opc(TimeSpan.FromSeconds(dwellS * 3 + 30 + (centring ? 30 : 0)));
        var values = GuardedQuery(":CALCulate:METer:POWer?")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(v => ParseNumber(v, $"{Profile.Name} meter reading")).ToList();
        if (values.Count < 3) throw new ScpiException($"{Profile.Name}: the receiver gave {values.Count} meter reading(s), but the program set up three meters");
        // p.252: "the minimum data value if the meter is off" — not a reading
        if (values.Take(3).Any(v => !double.IsFinite(v) || v < -150 || v > 300))
            throw new ScpiException($"{Profile.Name}: a meter answered {string.Join(", ", values.Take(3))} at {(hz / 1e6).ToString("G9", CultureInfo.InvariantCulture)} MHz. That is the answer of a meter that is off or has an overload, not a reading");
        // the adjustment of the centring. The driver reads it after the guarded meter read (which showed that the queue was clean)
        if (centring && presel.Length == 0) presel = PreselectorAdjust(hz);
        return MeterReading(hz, _prepared ?? band, values) with { Preselector = presel }; // the meters as they were set up
    }

    /// <summary>
    /// Marker 1 at the frequency, then Presel Center. The manual's rule for the key also applies to the command: "the
    /// analyzer performs the preselector calibration on that marker's frequency". *OPC? answers after a subsequent
    /// measurement is complete — the measurement of the final itself. Any entry that the centring put in the queue,
    /// positive or negative (but not an alignment message), means that the centring did not occur: the method reports
    /// it. "" if the receiver accepted the centring with no message (<see cref="PreselectorAdjust"/> then tells the
    /// adjustment).
    /// </summary>
    private string CentrePreselector(double hz, string marker)
    {
        Send($"{marker}:MODE POSition");
        Send($"{marker}:X {Num(hz)}");
        Send(":SENSe:POWer:RF:PCENter");
        var said = PollErrors().Where(e => !IsAlignmentMessage(e)).ToList();
        return said.Count > 0 ? $"the preselector could NOT be centred at {(hz / 1e6).ToString("F3", CultureInfo.InvariantCulture)} MHz ({said[0]}): the reading may be low by its tuning error" : "";
    }

    /// <summary>A centring that the receiver accepted with no message, in the words of the record: "centred" only if its adjustment answers.</summary>
    private string PreselectorAdjust(double hz)
    {
        var adjust = TryQuery(":SENSe:POWer:RF:PADJust?");
        var refused = Refusals(PollErrors());
        return refused.Count == 0 && adjust is { } a && double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out var adj)
            ? $"preselector centred at {(hz / 1e6).ToString("F3", CultureInfo.InvariantCulture)} MHz (adjust {(adj / 1e6).ToString("F1", CultureInfo.InvariantCulture)} MHz)"
            : $"preselector centring asked at {(hz / 1e6).ToString("F3", CultureInfo.InvariantCulture)} MHz; its adjustment did not read back{(refused.Count > 0 ? $" ({refused[0]})" : "")}";
    }

    /// <summary>The frequency at which the microwave (YIG) preselector of the MXE replaces the RF path: 3.6 GHz.</summary>
    public const double PreselectorFromHz = 3.6e9;

    // ---- the finals in the analyzer: TDK's current way on this receiver ----
    //
    // TDK Emissions Lab (its manual p.190, "Running a Final Measurements Test"): zoom to the frequency with a span of
    // two times the CISPR bandwidth for the band (400 Hz at 200 Hz, 18 kHz at 9 kHz, 240 kHz at 120 kHz). Do a peak
    // search on the signal and put the peak at the centre. Search again (and centre one more time only if the peak
    // increased by 1.5 dB or more). Then measure at that frequency with the detectors, for the set sweeps at the sweep
    // time of the set-up, and keep the maximum. The lab (2026-10-23): "currently it leaves it in SA and cuts span
    // down, then uses clear write".
    // Thus, here: the analyzer stays selected, with a zoom to the final span of the band around the prescan point,
    // with FinalPoints points, trace 1 only, clear-write, single. (The X-Series runs one CISPR detector at a time: a
    // quasi-peak on one active trace changes every active trace to quasi-peak — SA manual N9060-90027,
    // Trace/Detector.) Above 3.6 GHz the driver centres the preselector one time, at the prescan frequency, before
    // the first sweep. One sweep at the analyzer's own time finds the peak, and the driver centres the final on it
    // again (as it centred the finals of the meters at quarter steps). A second sweep confirms the peak if it moved.
    // Then there is one sweep for each detector on trace 1, each with a minimum of the dwell of the final — or the
    // analyzer's own time if that is longer: an EMI detector takes the time that is necessary for it. The driver
    // reads every detector at the point of the peak sweep. The driver never changes the attenuator, preamp, input
    // and application between finals, so nothing in the receiver clicks (the chamber, 2026-10-23: the finals through
    // the meters made the receiver go EMI ↔ SA at every final and centre the preselector six times for each final).
    // The rack did not see these yet: centre/span, the detector changes on trace 1, the marker. The driver reads
    // back every setting and guards every command.

    /// <summary>The sweep points of a final's zoomed span: 201 (a 2 MHz span at 1 MHz RBW in 10 kHz steps; 240 kHz at 120 kHz in 1.2 kHz).</summary>
    public const int FinalPoints = 201;

    /// <summary>TDK's rule (p.190): the driver centres the final again only if the second search finds the peak higher by this value, in dB.</summary>
    public const double RecentreAgainDb = 1.5;

    /// <summary>
    /// The detectors that the finals of a band measure in the analyzer, in the sequence of their sweeps: peak first
    /// (the frequency of the reading is that of the peak), then each other detector that the finals ask for, in the
    /// sequence in which Caffeinated EMC lists them. Each has one sweep, on trace 1: the X-Series runs one CISPR detector
    /// at a time — "When one of the CISPR detectors is selected, it is only possible to have that one detector so all
    /// active traces change to that detector" (Spectrum Analyzer Mode Reference N9060-90027, Trace/Detector) — and its
    /// Average Type is one setting for every trace.
    /// </summary>
    public static IReadOnlyList<EmissionsDetector> FinalDetectors(EmiScanSettings s)
    {
        var asked = s.FinalDetectors ?? Array.Empty<EmissionsDetector>();
        return new[] { EmissionsDetector.Peak }.Concat(Enum.GetValues<EmissionsDetector>().Where(d => d != EmissionsDetector.Peak && asked.Contains(d))).ToList();
    }

    /// <summary>
    /// The Average Type of the analyzer for a detector that averages: RMS (power) for RMS, voltage (SCALar) for the
    /// average detector. The other detectors do not change it. The rack did not see this yet (the
    /// <c>[:SENSe]:AVERage:TYPE</c> of the X-Series Swept SA); <see cref="CheckAverageType"/> reads it back.
    /// </summary>
    private void SetAverageType(EmissionsDetector d)
    {
        if (d == EmissionsDetector.Rms) Send(":SENSe:AVERage:TYPE RMS");
        else if (d == EmissionsDetector.Average) Send(":SENSe:AVERage:TYPE SCALar");
        else return;
        _averageTypeSet = true;
    }

    /// <summary>The set-up of a band set the average type of the analyzer (the next set-up puts it back to auto, the value of the preset).</summary>
    private bool _averageTypeSet;

    /// <summary>This run did the preset of the EMI / SA measurement one time: later set-ups write their settings without it.</summary>
    private bool _presetEmi, _presetSa;

    private void CheckAverageType(EmissionsDetector d)
    {
        if (d is not (EmissionsDetector.Rms or EmissionsDetector.Average)) return;
        var type = Head3(Text(":SENSe:AVERage:TYPE?"));
        var want = d == EmissionsDetector.Rms ? "RMS" : "SCA";
        if (type != want)
            throw new ScpiException($"{Profile.Name}: the analyzer's average type reads back {type}, but the program set the average type {(d == EmissionsDetector.Rms ? "RMS (power)" : "voltage")} for the {EmissionsDetectors.Long(d)} detector");
    }

    /// <summary>How this receiver measures the finals of a band, for the record.</summary>
    public string DescribeFinals(EmiScanSettings s)
    {
        if (!s.Analyzer)
            return $"the EMI receiver's meters ({string.Join(", ", MeterPlan(s).OfType<EmissionsDetector>().Select(EmissionsDetectors.Long))}), tuned to each emission for the final's dwell" +
                   (s.RecentreFinals ? ", re-centred first at quarter steps" : "");
        var span = s.EffectiveFinalSpanHz;
        var ratio = s.RbwHz > 0 ? (span / s.RbwHz).ToString("G3", CultureInfo.InvariantCulture) : "?";
        var detectors = string.Join(", ", FinalDetectors(s).Select(EmissionsDetectors.Long));
        return $"in the analyzer (TDK's way): span {SpanText(span)} ({ratio} × RBW) around each emission, {FinalPoints} points, clear write on trace 1, " +
               $"{(s.RecentreFinals ? "a peak search then " : "")}one sweep per detector ({detectors}), each of at least the final's dwell across the span " +
               $"(each point is swept for its share of it, not watched for the whole dwell; the analyzer runs one CISPR detector at a time); " +
               (s.CentrePreselector ? "Presel Center once per final above 3.6 GHz" : "the preselector left as it is");
    }

    private static string SpanText(double hz) => hz >= 1e6
        ? $"{(hz / 1e6).ToString("G4", CultureInfo.InvariantCulture)} MHz"
        : $"{(hz / 1e3).ToString("G4", CultureInfo.InvariantCulture)} kHz";

    /// <summary>The grid of the zoomed sweep: start, stop and the step between its points.</summary>
    private readonly record struct Zoom(double StartHz, double StopHz, double StepHz)
    {
        /// <summary>The video bandwidth that the driver read back after the zoom, Hz (NaN if not read).</summary>
        public double VbwHz { get; init; }
        public double HzAt(int i) => StartHz + i * StepHz;
        public int IndexOf(double hz) => StepHz > 0 ? (int)Math.Round((hz - StartHz) / StepHz) : 0;
    }

    /// <summary>
    /// Zooms the analyzer to a final: the final span of the band, then the centre (span first, so that the centre never
    /// moves the sweep out of the range of the receiver), then the points. Trace 1 only (clear-write, peak detector; the
    /// other traces are not active and not shown — an active trace would change to the CISPR detector that trace 1 gets
    /// next). VBW and sweep time to the analyzer (the 30 Hz VBW at 9 kHz of the prescan, TDK's state, would
    /// video-average the peak — low on an impulsive emission, and slow). Single. The driver reads back the centre,
    /// span, points and the detector.
    /// </summary>
    private Zoom ZoomTo(double hz, EmiScanSettings s)
    {
        EnsureAnalyzer();
        _live = null; // a live sweep stops when the analyzer gets a new zoom
        var span = s.EffectiveFinalSpanHz;
        Send(":INITiate:CONTinuous OFF");
        Opc(TimeSpan.FromSeconds(60)); // a continuous sweep is complete, so the single sweep that follows is a new sweep
        Send($":SENSe:FREQuency:SPAN {Num(span)}");
        Send($":SENSe:FREQuency:CENTer {Num(hz)}");
        Send($":SENSe:SWEep:POINts {FinalPoints}");
        for (var n = 2; n <= 6; n++) { Send($":TRACe{n}:UPDate OFF"); Send($":TRACe{n}:DISPlay OFF"); }
        Send(":TRACe1:TYPE WRITe");
        Send(":TRACe1:UPDate ON");
        Send(":TRACe1:DISPlay ON");
        Send($":SENSe:DETector:TRACe1 {AnalyzerDetector(EmissionsDetector.Peak)}");
        // the video bandwidth for a peak measurement with a spectrum analyzer: a minimum of three times the resolution
        // bandwidth (ANSI C63.4-2014 4.2.4.1; CISPR 25 4.4.1), or the band's own if that is wider — never the auto
        // coupling of the analyzer (1:1 on the X-Series), which would video-average a pulsed emission to a lower level.
        // This is the same :SENSe:BANDwidth:VIDeo that the scan sets (above). The driver reads it back and records it
        // with the final
        var vbw = Math.Max(3 * s.RbwHz, s.VbwHz);
        Send(":SENSe:BANDwidth:VIDeo:AUTO OFF");
        Send($":SENSe:BANDwidth:VIDeo {Num(vbw)}");
        Send(":SENSe:SWEep:TIME:AUTO ON");
        RequireAccepted($"the commands to zoom the analyzer to {(hz / 1e6).ToString("G9", CultureInfo.InvariantCulture)} MHz");
        var centre = Number(":SENSe:FREQuency:CENTer?");
        var readSpan = Number(":SENSe:FREQuency:SPAN?");
        var points = (int)Number(":SENSe:SWEep:POINts?");
        var readVbw = Number(":SENSe:BANDwidth:VIDeo?");
        Compare("the final's centre", centre, hz, Math.Max(1, span * 1e-4));
        Compare("the final's span", readSpan, span, span * 0.01);
        if (points != FinalPoints) throw new ScpiException($"{Profile.Name}: the final's sweep points read back {points}, but the program set {FinalPoints}");
        Compare("trace 1 detector", Head3(Text(":SENSe:DETector:TRACe1?")), Head3(AnalyzerDetector(EmissionsDetector.Peak)));
        // the analyzer adjusts the value to its own 1-3-10 steps: a value narrower than 3 × RBW is the one thing that the driver does not accept
        if (readVbw < 3 * s.RbwHz * 0.99)
            throw new ScpiException($"{Profile.Name}: the final's video bandwidth reads back {(readVbw / 1e3).ToString("G4", CultureInfo.InvariantCulture)} kHz, but the program set a minimum of " +
                                    $"{(3 * s.RbwHz / 1e3).ToString("G4", CultureInfo.InvariantCulture)} kHz (3 × RBW, ANSI C63.4 4.2.4.1)");
        return new Zoom(centre - readSpan / 2, centre + readSpan / 2, points > 1 ? readSpan / (points - 1) : 0) { VbwHz = readVbw };
    }

    /// <summary>
    /// Gives trace 1 the detector of a final (and, for the average and RMS detectors, the average type of the analyzer —
    /// one setting for every trace) and reads it back. A detector that the analyzer changed "due to physical
    /// constraints" reads back differently, and the driver refuses it here.
    /// </summary>
    private void DetectorOnTrace1(EmissionsDetector d)
    {
        SetAverageType(d);
        Send($":SENSe:DETector:TRACe1 {AnalyzerDetector(d)}");
        RequireAccepted($"the {EmissionsDetectors.Long(d)} detector on trace 1");
        Compare($"trace 1 detector ({EmissionsDetectors.Long(d)})", Head3(Text(":SENSe:DETector:TRACe1?")), Head3(AnalyzerDetector(d)));
        CheckAverageType(d);
    }


    /// <summary>Trace <paramref name="n"/> of the zoomed sweep, dBµV per point (NaN where the analyzer holds "no data"). The driver refuses it unless it has the points of the zoom.</summary>
    private double[] ZoomTrace(int n)
    {
        var reply = GuardedQuery($":TRACe:DATA? TRACE{n}");
        var values = reply.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                          .Select(v => ParseNumber(v, $"{Profile.Name} trace {n} point")).ToArray();
        if (values.Length != FinalPoints)
            throw new ScpiException($"{Profile.Name}: trace {n} has {values.Length} points, but the final's sweep has {FinalPoints}. This is not the trace of this final");
        for (var i = 0; i < values.Length; i++) if (values[i] < NoDataDbuv) values[i] = double.NaN;
        return values;
    }

    /// <summary>The point of the highest level of the trace; -1 if the trace holds nothing.</summary>
    private static int PeakIndex(double[] trace)
    {
        var best = -1;
        for (var i = 0; i < trace.Length; i++)
            if (!double.IsNaN(trace[i]) && (best < 0 || trace[i] > trace[best])) best = i;
        return best;
    }

    /// <summary>
    /// The highest point of the zoom of a final that is in the band. A final at the edge of the band zooms half its span
    /// out of the band, and a peak there belongs to a different band (it is possible that the limit and tables of this
    /// band do not include it — a run stopped "outside its coverage" at 1000.08 MHz). -1 if the part of the zoom in the
    /// band holds nothing.
    /// </summary>
    private static int PeakIndexIn(double[] trace, Zoom zoom, EmiScanSettings band)
    {
        var best = -1;
        for (var i = 0; i < trace.Length; i++)
        {
            var hz = zoom.HzAt(i);
            if (hz < band.StartHz - 1e-6 || hz > band.StopHz + 1e-6 || double.IsNaN(trace[i])) continue;
            if (best < 0 || trace[i] > trace[best]) best = i;
        }
        return best;
    }

    /// <summary>One single sweep of the zoomed span, and the wait for it (a quasi-peak or EMI-average sweep is slow; a centring takes a few seconds more).</summary>
    private void SweepOnce(string what, double sweepS, bool centring = false)
    {
        Send(":INITiate:IMMediate");
        Opc(TimeSpan.FromSeconds(sweepS * 3 + 30 + (centring ? 30 : 0)));
        RequireAccepted(what);
    }

    /// <summary>The band does not centre the preselector above 3.6 GHz: the reading tells this. "" where there is nothing to tell.</summary>
    private static string NotCentred(EmiScanSettings band, double hz) =>
        !band.CentrePreselector && hz > PreselectorFromHz ? $"preselector not centred at {(hz / 1e6).ToString("F3", CultureInfo.InvariantCulture)} MHz (the band's choice): the reading may be low by its tuning error" : "";

    /// <summary>The final of an analyzer band, by TDK's method (the section note above).</summary>
    private EmiMeterReading MeasureInAnalyzer(double hz, EmiScanSettings band, double dwellS)
    {
        var detectors = FinalDetectors(band);
        var centring = band.CentrePreselector && hz > PreselectorFromHz;
        // the peak search (or the centring's own sweep) at the speed of the peak detector, trace 1 only
        var searching = band.RecentreFinals || centring;
        var zoom = ZoomTo(hz, band);
        // the *OPC? of the centring answers after a subsequent measurement is complete: the first sweep below
        var presel = centring ? CentrePreselector(hz, ":CALCulate:MARKer1") : NotCentred(band, hz);
        // TDK p.190: the peak search at the analyzer's own sweep time, the peak to the centre, a second search — and the
        // driver centres again only if that search finds the peak 1.5 dB or more higher. If there is no re-centring and no
        // centring, there is no search sweep
        if (searching) SweepOnce("the analyzer's peak search for the final", Number(":SENSe:SWEep:TIME?"), centring);
        var centre = hz;
        if (band.RecentreFinals)
        {
            var search = ZoomTrace(1);
            var at = PeakIndexIn(search, zoom, band);
            if (at < 0) throw new ScpiException($"{Profile.Name}: the analyzer's sweep at {(hz / 1e6).ToString("G9", CultureInfo.InvariantCulture)} MHz holds no data");
            if (Math.Abs(zoom.HzAt(at) - hz) > zoom.StepHz / 2)
            {
                var first = search[at];
                centre = zoom.HzAt(at);
                zoom = ZoomTo(centre, band);
                SweepOnce("the analyzer's second peak search for the final", Number(":SENSe:SWEep:TIME?"));
                search = ZoomTrace(1);
                at = PeakIndexIn(search, zoom, band);
                if (at >= 0 && search[at] >= first + RecentreAgainDb && Math.Abs(zoom.HzAt(at) - centre) > zoom.StepHz / 2)
                {
                    centre = zoom.HzAt(at);
                    zoom = ZoomTo(centre, band);
                }
            }
        }
        // the measurement: one sweep for each detector on trace 1, each with a minimum of the dwell of the final (or the
        // analyzer's own time — that of a CISPR detector — if it is longer), read back; the driver reads every detector
        // at the point of the peak sweep
        var values = new Dictionary<EmissionsDetector, double>();
        var i = -1;
        var time = 0.0;
        foreach (var d in detectors)
        {
            DetectorOnTrace1(d);
            var auto = Number(":SENSe:SWEep:TIME?");
            var asked = Math.Max(auto, dwellS);
            if (dwellS > auto)
            {
                Send($":SENSe:SWEep:TIME {Num(dwellS)}");
                RequireAccepted("the final's sweep time");
            }
            var t = Number(":SENSe:SWEep:TIME?");
            if (t < asked * 0.99)
                throw new ScpiException($"{Profile.Name}: the final's sweep time reads back {t.ToString("G4", CultureInfo.InvariantCulture)} s, but a minimum of {asked.ToString("G4", CultureInfo.InvariantCulture)} s is necessary (the analyzer's own time is {auto.ToString("G4", CultureInfo.InvariantCulture)} s,{EmissionsDetectors.Long(d)})");
            time = Math.Max(time, t);
            SweepOnce($"the analyzer's {EmissionsDetectors.Long(d)} sweep for the final", t);
            var trace = ZoomTrace(1);
            if (i < 0)
            {
                i = band.RecentreFinals ? PeakIndexIn(trace, zoom, band) : Math.Clamp(zoom.IndexOf(centre), 0, trace.Length - 1);
                if (i < 0) throw new ScpiException($"{Profile.Name}: the analyzer's sweep at {(centre / 1e6).ToString("G9", CultureInfo.InvariantCulture)} MHz holds no data");
            }
            var v = trace[i];
            if (!double.IsFinite(v) || v < -150 || v > 300)
                throw new ScpiException($"{Profile.Name}: the {EmissionsDetectors.Long(d)} sweep reads {v} at {(zoom.HzAt(i) / 1e6).ToString("G9", CultureInfo.InvariantCulture)} MHz. That value is not a reading");
            values[d] = v;
            if (dwellS > auto)
            {
                Send(":SENSe:SWEep:TIME:AUTO ON"); // the analyzer's own time again: for the next detector, and so that the receiver does not stay on a 15 s sweep
                RequireAccepted("the change of the sweep time back to auto after the final");
            }
        }
        if (centring && presel.Length == 0) presel = PreselectorAdjust(hz);
        // the frequency of the measurement: with re-centring, the point of the peak. If not, the requested frequency (the read-back centre can be different because of its rounding)
        return EmiMeterReading.From(band.RecentreFinals ? zoom.HzAt(i) : hz, values) with { Preselector = presel, SweepTimeS = time, VbwHz = zoom.VbwHz };
    }

    /// <summary>The zoom in which the live display sweeps (ShowLive on an analyzer band); null if no live display is running.</summary>
    private Zoom? _live;

    /// <summary>
    /// Zooms the analyzer to the emission and starts the sweep: clear-write at its own time, peak detector on trace 1.
    /// The screen of the MXE shows the emission while the operator maximises (or the run maximises automatically);
    /// PeekMeters reads it.
    /// </summary>
    private void ShowLiveInAnalyzer(double hz, EmiScanSettings band)
    {
        var zoom = ZoomTo(hz, band);
        Send(":INITiate:CONTinuous ON");
        RequireAccepted($"the commands to sweep the analyzer at {(hz / 1e6).ToString("G9", CultureInfo.InvariantCulture)} MHz to maximise the emission");
        _live = zoom;
    }

    /// <summary>The live zoom at this moment: the maximum of the peak trace in the band. Null if it holds nothing or nothing is running.</summary>
    private EmiMeterReading? PeekInAnalyzer(EmiScanSettings band)
    {
        if (!_inAnalyzer || _live is not { } zoom) return null;
        try
        {
            var peak = ZoomTrace(1);
            var i = PeakIndexIn(peak, zoom, band);
            if (i < 0 || !double.IsFinite(peak[i]) || peak[i] is < -150 or > 300) return null;
            return EmiMeterReading.From(zoom.HzAt(i), new Dictionary<EmissionsDetector, double> { [EmissionsDetector.Peak] = peak[i] });
        }
        catch (ScpiException) { return null; }
    }

    /// <summary>This connection selected the EMI application (PrepareScan): Release returns the receiver to SA.</summary>
    private bool _selectedEmi;

    public string Release()
    {
        var notes = new List<string>();
        try { Send(":INITiate:CONTinuous ON"); } catch { /* a release never throws: the record already has its outcome */ }
        // the receiver's own corrections go back as they were: it is possible that TDK, or the next user, relies on them
        if (_correctionsWereApplied == true)
        {
            try
            {
                Send(":SENSe:CORRection:CSET:ALL:STATe ON");
                var back = Text(":SENSe:CORRection:CSET:ALL:STATe?") is "1" or "ON";
                notes.Add(back
                    ? $"Caffeinated EMC set the receiver's own amplitude corrections ({_correctionsWere}) to off for the run and back to on at the end of the run."
                    : $"Caffeinated EMC set the receiver's own amplitude corrections ({_correctionsWere}) to off for the run. At the end of the run, Apply Corrections did not read back ON. Examine Input/Output > Corrections on the MXE before the next TDK run.");
            }
            catch (Exception ex)
            {
                notes.Add($"Caffeinated EMC set the receiver's own amplitude corrections ({_correctionsWere}) to off for the run and could NOT set them back to on ({ex.Message}). Set Apply Corrections to on at the MXE (Input/Output > Corrections) before the next TDK run.");
            }
            _correctionsWereApplied = null;
        }
        // the input as the run found it: the driver puts back RF Input 2 or an External Gain that TDK (or the front panel) left, and the record tells this
        if (_inputPortWas is { } port && port != _inputPortUsed)
        {
            var used = _inputPortUsed == "RFIN2" ? "RF Input 2" : "RF Input 1";
            // also the scan range's own input, while the EMI application is selected (SA refuses its commands). A run
            // that stops in the analyzer leaves range 1 on the input of the band, and the next CONF:FSC presets it
            try { Send($":SENSe:FEED:RF:PORT {port}"); if (_selectedEmi && !_inAnalyzer) Send($":SENSe:FSCan:SCAN1:FEED:RF:PORT {port}"); notes.Add($"The receiver was on {port} when the run started. Caffeinated EMC measured on {used} (the band's input) and set the receiver back to {port} at the end. Make sure that the antenna's cable was on {used}."); }
            catch (Exception ex) { notes.Add($"The receiver was on {port} when the run started. Caffeinated EMC measured on {used} and could NOT set the receiver back to {port} ({ex.Message}). Set the input at the MXE (Input/Output > RF Input)."); }
        }
        _inputPortUsed = "RFIN";
        if (_externalGainWas is { } gain && Math.Abs(gain) > 0.005)
        {
            try { Send($":SENSe:CORRection:SA:RF:GAIN {Num(gain)}"); notes.Add($"The receiver had an External Gain of {gain.ToString("G4", CultureInfo.InvariantCulture)} dB when the run started. Caffeinated EMC measured with no External Gain (its tables correct the chain) and set the External Gain back to {gain.ToString("G4", CultureInfo.InvariantCulture)} dB at the end."); }
            catch (Exception ex) { notes.Add($"The receiver had an External Gain of {gain.ToString("G4", CultureInfo.InvariantCulture)} dB when the run started. Caffeinated EMC measured with no External Gain and could NOT set the External Gain back ({ex.Message}). Set the External Gain at the MXE (Input/Output > External Gain)."); }
        }
        if (_couplingWas is { } wasCoupling && _couplingUsed.Length > 0 && wasCoupling != _couplingUsed)
        {
            try { Send($":INPut:COUPling {wasCoupling}"); notes.Add($"The receiver was {wasCoupling} coupled when the run started. Caffeinated EMC measured {_couplingUsed} coupled (the band's coupling) and set the receiver back to {wasCoupling} at the end."); }
            catch (Exception ex) { notes.Add($"The receiver was {wasCoupling} coupled when the run started. Caffeinated EMC could NOT set the receiver back to {wasCoupling} ({ex.Message}). Set the coupling at the MXE (Input/Output > RF Input > RF Coupling)."); }
        }
        (_couplingWas, _couplingUsed) = (null, "");
        (_inputPortWas, _externalGainWas, _inputAsked) = (null, null, false);
        // the analyzer's Legacy trace switch, as the run found it
        if (_legacyTraceWas is { Length: > 0 })
        {
            try { Send(":CONTrol:COMPatible:TRACe ON"); notes.Add("The analyzer's Legacy trace switch was on when the run started (a single max hold is then one sweep). Caffeinated EMC set the switch to off for the run and back to on at the end of the run."); }
            catch (Exception ex) { notes.Add($"The analyzer's Legacy trace switch was on when the run started. Caffeinated EMC set the switch to off for the run and could NOT set it back to on ({ex.Message})."); }
        }
        _legacyTraceWas = null;
        // the auto alignment as the run found it (item 5 of 2026-10-23): the run set it to off, and Release puts it back for the next user
        if (_autoAlignWas is { } autoAlign)
        {
            try
            {
                Send($":CALibration:AUTO {autoAlign}");
                var back = Text(":CALibration:AUTO?");
                notes.Add(back.StartsWith(autoAlign, StringComparison.OrdinalIgnoreCase)
                    ? $"Caffeinated EMC set the receiver's auto alignment to off for the run and back to {autoAlign} at the end of the run."
                    : $"Caffeinated EMC set the receiver's auto alignment to off for the run. At the end of the run, the program set it back to {autoAlign}, but it read back {back}. Set the auto alignment at the MXE (System > Alignments > Auto Align).");
            }
            catch (Exception ex)
            {
                notes.Add($"Caffeinated EMC set the receiver's auto alignment to off for the run and could NOT set it back to {autoAlign} ({ex.Message}). Set the auto alignment at the MXE (System > Alignments > Auto Align).");
            }
            _autoAlignWas = null;
        }
        // back to the Spectrum Analyzer application, with the sweep on: TDK leaves the receiver in this condition (its
        // traces of 2020 end every run with :INSTRUMENT:SELECT SA), and the next person at the front panel, or TDK,
        // expects to find it. Only if this run selected the EMI application: a run that the program refused before it
        // changed the receiver changes nothing
        if (_selectedEmi)
        try
        {
            Send(":INSTrument:SELect SA");
            Opc(TimeSpan.FromSeconds(60));
            Send(":INITiate:CONTinuous ON");
            if (!Text(":INSTrument:SELect?").Equals("SA", StringComparison.OrdinalIgnoreCase))
                notes.Add("The receiver did not select the Spectrum Analyzer application again at the end of the run. Select the application at the MXE (Mode) before the next TDK run.");
        }
        catch (Exception ex)
        {
            notes.Add($"Caffeinated EMC could not set the receiver back to the Spectrum Analyzer application ({ex.Message}). Select the application at the MXE (Mode) before the next TDK run.");
        }
        // the analyzer as the finals left it: its average type goes back to auto (the value of the preset), and marker 1 (from the centring) goes off.
        // The zoomed span and points stay — TDK loads its own state, and a person at the front panel sees the last final
        if (_presetSa || _selectedEmi)
            try
            {
                if (_averageTypeSet) Send(":SENSe:AVERage:TYPE:AUTO ON");
                Send(":CALCulate:MARKer1:MODE OFF");
                Send(":SENSe:DETector:TRACe1 POSitive"); // removes the detector of the last final from trace 1
                Send(":INITiate:CONTinuous ON");
            }
            catch { /* a release never throws: the record already has its outcome */ }
        _selectedEmi = false;
        _inAnalyzer = false;
        (_presetEmi, _presetSa, _averageTypeSet) = (false, false, false);
        _prepared = null;
        _live = null;
        return string.Join(" ", notes);
    }

    /// <summary>Time for the receiver to settle is necessary at every step in addition to the dwell. The timeout is large, because a timeout here starts the bus ladder.</summary>
    public static TimeSpan ScanTimeout(EmiScanSettings s) =>
        TimeSpan.FromSeconds(Math.Min(4 * 3600, s.Expected.TotalSeconds * 10 + s.Points * 0.005 + 120));

    /// <summary>
    /// Waits until the receiver completes the operation that the driver started (a scan, the sweeps of a hold, a meter
    /// measurement, an alignment), and does not hold the bus. *OPC? would hold the bus until the operation is complete
    /// (N6141-90001, June 2015 edition, p.150-151: "*OPC is an overlapped command, but *OPC? is sequential"), and a
    /// stop request in that time could get to the receiver only after the full scan — the lab, 2026-11-04: "it takes a
    /// bit before it stops". Thus the driver sends *OPC as an alternative, which "sets bit 0 in the standard event
    /// status register to 1 when pending operations have finished … It does not hold off subsequent operations"
    /// (p.150). The driver polls that bit with *ESR? ("queries and clears the standard event status event register",
    /// p.149) every <see cref="CompletionPoll"/>. A cancellation between two polls tells the receiver to stop
    /// (<see cref="StopForCancellation"/>) and throws. A timeout also stops the receiver, and it is an error of the
    /// receiver, not a bus fault (the receiver answered every poll).
    /// </summary>
    private void Opc(TimeSpan timeout)
    {
        RawQuery("*ESR?"); // the read clears a bit 0 that an earlier *OPC left when its wait stopped early (a stop, a fault)
        if (Cancellation.IsCancellationRequested) StopForCancellation();
        Send("*OPC");
        var clock = Stopwatch.StartNew();
        while (true)
        {
            var esr = RawQuery("*ESR?").Trim().TrimStart('+');
            if (!int.TryParse(esr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bits) &&
                !int.TryParse(esr, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out bits))
                throw new ScpiException($"{Profile.Name}: *ESR? answered '{esr}', not a number");
            if ((bits & 1) != 0) return;
            if (clock.Elapsed > timeout)
            {
                TryStop();
                throw new ScpiException($"{Profile.Name}: the operation was not complete after {timeout.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture)} s " +
                                        "(the program sent *OPC, but *ESR? never showed bit 0). The program told the receiver to stop");
            }
            Pause(CompletionPoll);
        }
    }

    /// <summary>A wait of <paramref name="span"/> that a cancellation stops early — the driver tells the receiver to stop, and the wait throws.</summary>
    private void Pause(TimeSpan span)
    {
        if (span <= TimeSpan.Zero) { if (Cancellation.IsCancellationRequested) StopForCancellation(); return; }
        if (Cancellation.WaitHandle.WaitOne(span)) StopForCancellation();
    }

    /// <summary>
    /// The Stop key, by remote. In the EMI application: [:SENSe]:FSCan:SCAN:ABORt, which stops the scan sequence in
    /// progress, with :ABORt as its ESU-compatible form (N6141-90001, 2015 edition, p.645; p.574 of the 2014 edition
    /// that other comments here cite). In the Spectrum Analyzer application: :ABORt stops the sweep or measurement (the
    /// SA mode reference, N9060-90027, ABORt). This is the one analyzer command here that the lab's MXE did not answer
    /// yet: a rack check is necessary, and the twin has a model of it. Then *OPC? for the stop itself, which is quick
    /// and sequential (p.150).
    /// </summary>
    private void TryStop()
    {
        try
        {
            if (_inAnalyzer) Send(":ABORt");
            else Send(":SENSe:FSCan:SCAN:ABORt");
            var before = QueryTimeoutMs;
            QueryTimeoutMs = 30_000;
            try { RawQuery("*OPC?"); }
            finally { QueryTimeoutMs = before; }
            _stopped = _inAnalyzer ? ":ABORt sent to the analyzer, and answered" : ":SENSe:FSCan:SCAN:ABORt sent to the receiver, and answered";
        }
        catch (Exception ex) when (ex is ScpiException or TimeoutException or TransportException or BusFaultException)
        {
            _stopped = $"the receiver was told to stop but did not answer ({ex.Message}) — check its Start/Stop key";
        }
    }

    private string _stopped = "";

    /// <summary>What the last cancellation did to the receiver, for the record; "" if there was no cancellation.</summary>
    public string LastStop => _stopped;

    private void StopForCancellation()
    {
        TryStop();
        throw new OperationCanceledException(_stopped, Cancellation);
    }

    /// <summary>The driver accepts a group of settings only if the error queue holds no rejection (negative code).</summary>
    private void RequireAccepted(string what)
    {
        var rejected = Refusals(PollErrors());
        if (rejected.Count > 0)
            throw new ScpiException($"{Profile.Name} refused {what}: {string.Join("; ", rejected)}");
    }

    /// <summary>
    /// The refusals in the error-queue entries that the driver reads after settings: the negative codes. A positive
    /// code there is a condition that the receiver reports, never a refusal of the setting (Caffeinated EMC always read
    /// it that way). The driver now keeps it for the record and does not drop it
    /// (<see cref="ScpiInstrument.TakeAdvisories"/>; the run writes each as a warning).
    /// </summary>
    private List<string> Refusals(List<string> entries)
    {
        var refused = new List<string>();
        foreach (var e in entries)
        {
            if (e.TrimStart().StartsWith('-')) refused.Add(e);
            else NoteAdvisory(e);
        }
        return refused;
    }

    /// <summary>
    /// The alignment messages of the MXE — "+1066, Align 20 Hz to 30 MHz required", "Align Now, All required", each
    /// with " - CLEARED" when the condition clears — are its advisories: a reply that the driver reads with one of them
    /// in the queue is valid (the run of 2026-10-22 stopped on one as "rejected"). Every other entry after a reading
    /// still makes the reading invalid, also an entry with a positive code: the review of 2026-10-22 found that the
    /// X-Series reports "No result; Meas invalid with this input" and equivalent messages with positive codes.
    /// </summary>
    protected override bool IsAdvisory(string entry) => IsAlignmentMessage(entry);

    /// <summary>
    /// A positive error-queue entry that tells that an alignment is necessary ("Align 20 Hz to 30 MHz required", "Align
    /// Now, All required"), or that this condition cleared. Not "Align RF failed" and not "Align skipped: …
    /// interference": those are problems, and make a reply invalid as before.
    /// </summary>
    public static bool IsAlignmentMessage(string entry) =>
        !entry.TrimStart().StartsWith('-') && entry.Contains("Align", StringComparison.OrdinalIgnoreCase) && entry.Contains("required", StringComparison.OrdinalIgnoreCase)
        && !entry.Contains("fail", StringComparison.OrdinalIgnoreCase) && !entry.Contains("skipped", StringComparison.OrdinalIgnoreCase);

    /// <summary>An alignment that ran a moment before ("… required - CLEARED"): it stops and restarts the measurement in progress (the manual's Align Now), so a hold or reading that was in progress at that time starts again.</summary>
    public static bool IsAlignmentDone(string entry) =>
        IsAlignmentMessage(entry) && entry.Contains("CLEARED", StringComparison.OrdinalIgnoreCase);

    private void Compare(string what, double actual, double wanted, double tolerance)
    {
        if (Math.Abs(actual - wanted) > tolerance)
            throw new ScpiException($"{Profile.Name}: {what} reads back {actual.ToString("G9", CultureInfo.InvariantCulture)}, but the program set {wanted.ToString("G9", CultureInfo.InvariantCulture)}. The receiver selected a different value. The scan would not be the specified scan");
    }

    private void Compare(string what, string actual, string wanted)
    {
        if (!actual.Equals(wanted, StringComparison.OrdinalIgnoreCase))
            throw new ScpiException($"{Profile.Name}: {what} reads back '{actual}', but the program set '{wanted}'");
    }

    /// <summary>"f1,y1,f2,y2,…" → pairs. For an odd count or a value that is not a number, the method refuses the full trace.</summary>
    public static List<(double Hz, double Dbuv)> ParsePairs(string reply)
    {
        var list = ParsePairs(reply, out var unwritten);
        if (unwritten > 0) throw new ScpiException($"the trace has {unwritten} point(s) with no value (9.91E+37)");
        return list;
    }

    /// <summary>
    /// The same, but it counts the "no value" points of the receiver and does not refuse them — 9.91E+37 (p.379), and
    /// its "no data" of −1000 dBm (−893 dBµV), which a point holds until a scan writes it: a scan that is still in
    /// progress has them.
    /// </summary>
    public static List<(double Hz, double Dbuv)> ParsePairs(string reply, out int unwritten)
    {
        var list = ParsePairs(reply, out var notANumber, out var noData);
        unwritten = notANumber + noData;
        return list;
    }

    /// <summary>The same, with separate counts of the receiver's "not a number" points (9.91E+37) and its "no data" points (−1000 dBm).</summary>
    public static List<(double Hz, double Dbuv)> ParsePairs(string reply, out int unwritten, out int noData)
    {
        unwritten = 0;
        noData = 0;
        var cells = reply.Split(',', StringSplitOptions.TrimEntries);
        if (cells.Length % 2 != 0) throw new ScpiException($"the trace has {cells.Length} values. An odd count cannot be (frequency, level) pairs");
        var list = new List<(double, double)>(cells.Length / 2);
        for (var i = 0; i < cells.Length; i += 2)
        {
            if (!double.TryParse(cells[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ||
                !double.TryParse(cells[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) ||
                !double.IsFinite(f) || !double.IsFinite(y))
                throw new ScpiException($"the trace's pair {i / 2 + 1} ('{cells[i]}', '{cells[i + 1]}') is not two numbers");
            // 9.91e37 is the receiver's "not a number" (p.379) and a value less than −500 dBµV is its "no data": the method counts these, and they are never a level
            if (y > 1e30) { unwritten++; continue; }
            if (y < NoDataDbuv) { noData++; continue; }
            list.Add((f, y));
        }
        return list;
    }

    private string Text(string query) => GuardedQuery(query).Trim().Trim('"').ToUpperInvariant();

    private double Number(string query)
    {
        var v = ParseNumber(GuardedQuery(query), $"{Profile.Name} {query}");
        if (!double.IsFinite(v)) throw new ScpiException($"{Profile.Name}: {query} answered {v}");
        return v;
    }
}
