using System.Globalization;
using Caffeinated.Core;

namespace Caffeinated.Drivers.Virtual;

/// <summary>
/// The simulation twin of the full bench (design-plan §1.5): one shared RF state, with
/// instrument facades in a SCPI style attached to it. It reproduces accurately the quirks
/// that were found on the bench. These include the trap of the NRVD, which rejects a query
/// but keeps a stale reply (§10.6.6). Thus tests can test the guard layer of the drivers
/// without hardware.
/// </summary>
public sealed class VirtualBench
{
    // ---- RF state ----
    public double FrequencyHz { get; private set; } = 80e6;
    public double LevelDbm { get; private set; } = -60;
    public bool RfOn { get; private set; }
    public bool AmOn { get; private set; }
    public double AmDepthPercent { get; private set; }
    public double AmRateHz { get; private set; }

    /// <summary>INT = the internal LF generator modulates; EXT = an input to which nothing is connected, thus "AM on" changes nothing.</summary>
    public string AmSource { get; private set; } = "INT";
    public bool PulseOn { get; private set; }
    public double PulseOnS { get; private set; }
    public double PulsePeriodS { get; private set; }

    /// <summary>The pulse option (SML-B3 on an SML03): without it, every PULM command is rejected and
    /// changes nothing. This is the trap where a "pulsed" band runs CW and gives no indication.</summary>
    public bool PulseModulatorInstalled { get; set; } = true;

    public bool FmOn { get; private set; }
    public double FmDeviationHz { get; private set; }
    /// <summary>INT = the internal LF generator; EXT = an empty input.</summary>
    public string FmSource { get; private set; } = "INT";
    /// <summary>FM: standard on an SML, option SMR-B5 on an SMR. Without it every FM command is rejected.</summary>
    public bool FmModulatorInstalled { get; set; } = true;

    // the ranges of the generator (SML03 data sheet: 9 kHz to 3.3 GHz, −140 to +13 dBm). A value outside
    // them is rejected with −222 and changes nothing, as on the instrument (roadmap T-6)
    public double GeneratorMinHz { get; set; } = 9e3;
    public double GeneratorMaxHz { get; set; } = 3.3e9;
    public double GeneratorMinDbm { get; set; } = -140;
    public double GeneratorMaxDbm { get; set; } = 13;

    // ---- bench physics (tweakable per test) ----
    public double AmpGainDb { get; set; } = 45.0;
    public double ReflectedFraction { get; set; } = 0.03;
    public double FieldKPerSqrtW { get; set; } = 0.9;

    /// <summary>The value that a meter reads on a line that nothing drives.</summary>
    public const double NoiseW = 1e-12;

    /// <summary>The output of the amplifier: only if RF is on AND the generator is routed to an amplifier that covers this frequency.</summary>
    public double ForwardW => RfOn && SourceReachesAmplifier ? Amplify(Rf.DbmToW(LevelDbm + AmpGainDb)) : NoiseW;

    /// <summary>
    /// The power at which the amplifier saturates, in W (null = fully linear, the default). The output
    /// obeys P_sat·tanh(P_linear / P_sat): it is linear far below that power and becomes flat near it.
    /// This is the amplifier that the saturation check of IEC 61000-4-3 6.3.2 step 5 is there to find.
    /// </summary>
    public double? AmpSaturationW { get; set; }
    private double Amplify(double linearW) => AmpSaturationW is { } sat && sat > 0 ? sat * Math.Tanh(linearW / sat) : linearW;
    /// <summary>An amplifier whose output relay points to the other position sees an open switch: most of its power comes back.</summary>
    public double ReflectedW => ForwardW * (AmplifierReachesAntenna ? ReflectedFraction : OpenLineReflectedFraction);
    public double FieldVm => AmplifierReachesAntenna ? FieldKPerSqrtW * Math.Sqrt(ForwardW) : FieldKPerSqrtW * Math.Sqrt(NoiseW);

