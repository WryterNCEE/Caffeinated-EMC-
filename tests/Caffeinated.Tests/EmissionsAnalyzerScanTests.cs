using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Keysight;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// The prescan in the Spectrum Analyzer application of the receiver — TDK's way on this receiver (its states: Mode Analyzer,
/// 5 sweeps, max hold). The tests are for: the sweep of the analyzer, set up and read back; its sweeps held at a position;
/// its max hold during the movement; and its finals, which the run also takes in the analyzer (EmissionsAnalyzerFinalsTests).
/// </summary>
public partial class EmissionsRunTests
{
    /// <summary>The test band in the analyzer: a 50 kHz step (19,401 sweep points), so that the staged emissions are on the grid.</summary>
    private static EmissionsTemplate Analyzer(Action<EmissionsBand>? edit = null) =>
        Template(b => { b.ScanType = EmissionsScanType.Analyzer; b.StepHz = 50e3; edit?.Invoke(b); });

    [Fact]
    public void The_internal_preamp_goes_on_for_a_band_that_asks_and_a_clipped_reference_level_at_low_attenuation_is_taken()
    {
        var (bench, rx) = Twin();
        var rb = rx.PrepareScan(EmiScanSettings.Of(Analyzer(b => { b.InternalPreamp = true; b.AttenuationDb = 0; }).Bands[0]));
        var log = bench.GetInstrument("mxe").CommandLog;
        Assert.Contains(":SENSe:POWer:RF:GAIN:STATe ON", log);
        Assert.True(rb.InternalPreamp);
        Assert.True(bench.Mxe.SaPreamp);
        // The band asks for 100 dBµV. The MXE clips it to −20 dBm at 0 dB of attenuation and says -222 (chamber 2026-10-22): the clip is accepted, and nothing is refused.
        Assert.Equal(87, rb.ReferenceLevelDbuv, 1);
        Assert.Equal("+0,\"No error\"", bench.GetInstrument("mxe").Handle("SYST:ERR?"));

        // the lab's list of 2026-10-23, item 4 ("preamp default to allband"): the full-band preamp unless the band says low, and it is sent and read back
        Assert.Contains(":SENSe:POWer:RF:GAIN:BAND FULL", log);
        Assert.Equal("FULL", rb.PreampBand);
        Assert.Equal("FULL", bench.Mxe.PreampBand);
        Assert.Equal("on (full band)", rb.PreampText);

        // the scan of the EMI application and its meters also follow the band
        var (bench2, rx2) = Twin();
        var rb2 = rx2.PrepareScan(EmiScanSettings.Of(Template(b => b.InternalPreamp = true).Bands[0]));
        var log2 = bench2.GetInstrument("mxe").CommandLog;
        Assert.Contains(":SENSe:FSCan:SCAN1:POWer:GAIN ON", log2);
        Assert.Contains(":SENSe:POWer:RF:GAIN:STATe ON", log2);
        Assert.Contains(":SENSe:POWer:RF:GAIN:BAND FULL", log2);
        Assert.Equal("FULL", rb2.PreampBand);

        // The low-band preamp on purpose: it is sent and read back. The plan gives a warning for a band that goes higher than 3.6 GHz, where the low band stops.
        var (bench3, rx3) = Twin();
        var low = Template(b => { b.InternalPreamp = true; b.InternalPreampBand = EmissionsPreampBand.Low; });
        var rb3 = rx3.PrepareScan(EmiScanSettings.Of(low.Bands[0]));
        Assert.Contains(":SENSe:POWer:RF:GAIN:BAND LOW", bench3.GetInstrument("mxe").CommandLog);
        Assert.Equal("on (low band, to 3.6 GHz)", rb3.PreampText);
        Assert.DoesNotContain(EmissionsPlan.Check(low, Factors, Limits).Warnings, w => w.Contains("low band, and that band stops at 3.6 GHz"));
        var high = Template(b => { b.InternalPreamp = true; b.InternalPreampBand = EmissionsPreampBand.Low; b.StartHz = 1e9; b.StopHz = 6e9; b.RbwHz = 1e6; b.StepHz = 500e3; b.Finals.Clear(); });
        Assert.Contains(EmissionsPlan.Check(high, Factors, Limits).Warnings, w => w.Contains("low band, and that band stops at 3.6 GHz"));

        // a receiver without the full-band option keeps the low band and says nothing: the read-back finds it, and the program refuses the run and gives the reason
        var (bench5, rx5) = Twin();
        bench5.Mxe.HasFullBandPreamp = false;
        var refused = Assert.Throws<ScpiException>(() => rx5.PrepareScan(EmiScanSettings.Of(Template(b => b.InternalPreamp = true).Bands[0])));
        Assert.Contains("reads back 'LOW', but the program set FULL", refused.Message);
        Assert.Contains("full-band preamp option", refused.Message);

        // Off: no band is sent. A template that is older than the field reads as full band.
        var (bench4, rx4) = Twin();
        rx4.PrepareScan(EmiScanSettings.Of(Template().Bands[0]));
        Assert.DoesNotContain(bench4.GetInstrument("mxe").CommandLog, c => c.Contains("GAIN:BAND "));
        Assert.Equal(EmissionsPreampBand.Full, System.Text.Json.JsonSerializer.Deserialize<EmissionsBand>("{\"InternalPreamp\":true}")!.InternalPreampBand);
    }

