using System.Diagnostics;
using System.Globalization;
using Caffeinated.Core;

namespace Caffeinated.Drivers.Keysight;

/// <summary>
/// The Keysight N9038A MXE as the conducted (LISN) prescan and its finals use it: the Frequency Scan of the EMI receiver
/// application with every range in the scan table at the same time, and the time domain scan if the receiver has it.
/// The peak and the average detectors are on traces 1 and 2 in one scan. The finals are by Measure at Marker on the
/// prescan.
///
/// Every command is the documented command (Keysight, "EMI Receiver Mode User's and Programmer's Reference",
/// N6141-90001; the comments cite the page where <see cref="MxeScanner"/> cites it). The sequence is the sequence that
/// the lab's conducted-emissions suite ran on this receiver thirty times between 2026-10-27 and 10-30. Its log of
/// 2026-10-30, without the serial and the addresses, is docs/traces/mxe-conducted-scan-2026-10-30.txt, and
/// docs/conducted-emissions.md §3 reads it. The same review checked every command against the receiver's own command
/// list (`:SYST:HELP:HEAD?`). The driver reads back every setting. A refused setting or a read-back that is different
/// throws, and the driver records nothing from it. Page numbers are those of the 2014 edition, as
/// <see cref="MxeScanner"/> cites them, unless the comment says "2015 edition" (the desk pass of 2026-11-05 read the
/// 2015 PDF: docs/conducted-pass-2026-11-05.md).
/// </summary>
public sealed class MxeConducted : ScpiInstrument, IConductedReceiver
{
    public MxeConducted(DeviceProfile profile, ITransport transport) : base(profile, transport) { }

    public override void Connect()
    {
        if (Profile.InitCommands().Count > 0)
            throw new SafetyException($"{Profile.Name}: the conducted scan itself sets up the receiver. Remove the init quirks from the profile");
        Transport.Open();
    }

    /// <inheritdoc/>
    public CancellationToken Cancellation { get; set; }

    /// <summary>How frequently a wait asks the receiver if it is complete, and thus how soon a stop gets to the receiver.</summary>
    public static readonly TimeSpan CompletionPoll = TimeSpan.FromMilliseconds(250);

    /// <summary>p.110: STATus:OPERation bit 0 = calibrating (an alignment is running).</summary>
    public void EnsureIdle()
    {
        var cond = (int)ParseNumber(GuardedQuery(":STATus:OPERation:CONDition?"), $"{Profile.Name} status");
        if ((cond & 1) != 0)
            throw new ScpiException($"{Profile.Name} does an alignment at this time. Wait until the alignment is complete (one or two minutes). Then start again");
    }

    // ---- alignment: the same as the radiated driver's (the lab's list of 2026-10-23, item 5) ----