    // ---- the switched rack (bench, 2026-09-21) ----
    // Off by default: a bench with cables connected by hand, which every older test assumes. When it
    // is on, the sim has the topology of the lab (one generator, a low-band and a high-band amplifier,
    // one antenna, one meter) behind a relay panel with the captured relay map of the TS-RSP, and RF
    // goes only where the relays point. Register 0x95 bit n−1 is relay Kn (set = NO); 0x94 bit 2 is
    // K12 (set = position 2). At power-on and after init every register is zero, and this routes the
    // generator to the HIGH-band amplifier. A low-band run that does not route measures no signal,
    // exactly as the real rack did after EMC32 left it on the 1–3 GHz path.
    public bool SwitchedRack { get; set; }

    /// <summary>The band edge that the two amplifiers share (the 150W1000M3 stops where the 30S1G3M3 starts).</summary>
    public double BandEdgeHz { get; set; } = 1e9;
    public double OpenLineReflectedFraction { get; set; } = 0.9;

    private readonly Dictionary<string, int> _switchRegisters = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyDictionary<string, int> SwitchRegisters => _switchRegisters;

    /// <summary>Every relay write with the generator's RF state at that instant — relays must never move under power.</summary>
    public List<(string Command, bool RfWasOn)> SwitchWrites { get; } = new();

    /// <summary>Puts the panel in the condition in which a full EMC32 80 MHz–3 GHz run leaves it: on the high-band path.</summary>
    public void LeaveRackOnHighBand()
    {
        _switchRegisters["95"] = 0x40;
        _switchRegisters["94"] = 0x04;
    }

    private bool Relay(string register, int bit) => (_switchRegisters.GetValueOrDefault(register) & (1 << bit)) != 0;
    private bool LowBandAmpFed => !Relay("95", 0) && Relay("95", 1);      // K1_NC K2_NO
    private bool HighBandAmpFed => !Relay("95", 1);                       // K2_NC
    private bool InLowBand => FrequencyHz <= BandEdgeHz * (1 + 1e-9);
    private bool InHighBand => FrequencyHz >= BandEdgeHz * (1 - 1e-9);

    /// <summary>The generator is routed to an amplifier that can amplify this frequency.</summary>
    public bool SourceReachesAmplifier =>
        !SwitchedRack || (LowBandAmpFed && InLowBand) || (HighBandAmpFed && InHighBand);

    /// <summary>The output relay of the fed amplifier points to the antenna (K12: position 1 = low band, 2 = high band).</summary>
    public bool AmplifierReachesAntenna =>
        !SwitchedRack || (LowBandAmpFed ? !Relay("94", 2) : Relay("94", 2));

    /// <summary>The forward input of the meter is connected to the coupler of the fed amplifier (low: K3_NC K4_NO; high: K4_NC).</summary>
    public bool MeterSeesForward =>
        !SwitchedRack || (LowBandAmpFed ? !Relay("95", 2) && Relay("95", 3) : !Relay("95", 3));

    /// <summary>The same for the reflected input (low: K5_NC K6_NO K7_NO; high: K6_NC K7_NO).</summary>
    public bool MeterSeesReflected =>
        !SwitchedRack || (LowBandAmpFed ? !Relay("95", 4) && Relay("95", 5) && Relay("95", 6) : !Relay("95", 5) && Relay("95", 6));

    /// <summary>
    /// The value that an average-responding power meter reads with AM: carrier × (1 + m²/2), which is
    /// +1.2 dB at 80 %. The carrier (ForwardW) does not change; only the METER sees the sidebands. For
    /// this reason a modulated reading cannot be compared with a CW cal. The virtual meters reproduce
    /// it, so that a runner that forgets this fails in CI and not on the bench.
    /// </summary>
    public double AmMeterFactor => AmOn && AmSource == "INT" ? 1.0 + Math.Pow(AmDepthPercent / 100.0, 2) / 2.0 : 1.0;
    /// <summary>With pulse modulation, the same meter reads carrier × duty cycle (12,5 % → −9 dB); the carrier does not change.</summary>
    public double PulseMeterFactor => PulseOn && PulsePeriodS > 0 ? Math.Clamp(PulseOnS / PulsePeriodS, 0.0, 1.0) : 1.0;
    public double MeterForwardW => !MeterSeesForward ? NoiseW : RfOn ? ForwardW * AmMeterFactor * PulseMeterFactor : ForwardW;
    public double MeterReflectedW => !MeterSeesReflected ? NoiseW : RfOn ? ReflectedW * AmMeterFactor * PulseMeterFactor : ReflectedW;