    [Fact]
    public void The_receivers_own_advisory_in_its_error_queue_is_a_warning_on_the_record_not_a_rejection()
    {
        // the chamber, 2026-10-22: +1066 "Align 20 Hz to 30 MHz required - CLEARED" after a trace read stopped the run as "rejected by MXE"
        var (bench, rx) = Twin();
        bench.Mxe.AdvisoryOnNextTrace = "+1066,\"Align 20 Hz to 30 MHz required - CLEARED\"";
        var run = new EmissionsRunner(Factors, Limits).Run(Analyzer(), rx, new Operator(bench.Mxe), new EmissionsRun());
        Assert.True(run.Outcome == "complete", $"{run.Outcome}: {run.OutcomeDetail}");
        // One time, for the record. An alignment that ran starts the measurement again, so the scan in which it occurred decides nothing.
        // (the review of 2026-10-22: EmissionsReviewFixesTests has both cases)
        Assert.Single(run.Warnings, w => w.Contains("+1066") && w.Contains("ran an alignment"));
    }

    [Fact]
    public void An_analyzer_scan_sets_the_spectrum_analyzer_application_up_TDKs_way_and_reads_every_setting_back()
    {
        var (bench, rx) = Twin();
        var s = EmiScanSettings.Of(Analyzer(b => { b.VbwHz = 300e3; b.SweepCount = 5; }).Bands[0]);
        Assert.True(s.Analyzer);
        Assert.True(s.Sweeping);
        Assert.True(s.SweepTimeAuto); // no sweep time in the band: the analyzer sets it, as TDK's states run it
        Assert.Equal("5 sweep(s) at the analyzer's own sweep time (auto) in max hold", s.ExpectedText);
        Assert.Equal(0.97 * 5, s.Expected.TotalSeconds, 6); // the time of Table 1 stays the reference for timeouts and estimates
        Assert.Equal(0.97, s.SweepS, 6);

        var rb = rx.PrepareScan(s);

        var log = bench.GetInstrument("mxe").CommandLog;
        // Only the analyzer: an analyzer band never selects the EMI application (its finals stay in the analyzer, 2026-10-23).
        // The Input/Output items that the EMI set-up did — the corrections of the receiver set to off, the preselector read — are done here.
        Assert.DoesNotContain(":INSTrument:SELect EMI", log);
        Assert.DoesNotContain(":SENSe:METer1:DETector POS", log);
        Assert.Contains(":INSTrument:SELect SA", log);
        Assert.Contains(":SENSe:CORRection:CSET:ALL:STATe OFF", log);
        Assert.Equal("off", rb.Corrections);
        Assert.Contains(rb.RfPreselector, new[] { "on", "off" });
        Assert.Contains(":CONFigure:SANalyzer", log);
        Assert.Contains(":SENSe:FREQuency:STARt 30000000", log);
        Assert.Contains(":SENSe:FREQuency:STOP 1000000000", log);
        Assert.Contains(":SENSe:BANDwidth:RESolution 120000", log);
        Assert.Contains(":SENSe:BANDwidth:VIDeo 300000", log);
        Assert.Contains(":SENSe:SWEep:POINts 19401", log);
        Assert.Contains(":SENSe:DETector:TRACe1 POSitive", log);
        Assert.Contains(":SENSe:POWer:RF:ATTenuation 10", log);
        Assert.Contains(":SENSe:POWer:RF:GAIN:STATe OFF", log);
        Assert.Contains(":SENSe:AVERage:COUNt 5", log);
        Assert.Contains(":SENSe:SWEep:TIME:AUTO ON", log);
        // the lab's list of 2026-10-23, item 1: auto must REACH the analyzer — no time is written after it (a written time
        // sets auto to off: the trace of 2026-10-22 from the chamber shows 34.7 ms read, then 2.6 s written)
        Assert.DoesNotContain(log, c => c.StartsWith(":SENSe:SWEep:TIME ", StringComparison.Ordinal));
        Assert.True(bench.Mxe.SaSweepTimeAuto);
        Assert.Equal("SA", bench.Mxe.Mode);
        Assert.False(bench.Mxe.Continuous); // nothing sweeps until the scan says so
        Assert.Equal("+0,\"No error\"", bench.GetInstrument("mxe").Handle("SYST:ERR?"));

        Assert.Equal("SA", rb.Mode);
        Assert.True(rb.Analyzer);
        Assert.Equal("analyzer", rb.TypeText);
        Assert.Equal(50e3, rb.StepHz, 1);
        Assert.Equal(300e3, rb.VbwHz, 1);
        Assert.Equal(5, rb.SweepCount);
        Assert.True(rb.SweepTimeAuto);
        Assert.InRange(rb.ScanTimeS, 0.13, 0.14); // the sweep time of the analyzer, read back and recorded
        Assert.InRange(rb.AutoScanTimeS, 0.13, 0.14);
        Assert.False(rb.InternalPreamp);
        Assert.False(bench.Mxe.SaMeasUncal);

        // the run asks for a sweep time in the band as it is, and auto then reads back OFF (the analyzer sets it to off itself)
        var (bench4, rx4) = Twin();
        var timed = EmiScanSettings.Of(Analyzer(b => b.SweepTimeS = 2).Bands[0]);
        Assert.False(timed.SweepTimeAuto);
        Assert.Equal("5 sweep(s) of approximately 2 s in max hold", timed.ExpectedText);
        var rb4 = rx4.PrepareScan(timed);
        Assert.Equal(2, Sent(bench4, ":SENSe:SWEep:TIME "), 6);
        Assert.False(rb4.SweepTimeAuto);
        Assert.Equal(2, rb4.ScanTimeS, 6);
        Assert.False(bench4.Mxe.SaSweepTimeAuto);

        // the reference level is that of the band (the Analyzer tab of the editor, item 7 of 2026-10-23): TDK's 100 dBµV if the band gives none
        Assert.Contains(":DISPlay:WINDow:TRACe:Y:SCALe:RLEVel 100", log);
        Assert.Equal(100, rb.ReferenceLevelDbuv, 1);
        var (bench5, rx5) = Twin();
        var rb5 = rx5.PrepareScan(EmiScanSettings.Of(Analyzer(b => b.ReferenceLevelDbuv = 90).Bands[0]));
        Assert.Contains(":DISPlay:WINDow:TRACe:Y:SCALe:RLEVel 90", bench5.GetInstrument("mxe").CommandLog);
        Assert.Equal(90, rb5.ReferenceLevelDbuv, 1);
        Assert.Contains(EmissionsPlan.Check(Analyzer(b => b.ReferenceLevelDbuv = 500).Bands[0] is { } ? Analyzer(b => b.ReferenceLevelDbuv = 500) : Analyzer(), Factors, Limits).Problems, p => p.Contains("reference level of 500"));

        // no video bandwidth is given: the analyzer uses its own coupling, and nothing is compared
        var (bench2, rx2) = Twin();
        var rb2 = rx2.PrepareScan(EmiScanSettings.Of(Analyzer().Bands[0]));
        Assert.Contains(":SENSe:BANDwidth:VIDeo:AUTO ON", bench2.GetInstrument("mxe").CommandLog);
        Assert.Equal(120e3, rb2.VbwHz, 1); // the twin couples it to the RBW
        // the 40,001-point rule of the EMI set-up also applies to the sweep points of the analyzer
        var (_, rx3) = Twin();
        var ex = Assert.Throws<ScpiException>(() => rx3.PrepareScan(EmiScanSettings.Of(Analyzer(b => b.StepHz = 10e3).Bands[0])));
        Assert.Contains("40,001", ex.Message);
    }

