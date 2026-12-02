using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Keysight;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// The review of the changes of 2026-10-22, done on 2026-10-23: the sixteen items to correct before the next chamber run.
/// Each item is pinned here on the twins.
/// </summary>
public partial class EmissionsRunTests
{
    // ---- where each point was first seen (a continuous prescan) ----

    [Fact]
    public void Each_point_of_a_continuous_prescan_starts_where_it_was_first_seen_highest_whatever_the_order_of_the_peaks()
    {
        // X is high early (the first turn at 1 m, at 90°), and Y is high late (the climb, at 3.5 m): their samples are in the opposite
        // order to their frequencies. The pruning before 2026-10-23 put the samples in peak order, and the ties of the max hold
        // then gave X a later sample — the review found that 59 of 80 peaks of the chamber records started at the sample of a different peak
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.Emissions.Add(new VirtualEmission(100.0e6, Reading(41, "H"), Polarization: "H", BestHeightM: 3.5));
        bench.Mxe.Emissions.Add(new VirtualEmission(900.0e6, Reading(44, "H"), Polarization: "H", BestAngleDeg: 90));
        var template = Continuous(new[] { 1.0, 4 }, new[] { 0.0, 359 }); // (1, 0) → (1, 359) → (4, 359) → (4, 0)
        using var positioner = TwinPositioner(bench, template);

        var run = new EmissionsRunner(Factors, Limits) { PeekEvery = TimeSpan.Zero }.Run(template, rx, new Operator(bench.Mxe), new EmissionsRun(), default, positioner);

        Assert.True(run.Outcome == "complete", $"{run.Outcome}: {run.OutcomeDetail}");
        var h = run.Scans.Single(s => s.Polarization == "H");
        Assert.NotNull(h.FirstSeen);
        Assert.Equal(h.Points.Count, h.FirstSeen!.Length);
        var x = h.BestPositionAt(900.0e6)!;
        var y = h.BestPositionAt(100.0e6)!;
        Assert.InRange(x.TurntableReadDeg!.Value, 85, 95);   // its own sample: the turn at 1 m
        Assert.InRange(x.MastReadM!.Value, 0.99, 1.02);
        Assert.InRange(y.MastReadM!.Value, 3.45, 3.6);        // its own: the climb
        Assert.True(h.Samples.IndexOf(x) < h.Samples.IndexOf(y));
        // any point has its own sample — this includes a point that the operator adds — and the record keeps the samples of the finals in the order taken
        Assert.NotNull(h.BestPositionAt(300.0e6));
        Assert.Equal(h.Positions.OrderBy(p => h.Samples.IndexOf(p)), h.Positions);
        Assert.All(h.Positions, p => Assert.True(p.Sampled));
        // each final started at the sample of its own point
        Assert.Contains("turntable 9", Assert.Single(run.Finals, f => f.Polarization == "H" && Math.Abs(f.Hz - 900e6) < 1e6).PrescanPosition);
        // the CSV of the scan contains the first-seen position of every point; the motion says how finely
        var csv = EmissionsRecords.ScanCsv(h);
        Assert.StartsWith("frequency_mhz,reading_dbuv,corrected_db,limit_db,margin_db,peak,first_seen_mast_m,first_seen_turntable_deg\n", csv);
        Assert.Contains("to within the travel between two reads", h.Motion);
    }