    private readonly Dictionary<string, VirtualInstrument> _instruments = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Simulated dual-directional coupler attenuation (DC6180-style: 60 dB + ripple).</summary>
    public const double CouplerDb = 60.15;

    public VirtualBench()
    {
        _instruments["gen"] = new VirtualInstrument("gen", HandleGenerator);
        _instruments["meter"] = new VirtualInstrument("meter", HandleMeter);
        _instruments["probe"] = new VirtualInstrument("probe", HandleProbe);
        _instruments["switch"] = new VirtualInstrument("switch", HandleSwitch);
        // the IEC-TTL interface answers without EOI: a read that does not stop at a line feed times out (T-6)
        _instruments["tsrsp"] = new VirtualInstrument("tsrsp", HandleRelayPanel) { RepliesWithoutEoi = true };
        _instruments["lsprobe"] = new VirtualInstrument("lsprobe", HandleLsProbe);
        _instruments["nrvd2"] = new VirtualInstrument("nrvd2", HandleCoupledMeter);
        // the emissions receiver: the lab connects to it through the LAN (TCPIP::<ip>::INSTR), not through the GPIB of the immunity rack
        _instruments["mxe"] = new VirtualInstrument("mxe", Mxe.Handle) { OnBus = false };
        // the emissions mast and turntable: one GPIB address each on the emissions PC, not on the bus of the immunity rack
        _instruments["sc99v-tower"] = new VirtualInstrument("sc99v-tower", Sc99v.Tower.Handle) { OnBus = false };
        _instruments["sc99v-tower2"] = new VirtualInstrument("sc99v-tower2", Sc99v.Tower2.Handle) { OnBus = false };
        _instruments["sc99v-turntable"] = new VirtualInstrument("sc99v-turntable", Sc99v.Turntable.Handle) { OnBus = false };
        // the receiver twin sees its emissions from the positions of the first mast and the turntable (the rehearsal of a moving prescan)
        Mxe.Positioner = () => (Sc99v.Tower.Position / 100, Sc99v.Turntable.Position);
        Mxe.AntennaSource = () => Sc99v.Tower.Polarization;
        Mxe.AntennaSet = p => Sc99v.Tower.Polarization = p.ToUpperInvariant() == "V" ? "V" : "H";
    }

    /// <summary>The Keysight N9038A MXE EMI receiver twin (radiated emissions).</summary>
    public VirtualMxe Mxe { get; } = new();

    /// <summary>The Sunol SC99V positioner controller twin: virtual://sc99v-tower, virtual://sc99v-tower2 and virtual://sc99v-turntable.</summary>
    public VirtualSc99v Sc99v { get; } = new();

    public VirtualInstrument GetInstrument(string name) =>
        _instruments.TryGetValue(name, out var i)
            ? i
            : throw new TransportException($"The virtual bench has no instrument '{name}'");

    /// <summary>The instruments that a bus scan of the simulated bench finds (Devices → Scan, virtual source).</summary>
    public IReadOnlyCollection<string> InstrumentNames =>
        _instruments.Where(kv => kv.Value.OnBus).Select(kv => kv.Key).ToList();

    /// <summary>Puts an error into the error queue of an instrument before use (this tests the drain-on-connect quirk).</summary>
    public void InjectError(string instrument, string error) => GetInstrument(instrument).Errors.Enqueue(error);