    [Fact]
    public void An_analyzer_scan_at_a_position_holds_TDKs_five_sweeps_and_its_finals_stay_in_the_analyzer()
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.Emissions.Add(new VirtualEmission(100.0e6, Reading(40, "H"), Polarization: "H"));
        bench.Mxe.Emissions.Add(new VirtualEmission(500.0e6, Reading(44, "V"), Polarization: "V"));
        var template = Analyzer();

        var run = new EmissionsRunner(Factors, Limits).Run(template, rx, new Operator(bench.Mxe), new EmissionsRun());

        Assert.True(run.Outcome == "complete", $"{run.Outcome}: {run.OutcomeDetail}");
        var h = run.Scans.Single(s => s.Polarization == "H");
        Assert.Equal(19401, h.Points.Count);
        Assert.InRange(h.Points.Single(p => Math.Abs(p.Hz - 100.0e6) < 1).CorrectedDb, 39.4, 40.6);
        Assert.Equal("analyzer", h.Settings["scan_type"]);
        Assert.Equal("", h.Integrity); // the twin latches bit 12 after each sweep, as the lab's MXE did: this is not an overload
        Assert.Equal("5", h.Settings["sweeps"]);
        // the analyzer sets the sweep time: the record shows it as auto, and the run says that it is less than the minimum of Table 1 for the band
        Assert.Equal("on", h.Settings["sweep_time_auto"]);
        Assert.Single(run.Warnings, w => w.Contains("left to the receiver (auto") && w.Contains("under CISPR 16-2-3 Table 1's 0.97 s"));
        Assert.InRange(bench.Mxe.SaSweepsRun, 14, 30); // five sweeps into the hold for each polarisation, then the zoomed sweeps of the finals (a noise reading and a final for each polarisation)
        Assert.Equal("WRIT", bench.Mxe.SaTraceType); // the hold stopped after each scan
        var log = bench.GetInstrument("mxe").CommandLog;
        Assert.Contains(":TRACe1:TYPE MAXHold", log);
        Assert.Contains(":INITiate:IMMediate", log);
        // the finals stay in the analyzer, zoomed to each emission (TDK's way, 2026-10-23): no application switch, no meters
        Assert.DoesNotContain(":INSTrument:SELect EMI", log);
        Assert.DoesNotContain(log, c => c.StartsWith(":CALCulate:METer", StringComparison.Ordinal));
        Assert.Contains(":SENSe:FREQuency:SPAN 240000", log); // twice the 120 kHz RBW
        Assert.Contains($":SENSe:SWEep:POINts {MxeScanner.FinalPoints}", log);
        Assert.Contains(":SENSe:DETector:TRACe1 QPEak", log); // the final of the template is quasi-peak: it has its own sweep on trace 1
        Assert.Contains(":TRACe1:TYPE WRITe", log);
        Assert.Contains(":SENSe:SWEep:TIME 1", log); // the 1 s dwell of the final as the sweep time (the sweep time of the analyzer is shorter)
        Assert.Equal(2, run.Finals.Count);
        Assert.InRange(run.Finals.Single(f => f.Polarization == "H").MarginDb, 2.9, 4.1);
        Assert.StartsWith("in the analyzer (TDK's way): span 240 kHz (2 × RBW)", h.Settings["finals"]);
        // the run leaves the receiver in the analyzer, and the analyzer sweeps — the state that TDK and the front panel expect
        Assert.Equal("SA", bench.Mxe.Mode);
        Assert.True(bench.Mxe.Continuous);
    }

    [Fact]
    public void A_continuous_prescan_in_the_analyzer_holds_the_maximum_on_the_move_and_stops_the_sweep_at_the_end()
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.Emissions.Add(new VirtualEmission(100.0e6, Reading(40, "H"), Polarization: "H", BestHeightM: 2.5));
        bench.Mxe.Emissions.Add(new VirtualEmission(500.0e6, Reading(44, "V"), Polarization: "V", BestAngleDeg: 180));
        var template = Moving(new[] { 1.0, 4 }, new[] { 0.0, 359 }, b => { b.ScanType = EmissionsScanType.Analyzer; b.StepHz = 500e3; });
        template.PrescanMotion = EmissionsPrescanMotion.Continuous;
        Assert.True(EmissionsPlan.Check(template, Factors, Limits).Ok, string.Join("; ", EmissionsPlan.Check(template, Factors, Limits).Problems));
        using var positioner = TwinPositioner(bench, template);
        // the receiver in the state in which its last user left it: Avg Mode Repeat, which clears a hold every 5 sweeps (the lab's list of 2026-10-23, item 3)
        bench.Mxe.SaAverageMode = "REP";

        var run = new EmissionsRunner(Factors, Limits) { PeekEvery = TimeSpan.Zero }.Run(template, rx, new Operator(bench.Mxe), new EmissionsRun(), default, positioner);

        Assert.True(run.Outcome == "complete", $"{run.Outcome}: {run.OutcomeDetail}");
        var h = run.Scans.Single(s => s.Polarization == "H");
        Assert.StartsWith("continuous: 3 move(s) through mast 1, 4 m × turntable 0, 359°", h.Motion);
        Assert.Contains("in max hold", h.Motion);
        Assert.Contains("the hold ran through the whole travel, never cleared (Avg Mode Exponential, read back; the band's 5 sweeps apply at a fixed position)", h.Motion);
        Assert.Equal(1941, h.Points.Count);
        Assert.InRange(h.Points.Single(p => Math.Abs(p.Hz - 100.0e6) < 1).CorrectedDb, 39.4, 40.6);
        Assert.True(bench.Mxe.SaSweepsHeld > 200, $"sweeps {bench.Mxe.SaSweepsHeld}");
        var hFinal = Assert.Single(run.Finals, f => f.Polarization == "H");
        Assert.StartsWith("started at the prescan maximum (mast 2.5", hFinal.Position);
        var vSeen = run.Scans.Single(s => s.Polarization == "V").BestPositionAt(500.0e6)!;
        Assert.InRange(vSeen.TurntableReadDeg!.Value, 179, 184);
        var log = bench.GetInstrument("mxe").CommandLog;
        Assert.Contains(":TRACe1:TYPE MAXHold", log);
        Assert.Contains(":SENSe:AVERage:TCONtrol EXPonential", log); // set before the hold starts, so that Repeat can never clear it during the travel
        Assert.True(log.IndexOf(":SENSe:AVERage:TCONtrol EXPonential") < log.IndexOf(":INITiate:CONTinuous ON"));
        Assert.Equal("EXP", bench.Mxe.SaAverageMode);
        Assert.Equal(0, bench.Mxe.SaHoldClears); // the hold was never cleared: the maximum of the full travel is the scan
        Assert.Contains(":INITiate:CONTinuous ON", log);
        Assert.DoesNotContain(":INITiate2:CONTinuous ON", log); // the scan of the EMI application never ran
        Assert.Equal("WRIT", bench.Mxe.SaTraceType);
    }

    [Fact]
    public void A_receiver_whose_analyzer_has_no_Avg_Mode_runs_the_hold_on_and_the_record_says_so()
    {
        // the lab's MXE (2026-10-23): -113 "Undefined header" to AVERage:TCONtrol stopped the first run of the day when the hold started
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.HasAverageMode = false;
        bench.Mxe.Emissions.Add(new VirtualEmission(100.0e6, Reading(40, "H"), Polarization: "H", BestHeightM: 2.5));
        var template = Moving(new[] { 1.0, 4 }, new[] { 0.0, 359 }, b => { b.ScanType = EmissionsScanType.Analyzer; b.StepHz = 500e3; });
        template.PrescanMotion = EmissionsPrescanMotion.Continuous;
        using var positioner = TwinPositioner(bench, template);

        var run = new EmissionsRunner(Factors, Limits) { PeekEvery = TimeSpan.Zero }.Run(template, rx, new Operator(bench.Mxe), new EmissionsRun(), default, positioner);

        Assert.True(run.Outcome == "complete", $"{run.Outcome}: {run.OutcomeDetail}");
        var h = run.Scans.Single(s => s.Polarization == "H");
        Assert.Contains("this receiver's analyzer has no Avg Mode (-113 to AVERage:TCONtrol)", h.Motion);
        Assert.Equal(0, bench.Mxe.SaHoldClears);
        Assert.DoesNotContain(run.Warnings, w => w.Contains("-113"));                       // accepted as the answer that it is, not as a condition
        Assert.Equal("+0,\"No error\"", bench.GetInstrument("mxe").Handle("SYST:ERR?"));   // and it does not stay in the queue for the next check
        Assert.InRange(h.Points.Single(p => Math.Abs(p.Hz - 100.0e6) < 1).CorrectedDb, 39.4, 40.6);
    }

    [Fact]
    public void The_twin_clears_a_hold_every_hold_number_of_sweeps_in_Avg_Mode_Repeat_and_never_in_Exponential()
    {
        // The fact on which item 3 of the lab's list (2026-10-23) depends: in Repeat the analyzer starts the hold again every 5 sweeps; in
        // Exponential the hold continues. The lab's MXE held for 39 s (approximately 15 sweeps) without a drop on 2026-10-22: it was in Exponential
        foreach (var (mode, clears) in new[] { ("REPeat", 2), ("EXPonential", 0) })
        {
            var bench = new VirtualBench();
            var mxe = bench.GetInstrument("mxe");
            foreach (var c in new[] { ":INSTrument:SELect SA", ":CONFigure:SANalyzer", ":SENSe:SWEep:POINts 1001", ":SENSe:AVERage:COUNt 5", $":SENSe:AVERage:TCONtrol {mode}", ":TRACe1:TYPE MAXHold", ":INITiate:CONTinuous ON" })
                mxe.Handle(c);
            Assert.Equal(mode[..3].ToUpperInvariant(), mxe.Handle(":SENSe:AVERage:TCONtrol?"));
            for (var i = 0; i < 12; i++) mxe.Handle(":TRACe:DATA? TRACE1"); // continuous: a sweep for each read
            Assert.Equal(clears, bench.Mxe.SaHoldClears);
            Assert.Equal("+0,\"No error\"", mxe.Handle("SYST:ERR?"));
        }
    }

    [Fact]
    public void The_plan_checks_an_analyzer_bands_video_bandwidth_and_sweeps()
    {
        var narrow = EmissionsPlan.Check(Analyzer(b => b.VbwHz = 30), Factors, Limits);
        Assert.True(narrow.Ok);
        Assert.Contains(narrow.Warnings, w => w.Contains("video bandwidth of 0.03 kHz is narrower than the 120 kHz resolution bandwidth") && w.Contains("CISPR 32 C.2"));
        Assert.DoesNotContain(EmissionsPlan.Check(Analyzer(b => b.VbwHz = 120e3), Factors, Limits).Warnings, w => w.Contains("narrower than"));
        Assert.DoesNotContain(EmissionsPlan.Check(Analyzer(), Factors, Limits).Warnings, w => w.Contains("narrower than"));
        Assert.Contains(EmissionsPlan.Check(Analyzer(b => b.VbwHz = -1), Factors, Limits).Problems, p => p.Contains("video bandwidth must be 0"));
        Assert.Contains(EmissionsPlan.Check(Analyzer(b => b.SweepCount = 0), Factors, Limits).Problems, p => p.Contains("a minimum of one sweep"));
        // Five held sweeps are the multiple-sweeps method of the standard: there is no single-sweep caveat. One sweep gets the caveat, as the swept scan does.
        Assert.DoesNotContain(EmissionsPlan.Check(Analyzer(), Factors, Limits).Warnings, w => w.Contains("sees an emission only while the sweep passes"));
        Assert.Contains(EmissionsPlan.Check(Analyzer(b => b.SweepCount = 1), Factors, Limits).Warnings, w => w.Contains("sees an emission only while the sweep passes"));
        // the minimum of Table 1 applies to the sweep of the analyzer as it applies to the sweep of the EMI receiver
        Assert.Contains(EmissionsPlan.Check(Analyzer(b => b.SweepTimeS = 0.5), Factors, Limits).Warnings, w => w.Contains("faster than CISPR 16-2-3 Table 1 allows"));
        // the time estimate counts the sweeps
        Assert.Equal(0.97 * 5 + 1, Analyzer().Bands[0].EstimatedScanS, 6);
    }
}