    [Fact]
    public void A_sample_taken_while_the_turntable_overshot_is_inside_the_range_so_the_final_moves_there()
    {
        // the turntable of the rack stayed at 363° for seconds after GOTO 359 (2026-10-22): a sample there caused a refusal of the move of the final
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.Emissions.Add(new VirtualEmission(500.0e6, Reading(44, "H"), Polarization: "H", BestAngleDeg: 359));
        bench.Sc99v.Turntable.OvershootBy = 3;
        var template = Continuous(new[] { 1.0, 2 }, new[] { 0.0, 359 });
        using var positioner = TwinPositioner(bench, template);

        var run = new EmissionsRunner(Factors, Limits) { PeekEvery = TimeSpan.Zero }.Run(template, rx, new Operator(bench.Mxe), new EmissionsRun(), default, positioner);

        Assert.True(run.Outcome == "complete", $"{run.Outcome}: {run.OutcomeDetail}");
        var samples = run.Scans.SelectMany(s => s.Samples).ToList();
        Assert.Contains(samples, s => s.TurntableReadDeg > 359);                // the overshoot was read…
        Assert.All(samples, s => Assert.InRange(s.TurntableDeg!.Value, 0, 359)); // …and the start of a final is inside the range
        Assert.NotEmpty(run.Finals);
    }

    // ---- sensitivity ----

    [Fact]
    public void Noise_over_the_limit_makes_the_run_INCOMPLETE_not_sensitive_enough_rather_than_a_FAIL_on_noise()
    {
        // the chamber, 2026-10-22: the preamp was bypassed, the noise of the receiver was 30–60 dB more than the limit, and the selected peaks were noise
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 60; // corrected, approximately 53 dBµV/m compared with 40–46
        var run = new EmissionsRunner(Factors, Limits).Run(Template(b => b.MaxPeaks = 2), rx, new Operator(bench.Mxe), new EmissionsRun());

        Assert.True(run.Outcome == "complete", $"{run.Outcome}: {run.OutcomeDetail}");
        Assert.All(run.Scans, s => Assert.StartsWith("NOT SENSITIVE ENOUGH", s.Sensitivity));
        Assert.Contains(run.Warnings, w => w.Contains("NOT SENSITIVE ENOUGH") && w.Contains("preamp"));
        Assert.NotEmpty(run.Finals);
        Assert.All(run.Finals, f => { Assert.False(f.Pass); Assert.Contains("not sensitive enough", f.Integrity); });
        Assert.Equal("INCOMPLETE", run.Verdict);
        // far more than the limit is not a reason for the long dwell (it was taken as "within 3 dB": 15 s for each noise final)
        Assert.All(run.Finals, f => Assert.DoesNotContain(f.Notes, n => n.Contains("measured again")));
    }

    [Fact]
    public void A_clear_emission_over_the_limit_well_above_the_noise_is_still_a_FAIL()
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.Emissions.Add(new VirtualEmission(500.04e6, Reading(52, "H"), QpBelowPeakDb: 0, Polarization: "H")); // 6 dB more than 46.02
        var run = new EmissionsRunner(Factors, Limits).Run(Template(b => b.MaxPeaks = 1), rx, new Operator(bench.Mxe), new EmissionsRun());