    // ---- generator: the dialect proven on an R&S SML03 ----
    private string? HandleGenerator(VirtualInstrument self, string cmd)
    {
        var c = cmd.Trim();
        var upper = c.ToUpperInvariant();

        if (upper == "*IDN?") return "CaffeinatedEMC-VIRTUAL,SML03-SIM,000001,1.0";
        if (upper == "SYST:ERR?") return self.NextError();
        if (upper == "FREQ?") return FrequencyHz.ToString("E12", CultureInfo.InvariantCulture);
        if (upper == "POW?") return LevelDbm.ToString("E6", CultureInfo.InvariantCulture);
        if (upper == "OUTP?") return RfOn ? "1" : "0";
        if (upper == "AM:STAT?") return AmOn ? "1" : "0";

        if (TryArg(c, "FREQ ", out var f))
        {
            if (f < GeneratorMinHz || f > GeneratorMaxHz) { self.Errors.Enqueue($"-222,\"Data out of range;{c}\""); return null; }
            FrequencyHz = f; return null;
        }
        if (TryArg(c, "POW ", out var p))
        {
            if (p < GeneratorMinDbm || p > GeneratorMaxDbm) { self.Errors.Enqueue($"-222,\"Data out of range;{c}\""); return null; }
            LevelDbm = p; return null;
        }
        if (upper == "OUTP ON") { RfOn = true; return null; }
        if (upper == "OUTP OFF") { RfOn = false; return null; }
        if (TryArg(c, "AM:DEPT ", out var d)) { AmDepthPercent = d; return null; }
        if (TryArg(c, "AM:INT:FREQ ", out var r)) { AmRateHz = r; return null; }
        if (upper == "AM:STAT ON") { AmOn = true; return null; }
        if (upper == "AM:STAT OFF") { AmOn = false; return null; }
        // the R&S AM source (SMR manual SOURce:AM:SOURce; the SML has the same): if a different
        // program left it on EXT, "AM on" modulates from an empty input, and the dwell is in effect CW
        if (upper is "AM:SOUR INT" or "AM:SOURCE INT" or "AM:SOUR INTERNAL") { AmSource = "INT"; return null; }
        if (upper is "AM:SOUR EXT" or "AM:SOURCE EXT" or "AM:SOUR EXTERNAL") { AmSource = "EXT"; return null; }
        if (upper == "AM:SOUR?") return AmSource;

        // FM as the R&S manuals give it (SML manual §6.17, SMR §6.18): deviation 0 to 20/40 MHz, and the
        // frequency of the LF generator is shared with AM (the manuals couple AM:INT:FREQ and FM:INT:FREQ).
        // A constant envelope: the meter reads the carrier with or without FM.
        if (upper.StartsWith("FM"))
        {
            if (!FmModulatorInstalled) { self.Errors.Enqueue($"-241,\"Hardware missing;{c}\""); return null; }
            if (upper == "FM:STAT?") return FmOn ? "1" : "0";
            if (upper == "FM:SOUR?") return FmSource;
            if (upper is "FM:SOUR INT" or "FM:SOURCE INT" or "FM:SOUR INTERNAL") { FmSource = "INT"; return null; }
            if (upper is "FM:SOUR EXT" or "FM:SOURCE EXT" or "FM:SOUR EXTERNAL") { FmSource = "EXT"; return null; }
            if (TryArg(c, "FM:DEV ", out var dev))
            {
                if (dev < 0 || dev > 20e6) { self.Errors.Enqueue($"-222,\"Data out of range;{c}\""); return null; }
                FmDeviationHz = dev; return null;
            }
            if (TryArg(c, "FM:INT:FREQ ", out var fr))
            {
                if (fr < 0.1 || fr > 1e6) { self.Errors.Enqueue($"-222,\"Data out of range;{c}\""); return null; }
                AmRateHz = fr; return null;
            }
            if (upper == "FM:STAT ON") { FmOn = true; return null; }
            if (upper == "FM:STAT OFF") { FmOn = false; return null; }
        }

        // the pulse modulator as the R&S manuals give it (SML-B3 manual §6.26/6.27, SMR-B14 §6.31/6.32):
        // the source and state of the modulator are under PULM, and the timing of the internal generator
        // is under PULSe, with the ranges of the manuals. It is an option, thus there is the installed check
        if (upper.StartsWith("PULM") || upper.StartsWith("PULS"))
        {
            if (!PulseModulatorInstalled) { self.Errors.Enqueue($"-241,\"Hardware missing;{c}\""); return null; }
            if (upper == "PULM:STAT?") return PulseOn ? "1" : "0";
            if (upper is "PULM:SOUR INT" or "PULM:SOUR EXT" or "PULM:POL NORM" or "PULM:POL INV"
                      or "PULS:DOUB:STAT OFF" or "PULS:DOUB:STAT ON") return null;
            if (TryArg(c, "PULS:PER ", out var per))
            {
                if (per < 100e-9 || per > 85) { self.Errors.Enqueue($"-222,\"Data out of range;{c}\""); return null; }
                PulsePeriodS = per; return null;
            }
            if (TryArg(c, "PULS:WIDT ", out var wid))
            {
                if (wid < 20e-9 || wid > 1.3) { self.Errors.Enqueue($"-222,\"Data out of range;{c}\""); return null; }
                PulseOnS = wid; return null;
            }
            if (upper == "PULM:STAT ON") { PulseOn = true; return null; }
            if (upper == "PULM:STAT OFF") { PulseOn = false; return null; }
        }

        self.Errors.Enqueue($"-113,\"Undefined header;{c}\"");
        return null;
    }