    public EmiAlignment? Alignment()
    {
        var auto = Text(":CALibration:AUTO?");
        var reply = TryQuery(":STATus:QUEStionable:CALibration:CONDition?")?.Trim().TrimStart('+');
        Refusals(PollErrors());
        bool? due = int.TryParse(reply, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bits) ? (bits & (MxeScanner.AlignAllRequiredBit | MxeScanner.AlignRfRequiredBit)) != 0 : null;
        return new EmiAlignment(auto, due);
    }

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
        var trouble = entries.Where(e => !rejected.Contains(e) && (e.Contains("skipped", StringComparison.OrdinalIgnoreCase) || e.Contains("fail", StringComparison.OrdinalIgnoreCase))).ToList();
        foreach (var e in entries.Where(e => !rejected.Contains(e) && !trouble.Contains(e) && !MxeScanner.IsAlignmentDone(e))) NoteAdvisory(e);
        if (reply != "0") return $"the receiver's alignment did not pass (the receiver answered '{reply}', and 0 is a pass). Examine System > Alignments on the MXE";
        if (trouble.Count > 0)
            return $"the receiver's alignment answered 'passed' but also said {string.Join("; ", trouble)}. The receiver skipped a part of the alignment, or a part failed (an interfering signal: set the EUT to off and do the alignment again)";
        return "";
    }

    private string? _autoAlignWas;

    public void SetAutoAlign(bool on)
    {
        var was = Text(":CALibration:AUTO?");
        var wanted = on ? "ON" : "OFF";
        Send($":CALibration:AUTO {wanted}");
        RequireAccepted($"the change of auto align to {wanted}");
        var now = Text(":CALibration:AUTO?");
        if (!now.StartsWith(wanted, StringComparison.OrdinalIgnoreCase))
            throw new ScpiException($"{Profile.Name}: auto align reads back {now}, but the program set {wanted}");
        if (!was.StartsWith(wanted, StringComparison.OrdinalIgnoreCase)) _autoAlignWas ??= was;
    }

    // ---- the receiver's options ----

    private string? _options;

    /// <summary>*OPT? as the receiver lists it (the suite's log: "544,B24,B25,…,TDS,…"). The driver asks one time for each connection.</summary>
    public string Options()
    {
        if (_options is not null) return _options;
        var reply = TryQuery("*OPT?")?.Trim().Trim('"') ?? "";
        Refusals(PollErrors());
        return _options = reply;
    }

    /// <summary>The time domain scan option, TDS, is one of the receiver's options.</summary>
    public bool HasTimeDomain() => Options().Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Any(o => o.Equals("TDS", StringComparison.OrdinalIgnoreCase));

    // ---- the set-up ----

    private ConductedScanSettings? _prepared;
    private ConductedReadback? _readback;
    private bool _selectedEmi;

    /// <summary>The detector names that the EMI application uses for the traces and the finals: POS, QPE, EAV, AVER, RAV.</summary>
    public static string ScpiDetector(EmissionsDetector d) => MxeScanner.ScpiDetector(d);

    public ConductedReadback PrepareScan(ConductedScanSettings s)
    {
        if (s.Ranges.Count == 0) throw new ScpiException($"{Profile.Name}: no range to scan");
        if (s.Ranges.Count > 10) throw new ScpiException($"{Profile.Name}: {s.Ranges.Count} ranges. The scan table can hold only ten");
        _prepared = s;

        // the EMI receiver application (p.222). The receiver takes some time to change the application, so the driver waits for *OPC?
        if (!Text(":INSTrument:SELect?").Equals("EMI", StringComparison.OrdinalIgnoreCase))
        {
            Send(":INSTrument:SELect EMI");
            Opc(TimeSpan.FromSeconds(120));
            RequireAccepted("the selection of the EMI receiver application");
        }
        _selectedEmi = true;
        // the receiver can have a scan in progress (from the preset, from the front panel). The driver stops it before it
        // sets anything: a scan sequence in progress refuses its settings with -221 (p.246, p.473; the lab's MXE on
        // 2026-10-20 and the suite's first runs on 2026-10-28). Single (scan) first (p.573), then Stop (p.574), then the
        // wait for the completion — the sequence of MxeScanner.StopScanSequence, which the rack proved. The Single of the
        // meters (:INITiate:CONTinuous) comes AFTER the stop: it is one of the keys that are grey while a scan sequence
        // runs, and the receiver then refuses its command with -221 (p.646 of the 2015 edition). When the driver sent it
        // first, it stopped the run before the driver sent the stop (the desk pass of 2026-11-05)
        Send(":INITiate2:CONTinuous OFF");
        Send(":SENSe:FSCan:SCAN:ABORt");
        Opc(TimeSpan.FromSeconds(60));
        RequireAccepted("the stop of the scan in progress");
        Send(":INITiate:CONTinuous OFF");
        RequireAccepted("single (meters), with the scan stopped");
        // the Frequency Scan measurement WITHOUT the preset (the suite's log: :CONF:FSC:NDEF). The receiver keeps its own
        // Input/Output settings, and the code below writes every scan setting. Thus nothing depends on the settings that
        // the preset would have left
        Send(":CONFigure:FSCan:NDEFault");
        Opc(TimeSpan.FromSeconds(60));
        RequireAccepted("the selection of the Frequency Scan measurement");

        UseInputNoExternalGain(s);

        Send(":SENSe:EMC:STANdard CISPr");                 // p.246: CISPR bandwidths and detector couplings
        Send(":UNIT:POWer DBUV");                           // p.385
        Send(":FORMat:TRACe:DATA ASCii");                   // p.437
        Send(":SENSe:FSCan:SEQuence SCAN");                 // p.473: scan only; Caffeinated EMC searches and measures
        RequireAccepted("the settings for the measurement");

        // time domain (TDOM) if the receiver has the option. If not, stepped (DISCrete, p.481). A receiver without TDS
        // answers -241 "Hardware missing;Option not installed" (the second lab MXE, 2026-10-29): the driver does not ask
        // it, and the note tells this. The decision is here, before the ranges: a time domain range sets Dwell Time Auto
        // to off (the suite's log; the lab's receiver accepted it with the ranges in time domain). A discrete range has
        // no such key (p.457: Smooth scan only)
        var timeDomainNote = "";
        var wantTdom = s.TimeDomain;
        if (wantTdom && !HasTimeDomain())
        {
            timeDomainNote = $"the template asks for a time domain scan but this receiver has no time domain scan option (TDS is not among its options: {Options()}) — the prescan was stepped (discrete) instead";
            wantTdom = false;
        }

        // the driver sets every range of the scan table to off. Then it writes each range of the test as range n, in
        // frequency sequence, and sets it to on. The result is one scan through all of them, with the full prescan on
        // the screen of the receiver for the finals at markers
        for (var r = 1; r <= 10; r++) Send($":SENSe:FSCan:SCAN{r}:STATe OFF");
        var n = 0;
        foreach (var r in s.Ranges)
        {
            n++;
            Send($":SENSe:FSCan:SCAN{n}:STATe ON");
            Send($":SENSe:FSCan:SCAN{n}:STARt {Num(r.StartHz)}");          // p.453
            Send($":SENSe:FSCan:SCAN{n}:STOP {Num(r.StopHz)}");            // p.454
            Send($":SENSe:FSCan:SCAN{n}:BANDwidth {Num(r.RbwHz)}");        // p.455
            Send($":SENSe:FSCan:SCAN{n}:FEED:RF:PORT {r.PortText}");        // the range's own input (the receiver's choice of inputs; the suite's log)
            Send($":SENSe:FSCan:SCAN{n}:INPut:ATTenuation:AUTO OFF");       // p.467: no autorange — the receiver would change the attenuation by itself
            Send($":SENSe:FSCan:SCAN{n}:INPut:ATTenuation {Num(r.AttenuationDb)}"); // p.465
            Send($":SENSe:FSCan:SCAN{n}:POWer:GAIN:AUTO OFF");
            Send($":SENSe:FSCan:SCAN{n}:POWer:GAIN {(r.InternalPreamp ? "ON" : "OFF")}"); // p.465
            if (wantTdom) Send($":SENSe:FSCan:SCAN{n}:TIME:AUTO OFF");      // the suite's log; p.457
            Send($":SENSe:FSCan:SCAN{n}:TIME {Num(r.DwellS)}");            // p.457: the dwell per point
            if (!wantTdom) StepByBandwidth(n);
        }
        Send($":SENSe:FREQuency:STARt {Num(s.StartHz)}");                  // the scan's own span, as the suite's log sets it
        Send($":SENSe:FREQuency:STOP {Num(s.StopHz)}");
        RequireAccepted("the settings for the scan table");

        // the scan type, LAST, for each range — when it was set before the ranges, the receiver dropped it (the suite's README)
        for (var k = 1; k <= s.Ranges.Count; k++) Send($":SENSe:FSCan:SCAN{k}:TYPE {(wantTdom ? "TDOMain" : "DISCrete")}");
        var refused = Refusals(PollErrors());
        if (refused.Count > 0 && wantTdom)
        {
            // the receiver lists the option but refused the type: the prescan is stepped, and the record tells what the receiver said
            timeDomainNote = $"the receiver refused the time domain scan ({refused[0]}) — the prescan was stepped (discrete) instead";
            wantTdom = false;
            for (var k = 1; k <= s.Ranges.Count; k++) { Send($":SENSe:FSCan:SCAN{k}:TYPE DISCrete"); StepByBandwidth(k); }
            RequireAccepted("the scan type");
        }
        else if (refused.Count > 0) throw new ScpiException($"{Profile.Name} refused the scan type:{string.Join("; ", refused)}");

        // the two traces: peak on trace 1, average on trace 2 (p.582), both with update on and display on; trace 3 stays as it is
        Send($":SENSe:FSCan:DETector:TRACe1 {ScpiDetector(EmissionsDetector.Peak)}");
        Send($":SENSe:FSCan:DETector:TRACe2 {ScpiDetector(EmissionsDetector.Average)}");
        Send(":TRACe1:FSCan:UPDate ON");                    // p.581
        Send(":TRACe1:FSCan:DISPlay ON");
        Send(":TRACe2:FSCan:UPDate ON");
        Send(":TRACe2:FSCan:DISPlay ON");
        Send(":TRACe3:FSCan:UPDate OFF");
        Send(":INITiate:CONTinuous OFF");                   // single, never continuous (the suite: after every setup and at the end)
        Send(":INITiate2:CONTinuous OFF");
        RequireAccepted("the settings for the traces");
        // the proof that trace 2 is the trace of this scan is that its update is ON (for trace 1, the mark that RunScan writes): the driver reads it back
        if (Text(":TRACe2:FSCan:UPDate?") is not ("1" or "ON"))
            throw new ScpiException($"{Profile.Name}: trace 2's update reads back OFF, but the program set ON. The average trace would be an old trace");

        var corrections = SwitchOffReceiverCorrections();

        // the driver reads back and compares every setting; the record keeps what the receiver says
        var ranges = new List<ConductedRangeReadback>();
        for (var k = 1; k <= s.Ranges.Count; k++)
        {
            var r = s.Ranges[k - 1];
            var rb = new ConductedRangeReadback(r.Name,
                Text($":SENSe:FSCan:SCAN{k}:STATe?") is "1" or "ON",
                Number($":SENSe:FSCan:SCAN{k}:STARt?"), Number($":SENSe:FSCan:SCAN{k}:STOP?"), Number($":SENSe:FSCan:SCAN{k}:BANDwidth?"),
                Number($":SENSe:FSCan:SCAN{k}:TIME?"), Number($":SENSe:FSCan:SCAN{k}:INPut:ATTenuation?"),
                Text($":SENSe:FSCan:SCAN{k}:POWer:GAIN?") is "1" or "ON",
                PortName(Text($":SENSe:FSCan:SCAN{k}:FEED:RF:PORT?")), Text($":SENSe:FSCan:SCAN{k}:TYPE?"), (int)Number($":SENSe:FSCan:SCAN{k}:POINts?"));
            var what = $"range {k} ('{r.Name}')";
            // the lab's MXE, 2026-10-21: the receiver sets a range of too many points to OFF and puts no error in the queue (p.460)
            if (!rb.On) throw new ScpiException($"{Profile.Name}: {what} reads back OFF. The receiver itself set the range to off (more than {MxeScanner.MaxRangePoints.ToString("N0", CultureInfo.InvariantCulture)} points: the lab's MXE did this on 2026-10-21 with no error in the queue, and the maximum in the manual is higher). Divide the range");
            Compare($"{what} start", rb.StartHz, r.StartHz, 1);
            Compare($"{what} stop", rb.StopHz, r.StopHz, 1);
            Compare($"{what} resolution bandwidth", rb.RbwHz, r.RbwHz, r.RbwHz * 0.01);
            Compare($"{what} dwell", rb.DwellS, r.DwellS, Math.Max(r.DwellS * 0.01, 1e-6));
            Compare($"{what} attenuation", rb.AttenuationDb, r.AttenuationDb, 0.01);
            if (rb.InternalPreamp != r.InternalPreamp) throw new ScpiException($"{Profile.Name}: {what}: the internal preamp reads back {(rb.InternalPreamp ? "ON" : "OFF")}, but the program set {(r.InternalPreamp ? "ON" : "OFF")}");
            if (_inputPortWas is not null && rb.InputPort != r.PortText) throw new ScpiException($"{Profile.Name}: {what} reads back input {rb.InputPort}, but the program set {r.InputText}");
            if (Text($":SENSe:FSCan:SCAN{k}:INPut:ATTenuation:AUTO?") is "1" or "ON")
                throw new ScpiException($"{Profile.Name}: {what}: Autorange reads back ON. The receiver itself would change the attenuation during the scan");
            Compare($"{what} scan type", Head3(rb.ScanType), wantTdom ? "TDO" : "DIS");
            if (!wantTdom)
            {
                // a discrete scan steps by the rule of its range: a per cent of the RBW (the points at equal intervals, as
                // Grid puts them) or a log per cent of the frequency (geometric — the driver could not give frequencies to
                // the trace)
                if (Text($":SENSe:FSCan:SCAN{k}:STEP:AUTO?") is not ("1" or "ON"))
                    throw new ScpiException($"{Profile.Name}: {what}: Step Auto reads back OFF, but the program set ON. With a manual step, the trace's points would not be at the frequencies that the receiver counts");
                Compare($"{what} step rule", Head3(Text($":SENSe:FSCan:SCAN{k}:RULes?")), "PRB");
            }
            if (rb.Points <= 1) throw new ScpiException($"{Profile.Name}: {what} reads back {rb.Points} point(s)");
            ranges.Add(rb);
        }
        var mode = Text(":INSTrument:SELect?");
        Compare("mode", mode, "EMI");
        var detectors = new[] { Text(":SENSe:FSCan:DETector:TRACe1?"), Text(":SENSe:FSCan:DETector:TRACe2?") };
        Compare("trace 1 detector", Head3(detectors[0]), Head3(ScpiDetector(EmissionsDetector.Peak)));
        Compare("trace 2 detector", Head3(detectors[1]), Head3(ScpiDetector(EmissionsDetector.Average)));
        var unit = Text(":UNIT:POWer?");
        Compare("amplitude unit", unit, "DBUV");
        var sequence = Text(":SENSe:FSCan:SEQuence?");
        Compare("sequence", Head3(sequence), "SCA");
        var (coupling, gain) = ReadBackInput(s);
        _readback = new ConductedReadback(mode, ranges[0].ScanType, wantTdom, timeDomainNote, Options(), coupling, unit, corrections, detectors, gain, sequence, ranges);
        return _readback;
    }

    /// <summary>
    /// A discrete range steps by the rule that the front panel left, unless the driver sets the rule. The driver sets Step
    /// Auto ON and the rule "% of RBW" ([:SENSe]:FSCan:SCAN&lt;n&gt;:STEP:AUTO and :RULes PRBW|LPCT, 2015 edition p.519 and
    /// p.523; both in the receiver's own list). The points are then at equal intervals, which is how <see cref="Grid"/>
    /// puts the trace; "Log % of Freq" would be geometric. The fallback of the suite sent STEP:AUTO ON (its log of
    /// 2026-10-29 10:03). PrepareScan reads them back.
    /// </summary>
    private void StepByBandwidth(int range)
    {
        Send($":SENSe:FSCan:SCAN{range}:RULes PRBW");
        Send($":SENSe:FSCan:SCAN{range}:STEP:AUTO ON");
    }

    // ---- the input: the range's (RF Input 2 on the lab's conducted bench), no External Gain, the template's coupling (as the radiated driver does, per band) ----

    private string? _inputPortWas;
    private string _inputPortUsed = "RFIN";
    private string? _couplingWas;
    private string _couplingUsed = "";
    private double? _externalGainWas;
    private bool _inputAsked;

    private void UseInputNoExternalGain(ConductedScanSettings s)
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
        var input = s.Ranges[0];
        if (_inputPortWas is null && s.Ranges.Any(r => r.RfInput == 2))
            throw new ScpiException($"{Profile.Name} cannot select an RF input (the receiver refused the query), but a range specifies RF Input 2");
        if (_inputPortWas is not null) { Send($":SENSe:FEED:RF:PORT {input.PortText}"); _inputPortUsed = input.PortText; }
        Send(":SENSe:CORRection:SA:RF:GAIN 0");             // Caffeinated EMC's tables correct the chain: no External Gain in addition
        if (_couplingWas is null && s.Coupling == EmissionsInputCoupling.Dc)
            throw new ScpiException($"{Profile.Name} cannot select an RF coupling (the receiver refused the query), but the template specifies DC coupling");
        // DC coupling for a conducted scan (the suite's default: AC coupling is not specified at the low end). The driver sets it and reads it back (the suite's log: :INP:COUP DC)
        if (_couplingWas is not null && _couplingUsed != s.CouplingText)
        {
            Send($":INPut:COUPling {s.CouplingText}");
            _couplingUsed = s.CouplingText;
        }
        RequireAccepted($"the selection of {input.InputText}, {s.CouplingText} coupled, with no External Gain");
    }

    private (string Coupling, double GainDb) ReadBackInput(ConductedScanSettings s)
    {
        var gain = Number(":SENSe:CORRection:SA:RF:GAIN?");
        if (Math.Abs(gain) > 0.005)
            throw new ScpiException($"{Profile.Name}: the External Gain reads back {gain.ToString("G4", CultureInfo.InvariantCulture)} dB, but the program set 0. Each reading would be incorrect by this value");
        var coupling = _couplingWas is null ? "fixed" : Text(":INPut:COUPling?").Trim().Trim('"').ToUpperInvariant();
        if (_couplingWas is not null && coupling != s.CouplingText)
            throw new ScpiException($"{Profile.Name}: the RF coupling reads back {coupling}, but the program set {s.CouplingText}");
        return (coupling, gain);
    }

    private static string PortName(string reply) => reply.Trim().Trim('"').ToUpperInvariant() switch
    {
        "INP2" or "INPUT2" => "RFIN2",
        "INP" or "INP1" or "INPUT" or "INPUT1" => "RFIN",
        var p => p,
    };

    // ---- the receiver's own amplitude corrections: off for the scan, back as they were at the end (as the radiated driver) ----

    private bool? _correctionsWereApplied;
    private string _correctionsWere = "";
    private bool _correctionsMattered;

    private string SwitchOffReceiverCorrections()
    {
        var applied = Text(":SENSe:CORRection:CSET:ALL:STATe?") is "1" or "ON";
        var on = new List<int>();
        for (var n = 1; n <= 4; n++)
            if (Text($":SENSe:CORRection:CSET{n}:STATe?") is "1" or "ON") on.Add(n);
        for (var n = 5; n <= MxeScanner.CorrectionSets; n++)
        {
            var reply = TryQuery($":SENSe:CORRection:CSET{n}:STATe?")?.Trim().ToUpperInvariant();
            if (reply is not ("0" or "1" or "ON" or "OFF")) { DrainErrors(); break; }
            if (reply is "1" or "ON") on.Add(n);
        }
        if (_correctionsWereApplied is null)
        {
            _correctionsWereApplied = applied;
            _correctionsMattered = applied && on.Count > 0;
            _correctionsWere = !applied ? "off"
                : on.Count == 0 ? "Apply Corrections was on with no set on (nothing applied)"
                : $"Apply Corrections was on, correction set(s) {string.Join(", ", on)} on";
        }
        Send(":SENSe:CORRection:CSET:ALL:STATe OFF");       // p.193
        RequireAccepted("the change of the receiver's amplitude corrections to off");
        if (Text(":SENSe:CORRection:CSET:ALL:STATe?") is "1" or "ON")
            throw new ScpiException($"{Profile.Name}: Apply Corrections reads back ON after the program set it to OFF. The receiver would add its own corrections to the corrections of Caffeinated EMC");
        return _correctionsMattered ? $"switched off for the scan ({_correctionsWere}); restored at the end" : "off";
    }

    // ---- the scan ----

    /// <summary>The level, in dBµV, that the driver gives to every point of trace 1 before a scan. No scan writes this level, so the receiver never scanned a point that still holds it.</summary>
    public const double TraceMarkDbuv = -777;

    /// <summary>The receiver's "no data" level in dBµV (−1000 dBm): what a trace point holds until a scan writes it.</summary>
    public const double NoDataDbuv = -893.0103;

    public ConductedTraces RunScan(ConductedScanSettings s)
    {
        if (_prepared is null || _readback is null) throw new InvalidOperationException("PrepareScan first");
        // the proof that trace 1 is the trace of THIS scan: the driver marks every point first (p.587: TRACe:FSCan:DATA
        // TRACE1,<data> writes the trace), as the radiated driver does. The list must be as long as the trace is now (the
        // lab's MXE, 2026-10-20)
        MarkTrace();
        // the receiver's own corrections are off, and the driver reads this back immediately before the scan (the suite also does so): a trace with them on counts the chain two times
        if (Text(":SENSe:CORRection:CSET:ALL:STATe?") is "1" or "ON")
            throw new ScpiException($"{Profile.Name}: Apply Corrections reads back ON before the scan. The program set it to OFF, but it did not stay OFF. The program did not start the scan");
        Send(":INITiate:CONTinuous OFF");
        Send(":INITiate2:CONTinuous OFF");
        RequireAccepted("single scan");
        // :INITiate:FSCan starts the frequency scan (the suite's log; the receiver's list: :INITiate{1:2}:FSCan). *OPC arms
        // bit 0 of the event status register for its completion, and the driver polls *ESR? (p.149-150; Opc below)
        Send(":INITiate:FSCan");
        Opc(ScanTimeout(s));
        RequireAccepted("the scan");

        Send(":FORMat:TRACe:DATA ASCii");
        Send(":UNIT:POWer DBUV");
        RequireAccepted("the settings to read the traces");
        // the amplitudes of each trace (the suite's log: :TRAC:DATA? TRACE1 and TRACE2, one value per point, in the Y unit),
        // on the grid that the ranges of the scan table make: the driver asks the receiver for the points of each range
        // (:SENSe:FSCan:SCAN<n>:POINts?)
        var peak = Amplitudes(GuardedQuery(":TRACe:DATA? TRACE1"), "trace 1");
        var average = Amplitudes(GuardedQuery(":TRACe:DATA? TRACE2"), "trace 2");
        if (peak.Count == 0) throw new ScpiException($"{Profile.Name}: the scan gave no trace");
        if (average.Count != peak.Count) throw new ScpiException($"{Profile.Name}: trace 2 has {average.Count} points, but trace 1 has {peak.Count}. These are not the two traces of one scan");
        var marks = peak.Count(v => Math.Abs(v - TraceMarkDbuv) < 0.01);
        if (marks > 0) throw new ScpiException($"{Profile.Name}: the scan never wrote {marks} of {peak.Count} trace points (these points still hold the mark that the program set before the scan). The trace is not the trace of this scan. The program records nothing from the trace");
        var noData = peak.Count(v => v < NoDataDbuv) + average.Count(v => v < NoDataDbuv);
        if (noData > 0) throw new ScpiException($"{Profile.Name}: {noData} trace point(s) hold the receiver's 'no data' value (−1000 dBm). The scan did not write these points (a range that the receiver set to off?)");
        var grid = Grid(peak.Count);
        return new ConductedTraces(grid.Zip(peak, (hz, db) => (hz, db)).ToList(), grid.Zip(average, (hz, db) => (hz, db)).ToList());
    }

    /// <summary>
    /// The frequencies of the points of the scan: the points of each range as the receiver counts them, at equal intervals
    /// from its start to its stop. Adjacent ranges can share their boundary point (a stop that is the next start). The
    /// counts of the receiver show this when their sum is one more for each shared edge than the trace holds. For any
    /// other mismatch, the driver refuses the trace.
    /// </summary>
    private List<double> Grid(int traceLength)
    {
        var ranges = _readback!.Ranges;
        var counts = ranges.Select((_, k) => (int)Number($":SENSe:FSCan:SCAN{k + 1}:POINts?")).ToList();
        var shared = new bool[ranges.Count];
        for (var k = 1; k < ranges.Count; k++) shared[k] = Math.Abs(ranges[k - 1].StopHz - ranges[k].StartHz) < 1;
        var sum = counts.Sum();
        var sharedEdges = shared.Count(x => x);
        bool dropShared;
        if (sum == traceLength) dropShared = false;
        else if (sum - sharedEdges == traceLength) dropShared = true;
        else throw new ScpiException($"{Profile.Name}: the trace has {traceLength} points, but the scan table's ranges have {string.Join(" + ", counts)} = {sum}{(sharedEdges > 0 ? $" ({sharedEdges} shared edge(s))" : "")}. The program cannot give a frequency to each point. The program records nothing from the trace");
        var grid = new List<double>(traceLength);
        for (var k = 0; k < ranges.Count; k++)
        {
            var (start, stop, n) = (ranges[k].StartHz, ranges[k].StopHz, counts[k]);
            var step = n > 1 ? (stop - start) / (n - 1) : 0;
            for (var i = dropShared && shared[k] ? 1 : 0; i < n; i++) grid.Add(start + i * step);
        }
        return grid;
    }

    private void MarkTrace()
    {
        string reply;
        try { reply = GuardedQuery(":TRACe:FSCan:DATA? TRACE1"); }
        catch (ScpiException) { return; } // a receiver that has no trace to give holds no trace: there is nothing to mark
        var current = reply.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length;
        if (current == 0) return;
        Send(":TRACe:FSCan:DATA TRACE1," + string.Join(",", Enumerable.Repeat(TraceMarkDbuv.ToString("F0", CultureInfo.InvariantCulture), current)));
        RequireAccepted($"the marks on trace 1 ({current} points) before the scan (without the marks, Caffeinated EMC cannot show that the trace is the trace of this scan)");
    }

    private List<double> Amplitudes(string reply, string what)
    {
        var cells = reply.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var list = new List<double>(cells.Length);
        foreach (var c in cells)
        {
            if (!double.TryParse(c, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) throw new ScpiException($"{Profile.Name}: {what}'s value '{c}' is not a number");
            // 9.91e37 is the receiver's "not a number" (p.379)
            list.Add(v > 1e30 ? NoDataDbuv - 1 : v);
        }
        return list;
    }

    /// <summary>Time for the receiver to settle is necessary in addition to the dwell. The timeout is large, because a timeout here starts the bus ladder.</summary>
    public static TimeSpan ScanTimeout(ConductedScanSettings s) =>
        TimeSpan.FromSeconds(Math.Min(4 * 3600, s.Expected.TotalSeconds * 10 + s.EstimatedPoints * 0.005 + 120));

    // ---- the finals: Measure at Marker on the prescan ----

    private readonly string[] _finalDetectors = new string[3];
    private readonly double[] _finalDwells = new double[3];
    /// <summary>The three final detectors and their dwells as the run found them: "Not affected by a Mode Preset" (2015 edition p.539), so Release puts back the operator's own settings.</summary>
    private readonly (string Detector, double DwellS)?[] _finalsWere = new (string, double)?[3];

    /// <summary>A reading less than this is not a reading: a detector that is off answers −999.0 dBm (2015 edition p.463). That is less than the no-data level of the trace in any unit in which the receiver answers.</summary>
    public const double NoReadingDbuv = -800;

    private void RememberFinal(int i)
    {
        if (_finalsWere[i] is not null) return;
        _finalsWere[i] = (Text($":SENSe:FSCan:FINal:DETector{i + 1}?"), Number($":SENSe:FSCan:FINal:DETector{i + 1}:DWELl?"));
    }

    public ConductedMarkerReading MeasureAtMarker(double hz, IReadOnlyList<(EmissionsDetector Detector, double DwellS)> detectors)
    {
        if (_prepared is null) throw new InvalidOperationException("PrepareScan first");
        if (detectors.Count is 0 or > 3) throw new ArgumentException("one to three detectors", nameof(detectors));
        if (detectors.Count(d => EmissionsDetectors.IsEmi(d.Detector)) > 2) throw new ScpiException($"{Profile.Name}: a maximum of two EMI detectors at a marker");
        // the final detectors and their dwells (the receiver's list: [:SENSe]:FSCan:FINal:DETector{1:3} and :DWELl; the
        // suite's log). The driver writes them only when they change — usually one time for each run
        for (var i = 0; i < detectors.Count; i++)
        {
            var (det, dwell) = (ScpiDetector(detectors[i].Detector), detectors[i].DwellS);
            if (_finalDetectors[i] == det && Math.Abs(_finalDwells[i] - dwell) < 1e-9) continue;
            RememberFinal(i);
            Send($":SENSe:FSCan:FINal:DETector{i + 1} {det}");
            Send($":SENSe:FSCan:FINal:DETector{i + 1}:DWELl {Num(dwell)}");
            RequireAccepted($"the change of final detector {i + 1} to {det}, {dwell.ToString("G3", CultureInfo.InvariantCulture)} s");
            Compare($"final detector {i + 1}", Head3(Text($":SENSe:FSCan:FINal:DETector{i + 1}?")), Head3(det));
            Compare($"final detector {i + 1} dwell", Number($":SENSe:FSCan:FINal:DETector{i + 1}:DWELl?"), dwell, Math.Max(dwell * 0.01, 1e-6));
            (_finalDetectors[i], _finalDwells[i]) = (det, dwell);
        }
        // the driver sets the detectors that the caller did not ask for to OFF. Measure at Marker measures all three
        // together. A third detector that the front panel left on (EMI average at preset, with any dwell up to 60 s)
        // would add its dwell to every final, in a timeout that is calculated for the requested detectors (2015 edition
        // p.463, p.539; the desk pass of 2026-11-05)
        for (var i = detectors.Count; i < 3; i++)
        {
            if (_finalDetectors[i] == "OFF") continue;
            RememberFinal(i);
            Send($":SENSe:FSCan:FINal:DETector{i + 1} OFF");
            RequireAccepted($"the change of final detector {i + 1} to off");
            Compare($"final detector {i + 1}", Head3(Text($":SENSe:FSCan:FINal:DETector{i + 1}?")), "OFF");
            (_finalDetectors[i], _finalDwells[i]) = ("OFF", 0);
        }
        // marker 1 on trace 1 at the frequency (the receiver's list: :CALCulate:FSCan:MARKer1:STATe, :TRACe, :X; the suite's log)
        Send(":CALCulate:FSCan:MARKer1:STATe ON");
        Send(":CALCulate:FSCan:MARKer1:TRACe 1");
        Send($":CALCulate:FSCan:MARKer1:X {Num(hz)}");
        RequireAccepted($"the commands to set marker 1 to {(hz / 1e6).ToString("G9", CultureInfo.InvariantCulture)} MHz");
        if (Cancellation.IsCancellationRequested) StopForCancellation();
        // Measure at Marker (:CALCulate:FSCan:MARKer1:FUNCtion:MAMarker?): the three final detectors measure at the marker
        // together — the lab's receiver answered two 5 s dwells in 6.4 s. The reply is the three readings and then the
        // frequency of the measurement ("5.3300E+01,4.5700E+01,4.5700E+01,2.3550E+05", 2026-10-30). The query holds the
        // bus for the dwell: its timeout is the sum of the dwells plus a margin
        var before = QueryTimeoutMs;
        QueryTimeoutMs = (int)TimeSpan.FromSeconds(60 + 3 * detectors.Sum(d => d.DwellS)).TotalMilliseconds;
        string reply;
        try { reply = GuardedQuery(":CALCulate:FSCan:MARKer1:FUNCtion:MAMarker?"); }
        finally { QueryTimeoutMs = before; }
        var values = new List<double>();
        foreach (var c in reply.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (!double.TryParse(c, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) throw new ScpiException($"{Profile.Name}: Measure at Marker answered '{reply}'. '{c}' is not a number");
            values.Add(v);
        }
        if (values.Count < detectors.Count + 1)
            throw new ScpiException($"{Profile.Name}: Measure at Marker answered {values.Count} value(s) ('{reply}'), but the correct answer has {detectors.Count} detector reading(s) and the frequency");
        var measuredHz = values[^1];
        if (!(measuredHz > 0) || Math.Abs(measuredHz - hz) > Math.Max(1e3, hz * 0.01))
            throw new ScpiException($"{Profile.Name}: Measure at Marker answered a frequency of {measuredHz.ToString("G9", CultureInfo.InvariantCulture)} Hz, but the program set the marker to {hz.ToString("G9", CultureInfo.InvariantCulture)} Hz ('{reply}')");
        var readings = new Dictionary<EmissionsDetector, double>();
        for (var i = 0; i < detectors.Count; i++)
        {
            var v = values[i];
            // 9.91E+37 is "not a number", −999.0 dBm is a detector that is off, and a value less than the no-data level is not a reading (p.379)
            if (v > 1e30 || v < NoReadingDbuv || !double.IsFinite(v))
                throw new ScpiException($"{Profile.Name}: Measure at Marker gave no reading for {EmissionsDetectors.Long(detectors[i].Detector)} at {(hz / 1e6).ToString("G9", CultureInfo.InvariantCulture)} MHz ('{reply}')");
            readings[detectors[i].Detector] = v;
        }
        return new ConductedMarkerReading(hz, measuredHz, readings);
    }

    public string DescribeFinals() =>
        "the receiver's Measure at Marker on the prescan: marker 1 at each peak, the final detectors measured there together for their dwells, no second scan";

    // ---- the receiver's own word on its measurements ----

    /// <summary>
    /// The Questionable Integrity event register (p.128), which latches and which a read clears, with the Signal and
    /// Uncalibrated sub-registers behind its summary bits. Bit 4 (16) is Input Overload (N9020-90095) and counts as an
    /// overload. Bit 12 (4096) has the name Input Overload in the EMI reference (p.275). The lab's receiver sets it after
    /// every EMI-application scan and Measure at Marker with no overload (the suite's logs, 2026-10-27 to 10-30;
    /// docs/conducted-emissions.md §3). Thus the driver records it in the bits and does not judge it. The driver also
    /// reads and records the Questionable Power condition register (the suite reads it as the overload register). Until
    /// the rack shows what its bits mean, the driver reports it and does not judge it.
    /// </summary>
    public EmiIntegrity Integrity()
    {
        string reply;
        try { reply = GuardedQuery(":STATus:QUEStionable:INTegrity:EVENt?").Trim().TrimStart('+'); }
        catch (ScpiException ex) { return new EmiIntegrity(false, false, ex.Message); }
        if (!int.TryParse(reply, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bits))
            return new EmiIntegrity(false, false, $"answered '{reply}', not a number");
        // the event register latches a 0→1 transition only (p.135: PTRansition preset). The driver cleared the register
        // with a read before the measurement. An overload that started before that read and continues would not show
        // again. The driver also reads the condition register, which tells what is there now (the suite read the
        // condition registers after every scan and final)
        var standing = SubRegister(":STATus:QUEStionable:INTegrity:CONDition?");
        if (int.TryParse(standing, NumberStyles.Integer, CultureInfo.InvariantCulture, out var now)) bits |= now & (16 | 8);
        var detail = $"integrity {bits}" + (standing != "0" ? $" (condition {standing})" : "");
        if ((bits & 1) != 0) detail += $", signal {SubRegister(":STATus:QUEStionable:INTegrity:SIGNal:EVENt?")}";
        if ((bits & 8) != 0) detail += $", uncalibrated {SubRegister(":STATus:QUEStionable:INTegrity:UNCalibrated:EVENt?")}";
        if ((bits & 4096) != 0) detail += " (bit 12 set: Input Overload by the manual's name; this receiver sets it after every EMI scan with nothing overloaded — recorded, not judged)";
        var power = SubRegister(":STATus:QUEStionable:POWer:CONDition?");
        if (power != "0") detail += $", questionable power {power} (recorded, not judged — look at the MXE's status bar)";
        return new EmiIntegrity((bits & 16) != 0, (bits & 8) != 0, Bits: detail);
    }

    private string SubRegister(string query)
    {
        try { return GuardedQuery(query).Trim().TrimStart('+'); }
        catch (ScpiException ex) { return $"unreadable ({ex.Message})"; }
    }

    /// <inheritdoc cref="MxeScanner.IsAdvisory"/>
    protected override bool IsAdvisory(string entry) => MxeScanner.IsAlignmentMessage(entry);

    // ---- the end: the receiver as the operator expects to find it ----

    /// <summary>
    /// Sets the receiver's own corrections, input, coupling, External Gain and auto alignment back as the run found them.
    /// The receiver stays in the EMI application, in single, with the last scan on its screen (as the lab's suite leaves
    /// it: the finals at markers that an operator can want to add use that scan). Never throws.
    /// </summary>
    public string Release()
    {
        var notes = new List<string>();
        if (_correctionsWereApplied == true)
        {
            try
            {
                Send(":SENSe:CORRection:CSET:ALL:STATe ON");
                var back = Text(":SENSe:CORRection:CSET:ALL:STATe?") is "1" or "ON";
                notes.Add(back
                    ? $"Caffeinated EMC set the receiver's own amplitude corrections ({_correctionsWere}) to off for the run and back to on at the end of the run."
                    : $"Caffeinated EMC set the receiver's own amplitude corrections ({_correctionsWere}) to off for the run. At the end of the run, Apply Corrections did not read back ON. Examine Input/Output > Corrections on the MXE.");
            }
            catch (Exception ex)
            {
                notes.Add($"Caffeinated EMC set the receiver's own amplitude corrections ({_correctionsWere}) to off for the run and could NOT set them back to on ({ex.Message}). Set Apply Corrections to on at the MXE (Input/Output > Corrections).");
            }
            _correctionsWereApplied = null;
        }
        if (_inputPortWas is { } port && port != _inputPortUsed)
        {
            var used = _inputPortUsed == "RFIN2" ? "RF Input 2" : "RF Input 1";
            try { Send($":SENSe:FEED:RF:PORT {port}"); if (_selectedEmi) Send($":SENSe:FSCan:SCAN1:FEED:RF:PORT {port}"); notes.Add($"The receiver was on {port} when the run started. Caffeinated EMC measured on {used} (the range's input) and set the receiver back to {port} at the end. Make sure that the LISN's cable was on {used}."); }
            catch (Exception ex) { notes.Add($"The receiver was on {port} when the run started. Caffeinated EMC measured on {used} and could NOT set the receiver back to {port} ({ex.Message}). Set the input at the MXE (Input/Output > RF Input)."); }
        }
        _inputPortUsed = "RFIN";
        if (_externalGainWas is { } gain && Math.Abs(gain) > 0.005)
        {
            try { Send($":SENSe:CORRection:SA:RF:GAIN {Num(gain)}"); notes.Add($"The receiver had an External Gain of {gain.ToString("G4", CultureInfo.InvariantCulture)} dB when the run started. Caffeinated EMC measured with no External Gain (its tables correct the chain) and set the External Gain back at the end."); }
            catch (Exception ex) { notes.Add($"The receiver had an External Gain of {gain.ToString("G4", CultureInfo.InvariantCulture)} dB when the run started. Caffeinated EMC measured with no External Gain and could NOT set the External Gain back ({ex.Message}). Set the External Gain at the MXE (Input/Output > External Gain)."); }
        }
        if (_couplingWas is { } wasCoupling && _couplingUsed.Length > 0 && wasCoupling != _couplingUsed)
        {
            try { Send($":INPut:COUPling {wasCoupling}"); notes.Add($"The receiver was {wasCoupling} coupled when the run started. Caffeinated EMC measured {_couplingUsed} coupled (the template's coupling) and set the receiver back to {wasCoupling} at the end."); }
            catch (Exception ex) { notes.Add($"The receiver was {wasCoupling} coupled when the run started. Caffeinated EMC could NOT set the receiver back to {wasCoupling} ({ex.Message}). Set the coupling at the MXE (Input/Output > RF Input > RF Coupling)."); }
        }
        (_couplingWas, _couplingUsed) = (null, "");
        (_inputPortWas, _externalGainWas, _inputAsked) = (null, null, false);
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
        // the final detectors and dwells as the run found them (a Mode Preset does not put them back, p.539 of the 2015 edition)
        var finalsBack = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            if (_finalsWere[i] is not { } was) continue;
            if (was.Detector == _finalDetectors[i] && Math.Abs(was.DwellS - _finalDwells[i]) < 1e-9) continue;
            try
            {
                Send($":SENSe:FSCan:FINal:DETector{i + 1} {was.Detector}");
                if (was.Detector != "OFF" && was.DwellS > 0) Send($":SENSe:FSCan:FINal:DETector{i + 1}:DWELl {Num(was.DwellS)}");
                finalsBack.Add($"{i + 1} to {was.Detector}{(was.Detector == "OFF" ? "" : $" {was.DwellS.ToString("G3", CultureInfo.InvariantCulture)} s")}");
            }
            catch (Exception ex) { finalsBack.Add($"{i + 1}: the program could NOT set this detector back to {was.Detector} ({ex.Message}). Set it at the MXE (Meas Setup > Final Detectors)"); }
        }
        if (finalsBack.Count > 0) notes.Add($"Caffeinated EMC set the receiver's final detectors for the run's finals and set them back at the end of the run: {string.Join("; ", finalsBack)}.");
        Array.Clear(_finalsWere);
        // single, with the last scan on the screen: the suite leaves the receiver this way, and a person who adds a final at a marker wants this
        if (_selectedEmi)
            try { Send(":INITiate:CONTinuous OFF"); Send(":INITiate2:CONTinuous OFF"); } catch { /* a release never throws: the record already has its outcome */ }
        if (_selectedEmi) notes.Add("The receiver stays in the EMI application with the run's scan table, scan type, detectors and unit. The last scan stays on the receiver's screen (Mode Preset sets the table to its initial condition).");
        _selectedEmi = false;
        _prepared = null;
        _readback = null;
        Array.Clear(_finalDetectors);
        Array.Clear(_finalDwells);
        return string.Join(" ", notes);
    }

    // ---- waiting, stopping, guarding (as the radiated driver does it) ----

    /// <summary>
    /// Waits until the receiver completes the operation that the driver started, and does not hold the bus. *OPC arms
    /// bit 0 of the standard event status register, and *ESR? reads and clears it (N6141-90001, 2015 edition, p.149-150).
    /// The driver polls every <see cref="CompletionPoll"/>, so that a stop gets to the receiver in one poll, not after
    /// the scan (the suite polls the same way, every 0.5 s).
    /// </summary>
    private void Opc(TimeSpan timeout)
    {
        RawQuery("*ESR?");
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
            if (Cancellation.WaitHandle.WaitOne(CompletionPoll)) StopForCancellation();
        }
    }

    private string _stopped = "";

    /// <summary>What the last cancellation did to the receiver, for the record; "" if there was no cancellation.</summary>
    public string LastStop => _stopped;

    /// <summary>The Stop key, by remote: [:SENSe]:FSCan:SCAN:ABORt stops the scan sequence in progress (p.645 of the 2015 edition), then *OPC? for the stop itself.</summary>
    private void TryStop()
    {
        try
        {
            Send(":SENSe:FSCan:SCAN:ABORt");
            var before = QueryTimeoutMs;
            QueryTimeoutMs = 30_000;
            try { RawQuery("*OPC?"); }
            finally { QueryTimeoutMs = before; }
            _stopped = ":SENSe:FSCan:SCAN:ABORt sent to the receiver, and answered";
        }
        catch (Exception ex) when (ex is ScpiException or TimeoutException or TransportException or BusFaultException)
        {
            _stopped = $"the receiver was told to stop but did not answer ({ex.Message}) — check its Start/Stop key";
        }
    }

    private void StopForCancellation()
    {
        TryStop();
        throw new OperationCanceledException(_stopped, Cancellation);
    }

    private void RequireAccepted(string what)
    {
        var rejected = Refusals(PollErrors());
        if (rejected.Count > 0)
            throw new ScpiException($"{Profile.Name} refused {what}: {string.Join("; ", rejected)}");
    }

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

    private static string Head3(string s) => s.Length > 3 ? s[..3] : s;

    /// <summary>A number as the driver sends it to the receiver: the shortest form that reads back the same (0.1, not 0.10000000000000001), in the invariant culture.</summary>
    private new static string Num(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private string Text(string query) => GuardedQuery(query).Trim().Trim('"').ToUpperInvariant();

    private double Number(string query)
    {
        var v = ParseNumber(GuardedQuery(query), $"{Profile.Name} {query}");
        if (!double.IsFinite(v)) throw new ScpiException($"{Profile.Name}: {query} answered {v}");
        return v;
    }
}