        Assert.All(run.Scans, s => Assert.Equal("", s.Sensitivity));
        Assert.Equal("FAIL", run.Verdict);
    }

    // ---- the antenna at a final ----

    private sealed class FlippingOperator(VirtualBench bench) : IEmissionsOperator
    {
        public bool ConfirmPosition(EmissionsBand band, string polarization) => true;
        public void Progress(string message) { }
        public void Positioned(EmissionsBand band, string polarization, EmissionsScanPosition position, int index, int count) => bench.Mxe.AntennaPolarization = polarization;
        /// <summary>A person turns the antenna at the front panel of the controller during the maximisation.</summary>
        public string? MaximiseAt(EmissionsBand band, string polarization, double hz)
        {
            bench.Sc99v.Tower.Polarization = polarization == "H" ? "V" : "H";
            return "maximised";
        }
    }

    [Fact]
    public void An_antenna_turned_by_hand_at_a_maximise_pause_is_turned_back_before_the_final_is_measured()
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.Emissions.Add(new VirtualEmission(500.04e6, Reading(44, "V"), Polarization: "V"));
        var template = Moving(new[] { 1.0, 2 }, Array.Empty<double>());
        template.Polarizations = new List<string> { "V" };
        using var positioner = TwinPositioner(bench, template);

        var run = new EmissionsRunner(Factors, Limits).Run(template, rx, new FlippingOperator(bench), new EmissionsRun(), default, positioner);

        Assert.True(run.Outcome == "complete", $"{run.Outcome}: {run.OutcomeDetail}");
        var final = Assert.Single(run.Finals, f => Math.Abs(f.Hz - 500.04e6) < 1e6);
        Assert.Contains(final.Notes, n => n.Contains("found H") && n.Contains("turned back to V"));
        Assert.Equal("V", bench.Sc99v.Tower.Polarization);
        Assert.InRange(final.MarginDb, 1.5, 2.5); // measured in V: 44 compared with 46.02
    }

    // ---- the receiver: messages, preamp band, input, preselector ----

    [Fact]
    public void An_alignment_asked_for_is_a_warning_and_one_that_ran_voids_the_scan_it_fell_in()
    {
        var (bench, rx) = Twin();
        bench.Mxe.AdvisoryOnNextTrace = "+1066,\"Align 20 Hz to 30 MHz required\"";
        var asked = new EmissionsRunner(Factors, Limits).Run(Analyzer(), rx, new Operator(bench.Mxe), new EmissionsRun());
        Assert.True(asked.Outcome == "complete", $"{asked.Outcome}: {asked.OutcomeDetail}");
        Assert.Single(asked.Warnings, w => w.Contains("asked for an alignment") && w.Contains("+1066"));
        Assert.All(asked.Scans, s => Assert.Equal("", s.Integrity));

        var (bench2, rx2) = Twin();
        bench2.Mxe.AdvisoryOnNextTrace = "+1066,\"Align 20 Hz to 30 MHz required - CLEARED\"";
        var ran = new EmissionsRunner(Factors, Limits).Run(Analyzer(), rx2, new Operator(bench2.Mxe), new EmissionsRun());
        Assert.True(ran.Outcome == "complete", $"{ran.Outcome}: {ran.OutcomeDetail}");
        Assert.Contains(ran.Warnings, w => w.Contains("ran an alignment"));
        Assert.Contains(ran.Scans, s => s.Integrity.Contains("+1066") && s.Integrity.Contains("restarted"));
        Assert.Equal("INCOMPLETE", ran.Verdict);
    }

    [Fact]
    public void A_positive_error_code_from_any_other_instrument_still_voids_its_reply()
    {
        // SCPI gives device-specific ERRORS positive codes (the "110, Output unleveled" of an R&S generator): the alignment
        // messages of the MXE are its own advisories, and the positive code of no other instrument is an advisory
        var world = new TestWorld();
        using var gen = world.NewGenerator();
        gen.Connect();
        world.Bench.InjectError("gen", "110,\"Output unleveled; OPU3\"");
        var ex = Assert.Throws<ScpiException>(() => gen.GuardedQuery("FREQ?"));
        Assert.Contains("Output unleveled", ex.Message);
        Assert.Empty(gen.TakeAdvisories());
    }

    [Fact]
    public void The_scan_range_gets_the_preamp_band_too_and_the_meters_preamp_is_read_back()
    {
        var (bench, rx) = Twin();
        var rb = rx.PrepareScan(EmiScanSettings.Of(Template(b => b.InternalPreamp = true).Bands[0]));
        var log = bench.GetInstrument("mxe").CommandLog;
        Assert.Contains(log, c => c.StartsWith(":SENSe:FSCan:SCAN1:POWer:GAIN:BAND ", StringComparison.Ordinal));
        Assert.Equal(bench.Mxe.PreampBand, bench.Mxe.Ranges[0].PreampBand);
        Assert.True(rb.InternalPreamp);
    }

    [Fact]
    public void RF_Input_2_or_an_External_Gain_left_by_TDK_is_set_right_for_the_run_and_put_back_at_its_end()
    {
        var (bench, rx) = Twin();
        bench.Mxe.RfPort = "RFIN2";
        bench.Mxe.ExternalGainDb = 10;
        var rb = rx.PrepareScan(EmiScanSettings.Of(Template().Bands[0]));
        Assert.Equal("RFIN", rb.InputPort);
        Assert.Equal(0, rb.ExternalGainDb, 3);
        Assert.Equal("RFIN", bench.Mxe.RfPort);
        Assert.Equal(0, bench.Mxe.ExternalGainDb, 3);
        Assert.Equal("RFIN", bench.Mxe.Ranges[0].Port);

        var released = rx.Release();
        Assert.Equal("RFIN2", bench.Mxe.RfPort);
        Assert.Equal(10, bench.Mxe.ExternalGainDb, 3);
        Assert.Contains("RF Input 1", released);
        Assert.Contains("External Gain of 10 dB", released);
    }

    [Fact]
    public void A_final_above_3_6_GHz_is_measured_with_the_preselector_centred_on_it()
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.PreselMistuneDb = 3; // the reading is 3 dB low unless the preselector is centred
        bench.Mxe.Emissions.Add(new VirtualEmission(4.5e9, 50));
        var settings = EmiScanSettings.Of(Template(b => { b.StartHz = 4e9; b.StopHz = 5e9; b.StepHz = 1e6; b.RbwHz = 1e6; }).Bands[0]);
        rx.PrepareScan(settings);

        var reading = rx.Measure(4.5e9, settings, 0.1);

        Assert.Equal(50, reading.PeakDbuv, 1);
        Assert.StartsWith("preselector centred at 4500.000 MHz (adjust", reading.Preselector);
        Assert.Equal(1, bench.Mxe.PreselCentres);
        // at less than 3.6 GHz there is nothing to centre
        var low = EmiScanSettings.Of(Template().Bands[0]);
        rx.PrepareScan(low);
        Assert.Equal("", rx.Measure(500e6, low, 0.1).Preselector);
        Assert.Equal(1, bench.Mxe.PreselCentres);
    }

    // ---- the review of the fixes (2026-10-23) ----

    [Fact]
    public void An_average_final_over_its_limit_well_clear_of_the_average_noise_stays_a_FAIL()
    {
        // The first rule compared every detector with the noise of the peak trace. An average reading 1 dB more than its limit, 13 dB
        // more than the noise of the average detector but less than the peak noise + 6, was voided — a real FAIL became INCOMPLETE.
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 52;          // the noise of the peak detector: 45 dBµV/m corrected, 1 dB less than the limit
        bench.Mxe.NoiseAvgBelowPeakDb = 11;     // the average detector reads it 11 dB lower, as a real receiver does
        bench.Mxe.Emissions.Add(new VirtualEmission(500.04e6, 60, AvgBelowPeakDb: 6)); // average 54 at the receiver: 47 corrected, 1 dB more than 46.02
        var template = Template(b =>
        {
            b.MaxPeaks = 1;
            b.Finals.Clear();
            b.Finals.Add(new EmissionsFinal { Detector = EmissionsDetector.CisprAverage, LimitName = "Class B", DwellS = 1 });
        });
        var run = new EmissionsRunner(Factors, Limits).Run(template, rx, new Operator(bench.Mxe), new EmissionsRun());

        var final = Assert.Single(run.Finals, f => Math.Abs(f.Hz - 500.04e6) < 1e6 && f.Polarization == "H");
        Assert.False(final.Pass);
        Assert.Equal("", final.Integrity);
        Assert.Equal("FAIL", run.Verdict);
        Assert.Contains("CISPR avg 41.0", run.Scans[0].NoiseMeters); // the noise of the band, read with every detector before the finals
    }

    [Fact]
    public void The_noise_is_taken_out_before_a_reading_decides()
    {
        Assert.False(EmissionsRunner.Reaches(60, 60, 50));   // the noise itself
        Assert.False(EmissionsRunner.Reaches(61, 60, 56));   // 1 dB more than the noise: the emission is approximately 54, less than 56
        Assert.True(EmissionsRunner.Reaches(61, 60, 54));
        Assert.True(EmissionsRunner.Reaches(70, 50, 69.9));  // 20 dB clear: the noise changes nothing
    }

    [Fact]
    public void A_preselector_that_will_not_centre_is_said_on_the_final_not_claimed_centred()
    {
        var (bench, rx) = Twin();
        bench.Mxe.PreselRefuses = true;
        bench.Mxe.Emissions.Add(new VirtualEmission(4.5e9, 50));
        var settings = EmiScanSettings.Of(Template(b => { b.StartHz = 4e9; b.StopHz = 5e9; b.StepHz = 1e6; b.RbwHz = 1e6; }).Bands[0]);
        rx.PrepareScan(settings);
        var reading = rx.Measure(4.5e9, settings, 0.1);
        Assert.StartsWith("the preselector could NOT be centred at 4500.000 MHz", reading.Preselector);
        Assert.DoesNotContain("preselector centred", reading.Preselector);
    }

    [Fact]
    public void Whether_an_alignment_is_due_is_read_without_running_one_and_a_skipped_alignment_is_no_pass()
    {
        // :CALibration:EXPired? RUNS the expired alignments (the manual): the question before a run must not run them
        var (bench, rx) = Twin();
        bench.Mxe.CalExpired = true;
        Assert.True(rx.Alignment()!.Expired);
        Assert.Equal(0, bench.Mxe.CalAlignments);
        Assert.DoesNotContain(bench.GetInstrument("mxe").CommandLog, c => c.StartsWith(":CALibration:EXPired", StringComparison.OrdinalIgnoreCase));

        // Align Now, All answers 0 when its RF part was skipped because of an interfering signal: this is said, and not accepted as a pass
        bench.InjectError("mxe", "+56,\"Align skipped: 50 MHz interference\"");
        Assert.Contains("skipped", rx.Align());
        Assert.False(MxeScanner.IsAlignmentMessage("+62,\"Align RF failed\""));
        Assert.True(MxeScanner.IsAlignmentMessage("+1066,\"Align 20 Hz to 30 MHz required\""));
        Assert.True(MxeScanner.IsAlignmentDone("+1066,\"Align 20 Hz to 30 MHz required - CLEARED\""));
    }

    [Fact]
    public void The_receiver_check_lets_an_alignment_message_through_as_the_scanner_does()
    {
        var bench = new VirtualBench();
        var profile = new DeviceProfile { Name = "MXE", Class = DeviceClass.EmiReceiver, TransportUri = "virtual://mxe", Quirks = { ["settleMs"] = "0" } };
        using var check = new MxeReceiver(profile, TransportFactory.Create("virtual://mxe", bench));
        check.Connect();
        bench.InjectError("mxe", "+1066,\"Align 20 Hz to 30 MHz required\"");
        Assert.False(string.IsNullOrWhiteSpace(check.GuardedQuery(MxeReceiver.ModeQuery)));
        Assert.Single(check.TakeAdvisories());
    }

    // ---- the report ----

    [Fact]
    public void The_emissions_reports_heading_text_and_signature_blocks_are_well_formed()
    {
        var (bench, rx) = Twin();
        var run = new EmissionsRunner(Factors, Limits).Run(Template(), rx, new Operator(bench.Mxe), new EmissionsRun());
        var html = EmissionsReport.Html(run, layout: new List<ReportBlock>
        {
            ReportBlock.Of("heading", ("text", "Radiated emissions")),
            ReportBlock.Of("paragraph", ("text", "Measured at 3 m.")),
            ReportBlock.Of("signatures"),
        });
        // a quote that was changed at only one end made the attribute of each block continue into the next block ("class=\"hd'>…")
        Assert.DoesNotContain("class=\"hd'", html);
        Assert.DoesNotContain("class=\"txt'", html);
        Assert.DoesNotContain("class=\"sign'", html);
        Assert.Contains("<h2 class='hd'>Radiated emissions</h2>", html);
        Assert.Contains("<p class='txt'>Measured at 3 m.</p>", html);
    }
}