    // ---- power meter: virtual NRVD, faithful to the bench trap ----
    private string? HandleMeter(VirtualInstrument self, string cmd)
    {
        var c = cmd.Trim();
        var upper = c.ToUpperInvariant();

        if (upper == "*IDN?") return Reply(self, "CaffeinatedEMC-VIRTUAL,NRVD-SIM,000002,1.0");
        if (upper == "SYST:ERR?") return self.NextError();
        if (TryUnit(self, upper, out var unitReply)) return unitReply;

        // channel 1 = forward power: the dialect that the real NRVD accepted
        if (upper == "MEAS1?") return Reply(self, InUnit(self, MeterForwardW));

        // FETCh = read-without-reconfigure (the deep-probe fingerprint for meters:
        // MEAS? is never probed, and this is intended, because it is CONF+READ on NRVD-class equipment)
        if (upper == "FETC1?") return Reply(self, InUnit(self, MeterForwardW));

        // channel 2 through MEAS2?: the REAL NRVD rejects this with -114, but a stale
        // value stays readable (chaincheck run 2026-07-06). Reproduce exactly.
        if (upper == "MEAS2?")
        {
            self.Errors.Enqueue("-114,\"Header suffix out of range;MEAS2?\"");
            return self.LastReply ?? "0.000E-03";
        }

        // channel 2 through the discovered/configured dialect works
        if (upper == "SENS2:DATA?") return Reply(self, InUnit(self, MeterReflectedW));

        self.Errors.Enqueue($"-113,\"Undefined header;{c}\"");
        return self.LastReply;
    }

    /// <summary>
    /// AMPL:UNIT W|DBM, as the NRVD accepts it (EMC32 sends DBM at init). After that, every reading
    /// comes back in that unit. Thus the unit check at rest catches a profile that declares the other
    /// unit, as on the bench (roadmap T-6). AMPL:UNIT? answers it.
    /// </summary>
    private static bool TryUnit(VirtualInstrument self, string upper, out string? reply)
    {
        reply = null;
        if (upper == "AMPL:UNIT?") { reply = self.Unit; return true; }
        if (upper is "AMPL:UNIT DBM" or "AMPL:UNIT W") { self.Unit = upper[10..]; return true; }
        return false;
    }

    private static string InUnit(VirtualInstrument self, double watts) =>
        (self.Unit == "DBM" ? Rf.WToDbm(Math.Max(watts, NoiseW)) : watts).ToString("E6", CultureInfo.InvariantCulture);

    // ---- coupled meter: the honest NRVD (decoded from the live lab dump 2026-07-09) ----
    // Channel 1 reads the coupler PORT (forward power minus ~60 dB), not the line.
    // This is exactly the trap that the idealized 'meter' instrument would hide.
    // Channel 2 has an insertion unit of the URV5-Z4 type and returns VOLTS.
    // Accepts the init vocabulary that EMC32 documents (AMPL/CORR/INP/CALC/NSEL) and gives no indication.
    private string? HandleCoupledMeter(VirtualInstrument self, string cmd)
    {
        var c = cmd.Trim();
        var upper = c.ToUpperInvariant();

        if (upper == "*IDN?") return Reply(self, "CaffeinatedEMC-VIRTUAL,NRVD-SIM-COUPLED,000005,1.0");
        if (upper == "SYST:ERR?") return self.NextError();
        if (TryUnit(self, upper, out var unitReply)) return unitReply;

        var portFactor = Math.Pow(10.0, -CouplerDb / 10.0);
        if (upper == "MEAS1?")
            return Reply(self, InUnit(self, MeterForwardW * portFactor));
        if (upper == "SENS2:DATA?")
        {
            if (self.Unit == "DBM") return Reply(self, InUnit(self, MeterReflectedW * portFactor)); // the two channels follow the unit
            var vAtPort = Math.Sqrt(MeterReflectedW * portFactor * 50.0); // URV5-Z4: volts on a 50 Ω line
            return Reply(self, vAtPort.ToString("E6", CultureInfo.InvariantCulture));
        }

        // init vocabulary from RsNrvd.DeviceConfiguration — accepted, no reply, no error
        if (upper.StartsWith("*CLS") || upper.StartsWith("*RST") || upper.StartsWith("AMPL:") ||
            upper.StartsWith("CORR:") || upper.StartsWith("INP:") || upper.StartsWith("CALC:") ||
            upper.StartsWith("NSEL")) return null;

        self.Errors.Enqueue($"-113,\"Undefined header;{c}\"");
        return self.LastReply;
    }

    // ---- switch unit: pre-488.2 sim (TS-RSP-like) ----
    // No *IDN?, no SYST:ERR?, no error queue: unknown commands get no answer at all.
    // Answers the classic vendor identity query with a bare model word (not 488.2
    // comma format). CI uses this to exercise the legacy-ID ladder.
    private static string? HandleSwitch(VirtualInstrument self, string cmd)
    {
        var upper = cmd.Trim().ToUpperInvariant();
        if (upper == "ID?") return "SWITCH-SIM";
        return null;
    }

    // ---- relay panel: the TS-RSP as captured from EMC32 on 2026-09-21 ----
    // An IEC-bus TTL interface, not a SCPI instrument: it identifies with two leading spaces, has
    // no error queue, does not answer a command that it does not know, and accepts
    // "WD<data><register>10" register writes. RO8310 (the presence check of EMC32) answers 255.
    private string? HandleRelayPanel(VirtualInstrument self, string cmd)
    {
        var c = cmd.Trim().ToUpperInvariant();
        if (c == "*IDN?") return "  R&S,IEC-TTL-INTERFACE,2.2,29.09.99";
        if (c == "RO8310") return "255";
        if (c.Length == 8 && c.StartsWith("WD", StringComparison.Ordinal) && c.EndsWith("10", StringComparison.Ordinal) &&
            int.TryParse(c.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var data))
        {
            _switchRegisters[c.Substring(4, 2)] = data;
            SwitchWrites.Add((c, RfOn));
        }
        return null;
    }

    // ---- field probe ----
    private string? HandleProbe(VirtualInstrument self, string cmd)
    {
        var upper = cmd.Trim().ToUpperInvariant();
        if (upper == "*IDN?") return "CaffeinatedEMC-VIRTUAL,PROBE-SIM,000003,1.0";
        if (upper == "SYST:ERR?") return self.NextError();
        if (upper == "READ?") return FieldVm.ToString("E6", CultureInfo.InvariantCulture);
        return null;
    }

    // ---- the LUMILOOP LSProbe through its TCP Server (roadmap T-6) ----
    // The documented commands that the pack uses (LSProbe User's Manual ch. 11-12, proven on the bench
    // 2026-09-21). NAN is "no reading": the laser is off or not ready, there is no calibration data for
    // the probe, no frequency was set since the server started, or the frequency is outside the
    // calibrated range. It is never zero. The laser is the operator's: the twin starts with it on and ready.
    public bool LsLaserEnabled { get; set; } = true;
    public bool LsSafetyTurnOff { get; set; }
    public bool LsCalibrationInstalled { get; set; } = true;
    public double? LsFrequencyHz { get; private set; }
    public double LsMinHz { get; set; } = 30e6;
    public double LsMaxHz { get; set; } = 8.2e9;
    public bool LsReady => LsLaserEnabled && !LsSafetyTurnOff && LsCalibrationInstalled;

    private string? HandleLsProbe(VirtualInstrument self, string cmd)
    {
        var c = cmd.Trim();
        var upper = c.ToUpperInvariant();
        if (upper.StartsWith(':')) upper = upper[1..];
        string Flag(bool b) => b ? "1" : "0";
        switch (upper)
        {
            case "*IDN?": return "LUMILOOP GmbH,LSProbe 1.2,935,SIM";
            case "SYST:ERR?": return self.NextError();
            case "MEAS:SER?": return "935";
            case "MEAS:RDY?": return Flag(LsReady);
            case "SYST:LAS:EN?": return Flag(LsLaserEnabled);
            case "SYST:LAS:RDY?": return Flag(LsLaserEnabled && !LsSafetyTurnOff);
            case "SYST:LAS:TO?": return Flag(LsSafetyTurnOff);
            case "SYST:FREQ?": return (LsFrequencyHz ?? double.NaN).ToString("E6", CultureInfo.InvariantCulture);
            case "SYST:FREQ:MIN?": return LsMinHz.ToString("E6", CultureInfo.InvariantCulture);
            case "SYST:FREQ:MAX?": return LsMaxHz.ToString("E6", CultureInfo.InvariantCulture);
            case "SYST:LAS:EN 1": LsLaserEnabled = true; LsSafetyTurnOff = false; return null;
            case "SYST:LAS:EN 0": LsLaserEnabled = false; return null;
            case "MEAS:MAG?":
                if (!LsCalibrationInstalled) { self.Errors.Enqueue("-200,\"No calibration data for FP935\""); return "NAN"; }
                if (!LsReady || LsFrequencyHz is not { } hz || hz < LsMinHz || hz > LsMaxHz) return "NAN";
                return FieldVm.ToString("E6", CultureInfo.InvariantCulture);
        }
        if (TryArg(c.TrimStart(':'), "SYST:FREQ ", out var f)) { LsFrequencyHz = f; return null; }
        self.Errors.Enqueue($"-113,\"Undefined header;{c}\"");
        return null;
    }

    private static string Reply(VirtualInstrument self, string value)
    {
        self.LastReply = value;
        return value;
    }

    private static bool TryArg(string cmd, string prefix, out double value)
    {
        value = 0;
        return cmd.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && double.TryParse(cmd[prefix.Length..], NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }
}

public sealed class VirtualInstrument
{
    public string Name { get; }
    public Queue<string> Errors { get; } = new();

    /// <summary>False for a LAN-only instrument that the simulated bus scan must not list.</summary>
    public bool OnBus { get; init; } = true;
    public string? LastReply { get; set; }

    /// <summary>Everything ever sent — lets tests assert init sequences reached the wire. Read it once
    /// the run is over; while a run still talks to the instrument, read <see cref="CommandsSoFar"/>.</summary>
    public List<string> CommandLog { get; } = new();

    /// <summary>A copy of <see cref="CommandLog"/>, taken under the lock every write takes. A run sends from
    /// its own thread — a positioner polls through a maximise pause — and counting the live list while it
    /// grows throws "Collection was modified" (an App test did, on CI's two-core runner, 2026-11-16).</summary>
    public string[] CommandsSoFar()
    {
        lock (CommandLog) return CommandLog.ToArray();
    }

    internal void Log(string command)
    {
        lock (CommandLog) CommandLog.Add(command);
    }

    // ---- bus fault injection (§8.2 recovery ladder, testable without hardware) ----

    /// <summary>The next N replies miss their read deadline, then arrive late, before the reply of
    /// the next command. This is the misalignment hazard that device clear is there to remove.</summary>
    public int LateReplies { get; set; }

    /// <summary>Hung parser: commands are ignored and nothing answers until a device clear
    /// (SDC resets the parser: the classic recovery of a wedged GPIB instrument).</summary>
    public bool Wedged { get; set; }

    /// <summary>Crashed firmware behind a live bus interface: the interface continues to accept bytes
    /// and accepts device clear, but nothing ever answers. Exits the ladder at the retry.</summary>
    public bool Unresponsive { get; set; }

    /// <summary>Powered off / cable pulled: every write and the device clear itself fail
    /// (VISA's "no listeners"). Exits the ladder at the clear.</summary>
    public bool Disconnected { get; set; }

    /// <summary>The number of device clears that got to this instrument.</summary>
    public int DeviceClears { get; set; }

    /// <summary>A meter's unit (AMPL:UNIT): "W" or "DBM".</summary>
    public string Unit { get; set; } = "W";

    /// <summary>
    /// Replies have no EOI (the IEC-TTL interface of the TS-RSP). A transport that does not end reads at
    /// a line feed never sees a complete reply, and times out, as a VISA read does (roadmap T-6).
    /// </summary>
    public bool RepliesWithoutEoi { get; set; }

    /// <summary>
    /// IEEE 488.2 output-queue discipline: a command that arrives while a reply is not read yet
    /// discards that reply and queues −410 "Query INTERRUPTED". This is the trap for a driver that
    /// does not read every reply, on a strict instrument. Off unless a test sets it to on.
    /// </summary>
    public bool InterruptsUnreadReplies { get; set; }

    private readonly Func<VirtualInstrument, string, string?> _handler;

    public VirtualInstrument(string name, Func<VirtualInstrument, string, string?> handler)
    {
        Name = name;
        _handler = handler;
    }

    public string? Handle(string command)
    {
        Log(command);
        return _handler(this, command);
    }

    public string NextError() => Errors.Count > 0 ? Errors.Dequeue() : "0,\"No error\"";
}

/// <summary>In-memory transport pair for a virtual instrument.</summary>
public sealed class VirtualTransport : ITransport
{
    private readonly VirtualInstrument _instrument;
    private readonly Queue<string> _pending = new();
    private readonly Queue<string> _late = new();
    private readonly bool _lineFeedEndsReads;

    /// <param name="lineFeedEndsReads">virtual://…?termchar=lf: reads end at a line feed, which is necessary for the TS-RSP.</param>
    public VirtualTransport(VirtualInstrument instrument, bool lineFeedEndsReads = false)
    {
        _instrument = instrument;
        _lineFeedEndsReads = lineFeedEndsReads;
    }

    public string Descriptor => $"virtual://{_instrument.Name}{(_lineFeedEndsReads ? "?termchar=lf" : "")}";
    public bool IsOpen { get; private set; }

    public void Open() => IsOpen = true;
    public void Close() => IsOpen = false;

    public void Write(string command)
    {
        if (!IsOpen) throw new TransportException($"{Descriptor} is not open");
        if (_instrument.Disconnected) throw NoListeners();

        // IEEE 488.2: the next command discards an unread reply, and the instrument reports this
        if (_instrument.InterruptsUnreadReplies && _pending.Count > 0)
        {
            _pending.Clear();
            _instrument.Errors.Enqueue("-410,\"Query INTERRUPTED\"");
        }

        // a reply that missed its deadline arrives now, before the reply of this command
        while (_late.Count > 0) _pending.Enqueue(_late.Dequeue());

        if (_instrument.Unresponsive || _instrument.Wedged)
        {
            _instrument.Log(command); // it hit the wire; nobody is parsing it
            return;
        }

        var reply = _instrument.Handle(command);
        if (reply is null) return;
        if (_instrument.LateReplies > 0)
        {
            _instrument.LateReplies--;
            _late.Enqueue(reply);
            return;
        }
        // a reply with line feeds in it is several lines on the wire; an instrument usually answers with one line
        foreach (var line in reply.Split('\n')) _pending.Enqueue(line);
    }

    public string ReadLine(int timeoutMs)
    {
        // no EOI and no line-feed stop: the bytes arrive, but the read never completes
        if (_instrument.RepliesWithoutEoi && !_lineFeedEndsReads)
            throw new TimeoutException($"{Descriptor}: no end of reply — this instrument answers without EOI. Make the reads end at a line feed (?termchar=lf)");
        return _pending.Count > 0 ? _pending.Dequeue() : throw new TimeoutException($"{Descriptor}: no response");
    }

    public string Query(string command, int timeoutMs)
    {
        Write(command);
        return ReadLine(timeoutMs);
    }

    public void Clear()
    {
        if (!IsOpen) throw new TransportException($"{Descriptor} is not open");
        if (_instrument.Disconnected) throw NoListeners();
        _instrument.DeviceClears++;
        _pending.Clear();
        _late.Clear();
        _instrument.Wedged = false; // SDC resets a hung parser; an unresponsive unit continues to give no answer
    }

    private TransportException NoListeners() =>
        new($"{Descriptor}: no listeners on the bus (the instrument is off or disconnected)");

    public void Dispose() => Close();
}
